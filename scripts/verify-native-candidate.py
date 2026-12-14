#!/usr/bin/env python3
"""Run the registered local native gates on one immutable private candidate. No integration effects."""
import argparse
import hashlib
from collections import Counter
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import browser_tools
import postgres_fixture

BASE = "008cf2482a19a285f591667ead21a1d1c29afc4f"
V06_BASE = "c4088d84b8ce9f28846b138abba3ae5d2a51d727"


INTEGRATION = "integration/v06-v061-website"
INTEGRATED_DELIVERIES = ("2e9cc28f9087017b27dd37c8bc963bb6c141721f",
                        "bb3f4f8ba80e1968b194ba75872d033d492f8575",
                        "6687fd87755467e93aa91f1662fe0e7c5c52df90")


def milestone_base(branch):
    return V06_BASE if branch in ("milestone/v06", INTEGRATION) else BASE


TARGETS = {"throughput","idleCpu","idleRss","loadRss","eventVisibility","queryLatency","eventDelivery","healthyOptionalDelivery"}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def git(*args):
    return subprocess.check_output(["git", "--no-replace-objects", *args], cwd=ROOT, text=True).strip()


def check_revision(branch, revision, retired=False):
    require(re.fullmatch("[0-9a-f]{40}", revision), "Expected full candidate commit")
    current = git("branch", "--show-current")
    require((current == branch or (retired and branch != INTEGRATION and current == "main")) and git("rev-parse","HEAD") == revision,
            "Checkout or candidate revision differs")
    require(not git("status","--porcelain=v1","--untracked-files=all"), "Checkout contains changes")
    git("merge-base","--is-ancestor",milestone_base(branch),revision)
    if branch == INTEGRATION:
        for delivery in INTEGRATED_DELIVERIES:
            git("merge-base","--is-ancestor",delivery,revision)


def fresh(pattern, before):
    return sorted(set(ROOT.glob(pattern)) - before)


def registered_receipt(paths, expected, revision):
    matches = []
    for path in paths:
        report = json.loads(path.read_text())
        ids = [row["id"] for row in report["suites"]]
        if report["revision"] == revision and ids == expected:
            matches.append((path, report))
    require(len(matches) == 1, "Expected one exact full inventory receipt")
    return matches[0]


FAULT_SUITE = "tests-independent-persistence-test_v05_crash_postgresql"
FAULT_RECEIPTS = "diagnostics/v05/crash-*/summary.json"
FAULT_BOUNDARIES = [
    "interrupted-claim", "contended-same-job", "shared-global-prepaid-ceiling", "member-ceiling",
    "effect", "interrupted-settle", "concurrent-replay-after-settlement-commit", "intent", "database-restart-verified",
]


def verify_fault_receipt(root, paths, run, revision):
    """Bind one completed fault journal to the particular registered process that produced it."""
    suites = [r for r in run["suites"] if r["id"] == FAULT_SUITE]
    require(len(suites) == 1 and suites[0].get("status") == "passed" and suites[0].get("exit") == 0,
            "Mandatory V05 fault suite did not pass")
    require(len(paths) == 1, "Expected exactly one V05 fault receipt")
    path, = paths
    require(path.resolve(strict=True) == path and path.parent.parent == root / "diagnostics/v05"
            and path.name == "summary.json" and path.parent.name.startswith("crash-"), "Invalid V05 fault receipt location")
    fault = json.loads(path.read_text())
    require(fault.get("revision") == revision and fault.get("dirty") is False and fault.get("passed") is True
            and fault.get("completedBoundaries") == FAULT_BOUNDARIES, "Incomplete or mismatched V05 fault evidence")
    log = root / suites[0]["log"]
    require(log.is_relative_to(root / "diagnostics/registered" / revision), "Fault log outside candidate evidence")
    require(log.is_file() and log.resolve() == log, "V05 fault suite log is missing or redirected")
    log_bytes = log.read_bytes()
    references = re.findall(rb"(?<![\w./-])diagnostics/v05/crash-[A-Za-z0-9_-]+/summary\.json(?=\s|$)", log_bytes)
    relative = str(path.relative_to(root))
    require(references == [relative.encode("ascii")], "Registered fault suite did not identify this receipt")
    return {"receipt": relative, "suiteLogSha256": hashlib.sha256(log_bytes).hexdigest()}


