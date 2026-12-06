#!/usr/bin/env python3
"""Resume native verification and guarded private integration of the supplied exact stacked revisions."""
import argparse
import fcntl
import json
import os
from pathlib import Path
import re
import runpy
import shlex
import subprocess
import sys


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def git(root, *args):
    return subprocess.check_output(["git", "--no-replace-objects", "-C", str(root), *args], text=True).strip()


def head(root):
    return git(root, "rev-parse", "HEAD")


def current(root):
    return git(root, "branch", "--show-current")


def clean(root):
    require(not git(root, "status", "--porcelain=v1", "--untracked-files=all"), "Checkout contains changes")


def ancestor(root, earlier, later):
    git(root, "merge-base", "--is-ancestor", earlier, later)


def exact(value):
    require(re.fullmatch(r"[0-9a-f]{40}", value), "Expected full commit")
    return value


def native(root, branch, tip):
    cmd = [sys.executable, "-I", "-B", "scripts/verify-native-candidate.py", branch, tip]
    if current(root) == branch:
        # The gate itself revalidates a successful checkpoint or resumes its suite journal.
        subprocess.run(cmd, cwd=root, check=True)
    else:
        require(current(root) == "main", "Unexpected native checkout")
        subprocess.run([*cmd, "--check"], cwd=root, check=True)


def helper(root):
    os.chdir(root)
    return runpy.run_path(str(root / "governance/milestone_branch.py"))


def lifecycle(root, action, branch, base, *expected):
    subprocess.run([sys.executable, "-I", "-B", "governance/milestone_branch.py",
                    action, branch, base, *expected], cwd=root, check=True)


def guard_push(lines, ref, before, tip):
    changes = [line.split() for line in lines]
    require(len(changes) == 1 and len(changes[0]) == 4 and changes[0][1:] == [tip, ref, before],
            "Advertised remote update differs from inspected predecessor")


def push_exact(root, ref, before, tip):
    ancestor(root, before, tip)
    command = shlex.join([sys.executable, "-I", "-B", str(Path(__file__).resolve()),
                          "_guard-push", ref, before, tip])
    options = ["-c", "hook.orchestrix-native-predecessor.event=pre-push",
               "-c", "hook.orchestrix-native-predecessor.command=" + command,
               "-c", "remote.origin.mirror=false"]
    require("orchestrix-native-predecessor" in git(root, *options, "hook", "list", "pre-push").splitlines(),
            "Git must support process-local push guards")
    result = git(root, *options, "push", "--porcelain", "--no-follow-tags", "origin", tip + ":" + ref)
    require(any(line.split("\t")[:2] == [" ", tip + ":" + ref] for line in result.splitlines()),
            "Exact fast-forward was not acknowledged")


def synchronize(root, upstream):
    clean(root)
    require(current(root) == "main", "Primary checkout must be on main")
    git(root, "fetch", "--no-tags", "origin", "main")
    require(git(root, "rev-parse", "FETCH_HEAD") == upstream, "Remote main changed before synchronization")
    git(root, "merge", "--ff-only", upstream)
    require(head(root) == upstream, "Main synchronization failed")


def integrate(root, source, branch, base, tip, expected_remote, peers):
    """Recover only transitions provable from exact tips and the existing lifecycle ownership receipt."""
    h = helper(root)
    origin = h["origin"]()
    ref = "refs/heads/" + branch
    main = "refs/heads/main"
    marker = Path(git(root, "rev-parse", "--absolute-git-dir")) / ("orchestrix-task-" + branch.split("/")[1] + ".json")
    heads = h["remote_heads"]()
    local_main = git(root, "rev-parse", main)
    require(local_main in {base, tip} and heads.get(main) in {base, tip}, "Unexpected main revision")
    require(current(root) in {"main", branch}, "Integration checkout on unexpected branch")
    h["check_host"](branch, False)
    if not marker.exists():
        if local_main == heads[main] == tip:
            require(ref not in heads and ref not in h["refs"]() and current(root) == "main",
                    "Retirement state cannot be verified")
            return
        require(source != root and local_main == base and heads[main] == base, "Original ownership receipt missing")
        lifecycle(root, "begin", branch, base)
    owner = json.loads(marker.read_bytes())
    require((owner["branch"], owner["base"], owner["origin"]) == (branch, base, origin), "Branch ownership mismatch")
    if source != root and current(root) == branch and head(root) == base:
        git(root, "fetch", "--no-tags", str(source), "refs/heads/candidate/v05")
        require(git(root, "rev-parse", "FETCH_HEAD") == tip, "Stack moved during transfer")
        git(root, "merge", "--ff-only", tip)
    if "published" not in owner:
        require(source != root and ref not in heads and current(root) == branch and head(root) == tip,
                "Remote creation was not acknowledged by the lifecycle helper")
        lifecycle(root, "publish", branch, base)
        owner = json.loads(marker.read_bytes())
    ancestor(root, exact(owner["published"]), tip)
    heads = h["remote_heads"]()
    deleting = owner.get("deleting") == tip
    if not deleting:
        require(git(root, "rev-parse", ref) == tip, "Local milestone differs from accepted tip")
        if heads.get(ref) != tip:
            require(source == root and heads.get(ref) == expected_remote and current(root) == branch and
                    local_main == heads.get(main) == base, "Unexpected remote candidate")
            ancestor(root, expected_remote, tip)
            h["check_host"](branch, False)
            push_exact(root, ref, expected_remote, tip)
        require(h["remote_heads"]().get(ref) == tip, "Remote candidate differs from acceptance")
    if current(root) == branch:
        require(head(root) == tip, "Working branch moved")
        git(root, "switch", "main")
    for checkout in peers:
        clean(checkout)
        peer = helper(checkout)
        peer["origin"]()
        peer["check_worktrees"](ref, tip)
    os.chdir(root)
    heads = h["remote_heads"]()
    h["check_host"](branch, ref in heads)
    require(heads.get(ref) == tip or (deleting and ref not in heads), "Remote branch moved before integration")
    require(heads.get(main) in {base, tip}, "Remote main moved")
    ancestor(root, base, tip)
    require(git(root, "rev-parse", main) in {base, tip}, "Local main moved")
    git(root, "merge", "--ff-only", tip)
    require(head(root) == tip, "Local main differs before push")
    if heads[main] == base:
        h["check_host"](branch, False)
        push_exact(root, main, base, tip)
    require(h["remote_heads"]().get(main) == tip, "Remote main differs after push")
    lifecycle(root, "finish", branch, base, tip)


