"""Native PostgreSQL 17 historical-growth gate. Run from a clean, committed checkout."""
import argparse
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack
import csv
import hashlib
import importlib.util
import json
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("growth_fixture", ROOT / "tests/independent/persistence/test_t05_postgresql.py")
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
from benchmark_progress import Progress

REFERENCE = "c80903ea4e4c30c9cb37896f344d09450667bdac"
SIZES = (0, 100, 1000, 10000)
OPERATIONS = ("empty", "authority", "checkpoint")
MUTATIONS = ("enqueue", "acquire", "renew", "dispatch", "unknown", "reconcile", "replay", "recover", "cancel")
MEASURED = 40
DATABASE = "orchestrix_test"
PROFILING = """
logging_collector = on
log_destination = 'csvlog'
log_filename = 'growth.csv.log'
log_rotation_age = 0
log_rotation_size = 0
log_statement = 'all'
log_parameter_max_length = 0
log_parameter_max_length_on_error = 0
log_lock_waits = on
deadlock_timeout = '1ms'
log_statement_stats = on
session_preload_libraries = 'auto_explain'
auto_explain.log_min_duration = 0
auto_explain.log_analyze = on
auto_explain.log_timing = off
auto_explain.log_verbose = on
auto_explain.log_format = 'json'
auto_explain.log_parameter_max_length = 0
"""


class GrowthInvariant(AssertionError):
    """Identifiers are constructed only from fixed, fixture-owned operation names."""


def require(condition, message):
    if not condition:
        raise GrowthInvariant(message)


def write_receipt(path, value):
    pending = path.with_suffix(".pending")
    pending.write_text(json.dumps(value, indent=2) + "\n")
    pending.replace(path)


def invoke(case, dll, action, size, worker=0, repetitions=1, barrier="-"):
    result = subprocess.run([case.tools["dotnet"], str(dll), action, str(case.port), str(size),
                            str(worker), str(repetitions), str(barrier)], cwd=case.root,
                            env=case.env, input=case.password + "\n", capture_output=True,
                            text=True, timeout=3600 if action == "seed" else 180)
    if result.returncode:
        raise fixture.diag.FixtureCommandFailure("dotnet", 0, result.returncode, result.stderr)
    return json.loads(result.stdout) if action in (*OPERATIONS, "mutation-cycle") else None


def transaction_counts(case):
    # The observer connects to postgres. Each measured process disposes its
    # independent pool before the final read. Counters include background activity.
    for _ in range(50):
        fields = case.sql("postgres", """
            SELECT xact_commit, xact_rollback, numbackends FROM pg_stat_database
            WHERE datname='orchestrix_test'
            """).stdout.strip().split("|")
        if len(fields) == 3 and fields[2] == "0":
            return tuple(map(int, fields[:2]))
        time.sleep(.02)
    raise RuntimeError("Could not isolate the target database transaction sample")


def timed(case, dll, size, operation, workers, repetitions=MEASURED):
    before = transaction_counts(case)
    with tempfile.TemporaryDirectory(dir=case.root) as folder, ThreadPoolExecutor(max_workers=workers) as pool:
        barrier = Path(folder)
        processes = [pool.submit(invoke, case, dll, operation, size, i, repetitions, barrier) for i in range(workers)]
        try:
            deadline = time.monotonic() + 100
            while not all((barrier / f"ready-{i}").is_file() for i in range(workers)):
                for process in processes:
                    if process.done():
                        process.result()
                        raise RuntimeError("Worker exited before benchmark barrier")
                require(time.monotonic() < deadline, "benchmark startup timed out")
                time.sleep(.02)
        finally:
            (barrier / "go").touch()
        rows = [process.result() for process in processes]
    after = transaction_counts(case)
    samples = sorted(t for row in rows for t in row["samples"])
    require(len(samples) == repetitions * workers, "incomplete latency sample")
    elapsed = (max(row["end"] for row in rows) - min(row["start"] for row in rows)) / rows[0]["frequency"]
    return {"processes": rows, "databaseCommittedIncludingWarmup": after[0] - before[0],
            "databaseRolledBackIncludingWarmup": after[1] - before[1], "p50Ms": samples[math.ceil(.50 * len(samples))-1],
            "p95Ms": samples[math.ceil(.95 * len(samples))-1], "maxMs": samples[-1],
            "operationsPerSecond": len(samples)/elapsed}