def verify_pair(path, revision):
    pair = json.loads(path.read_text())
    require(pair["revision"] == revision and pair["idleSeconds"] == 60 and len(pair["arms"]) == 2, "Wrong pair inputs")
    require(set(pair["targets"]) == TARGETS and all(v is True for v in pair["targets"].values()), "Failed pair target")
    off, on = sorted(pair["arms"], key=lambda arm: arm["optionalTelemetry"])
    require(off["optionalTelemetry"] is False and on["optionalTelemetry"] is True, "Invalid pair order")
    for arm in (off, on):
        require((arm["workers"],arm["sessions"],arm["runs"],arm["sampleSeconds"]) == (2,2,100,1), "Wrong workload")
    require(1-on["runsPerSecond"]/off["runsPerSecond"] <= .15 and on["idleCpuCores"]-off["idleCpuCores"] <= .02
            and on["idleRssBytes"]-off["idleRssBytes"] <= 128*1024**2
            and on["peakLoadRssBytes"]-off["peakLoadRssBytes"] <= 256*1024**2, "Resource budget exceeded")
    require(on["postCommitVisibilityMs"]["p95"] <= 1000 and on["authenticatedQueryMs"]["p95"] <= 500
            and on["eventPageDiscrepancies"] == on["receiverDelivery"]["missingMeasuredEvents"] == 0
            and on["receiverDelivery"]["healthyTraceDrops"] == on["receiverDelivery"]["expiredEvents"] == 0, "Delivery budget exceeded")
    return pair["arms"][0]["optionalTelemetry"]


EXCLUSIONS = {"strict-codex-live", "hosted-draft", "production-database", "target-platform-matrix",
              "docker-containment", "operational-benchmark"}


def native_environment(args):
    os.environ.update(DOTNET_GENERATE_ASPNET_CERTIFICATE="false",
                      PATH=str(args.postgres_bin) + os.pathsep + os.environ["PATH"],
                      PLAYWRIGHT_MODULE=str(args.browser_tools / "node_modules/playwright"),
                      PLAYWRIGHT_BROWSERS_PATH=str(args.browser_tools / "browsers"))
    for tool in ("initdb", "postgres", "pg_ctl", "psql", "pg_dump", "pg_restore"):
        resolved = shutil.which(tool)
        require(resolved and Path(resolved).resolve() == (args.postgres_bin / tool).resolve(),
                "PostgreSQL executable mismatch")
        require(re.search(r"\b17\.\d+", subprocess.check_output([resolved, "--version"], text=True)),
                "PostgreSQL 17 required")
    browser_tools.inspect(browser_tools.environment())


def safe_artifact(relative):
    path = ROOT / relative
    require(path.resolve(strict=True) == path and path.is_relative_to(ROOT / "diagnostics")
            and path.name == "summary.json" and path.is_file(), "Invalid diagnostic artifact")
    return path


def uses_reference_v1(branch):
    return branch in ("milestone/v06", INTEGRATION)


def registered_command(mode, reference_v1):
    return [sys.executable, "-I", "-B", "scripts/verify-v02.py", mode] + (
        [] if reference_v1 else ["--historical-native"])


def evaluate_for_branch(branch, revision):
    if uses_reference_v1(branch):
        return evaluated(revision, reference_v1=True)
    return evaluated(revision)


def evaluated(revision, reference_v1=False):
    subprocess.run(registered_command("--evaluate-native", reference_v1), check=True)
    full = ROOT / "diagnostics/registered" / revision / "evaluation.json"
    run = json.loads(full.read_bytes())
    registration = runpy.run_path(str(ROOT / "scripts/verify-v02.py"))
    suites = list(registration["reference_inventory" if reference_v1 else "inventory"]())
    registered_receipt([full], [suite.name for suite in suites], revision)
    require(run["complete"] is True and run["stable_inputs"] is True and run["uncommitted_inputs"] is False,
            "Registered regression incomplete")
    withdrawn = {s.name: s.withdrawal for s in suites if s.withdrawal}
    excluded = EXCLUSIONS - withdrawn.keys()
    for suite, row in zip(suites, run["suites"], strict=True):
        if suite.name in withdrawn:
            require(row == {"id": suite.name, "status": "withdrawn", "reason": withdrawn[suite.name]},
                    "Withdrawn suite disposition differs")
        elif suite.name in excluded:
            require(row["status"] == "excluded", "Native exclusion differs")
        else:
            require(row["status"] == "passed" and row["exit"] == 0, "Mandatory native suite missing or failed")
    return full, run


