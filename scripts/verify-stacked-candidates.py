#!/usr/bin/env python3
"""Verify two exact candidate checkouts in dependency order. Performs no Git or product writes outside diagnostics."""
import argparse
import os
from pathlib import Path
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


def accepted_receipt(root, branch, revision):
    """Evaluate in a fresh interpreter with the candidate's own modules and environment."""
    result = subprocess.run([sys.executable, "-I", "-B", "scripts/verify-native-candidate.py",
                             branch, revision, "--check"], cwd=root)
    if result.returncode == 3:
        return False
    result.check_returncode()
    return True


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
        subprocess.run([sys.executable, "-I", "-B", "scripts/verify-native-candidate.py", branch, revision],
                       check=True)
        validate_checkout(root, branch, revision)
        receipt = accepted_receipt(root, branch, revision)
        require(receipt, "Native process returned without an exact accepted receipt")
        print(branch, revision, receipt, flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