def run(args):
    task, stack, primary = (p.resolve(strict=True) for p in (args.v041, args.v05, args.primary))
    peers = [task, stack, primary]
    if args.handoff:
        peers.append(args.handoff.resolve(strict=True))
    require(len(set(peers)) == len(peers), "Separate checkouts required")
    for root in peers:
        clean(root)
        helper(root)["origin"]()
    a, b, base = args.v041_revision, args.v05_revision, args.base
    require(current(stack) == "candidate/v05" and head(stack) == b, "Stacked candidate moved")
    ancestor(stack, a, b)
    ancestor(task, base, args.v041_remote)
    ancestor(task, args.v041_remote, a)
    require(head(task) in {a, base} and current(task) in {"milestone/v04.1", "main"},
            "Original V04.1 checkout required")
    require(current(primary) in {"main", "milestone/v05"}, "Unexpected primary branch")
    lock = Path(git(task, "rev-parse", "--absolute-git-dir")) / "orchestrix-native-closure.lock"
    with lock.open("a") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
        h = helper(task)
        remote = h["remote_heads"]()
        main = remote.get("refs/heads/main")
        require(main in {base, a, b}, "Remote main outside exact authorized chain")
        # Resume after switching task to main but before advancing it. The owned branch still exists.
        if head(task) == base:
            require(current(task) == "main" and git(task, "rev-parse", "milestone/v04.1") == a and
                    (Path(git(task, "rev-parse", "--absolute-git-dir")) / "orchestrix-task-v04.1.json").is_file(),
                    "Cannot identify interrupted V04.1 integration")
            git(task, "switch", "milestone/v04.1")
        native(task, "milestone/v04.1", a)
        if main != b:
            integrate(task, task, "milestone/v04.1", base, a, args.v041_remote, peers)
        else:
            require(head(task) == a and current(task) == "main" and "refs/heads/milestone/v04.1" not in remote
                    and "refs/heads/milestone/v04.1" not in h["refs"](), "V04.1 retirement incomplete")
        if head(primary) == base:
            synchronize(primary, a)
        require(head(primary) in {a, b}, "Unexpected primary revision")
        native(stack, "candidate/v05", b)
        integrate(primary, stack, "milestone/v05", a, b, None, peers)
        require(head(primary) == b and current(primary) == "main", "Primary checkout differs after V05 integration")
        for root in peers:
            clean(root)
        h = helper(primary)
        heads = h["remote_heads"]()
        require(heads.get("refs/heads/main") == b and
                all("refs/heads/" + branch not in heads for branch in ("milestone/v04.1", "milestone/v05")),
                "Final remote inventory differs")
        print(json.dumps({"integrated": [a, b], "main": b, "remoteRefs": sorted(heads),
                          "checkouts": [{"path": str(p), "branch": current(p), "revision": head(p),
                                         "localBranches": git(p, "for-each-ref", "--format=%(refname)", "refs/heads").splitlines()}
                                        for p in peers]}, indent=2), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--v041", type=Path, default=Path("/private/tmp/orchestrix-v041"))
    parser.add_argument("--v05", type=Path, default=Path("/private/tmp/orchestrix-v05"))
    parser.add_argument("--primary", type=Path, default=Path.home() / "Documents/Orchestrix")
    parser.add_argument("--handoff", type=Path, default=Path("/private/tmp/orchestrix-v041-v05-handoff"))
    for arg in ("base", "v041-remote", "v041-revision", "v05-revision"):
        parser.add_argument("--" + arg, type=exact, required=True)
    run(parser.parse_args())


if __name__ == "__main__":
    if sys.argv[1:2] == ["_guard-push"]:
        guard_push(sys.stdin, sys.argv[2], exact(sys.argv[3]), exact(sys.argv[4]))
    else:
        main()