def descendants(plan):
    yield plan
    for child in plan.get("Plans", []):
        yield from descendants(child)


def summarize_plans(logs, application):
    counts = Counter()
    per_query = []
    write_targets = []
    statement_costs = {}
    for row in logs:
        if len(row) < 23 or row[22] != application:
            continue
        message = row[13]
        if match := re.match(r"^(?:statement|execute [^:]+):\s*(.*)", message, re.S | re.I):
            counts["sqlStatements"] += 1
            command = match[1].strip().lower()
            if command.startswith(("begin", "start transaction")):
                counts["explicitTransactions"] += 1
            if re.match(r"^commit(?:;|$|\s)", command):
                counts["commits"] += 1
            if re.match(r"^rollback(?:;|$|\s)", command):
                counts["rollbacks"] += 1
            if command.startswith(("insert ", "update ", "delete ", "merge ", "truncate ")):
                counts["writeStatements"] += 1
        if waiting := re.search(r"acquired .* after ([\d.]+) ms", message):
            counts["loggedLockWaitMs"] += float(waiting[1])
        if message == "QUERY STATISTICS":
            cost = re.search(r"([\d.]+) s user, ([\d.]+) s system", row[14])
            if cost:
                counts["serverCpuMs"] += 1000 * (float(cost[1]) + float(cost[2]))
        if " plan:\n" not in message:
            continue
        entry = json.loads(message.split(" plan:\n", 1)[1])
        if isinstance(entry, list):
            entry, = entry
        plan = entry["Plan"]
        nodes = list(descendants(plan))
        for node in nodes:
            if node["Node Type"] == "ModifyTable":
                write_targets.append([node.get("Operation"), node.get("Schema"), node.get("Relation Name")])
        transfers = plan["Actual Rows"] * plan["Actual Loops"]
        counts["plannedStatements"] += 1
        counts["rowsReturned"] += transfers
        counts["rowLockPlans"] += sum(node["Node Type"] == "LockRows" for node in nodes)
        relations = sorted({node.get("Relation Name") for node in nodes if node.get("Schema") in
            ("orchestration", "accounting", "observability") and node.get("Relation Name")})
        sql = " ".join(entry["Query Text"].lower().split())
        shape = hashlib.sha256(sql.encode()).hexdigest()
        category = "application" if relations else "other"
        if sql.startswith("with expected(name, login, connection_limit) as"):
            category = "checkout-session"
        elif sql.startswith("with identities as") and "expected_tables(namespace, name)" in sql:
            category = "checkout-schema"
        elif sql.startswith("select to_regclass($1::text) is not null"):
            category = "checkout-relation-probe"
        cost = statement_costs.setdefault(shape, {"category": category, "calls": 0,
            "resultRows": 0, "catalogRelationVisits": 0})
        cost["calls"] += 1
        cost["resultRows"] += transfers
        for node in nodes:
            if node.get("Schema") != "pg_catalog" or "Relation Name" not in node:
                continue
            if "Actual Loops" not in node or "Actual Rows" not in node:
                cost["catalogRelationVisits"] = None
            elif cost["catalogRelationVisits"] is not None:
                cost["catalogRelationVisits"] += node["Actual Loops"] * (node["Actual Rows"] +
                    node.get("Rows Removed by Filter", 0) + node.get("Rows Removed by Index Recheck", 0))
        if not relations:
            continue
        probe = (sql.startswith("select exists (select from orchestration.scheduled_jobs ")
                 and "from orchestration.scheduler_state" in sql) or sql == (
            "select exists (select from orchestration.remote_build_verification "
            "where verified is null and next_attempt_at <= statement_timestamp())")
        # A complete history transfer or a new query shape is visible even if wall time improves.
        # Hash the parameterized query shape. Raw statements and parameters stay private.
        examined = Counter()
        for node in nodes:
            if node.get("Schema") in ("orchestration", "accounting", "observability") and node.get("Relation Name"):
                examined[node["Relation Name"]] += node.get("Actual Loops", 0) * (node.get("Actual Rows", 0) +
                    node.get("Rows Removed by Filter", 0) + node.get("Rows Removed by Index Recheck", 0))
        hydration = sql.startswith(("select j.job_id, t.task_id,", "select job_id, lease_epoch, account_id,",
                                    "select event_id, job_id, format_version, terminal_confirmed,",
                                    "select payload::text from orchestration.clarification_events",
                                    "select event_id, job_version, event_kind, payload::text"))
        bounded = bool(re.search(r"\bwhere (?:j\.)?job_id\s*=\s*(?:\$1\b|any\(\$1\))", sql)) if hydration else None
        per_query.append({"identityBoundHydration": bounded, "relations": relations, "returned": transfers, "existenceProbe": probe,
                          "shape": shape, "relationNodeRows": dict(examined)})
    require(counts["sqlStatements"] > 0 and counts["plannedStatements"] > 0 and per_query, "no statement/plan attribution")
    return {**{key: counts[key] for key in ("sqlStatements", "explicitTransactions", "plannedStatements",
            "rowsReturned", "rowLockPlans", "writeStatements", "loggedLockWaitMs", "commits", "rollbacks")},
            "statementCosts": statement_costs,
            "verifiedSessionChecks": sum(c["calls"] for c in statement_costs.values() if c["category"] == "checkout-session"),
            "serverCpuMs": counts.get("serverCpuMs"), "writeTargets": write_targets, "dataQueries": per_query}


