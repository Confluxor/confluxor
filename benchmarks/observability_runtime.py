"""Paired offline engineering benchmark using published binaries and two disposable clusters."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import importlib.util
import json
import math
import os
from pathlib import Path
import platform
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


def workload(case, number):
    run = str(uuid.uuid4())
    root = f"/api/v1/workspaces/{case.workspace}"
    path = f"{root}/backlog/{case.task}/runs/{run}"
    detail = f"{root}/observability/tasks/{case.task}/runs/{run}"
    # Alternate actual source-generation/check/review and single-invocation work.
    mode = "Build" if number % 4 == 0 else "Analyze"
    start = time.monotonic()
    case.assertEqual(202, case.api("POST", path + "?mode=" + mode)[0])
    q = next(q for q in case.api("GET", root + "/questions")[1] if q["run"] == run)
    case.assertEqual(204, case.api("POST", f"/api/v1/runs/{run}/clarification/answer",
        {"version": q["version"], "scope": q["scope"], "values": {"acceptance": "regression"}})[0])
    for _ in range(300):
        status, job = case.api("GET", path)
        case.assertEqual(200, status)
        if job["state"] == "Completed":
            break
        case.assertNotIn(job["state"], ("Cancelled", "Failed", "Interrupted"))
        time.sleep(.1)
    else:
        raise AssertionError("Published worker did not complete the benchmark run")
    duration = time.monotonic() - start
    return run, duration, detail


def measure_arm(enabled, count, idle_seconds):
    case_type = fixture.InstalledEngineeringWorker
    case_type.setUpClass()
    case = case_type("test_installed_modes_recovery_and_authority")
    try:
        profile = json.loads((ROOT / "deploy/observability/lightweight.json").read_text())
        profile["sampleSeconds"] = 1
        path = case.root / "observability.json"
        path.write_text(json.dumps(profile))
        env = {"ORCHESTRIX_MANAGEMENT_ENGINEERING_WORKERS": "2"}
        if enabled:
            env["ORCHESTRIX_MANAGEMENT_OBSERVABILITY_FILE"] = str(path)
        case.start_worker(engineering_env=env)
        pid = case.worker.pid
        start = time.monotonic()
        cpu, rss = cpu_rss(pid)
        time.sleep(idle_seconds)
        next_cpu, next_rss = cpu_rss(pid)
        idle_cores = (next_cpu - cpu) / (time.monotonic() - start)
        # Warm caches and verifier outside measured load.
        workload(case, 0)
        before = fetch_bytes(case)
        size_file = case.root / "state/operations-v1.json"
        disk_start = size_file.stat().st_size if size_file.is_file() else 0
        cpu, first_rss = cpu_rss(pid)
        load_rss = [first_rss]
        done = threading.Event()
        def sample():
            while not done.wait(.25):
                load_rss.append(cpu_rss(pid)[1])
        monitor = threading.Thread(target=sample)
        monitor.start()
        try:
            begin = time.monotonic()
            with ThreadPoolExecutor(max_workers=2) as pool:
                results = list(pool.map(lambda i: workload(case, i), range(count)))
            elapsed = time.monotonic() - begin
        finally:
            done.set()
            monitor.join()
        load_cpu = (cpu_rss(pid)[0] - cpu) / elapsed
        query_ms = []
        missing = 0
        events = 0
        ingestion = []
        queue_wait = []
        for run, duration, detail in results:
            safe_run = uuid.UUID(run)
            sql = f"""SELECT json_build_object('count',count(*), 'ms',json_agg(
                    extract(epoch FROM persisted_at-observed_at)*1000) FILTER (WHERE kind='job'),
                    'wait',extract(epoch FROM min(observed_at) FILTER (WHERE kind='job' AND state=2) -
                    min(observed_at) FILTER (WHERE kind='job'))*1000)
                    FROM observability.operational_events WHERE workspace_id='{case.workspace}' AND run_id='{safe_run}'"""
            stored = json.loads(case.sql("orchestrix_test", sql).stdout)
            case.assertGreater(stored["count"], 0)
            events += stored["count"]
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
                missing += abs(len(sequences) - stored["count"])
        db_growth = fetch_bytes(case) - before
        file_growth = (size_file.stat().st_size if size_file.is_file() else 0) - disk_start
        # Measure independent post-commit visibility in separate probes after timed throughput.
        # One client monotonic clock from acknowledged admission through a successful authorized read.
        visible = []
        if enabled:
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
        return {"optionalTelemetry": enabled, "workers": 2, "sessions": 2, "runs": count, "sampleSeconds": 1,
                "retentionDays": profile["retentionDays"], "idleCpuCores": idle_cores,
                "idleRssBytes": max(rss, next_rss), "loadCpuCores": load_cpu, "peakLoadRssBytes": max(load_rss),
                "runsPerSecond": count / elapsed, "producedEvents": events, "eventsPerSecond": events / elapsed,
                "eventPageDiscrepancies": missing if enabled else None, "databaseGrowthBytes": db_growth,
                "operationalHistoryGrowthBytes": file_growth, "postCommitVisibilityMs": summary(visible),
                "databaseEventPersistenceMs": summary(ingestion), "authenticatedQueryMs": summary(query_ms),
                "workflowWallSeconds": summary([row[1] for row in results]), "queueToFirstLeaseMs": summary(queue_wait)}
    finally:
        try: case.doCleanups()
        finally: case_type.tearDownClass()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runs", type=int, default=20)
    parser.add_argument("--idle-seconds", type=int, default=10)
    parser.add_argument("--enabled-first", action="store_true")
    args = parser.parse_args()
    if not 20 <= args.runs <= 100 or not 5 <= args.idle_seconds <= 120:
        parser.error("use 20–100 workflows per arm and 5–120 seconds idle")
    required = ("ps", "initdb", "psql", "pg_ctl", "git", "openssl", "dotnet")
    if missing := [v for v in required if not shutil.which(v)]:
        parser.error("missing executable(s) " + ", ".join(missing))
    report = {"platform": platform.platform(), "architecture": platform.machine(), "cpuCount": os.cpu_count(),
              "dotnet": subprocess.check_output(["dotnet", "--version"], text=True).strip(),
              "postgresql": subprocess.check_output(["psql", "--version"], text=True).strip(),
              "revision": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(),
              "backend": "PostgreSQL + bounded native history; remote export disabled", "idleSeconds": args.idle_seconds,
              "physicalMemoryBytes": None, "arms": []}
    if platform.system() == "Darwin":
        info = subprocess.run(["sysctl", "-n", "hw.memsize"], capture_output=True, text=True)
        if info.returncode == 0: report["physicalMemoryBytes"] = int(info.stdout)
    os.umask(0o077)
    dest = ROOT / "diagnostics/v04"
    dest.mkdir(parents=True, exist_ok=True)
    receipt = Path(tempfile.mkdtemp(prefix="paired-", dir=dest)) / "summary.json"
    try:
        for enabled in (args.enabled_first, not args.enabled_first):
            report["arms"].append(measure_arm(enabled, args.runs, args.idle_seconds))
        off, on = sorted(report["arms"], key=lambda a: a["optionalTelemetry"])
        report["throughputLoss"] = 1 - on["runsPerSecond"] / off["runsPerSecond"]
        report["targets"] = {"throughput": report["throughputLoss"] <= .15,
                             "idleCpu": on["idleCpuCores"] - off["idleCpuCores"] <= .02,
                             "idleRss": on["idleRssBytes"] - off["idleRssBytes"] <= 128*1024**2,
                             "loadRss": on["peakLoadRssBytes"] - off["peakLoadRssBytes"] <= 256*1024**2,
                             "eventVisibility": on["postCommitVisibilityMs"]["p95"] is not None and
                                 on["postCommitVisibilityMs"]["p95"] <= 1000,
                             "queryLatency": on["authenticatedQueryMs"]["p95"] is not None and on["authenticatedQueryMs"]["p95"] <= 500,
                             "eventDelivery": on["eventPageDiscrepancies"] == 0}
        passed = all(report["targets"].values())
        print("Paired observability targets passed." if passed else "Paired observability targets failed.")
        return 0 if passed else 1
    finally:
        receipt.write_text(json.dumps(report, indent=2) + "\n")
        print(receipt.relative_to(ROOT))

if __name__ == "__main__":
    raise SystemExit(main())