def child_evidence(branch, revision, run):
    paths = [safe_artifact(relative) for relative in run["artifacts"]]
    details = {"evidenceSha256": {str(p.relative_to(ROOT)): hashlib.sha256(p.read_bytes()).hexdigest() for p in paths}}
    if uses_reference_v1(branch):
        require(not any(p.parent.parent == ROOT / "diagnostics/v04" or p.parent.name.startswith("growth-")
                        for p in paths), "Withdrawn benchmark evidence cannot qualify the reference candidate")
        structures = [p for p in paths if p.parent.parent == ROOT / "diagnostics/v041"
                      and p.parent.name.startswith("structure-")]
        require(len(structures) == 1, "Expected one functional scheduling structure receipt")
        structure = json.loads(structures[0].read_bytes())
        require(structure["source"] == {"revision": revision, "uncommittedInputs": False}
                and structure["passed"] is True and structure["historySizes"] == [100]
                and structure["fixedIterations"] == 0, "Functional scheduling evidence differs")
    else:
        pairs = [p for p in paths if p.parent.parent == ROOT / "diagnostics/v04"]
        require(len(pairs) == 2 and {verify_pair(p, revision) for p in pairs} == {False, True},
                "Missing distinct benchmark order")
        growth = [p for p in paths if p.parent.parent == ROOT / "diagnostics/v041"]
        require(len(growth) == 1, "Expected one historical growth receipt")
        measured = json.loads(growth[0].read_bytes())
        require(measured["source"]["revision"] == revision and measured["source"]["uncommittedInputs"] is False
                and measured["passed"] is True and measured["historySizes"] == [0, 100, 1000, 10000]
                and [a["seededTerminalJobs"] for a in measured["arms"]] == measured["historySizes"],
                "Missing historical scalability acceptance")
    if branch in ("candidate/v05", "milestone/v06", INTEGRATION):
        faults = [p for p in paths if p.parent.parent == ROOT / "diagnostics/v05"]
        details["faultEvidence"] = verify_fault_receipt(ROOT, faults, run, revision)
    return details


def migrations(base=BASE):
    directory = "src/Orchestrix.Persistence.PostgreSql/Migrations/Sql"
    protected = git("ls-tree", "-r", "--name-only", base, "--", directory).splitlines()
    require(protected and not git("diff", "--name-only", base, "HEAD", "--", *protected),
            "Accepted migrations changed")


def verify_milestone_migrations(branch):
    if branch in ("milestone/v06", INTEGRATION):
        migrations(V06_BASE)
    else:
        migrations()


def verify_sealed(path, branch, revision, evaluation=None):
    record = json.loads(path.read_bytes())
    require(record["accepted"] is True and record["branch"] == branch and record["revision"] == revision and
            record["regressionExit"] == record["governanceExit"] == 0, "Invalid native seal")
    before, after = record["ipcBefore"], record["ipcAfter"]
    require(before["supported"] and after["supported"] and before["allocated"] == after["allocated"],
            "Invalid IPC evidence")
    full, run = evaluation or evaluate_for_branch(branch, revision)
    details = child_evidence(branch, revision, run)
    require(all(record[k] == v for k, v in details.items()) and
            record["registeredReceipt"] == str(full.relative_to(ROOT)) and
            record["registeredSha256"] == hashlib.sha256(full.read_bytes()).hexdigest(),
            "Native acceptance evidence changed")
    verify_milestone_migrations(branch)