def structural(case, dll, size, mutation_times=None, operations=OPERATIONS):
    # Enable tracing after all fixture credentials and seed records have been created.
    # Changes are confined to this disposable data directory. No extension/role/schema changes.
    case.stop_database()
    with (case.data / "postgresql.conf").open("a") as conf:
        conf.write(PROFILING)
    case.start()
    applications = {op: "growth-"+op+"-0" for op in operations}
    if mutation_times is None:
        for operation in operations:
            invoke(case, dll, operation, size)
    else:
        applications = {}
        for tenant in (0, 1):
            result = invoke(case, dll, "mutation-cycle", size, worker=tenant)
            for op in MUTATIONS:
                key = f"{op}-{tenant}"
                mutation_times[key] = result[op]
                applications[key] = "growth-mut-" + key
    case.stop_database()  # flush collector before reading
    csv.field_size_limit(4 * 1024 * 1024)
    records = []
    accepted_applications = set(applications.values())
    for log in sorted((case.data / "log").glob("*.csv")):
        with log.open(newline="", errors="strict") as stream:
            records.extend(row for row in csv.reader(stream) if len(row)>22 and row[22] in accepted_applications)
    # Disable sampling before the full-ledger oracle and subsequent settlement writes.
    with (case.data / "postgresql.conf").open("a") as conf:
        conf.write("\nlog_statement = 'none'\nsession_preload_libraries = ''\nlog_statement_stats = off\n")
    case.start()
    return {key: summarize_plans(records, app) for key, app in applications.items()}


def check_structural(structure):
    empty = structure["empty"]
    require(0 < len(empty["dataQueries"]) <= 2 and all(q["existenceProbe"] and q["returned"] == 1
            for q in empty["dataQueries"]), "empty-poll statement, scalar or history transfer budget")
    for op, report in structure.items():
        require(report["writeStatements"] == 0 and report["rowLockPlans"] == 0, op + " writes or row locks")
    checkpoint = structure["checkpoint"]["dataQueries"]
    require(all(q["returned"] <= (3 if "resource_reservations" in q["relations"] else 1)
                for q in checkpoint), "checkpoint transferred unrelated rows")
    require(all(q["returned"] <= 1 for q in structure["authority"]["dataQueries"]),
            "authority transferred unrelated historical rows")


def check_mutations(reports, baseline):
    expected = {f"{action}-{tenant}" for action in MUTATIONS for tenant in (0, 1)}
    require(set(reports) == set(baseline) == expected, "incomplete mutation profiles")
    for key in sorted(expected):
        current, first = reports[key], baseline[key]
        require(current["explicitTransactions"] > 0 and current["dataQueries"], key + " missing transaction attribution")
        if key.startswith("replay-"):
            # V05 records the decision and its sequence in the same transaction.
            # Capture every ModifyTable target, including those in nested CTEs.
            expected_targets = [["Insert", "observability", "operational_streams"],
                                ["Insert", "observability", "operational_events"]]
            require(current["writeStatements"] == 2 and current["writeTargets"] == expected_targets,
                    key + " replay wrote outside the single required audit event")
        else:
            require(current["writeStatements"] > 0, key + " missing durable transition")
        for counter in ("sqlStatements", "explicitTransactions", "writeStatements", "plannedStatements", "commits", "rollbacks"):
            require(current[counter] == first[counter], key + " additional or missing SQL statements/transactions")
        # At zero seeds the oracle already contains the same two settled control jobs and all
        # earlier measured jobs. Equal result cardinality per query shape prevents a constant
        # total from concealing additional history returned by an individual query.
        def shape_counts(report):
            return Counter((q["shape"], q["returned"]) for q in report["dataQueries"])
        require(shape_counts(current) == shape_counts(first), key + " changed query shapes or transferred rows")
        # During recovery, at most two matching expired jobs have three reservations each.
        # Other calls target one job; format/tenant metadata and grouped totals can supply
        # up to three scalar balance rows. Count root results, not internal aggregate inputs.
        for query in current["dataQueries"]:
            require(query.get("identityBoundHydration") is not False, key + " unscoped job history hydration")
            relations = set(query["relations"])
            if relations & {"resource_reservations", "scheduled_jobs", "settlement_events", "clarification_events"}:
                bound = 6 if key.startswith("recover-") else 3
                require(query["returned"] <= bound, key + " unrelated historical records")

