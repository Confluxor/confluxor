#!/usr/bin/env python3
"""Verify two exact candidate checkouts in dependency order. Performs no Git or product writes outside diagnostics."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def git(root, *args):
    return subprocess.check_output(["git", "--no-replace-objects", *args], cwd=root, text=True).strip()


def validate_checkout(root, branch, revision):
    require(len(revision) == 40 and git(root, "rev-parse", "HEAD") == revision, "Candidate revision mismatch")
    require(git(root, "branch", "--show-current") == branch, "Candidate branch mismatch")
    require(not git(root, "status", "--porcelain=v1", "--untracked-files=all"), "Candidate checkout has changes")


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def accepted_receipt(root, branch, revision):
    """Reuse only a full, still-verifiable receipt from this checkout, revision and ordered inventory."""
    gate = runpy.run_path(str(root / "scripts/verify-native-candidate.py"))
    registration = runpy.run_path(str(root / "scripts/verify-v02.py"))
    expected = [suite.name for suite in registration["inventory"]()]
    for path in sorted((root / "diagnostics/native-candidates").glob("gate-*/summary.json")):
        record = json.loads(path.read_text())
        if record.get("accepted") is not True or (record.get("branch"), record.get("revision")) != (branch, revision):
            continue
        require(record["regressionExit"] == record["governanceExit"] == 0, "Invalid accepted gate status")
        require(record["ipcBefore"]["supported"] and record["ipcAfter"]["supported"]
                and record["ipcBefore"]["allocated"] == record["ipcAfter"]["allocated"], "IPC evidence differs")
        paths = []
        for relative, expected_hash in record["evidenceSha256"].items():
            artifact = (root / relative).resolve(strict=True)
            require(artifact.is_relative_to(root / "diagnostics") and artifact.name == "summary.json"
                    and digest(artifact) == expected_hash, "Candidate evidence changed")
            paths.append(artifact)
        full, regression = gate["registered_receipt"](
            [p for p in paths if p.parent.parent == root / "diagnostics/v02"], expected, revision)
        require(full == root / record["registeredReceipt"] and regression["complete"] and regression["stable_inputs"]
                and not regression["uncommitted_inputs"] and regression["input_sha256"] == registration["input_digest"](),
                "Registered verification inputs differ")
        if branch == "candidate/v05":
            faults = [p for p in paths if p.parent.parent == root / "diagnostics/v05"]
            linked = gate["verify_fault_receipt"](root, faults, full, regression, revision)
            require(record.get("faultEvidence") == linked, "Retained V05 fault evidence differs")
        pairs = [p for p in paths if p.parent.parent == root / "diagnostics/v04"]
        require(len(pairs) == 2 and {gate["verify_pair"](p, revision) for p in pairs} == {True, False},
                "Missing ordered performance evidence")
        growth = [p for p in paths if p.parent.parent == root / "diagnostics/v041"]
        require(len(growth) == 1, "Missing scalability evidence")
        measured = json.loads(growth[0].read_text())
        require(measured["passed"] and measured["source"]["revision"] == revision
                and not measured["source"]["uncommittedInputs"] and measured["historySizes"] == [0, 100, 1000, 10000],
                "Historical growth receipt differs")
        return path
    return None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for phase in ("v041", "v05"):
        parser.add_argument("--" + phase, required=True, type=Path, metavar="CHECKOUT")
        parser.add_argument("--" + phase + "-revision", required=True, metavar="FULL_SHA")
    args = parser.parse_args()
    candidates = [(args.v041.resolve(), "milestone/v04.1", args.v041_revision),
                  (args.v05.resolve(), "candidate/v05", args.v05_revision)]
    for root, branch, revision in candidates:
        validate_checkout(root, branch, revision)
    git(candidates[1][0], "merge-base", "--is-ancestor", args.v041_revision, args.v05_revision)
    for root, branch, revision in candidates:
        os.chdir(root)
        if not accepted_receipt(root, branch, revision):
            subprocess.run([sys.executable, "-I", "-B", "scripts/verify-native-candidate.py", branch, revision],
                           check=True)
        validate_checkout(root, branch, revision)
        receipt = accepted_receipt(root, branch, revision)
        require(receipt is not None, "Native process returned without an exact accepted receipt")
        print(branch, revision, receipt, flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