def verify(args):
    import verification_receipts as vr
    os.chdir(ROOT)
    os.umask(0o077)
    check_revision(args.branch, args.revision, retired=args.check)
    native_environment(args)
    dest = ROOT / "diagnostics/native-candidates"
    dest.mkdir(parents=True, exist_ok=True)
    evaluation = None
    try:
        witnesses = sorted((vr.anchor(ROOT) / "outer").glob("gate-*"))
    except FileNotFoundError:
        witnesses = []
    for witness in witnesses:
        receipt = dest / witness.name / "summary.json"
        vr.verify_native(ROOT, receipt)
        record = json.loads(receipt.read_bytes())
        if (record.get("branch"), record.get("revision")) != (args.branch, args.revision):
            continue
        if evaluation is None:
            try:
                evaluation = evaluate_for_branch(args.branch, args.revision)
            except subprocess.CalledProcessError:
                if args.check:
                    raise
                # Resume validates each witness before choosing eligible work.
                break
        full, _ = evaluation
        if record["registeredSha256"] != hashlib.sha256(full.read_bytes()).hexdigest():
            continue  # A new witnessed attempt supersedes the expired suite set.
        verify_sealed(receipt, args.branch, args.revision, evaluation)
        print(json.dumps({"accepted": True, "receipt": str(receipt.relative_to(ROOT))}), flush=True)
        return 0
    if args.check:
        return 3

    receipt = Path(tempfile.mkdtemp(prefix="gate-", dir=dest)) / "summary.json"
    record = {"format": 2, "revision": args.revision, "branch": args.branch, "accepted": False}
    try:
        record["ipcBefore"] = postgres_fixture.ipc_snapshot()
        require(record["ipcBefore"]["supported"], "Reference native IPC inspection unavailable")
        postgres_fixture.require_headroom(record["ipcBefore"])
        try:
            record["regressionExit"] = subprocess.run(
                registered_command("--resume-native", uses_reference_v1(args.branch))).returncode
        finally:
            record["ipcAfter"] = postgres_fixture.ipc_snapshot()
        require(record["ipcBefore"]["allocated"] == record["ipcAfter"]["allocated"], "IPC allocation changed")
        require(record["regressionExit"] == 0, "Mandatory regression failed")
        full, run = evaluate_for_branch(args.branch, args.revision)
        record.update(child_evidence(args.branch, args.revision, run))
        record["registeredReceipt"] = str(full.relative_to(ROOT))
        record["registeredSha256"] = hashlib.sha256(full.read_bytes()).hexdigest()
        record["suiteCounts"] = dict(Counter(row["status"] for row in run["suites"]))
        verify_milestone_migrations(args.branch)
        record["governanceExit"] = subprocess.run([sys.executable, "-I", "-B", "governance/development.py",
                                                   "check", "--base", milestone_base(args.branch), "--worktree"]).returncode
        require(record["governanceExit"] == 0, "Development integrity failed")
        check_revision(args.branch, args.revision)
        record["accepted"] = True
    except postgres_fixture.PrerequisiteError as exc:
        record["prerequisite"] = exc.status
        raise
    except (ValueError, OSError, KeyError, subprocess.SubprocessError) as exc:
        record["failedGate"] = type(exc).__name__
        raise
    finally:
        vr.atomic(receipt, record)
        if record["accepted"]:
            vr.seal_native(ROOT, receipt)
        print(json.dumps({"accepted": record["accepted"], "receipt": str(receipt.relative_to(ROOT)),
                          "suites": record.get("suiteCounts", {})}), flush=True)
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("branch", choices=("milestone/v04.1", "candidate/v05", "milestone/v06", INTEGRATION))
    parser.add_argument("revision")
    parser.add_argument("--check", action="store_true", help="Revalidate retained evidence, including after branch retirement")
    parser.add_argument("--postgres-bin", type=Path, default=os.environ.get("CONFLUXOR_POSTGRES_BIN",
                                                                          "/opt/homebrew/opt/postgresql@17/bin"))
    parser.add_argument("--browser-tools", type=Path, default=os.environ.get("CONFLUXOR_BROWSER_TOOLS",
                                                Path.home() / "Documents/Confluxor/diagnostics/browser-tools"))
    args = parser.parse_args()
    from engineering_custody import CustodyError, verification_checkout, verify as verify_custody
    try:
        verification_checkout(ROOT)
        verify_custody(os.environ["CONFLUXOR_ENGINEERING_CUSTODY"], [ROOT / "diagnostics/native-candidates"])
    except (OSError, CustodyError, subprocess.SubprocessError) as error:
        parser.exit(1, f"Engineering custody rejected: {error}\n")
    return verify(args)


if __name__ == "__main__":
    sys.exit(main())