def check_replay_projection(case, measured=()):
    # finish replays the two settled control jobs (-2 in tenant zero, -1 in tenant one).
    controls = [
        "00000000-0005-0001-0000-000000000000|fffffffe-0001-0001-0000-000000000000|1",
        "00000001-0005-0001-0000-000000000000|ffffffff-0001-0001-0000-000000000000|1",
    ]
    # Compare the whole database, including any incorrectly unscoped decision.
    rows = case.sql(DATABASE, """
        SELECT workspace_id, job_id, count(*) FROM observability.operational_events
        WHERE kind='security-decision' AND state=8 GROUP BY workspace_id, job_id ORDER BY workspace_id, job_id
        """).stdout.strip().splitlines()
    require(rows == sorted([*controls, *measured]),
            "control and measured replays must each produce exactly one security decision in their own tenant")


def mutation_projection(case, size):
    counts = case.sql(DATABASE, """
       SELECT workspace_id, count(*) FROM observability.operational_events
       WHERE kind='settlement' GROUP BY workspace_id ORDER BY workspace_id;
       """).stdout.strip().splitlines()
    expected = [f"{tenant:08x}-0005-0001-0000-000000000000|{size//2+4}" for tenant in (0,1)]
    require(counts == expected, "mutation settlement projection or tenant mismatch")
    # Each measured dispatch/receipt and cancellation must remain attributable to its own
    # tenant. The deterministic UUID layout matches the probe's signed integer job keys.
    runs = [(f"{(n-tenant) & 0xffffffff:08x}-0001-0001-0000-000000000000",
             f"{tenant:08x}-0005-0001-0000-000000000000", events)
            for tenant in (0,1) for n,events in ((-10,2),(-12,0),(-14,1))]
    # The mutation-cycle replay follows an earlier settlement replay in each tenant.
    # Enforce the exact count and identity of both cohorts, including the absence of other events.
    measured = [f"{workspace}|{job}|1" for job, workspace, settlements in runs if settlements == 2]
    check_replay_projection(case, measured)
    for run, workspace, events in runs:
        values = case.sql(DATABASE, f"""
            SELECT count(*) FILTER (WHERE workspace_id IS DISTINCT FROM '{workspace}'::uuid),
                   count(*) FILTER (WHERE kind='settlement'), count(*) FILTER (WHERE kind='job')
            FROM observability.operational_events WHERE job_id='{run}'::uuid
            """).stdout.strip().split("|")
        require(len(values)==3 and values[:2]==["0",str(events)] and int(values[2])>0,
                "mutation job event isolation and settlement attribution")

def version(case):
    return case.sql(DATABASE, "SELECT version FROM orchestration.scheduler_state WHERE singleton").stdout.strip()


