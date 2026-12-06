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
TARGETS = {"throughput","idleCpu","idleRss","loadRss","eventVisibility","queryLatency","eventDelivery","healthyOptionalDelivery"}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def git(*args):
    return subprocess.check_output(["git", "--no-replace-objects", *args], cwd=ROOT, text=True).strip()


def check_revision(branch, revision):
    require(re.fullmatch("[0-9a-f]{40}", revision), "Expected full candidate commit")
    require(git("branch", "--show-current") == branch and git("rev-parse","HEAD") == revision,
            "Checkout or candidate revision differs")
    require(not git("status","--porcelain=v1","--untracked-files=all"), "Checkout contains changes")
    git("merge-base","--is-ancestor",BASE,revision)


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


def verify_fault_receipt(root, paths, full_path, run, revision):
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
    log = full_path.with_name(FAULT_SUITE + ".log")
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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("branch", choices=("milestone/v04.1", "candidate/v05"))
    parser.add_argument("revision")
    parser.add_argument("--postgres-bin", type=Path, default=Path("/opt/homebrew/opt/postgresql@17/bin"))
    parser.add_argument("--browser-tools", type=Path, default=Path.home()/"Documents/Orchestrix/diagnostics/browser-tools")
    args = parser.parse_args()
    os.chdir(ROOT)
    os.umask(0o077)
    check_revision(args.branch, args.revision)
    dest = ROOT/"diagnostics/native-candidates"
    dest.mkdir(parents=True, exist_ok=True)
    receipt = Path(tempfile.mkdtemp(prefix="gate-",dir=dest))/"summary.json"
    record = {"revision":args.revision, "branch":args.branch, "accepted":False}
    patterns = ["diagnostics/v02/verification-*/summary.json", "diagnostics/v04/paired-*/summary.json",
                "diagnostics/v041/growth-*/summary.json"]
    fault_before = set(ROOT.glob(FAULT_RECEIPTS)) if args.branch == "candidate/v05" else set()
    before = [set(ROOT.glob(p)) for p in patterns]
    try:
        os.environ.update(DOTNET_GENERATE_ASPNET_CERTIFICATE="false", PATH=str(args.postgres_bin)+os.pathsep+os.environ["PATH"],
                          PLAYWRIGHT_MODULE=str(args.browser_tools/"node_modules/playwright"),
                          PLAYWRIGHT_BROWSERS_PATH=str(args.browser_tools/"browsers"))
        for tool in ("initdb","postgres","pg_ctl","psql","pg_dump","pg_restore"):
            resolved = shutil.which(tool)
            require(resolved and Path(resolved).resolve() == (args.postgres_bin/tool).resolve(), "PostgreSQL executable mismatch")
            require(re.search(r'\b17\.\d+', subprocess.check_output([resolved,"--version"],text=True)), "PostgreSQL 17 required")
        browser_tools.inspect(browser_tools.environment())
        record["ipcBefore"] = postgres_fixture.ipc_snapshot()
        require(record["ipcBefore"]["supported"], "Reference native IPC inspection unavailable")
        postgres_fixture.require_headroom(record["ipcBefore"])
        try:
            record["regressionExit"] = subprocess.run([sys.executable,"-I","-B","scripts/verify-v02.py"]).returncode
        finally:
            record["ipcAfter"] = postgres_fixture.ipc_snapshot()
        summaries, pairs, growth = (fresh(p, prior) for p, prior in zip(patterns,before))
        record["evidence"] = [str(p.relative_to(ROOT)) for p in summaries+pairs+growth]
        # Browser dependency self-checks deliberately create their own one-suite receipts.
        # Only the receipt matching this revision's complete ordered registration can decide the gate.
        inventory = runpy.run_path(str(ROOT/"scripts/verify-v02.py"))["inventory"]
        full_path, run = registered_receipt(summaries, [suite.name for suite in inventory()], args.revision)
        record["registeredReceipt"] = str(full_path.relative_to(ROOT))
        if args.branch == "candidate/v05":
            faults = fresh(FAULT_RECEIPTS, fault_before)
            record["evidence"].extend(str(p.relative_to(ROOT)) for p in faults)
        statuses = Counter(row["status"] for row in run["suites"])
        record["suiteCounts"] = {key:statuses[key] for key in ("passed","failed","unavailable","excluded")}
        expected_exclusions = {"strict-codex-live","hosted-draft","production-database","target-platform-matrix",
                               "docker-containment","operational-benchmark"}
        require({r["id"] for r in run["suites"] if r["status"] == "excluded"} == expected_exclusions,
                "Unexpected exclusion on reference host")
        require(record["ipcBefore"]["allocated"] == record["ipcAfter"]["allocated"], "IPC allocation changed")
        require(record["regressionExit"] == 0 and run["complete"] and run["stable_inputs"] and not run["uncommitted_inputs"]
                and run["revision"] == args.revision and statuses["failed"] == statuses["unavailable"] == 0, "Mandatory regression failed")
        if args.branch == "candidate/v05":
            record["faultEvidence"] = verify_fault_receipt(ROOT, faults, full_path, run, args.revision)
        require(len(pairs)==2 and {verify_pair(p,args.revision) for p in pairs} == {False,True}, "Missing distinct benchmark order")
        require(len(growth)==1, "Expected one new growth receipt")
        measured = json.loads(growth[0].read_text())
        require(measured["source"]["revision"] == args.revision and not measured["source"]["uncommittedInputs"]
                and measured["passed"] and measured["historySizes"] == [0,100,1000,10000], "Missing historical scalability acceptance")
        migrations = "src/Orchestrix.Persistence.PostgreSql/Migrations/Sql"
        protected = git("ls-tree","-r","--name-only",BASE,"--",migrations).splitlines()
        require(protected and not git("diff","--name-only",BASE,"HEAD","--",*protected), "Accepted migrations changed")
        record["governanceExit"] = subprocess.run([sys.executable,"-I","-B","governance/development.py","check",
                                                  "--base",BASE,"--worktree"]).returncode
        require(record["governanceExit"] == 0,"Development integrity failed")
        check_revision(args.branch, args.revision)
        record["evidenceSha256"] = {relative: hashlib.sha256((ROOT/relative).read_bytes()).hexdigest()
                                    for relative in record["evidence"]}
        record["accepted"] = True
        return 0
    except postgres_fixture.PrerequisiteError as exc:
        record["prerequisite"] = exc.status
        raise
    except ValueError as exc:
        record["failedGate"] = str(exc)
        raise
    finally:
        receipt.write_text(json.dumps(record,indent=2)+"\n")
        print(receipt,flush=True)


if __name__ == "__main__":
    sys.exit(main())
