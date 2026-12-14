#!/usr/bin/env python3
"""Create an isolated candidate backed by an existing persistent Git repository."""

import argparse
import os
from pathlib import Path
import re
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from engineering_custody import CustodyError, verify

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--repository", type=Path, required=True)
parser.add_argument("--checkout", type=Path, required=True)
parser.add_argument("--branch", required=True)
parser.add_argument("--base", required=True)
args = parser.parse_args()
try:
    root = os.environ.get("CONFLUXOR_ENGINEERING_CUSTODY")
    if not root or not re.fullmatch(r"[0-9a-f]{40}", args.base) or args.branch == "main":
        raise CustodyError("Specify a custody root, exact base commit and isolated branch.")
    repo, target = verify(root, [args.repository, args.checkout])
    if target.exists() or args.checkout.is_symlink():
        raise CustodyError("The candidate checkout path must be new.")
    common = subprocess.check_output(["git", "-C", str(repo), "rev-parse", "--path-format=absolute", "--git-common-dir"],
                                     encoding="utf-8").strip()
    verify(root, [Path(common)])
    subprocess.run(["git", "-C", str(repo), "cat-file", "-e", args.base + "^{commit}"], check=True)
    subprocess.run(["git", "-C", str(repo), "worktree", "add", "-b", args.branch, str(target), args.base], check=True)
except (OSError, ValueError, subprocess.SubprocessError) as error:
    parser.exit(1, f"Candidate custody rejected: {error}\n")