def projection(case, size):
    counts = case.sql(DATABASE, """
        SELECT count(*) FROM observability.operational_events WHERE kind='settlement' GROUP BY workspace_id
        ORDER BY workspace_id;
        """).stdout.split()
    require(len(counts) == 2 and all(int(c) == size//2 + 1 for c in counts), "workspace settlement event projection")
    check_replay_projection(case)


def build_probe(dotnet, scratch, reference=False):
    scratch = scratch.resolve()
    build_root = ROOT
    if reference:
        build_root = scratch / "v04"
        build_root.mkdir()
        archive = scratch / "v04.tar"
        reference_names = {
            "Confluxor.Core": "Orchestrix.Core",
            "Confluxor.Persistence.PostgreSql": "Orchestrix.Persistence.PostgreSql",
        }
        subprocess.run(["git","-C",str(ROOT),"archive","--format=tar","-o",str(archive),REFERENCE,
                        *(f"src/{name}" for name in reference_names.values()), "Directory.Build.targets",
                        "global.json"],check=True)
        with tarfile.open(archive) as tree:
            tree.extractall(build_root, filter="data")
        project = build_root / "benchmarks/SchedulingGrowth"
        project.mkdir(parents=True)
        probe = ROOT / "benchmarks/SchedulingGrowth"
        source = (probe / "Program.cs").read_text(encoding="utf-8")
        references = (probe / "SchedulingGrowth.csproj").read_text(encoding="utf-8")
        # The immutable reference predates rebranding. Adapt only the copied probe's imports and references.
        for current, historical in reference_names.items():
            source = source.replace(f"using {current}", f"using {historical}")
            references = references.replace(f"/{current}/{current}.csproj", f"/{historical}/{historical}.csproj")
        (project / "Program.cs").write_text(source, encoding="utf-8")
        (project / "SchedulingGrowth.csproj").write_text(references, encoding="utf-8")
    artifacts = scratch / ("reference-artifacts" if reference else "candidate-artifacts")
    cmd = [dotnet,"build",str(build_root / "benchmarks/SchedulingGrowth/SchedulingGrowth.csproj"),"-c","Release",
           "--artifacts-path",str(artifacts),"--disable-build-servers","-m:1",
           "-p:NuGetAudit=true","-p:NuGetAuditMode=all"]
    if reference:
        cmd.append("-p:DefineConstants=V04_REFERENCE")
    subprocess.run(cmd,check=True,timeout=360,cwd=build_root,env={
        **os.environ, "NUGET_HTTP_CACHE_PATH":str(scratch / "http-cache"), "DOTNET_CLI_TELEMETRY_OPTOUT":"1"})
    return artifacts / "bin/SchedulingGrowth/release/SchedulingGrowth.dll"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--functional-only", action="store_true",
                        help="verify one deterministic SQL structure and projection case without workload timings")
    args = parser.parse_args()
    with Progress("growth") as progress:
        return run_growth(progress, args.functional_only)


def run_growth(progress, functional_only=False):
    os.umask(0o077)
    directory = ROOT / "diagnostics/v041"
    directory.mkdir(parents=True, exist_ok=True)
    sizes = (100,) if functional_only else SIZES
    prefix = "structure-" if functional_only else "growth-"
    receipt = Path(tempfile.mkdtemp(prefix=prefix, dir=directory)) / "summary.json"
    report = {"format": 1, "referenceRevision": REFERENCE, "passed": False, "source": fixture.diag.source_state(), "historySizes": list(sizes),
              "fixedIterations": 0 if functional_only else MEASURED, "lockWaitReportingThresholdMs": 1, "arms": []}
    write_receipt(receipt, report)
    try:
        require(not report["source"]["uncommittedInputs"], "Growth acceptance requires committed source")
        dotnet = shutil.which("dotnet")
        require(dotnet, ".NET 10 is required")
        with tempfile.TemporaryDirectory() as artifacts:
            progress.update(phase="build")
            dll = build_probe(dotnet, Path(artifacts))
            reference_dll = build_probe(dotnet, Path(artifacts), True)
            for size in sizes:
                progress.update(phase="setup", historySize=0, requiredHistorySize=size)
                arm = {"seededTerminalJobs": size, "activeDispatchedJobs": 2, "timings": {}}
                report["arms"].append(arm)
                with ExitStack() as lifecycle:
                    class Growth(fixture.DisposablePostgreSqlFixture):
                        log_directory = "v041/database"
                        addClassCleanup = staticmethod(lifecycle.callback)

                        @classmethod
                        def prepare_databases(cls):
                            cls.create_database(DATABASE,"orchestrix_test_owner","orchestrix_test_migrator","orchestrix_test")

                    Growth.setUpClass()
                    invoke(Growth, reference_dll, "migrate", size)
                    with tempfile.TemporaryDirectory(dir=Growth.root) as counter:
                        progress.seed_counter = Path(counter) / "committed"
                        progress.update(phase="seed")
                        invoke(Growth, reference_dll, "seed", size, barrier=counter)
                        progress.update(phase="reference", historySize=size)
                        progress.seed_counter = None
                    Growth.sql(DATABASE, "ANALYZE")
                    # Actual V04 worker pump on the same valid fixture before candidate schema upgrade.
                    # Five warmups and five descriptive reference samples; no timing comparison gate.
                    if not functional_only:
                        progress.update(phase="reference", workers=1)
                        arm["v04ReferenceEmptyOneProcess"] = timed(Growth, reference_dll, size, "empty", 1, 5)
                        write_receipt(receipt, report)
                    progress.update(phase="upgrade")
                    invoke(Growth, dll, "upgrade", size)
                    before = version(Growth)
                    if not functional_only:
                        for workers in (1,2):
                            for op in OPERATIONS:
                                progress.update(phase=op, workers=workers)
                                arm["timings"][f"{op}-{workers}"] = timed(Growth, dll, size, op, workers)
                                write_receipt(receipt, report)
                    progress.update(phase="structure")
                    arm["structural"] = structural(Growth, dll, size)
                    require(version(Growth) == before, "Read-only workloads changed scheduler version")
                    check_structural(arm["structural"])
                    members = structural(Growth, dll, size, operations=("members-snapshot", "members-scoped"))
                    arm["memberListing"] = members
                    scoped = members["members-scoped"]
                    require(scoped["verifiedSessionChecks"] == members["members-snapshot"]["verifiedSessionChecks"] == 1,
                            "member listings must verify one logical checkout")
                    require(scoped["rowsReturned"] <= members["members-snapshot"]["rowsReturned"],
                            "scoped member listing transferred more rows than full snapshot")
                    require(scoped["dataQueries"] and all(set(q["relations"]) <= {"scheduler_state", "workspace_membership_events"}
                                for q in scoped["dataQueries"]), "member listing read unrelated application tables")
                    write_receipt(receipt, report)
                    progress.update(phase="projection")
                    invoke(Growth, dll, "finish", size)
                    projection(Growth,size)
                    arm["measuredLatencyWorkflows"] = 0
                    arm["postMeasurementSettledActiveJobs"] = 2
                    write_receipt(receipt, report)
                    # The original read-only arm, oracle and projection have finished.
                    progress.update(phase="mutation")
                    arm["mutationProcessSamples"] = {}
                    arm["mutationProfiles"] = structural(Growth, dll, size, arm["mutationProcessSamples"])
                    write_receipt(receipt, report)
                    check_mutations(arm["mutationProfiles"], report["arms"][0]["mutationProfiles"])
                    progress.update(phase="projection")
                    invoke(Growth, dll, "mutation-final", size)
                    mutation_projection(Growth, size)
                    arm["mutationMeasuredJobs"] = {"completed": 4, "cancelled": 2, "tenants": 2}
                    write_receipt(receipt, report)
                    progress.update(phase="cleanup")
        progress.update(phase="targets")
        if functional_only:
            report["passed"] = True
            print("PostgreSQL scheduling structure, scoped members and mutation projection passed.")
            return 0
        reference = report["arms"][1]
        for arm in report["arms"]:
            for op in OPERATIONS:
                require(arm["structural"][op]["sqlStatements"] == reference["structural"][op]["sqlStatements"],
                        op + " query count changed with history size")
        for workers in (1,2):
            name = f"empty-{workers}"
            require(report["arms"][-1]["timings"][name]["p95Ms"] < 2 * reference["timings"][name]["p95Ms"],
                    name + " exceeded fixed P95 growth budget")
        report["passed"] = True
        print("Scheduling growth gate: 4 history sizes, 2 workspaces and 2 process configurations passed.")
        return 0
    except (AssertionError, RuntimeError, OSError, ValueError, subprocess.SubprocessError) as exc:
        # Input SQL/JSON, fixture environments and subprocess payloads stay private.
        progress.update(state="failed")
        report["failure"] = fixture.diag.exception_failure(exc)
        report["failure"]["phase"] = progress.fields["phase"]
        if type(exc) is GrowthInvariant:
            report["failure"]["invariant"] = str(exc)
        if isinstance(exc, fixture.pg.PrerequisiteError):
            report["prerequisiteStatus"] = exc.status
        return 1
    finally:
        write_receipt(receipt, report)
        print(receipt.relative_to(ROOT), flush=True)


if __name__ == "__main__":
    raise SystemExit(main())
