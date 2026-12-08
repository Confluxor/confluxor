"""Paired offline engineering benchmark using published binaries and two disposable clusters."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack
import importlib.util
import json
import math
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import tempfile
import threading
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
source = ROOT / "tests/independent/engineering/test_installed_runtime.py"
spec = importlib.util.spec_from_file_location("v04_installed_fixture", source)
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
from benchmark_progress import Progress
receiver_spec = importlib.util.spec_from_file_location("operational_receiver", Path(__file__).with_name("operational_receiver.py"))
receiver_module = importlib.util.module_from_spec(receiver_spec)
receiver_spec.loader.exec_module(receiver_module)


def cpu_rss(pid):
    raw = subprocess.check_output(["ps", "-o", "time=", "-o", "rss=", "-p", str(pid)], text=True).split()
    hours, minutes, seconds = ("0:" + raw[0]).split(":")[-3:]
    return float(seconds) + 60 * int(minutes) + 3600 * int(hours), 1024 * int(raw[1])


def summary(values):
    ordered = sorted(values)
    def rank(p):
        return ordered[math.ceil(len(ordered) * p) - 1] if len(ordered) >= 20 else None
    return {"n": len(ordered), "min": min(ordered, default=None), "max": max(ordered, default=None),
            "p50": rank(.5), "p95": rank(.95)}


def fetch_bytes(case):
    return int(case.sql("orchestrix_test", "SELECT pg_database_size(current_database())").stdout)


def workload(case, number, observations=None):
    run = str(uuid.uuid4())
    root = f"/api/v1/workspaces/{case.workspace}"
    path = f"{root}/backlog/{case.task}/runs/{run}"
    detail = f"{root}/observability/tasks/{case.task}/runs/{run}"
    # Alternate actual source-generation/check/review and single-invocation work.
    mode = "Build" if number % 4 == 0 else "Analyze"
    start = time.monotonic()
    case.assertEqual(202, case.api("POST", path + "?mode=" + mode)[0])
    admitted = time.monotonic()
    q = next(q for q in case.api("GET", root + "/questions")[1] if q["run"] == run)
    case.assertEqual(204, case.api("POST", f"/api/v1/runs/{run}/clarification/answer",
        {"version": q["version"], "scope": q["scope"], "values": {"acceptance": "regression"}})[0])
    answered = time.monotonic()
    polling = 0.0
    for poll in range(300):
        requested = time.monotonic()
        status, job = case.api("GET", path)
        polling += time.monotonic() - requested
        case.assertEqual(200, status)
        if job["state"] == "Completed":
            break
        case.assertNotIn(job["state"], ("Cancelled", "Failed", "Interrupted"))
        time.sleep(.1)
    else:
        raise AssertionError("Published worker did not complete the benchmark run")
    duration = time.monotonic() - start
    if observations is not None:
        observations.append((mode, admitted - start, answered - admitted, poll + 1, polling, duration))
    return run, duration, detail


def wait_for(description, ready, seconds=30):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        if ready():
            return
        time.sleep(.1)
    raise AssertionError("Timed out waiting for " + description)


def stored_sequences(case, runs):
    # Only locally generated UUIDs enter this fixture SQL.
    ids = ",".join("'" + str(uuid.UUID(run)) + "'" for run in runs)
    return {int(row) for row in case.sql("orchestrix_test", f"""
        SELECT sequence FROM observability.operational_events
        WHERE workspace_id='{uuid.UUID(case.workspace)}' AND run_id IN ({ids})""").stdout.splitlines() if row.strip()}


def replay_after_outage(case, receiver, env):
    receiver.set_mode("outage")
    run, _, _ = workload(case, 1)
    required = stored_sequences(case, [run])
    case.assertTrue(required)
    wait_for("retryable receiver outage", lambda: receiver.failures > 0)
    case.assertFalse(required.issubset(receiver.current()[0]))
    case.stop()
    # This cluster was created inside the fixture's private TemporaryDirectory.
    # A physical restart checks replay durability before either worker resumes.
    type(case).stop_database()
    type(case).start()
    case.assertEqual(required, stored_sequences(case, [run]))
    receiver.set_mode("slow")
    start = time.monotonic()
    case.start_worker(engineering_env=env)
    wait_for("committed receiver backlog after worker restart", lambda: required.issubset(receiver.current()[0]))
    elapsed = time.monotonic() - start
    case.assertGreater(receiver.delays, 0)
    receiver.set_mode("healthy")
    return {"backlogEvents":len(required), "disposableDatabaseRestarted":True, "recoverySecondsIncludingStartup":elapsed,
            "retryableRequests":receiver.failures, "slowReceiverRequests":receiver.delays}


def host_sample():
    result = {}
    try:
        result["loadAverage1m"] = os.getloadavg()[0]
    except (AttributeError, OSError):
        pass
    if platform.system() == "Darwin":
        for command, pattern, key in [
            (["sysctl", "-n", "kern.memorystatus_vm_pressure_level"], r"^([0-9]+)$", "memoryPressureLevel"),
            (["pmset", "-g", "therm"], r"CPU_Speed_Limit\s*=\s*([0-9]+)", "cpuSpeedLimitPercent"),
        ]:
            if not shutil.which(command[0]):
                continue
            try:
                answer = subprocess.run(command, capture_output=True, text=True, timeout=2)
                match = re.search(pattern, answer.stdout.strip()) if answer.returncode == 0 else None
                if match:
                    result[key] = int(match[1])
            except (OSError, subprocess.TimeoutExpired):
                pass
    return result


def database_activity(case):
    # Read cluster statistics from a different database. No SQL text, parameters,
    # user or backend identities are selected. Do not reset, flush or enable counters.
    return json.loads(case.sql("postgres", """
        SELECT json_build_object(
          'counters', json_build_object('commits',xact_commit,'rollbacks',xact_rollback,
            'blocksRead',blks_read,'bufferHits',blks_hit,'tuplesReturned',tup_returned,
            'tuplesFetched',tup_fetched,'tuplesInserted',tup_inserted,'tuplesUpdated',tup_updated,
            'tuplesDeleted',tup_deleted,'activeMs',active_time,'blockReadMs',blk_read_time,
            'blockWriteMs',blk_write_time,'deadlocks',deadlocks,'tempBytes',temp_bytes,
            'clusterWalBytes',pg_wal_lsn_diff(pg_current_wal_insert_lsn(),'0/0'),
            'checkpointsTimed',(SELECT num_timed FROM pg_stat_checkpointer),
            'checkpointsRequested',(SELECT num_requested FROM pg_stat_checkpointer)),
          'reset',stats_reset,'ioTiming',current_setting('track_io_timing'),
          'fsync',current_setting('fsync'),'synchronousCommit',current_setting('synchronous_commit'),
          'sharedBuffers',current_setting('shared_buffers'))
        FROM pg_stat_database WHERE datname='orchestrix_test'""").stdout)


def database_process_sample(case):
    # Backend start time distinguishes recycled process IDs. Neither identity is exported.
    def identities():
        rows = case.sql("postgres", """
            SELECT pid, extract(epoch FROM backend_start)
            FROM pg_stat_activity WHERE datname='orchestrix_test' ORDER BY pid
            """).stdout.splitlines()
        return {tuple(row.split("|", 1)) for row in rows}

    before = identities()
    sample = {}
    for pid, started in sorted(before):
        try:
            sample[(pid, started)] = cpu_rss(int(pid))
        except (subprocess.CalledProcessError, IndexError, ValueError):
            # A backend may exit between discovery and the OS sample.
            continue
    # Corroborate the process identity after the OS read to exclude mid-sample reuse.
    current = {identity: sample[identity] for identity in sample.keys() & identities()}
    return current, len(before) - len(current)


def database_process_window(start, end, intermediate=()):
    samples = [start, *intermediate, end]
    before, after = start[0], end[0]
    identities = set().union(*(reading for reading, _ in samples))
    surviving = before.keys() & after.keys()
    first_cpu = {}
    last_cpu = {}
    for reading, _ in samples:
        for identity, (cpu, _) in reading.items():
            first_cpu.setdefault(identity, cpu)
            last_cpu[identity] = cpu

    def rss_total(reading):
        return sum(rss for _, rss in reading.values())

    return {"backendsAtStart": len(before), "backendsAtEnd": len(after),
            "survivingBackends": len(surviving),
            "survivingCpuSeconds": sum(max(0, after[p][0] - before[p][0]) for p in surviving),
            "sumBackendRssAtEndBytes": rss_total(after),
            "sampleCount": len(samples),
            "distinctObservedBackends": len(identities),
            "observedBackendsMissingAtEnd": len(identities - after.keys()),
            "discoveredButUnreadableSamples": sum(missed for _, missed in samples),
            "observedBackendCpuLowerBoundSeconds": sum(max(0, last_cpu[p] - first_cpu[p]) for p in identities),
            "peakSampledSummedBackendRssBytes": max(rss_total(reading) for reading, _ in samples)}

def sample_waits(case):
    row = case.sql("postgres", """
        SELECT count(*) FILTER (WHERE wait_event_type='Lock'),
               count(*) FILTER (WHERE wait_event_type='IO'),
               count(*) FILTER (WHERE state='active'),
               coalesce(max(1000 * extract(epoch FROM clock_timestamp()-xact_start))
                   FILTER (WHERE xact_start IS NOT NULL),0)
        FROM pg_stat_activity WHERE datname='orchestrix_test'""").stdout.strip().split("|")
    return dict(zip(("lockWaiters", "ioWaiters", "activeBackends", "oldestTransactionMs"),
                    (int(row[0]), int(row[1]), int(row[2]), float(row[3])), strict=True))


def attributed_work(observations):
    report = {}
    for mode in ("Build", "Analyze"):
        rows = [row for row in observations if row[0] == mode]
        report[mode] = {name: summary([row[i] for row in rows]) for i, name in enumerate(
            ("admissionSeconds", "clarificationSeconds", "statusRequests", "statusRequestSeconds", "wallSeconds"), 1)}
    return report


def measure_arm(enabled, count, idle_seconds, order=None):
    with Progress("paired", arm="on" if enabled else "off", order=order or ("on-first" if enabled else "off-first"),
                  workers=2, completedWorkflows=0, requiredWorkflows=count) as progress:
        try:
            return run_arm(enabled, count, idle_seconds, progress)
        except Exception as exc:
            exc.benchmark_progress = progress.event()
            raise


def run_arm(enabled, count, idle_seconds, progress):
    # This is a direct fixture invocation, outside unittest's result/error collection.
    # Run every registered cleanup in LIFO order and propagate exceptions to the pair.
    with ExitStack() as cleanup:
        class BenchmarkWorker(fixture.InstalledEngineeringWorker):
            addClassCleanup = staticmethod(cleanup.callback)

        case = BenchmarkWorker("test_installed_modes_recovery_and_authority")
        case.addCleanup = cleanup.callback
        initialization = time.monotonic()
        BenchmarkWorker.setUpClass()
        initialization_seconds = time.monotonic() - initialization
        profile = json.loads((ROOT / "deploy/observability/lightweight.json").read_text())
        profile["sampleSeconds"] = 1
        path = case.root / "observability.json"
        receiver = receiver_module.OperationalReceiver(case) if enabled else None
        if receiver:
            profile["export"] = receiver.config
        path.write_text(json.dumps(profile))
        env = {"ORCHESTRIX_MANAGEMENT_ENGINEERING_WORKERS": "2"}
        if enabled:
            env["ORCHESTRIX_MANAGEMENT_OBSERVABILITY_FILE"] = str(path)
            env["ORCHESTRIX_OBSERVABILITY_EXPORT_TOKEN"] = receiver.key
        startup = time.monotonic()
        case.start_worker(engineering_env=env)
        readiness_seconds = time.monotonic() - startup
        db_ready = database_process_sample(case)
        pid = case.worker.pid
        host_before = host_sample()
        progress.update(phase="idle", state="waiting")
        start = time.monotonic()
        cpu, rss = cpu_rss(pid)
        time.sleep(idle_seconds)
        next_cpu, next_rss = cpu_rss(pid)
        idle_cores = (next_cpu - cpu) / (time.monotonic() - start)
        db_idle = database_process_sample(case)
        # Warm caches and verifier outside measured load.
        progress.update(phase="warmup", state="executing")
        warmup_started = time.monotonic()
        workload(case, 0)
        warmup_seconds = time.monotonic() - warmup_started
        before = fetch_bytes(case)
        size_file = case.root / "state/operations-v1.json"
        disk_start = size_file.stat().st_size if size_file.is_file() else 0
        db_load_start = database_process_sample(case)
        db_before = database_activity(case)
        observations, wait_samples, observer_errors, db_process_samples = [], [], [], []
        progress.update(phase="load")
        cpu, first_rss = cpu_rss(pid)
        load_rss = [first_rss]
        done = threading.Event()
        def sample():
            try:
                while not done.wait(.25):
                    load_rss.append(cpu_rss(pid)[1])
            except Exception as error:
                observer_errors.append(error)

        def sample_database():
            observed_from = time.monotonic()
            try:
                while not done.wait(10):
                    started = time.monotonic()
                    reading = sample_waits(case)
                    db_process_samples.append(database_process_sample(case))
                    reading.update(elapsedSecondsSinceObserverStart=started - observed_from,
                                   observerSeconds=time.monotonic() - started)
                    wait_samples.append(reading)
            except Exception as error:
                observer_errors.append(error)

        def measured(i):
            result = workload(case, i, observations)
            progress.completed()
            return result
        monitor = threading.Thread(target=sample)
        monitor.start()
        db_monitor = threading.Thread(target=sample_database)
        db_monitor.start()
        try:
            begin = time.monotonic()
            with ThreadPoolExecutor(max_workers=2) as pool:
                results = list(pool.map(measured, range(count)))
            elapsed = time.monotonic() - begin
        finally:
            done.set()
            monitor.join()
            try:
                # Capture worker CPU before waiting for a statistics client to exit.
                final_cpu = cpu_rss(pid)[0]
            finally:
                db_monitor.join()
        if observer_errors:
            raise observer_errors[0]
        case.assertGreater(len(load_rss), 1)
        load_cpu = (final_cpu - cpu) / elapsed
        progress.update(phase="reconcile")
        db_after = database_activity(case)
        db_load_end = database_process_sample(case)
        host_after = host_sample()
        case.assertEqual(db_before["reset"], db_after["reset"])
        deltas = {key: value - db_before["counters"][key] for key, value in db_after["counters"].items()}
        case.assertTrue(all(value >= 0 for value in deltas.values()))
        case.assertEqual(count, len(observations))
        query_ms = []
        missing = 0
        events = 0
        ingestion = []
        queue_wait = []
        for run, duration, detail in results:
            safe_run = uuid.UUID(run)
            sql = f"""WITH events AS (
                    SELECT sequence, job_id, kind, state, persisted_at, observed_at
                    FROM observability.operational_events
                    WHERE workspace_id='{uuid.UUID(case.workspace)}' AND run_id='{safe_run}'
                ), parent AS (
                    SELECT sequence,state,persisted_at,
                        lead(persisted_at) OVER (ORDER BY sequence) AS next_at
                    FROM events WHERE kind='job' AND job_id='{safe_run}'
                ), claimed AS (
                    SELECT min(sequence) AS first_claim FROM parent WHERE state IN (2,3)
                )
                SELECT json_build_object(
                    'ids', (SELECT json_agg(sequence ORDER BY sequence) FROM events),
                    'ms', (SELECT json_agg(extract(epoch FROM persisted_at-observed_at)*1000)
                        FROM events WHERE kind='job'),
                    'wait', (SELECT CASE WHEN count(*) > 0 AND bool_and(next_at >= persisted_at)
                        THEN sum(extract(epoch FROM next_at-persisted_at)*1000) FILTER (WHERE state IN (0,1))
                        END FROM parent,claimed WHERE sequence<first_claim))"""
            stored = json.loads(case.sql("orchestrix_test", sql).stdout)
            required = set(stored["ids"] or [])
            case.assertTrue(required)
            events += len(required)
            ingestion.extend(stored["ms"] or [])
            if stored["wait"] is not None:
                queue_wait.append(stored["wait"])
            if enabled:
                after = 0
                sequences = set()
                while after is not None:
                    started = time.monotonic()
                    status, page = case.api("GET", detail + "?after=" + str(after))
                    query_ms.append(1000 * (time.monotonic() - started))
                    case.assertEqual(200, status)
                    ids = [e["sequence"] for e in page["events"]]
                    case.assertEqual(ids, sorted(set(ids)))
                    case.assertFalse(sequences.intersection(ids))
                    sequences.update(ids)
                    after = page["nextAfter"]
                missing += len(sequences.symmetric_difference(required))
        delivery = None
        if receiver:
            progress.update(phase="delivery")
            expected = stored_sequences(case, [row[0] for row in results])
            case.assertEqual(events, len(expected))
            wait_for("all measured run events at receiver", lambda: expected.issubset(receiver.current()[0]))
            end_delivery = time.monotonic()
            delivered, attempts, span_count = receiver.current()
            case.assertFalse(receiver.errors)
            case.assertGreater(span_count, 0)
            def measured_history():
                samples = json.loads(size_file.read_text())["samples"]
                return samples[-1] if samples else {}
            wait_for("final healthy sampler after load", lambda: measured_history().get("exportedEvents", 0) >= len(expected))
            sample = measured_history()
            delivery = {"healthyTraceDrops":sample["droppedTraceExports"], "expiredEvents":sample["expiredUndelivered"],
                        "pendingTraceExportsAtObservation":sample["pendingTraceExports"],
                        "recentTraceEvictions":sample["traceEvictions"], "uniqueMeasuredEvents":len(expected & delivered), "missingMeasuredEvents":len(expected - delivered),
                        "measuredEventsPerSecondIncludingDrain":len(expected) / (end_delivery - begin),
                        "duplicatesIncludingWarmup":attempts - len(delivered), "receivedSpansIncludingWarmup":span_count}
        db_growth = fetch_bytes(case) - before
        file_growth = (size_file.stat().st_size if size_file.is_file() else 0) - disk_start
        # Measure independent post-commit visibility in separate probes after timed throughput.
        # One client monotonic clock from acknowledged admission through a successful authorized read.
        visible = []
        if enabled:
            progress.update(phase="visibility")
            root = f"/api/v1/workspaces/{case.workspace}"
            for _ in range(20):
                run = str(uuid.uuid4())
                target = f"{root}/backlog/{case.task}/runs/{run}"
                case.assertEqual(202, case.api("POST", target + "?mode=Analyze")[0])
                accepted = time.monotonic()
                status, page = case.api("GET", f"{root}/observability/tasks/{case.task}/runs/{run}")
                case.assertEqual(200, status)
                case.assertTrue(any(e["kind"] == "job" and e["job"] == run for e in page["events"]))
                visible.append((time.monotonic() - accepted)*1000)
                case.assertIn(case.api("POST", target + "/cancel")[0], (200, 202))
        progress.update(phase="replay" if receiver else "cleanup")
        fault = replay_after_outage(case, receiver, env) if receiver else None
        progress.update(phase="cleanup")
        return {"workloadByMode": attributed_work(observations), "loadSeconds": elapsed, "warmupSeconds": warmup_seconds,
                "fixtureInitializationSeconds": initialization_seconds, "startToReadinessSeconds": readiness_seconds,
                "databaseBackendIdle": database_process_window(db_ready, db_idle),
                "databaseBackendLoad": database_process_window(db_load_start, db_load_end, db_process_samples),
                "hostBeforeIdle": host_before, "hostAfterLoad": host_after,
                "databaseCounterDeltas": deltas, "databaseWaitSamples": wait_samples,
                "databaseSettings": {k: db_after[k] for k in ("ioTiming", "fsync", "synchronousCommit", "sharedBuffers")},
                "receiverDelivery":delivery, "outageAndReplay":fault, "optionalTelemetry": enabled, "workers": 2, "sessions": 2, "runs": count, "sampleSeconds": 1,
                "retentionDays": profile["retentionDays"], "idleCpuCores": idle_cores,
                "idleRssBytes": max(rss, next_rss), "loadCpuCores": load_cpu, "peakLoadRssBytes": max(load_rss),
                "runsPerSecond": count / elapsed, "producedEvents": events, "eventsPerSecond": events / elapsed,
                "eventPageDiscrepancies": missing if enabled else None, "databaseGrowthBytes": db_growth,
                "operationalHistoryGrowthBytes": file_growth, "postCommitVisibilityMs": summary(visible),
                "databaseEventPersistenceMs": summary(ingestion), "authenticatedQueryMs": summary(query_ms),
                "workflowWallSeconds": summary([row[1] for row in results]), "parentQueueResidenceBeforeFirstClaimMs": summary(queue_wait)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runs", type=int, default=20)
    parser.add_argument("--idle-seconds", type=int, default=10)
    order = parser.add_mutually_exclusive_group()
    order.add_argument("--enabled-first", action="store_true")
    order.add_argument("--both-orders", action="store_true", help="measure two independent pairs in opposite orders")
    args = parser.parse_args()
    if not 20 <= args.runs <= 100 or not 5 <= args.idle_seconds <= 120:
        parser.error("use 20–100 workflows per arm and 5–120 seconds idle")
    required = ("ps", "initdb", "psql", "postgres", "git", "openssl", "dotnet")
    if missing := [v for v in required if not shutil.which(v)]:
        parser.error("missing executable(s) " + ", ".join(missing))
    orders = (False, True) if args.both_orders else (args.enabled_first,)
    results = [measure_pair(enabled_first, args.runs, args.idle_seconds) for enabled_first in orders]
    passed = all(results)
    print("Paired observability targets passed." if passed else "Paired observability targets failed.")
    return 0 if passed else 1


def measure_pair(enabled_first, runs, idle_seconds):
    report = {"platform": platform.platform(), "architecture": platform.machine(), "cpuCount": os.cpu_count(),
              "dotnet": subprocess.check_output(["dotnet", "--version"], text=True).strip(),
              "postgresql": subprocess.check_output(["psql", "--version"], text=True).strip(),
              "revision": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(),
              "backend": "PostgreSQL + bounded native history and scoped loopback OTLP/HTTPS under load", "idleSeconds": idle_seconds,
              "physicalMemoryBytes": None, "arms": []}
    if platform.system() == "Darwin":
        info = subprocess.run(["sysctl", "-n", "hw.memsize"], capture_output=True, text=True)
        if info.returncode == 0: report["physicalMemoryBytes"] = int(info.stdout)
    os.umask(0o077)
    dest = ROOT / "diagnostics/v04"
    dest.mkdir(parents=True, exist_ok=True)
    receipt = Path(tempfile.mkdtemp(prefix="paired-", dir=dest)) / "summary.json"
    def save():
        pending = receipt.with_suffix(".pending")
        pending.write_text(json.dumps(report, indent=2) + "\n")
        pending.replace(receipt)
    save()
    try:
        for enabled in (enabled_first, not enabled_first):
            report["arms"].append(measure_arm(enabled, runs, idle_seconds, "on-first" if enabled_first else "off-first"))
            save()
        off, on = sorted(report["arms"], key=lambda a: a["optionalTelemetry"])
        report["throughputLoss"] = 1 - on["runsPerSecond"] / off["runsPerSecond"]
        report["targets"] = {"throughput": report["throughputLoss"] <= .15,
                             "idleCpu": on["idleCpuCores"] - off["idleCpuCores"] <= .02,
                             "idleRss": on["idleRssBytes"] - off["idleRssBytes"] <= 128*1024**2,
                             "loadRss": on["peakLoadRssBytes"] - off["peakLoadRssBytes"] <= 256*1024**2,
                             "eventVisibility": on["postCommitVisibilityMs"]["p95"] is not None and
                                 on["postCommitVisibilityMs"]["p95"] <= 1000,
                             "queryLatency": on["authenticatedQueryMs"]["p95"] is not None and on["authenticatedQueryMs"]["p95"] <= 500,
                             "eventDelivery": on["eventPageDiscrepancies"] == 0 and on["receiverDelivery"]["missingMeasuredEvents"] == 0,
                             "healthyOptionalDelivery": on["receiverDelivery"]["healthyTraceDrops"] == 0 and on["receiverDelivery"]["expiredEvents"] == 0}
        passed = all(report["targets"].values())
        Progress("paired", order="on-first" if enabled_first else "off-first").update(
            phase="targets", state="completed" if passed else "failed")
        return passed
    except Exception as exc:
        report["failure"] = fixture.helpers.diag.exception_failure(exc)
        if hasattr(exc, "benchmark_progress"):
            report["lastActivity"] = exc.benchmark_progress
        raise
    finally:
        save()
        print(receipt.relative_to(ROOT), flush=True)

if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as exc:
        print(json.dumps(fixture.helpers.diag.exception_failure(exc)), flush=True)
        raise SystemExit(1) from None
