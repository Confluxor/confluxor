"""Create and retire private development milestone branches in the current checkout."""
import argparse
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
import sys
import tempfile
from urllib.parse import quote

sys.path.insert(0, str(Path(__file__).resolve().parent))
from development import PRIVATE, profile


REPOSITORY = "mmeshref/orchestrix"
MAIN = "refs/heads/main"
VERIFY_WORKFLOWS = {"Offline verification", "Trusted test integrity", "Pre-T05 focused reconciliation"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def command(*args):
    return subprocess.check_output(args, text=True).rstrip("\n")


def git(*args):
    return command("git", "--no-replace-objects", *args)


def api(path):
    return json.loads(command("gh", "api", "--hostname", "github.com", f"repos/{REPOSITORY}/{path}".rstrip("/")))


def check_host(branch, deleting):
    metadata = api("")
    require(metadata["full_name"].lower() == REPOSITORY and metadata["visibility"] == "private"
            and metadata["fork"] is False
            and metadata["default_branch"] == "main", "unexpected repository, visibility or default branch")
    # Head-filtered queries below cover PRs targeting this repository. A
    # separate fork could target its own base with our branch as the head.
    require(metadata["network_count"] == 0, "fork network needs a cross-repository PR dependency check")
    workflows = api("actions/workflows?per_page=100")
    require(workflows["total_count"] == len(workflows["workflows"]), "incomplete workflow inventory")
    observed = {item["name"] for item in workflows["workflows"] if item["state"] == "disabled_manually"}
    require(VERIFY_WORKFLOWS <= observed and all(item["state"] == "disabled_manually"
            for item in workflows["workflows"] if item["name"] in VERIFY_WORKFLOWS),
            "verification workflows must be disabled")
    if deleting:
        info = api(f"branches/{quote(branch, safe='')}")
        require(info["name"] == branch and info["protected"] is False, "protected or unverified branch")
    for key, value in (("base", branch), ("head", f"mmeshref:{branch}")):
        pulls = api(f"pulls?state=open&per_page=1&{key}={quote(value, safe='')}")
        require(pulls == [], f"open PR or incomplete PR inventory for {key} branch")


def origin():
    urls = [git("remote", "get-url", *options, "--all", "origin") for options in ((), ("--push",))]
    allowed = {f"https://github.com/{REPOSITORY}.git", f"git@github.com:{REPOSITORY}.git",
               f"https://github.com/{REPOSITORY}"}
    require(all(url in allowed for url in urls), "origin must resolve only to the private task repository")
    return urls


def remote_heads():
    return {name: oid for oid, name in (line.split("\t") for line in git("ls-remote", "--heads", "origin").splitlines())}


def refs():
    return git("for-each-ref", "--format=%(refname)", "refs/heads/").splitlines()


def oid(value):
    require(re.fullmatch(r"[0-9a-f]{40}", value), "expected a full commit ID")
    return value


def worktrees():
    return [dict(line.partition(" ")[::2] for line in entry.split("\0"))
            for entry in git("worktree", "list", "--porcelain", "-z").rstrip("\0").split("\0\0")]


def check_worktrees(branch, expected):
    tracking = "refs/remotes/origin/" + branch.removeprefix("refs/heads/")
    for tree in worktrees():
        checked_out = tree.get("branch")
        require(checked_out != branch and not ("detached" in tree and tree.get("HEAD") == expected),
                "registered worktree depends on the milestone tip")
        if checked_out:
            upstream = git("for-each-ref", "--format=%(upstream)", checked_out)
            require(upstream not in {branch, tracking}, "active worktree tracks the milestone branch")
        if "detached" in tree:
            # A rebase or bisect may temporarily detach HEAD at another commit.
            path = tree["worktree"]
            require(Path(git("-C", path, "rev-parse", "--show-toplevel")).resolve() == Path(path).resolve(),
                    "cannot identify detached worktree")
            metadata = Path(git("-C", path, "rev-parse", "--absolute-git-dir"))
            for name in ("rebase-merge/head-name", "rebase-apply/head-name", "BISECT_START"):
                target = metadata / name
                if target.exists():
                    require(target.read_text().strip() not in {branch, branch.removeprefix("refs/heads/")},
                            "active worktree operation depends on the milestone branch")


def check_main(base, branch, expected=None):
    require(git("symbolic-ref", "HEAD") == MAIN, "run from main")
    require(not git("status", "--porcelain=v1", "--untracked-files=all"), "main checkout has changes")
    current = oid(git("rev-parse", MAIN))
    remote = remote_heads()
    require(remote.get(MAIN) == current, "local and remote main are not synchronized")
    if expected is None:
        require(current == base, "trusted starting revision differs from main")
    else:
        git("merge-base", "--is-ancestor", base, expected)
        git("merge-base", "--is-ancestor", expected, current)
        require(git("rev-list", "--count", f"{current}..{expected}") == "0", "branch has unique commits")
        check_worktrees(branch, expected)
    return remote


def guard_local(branch_ref, expected, phase):
    # In 'prepared' Git has locked the ref. branch -d may give the hook an
    # all-zero old OID, so compare the locked reference with the inspected tip.
    if phase == "prepared":
        changes = [line.split() for line in sys.stdin]
        require(len(changes) == 1 and changes[0][1:] == ["0" * 40, branch_ref], "unexpected local ref transaction")
        require(git("rev-parse", "--verify", branch_ref) == expected, "local branch advanced after inspection")


def hook_options(ref, expected):
    cmd = shlex.join([sys.executable, "-I", "-B", str(Path(__file__).resolve()), "_guard", ref, expected])
    opts = ["-c", "hook.orchestrix-milestone-tip.event=reference-transaction",
            "-c", f"hook.orchestrix-milestone-tip.command={cmd}"]
    require("orchestrix-milestone-tip" in git(*opts, "hook", "list", "reference-transaction").splitlines(),
            "Git must support process-local reference transaction hooks")
    return opts


def save_receipt(marker, receipt):
    with tempfile.NamedTemporaryFile(mode="w", dir=marker.parent, delete=False) as stream:
        json.dump(receipt, stream)
        stream.flush()
        os.fsync(stream.fileno())
    os.replace(stream.name, marker)


def publish(branch, base, ref, marker, receipt):
    require("published" not in receipt, "remote task branch creation already recorded")
    require(git("symbolic-ref", "HEAD") == ref and not git("status", "--porcelain=v1", "--untracked-files=all"),
            "publish from a clean, task-owned branch")
    tip = oid(git("rev-parse", ref))
    git("merge-base", "--is-ancestor", base, tip)
    require(ref not in remote_heads(), "remote branch already exists")
    check_host(branch, False)
    # An empty lease means create only. Do not accept Git's 'up to date' if
    # another writer creates an identical branch after initial inspection.
    result = git("-c", "remote.origin.mirror=false", "push", "--porcelain", "--no-follow-tags",
                 f"--force-with-lease={ref}:", "origin", f"{tip}:{ref}")
    require(any(row.split("\t")[:2] == ["*", f"{tip}:{ref}"] for row in result.splitlines()),
            "remote branch creation was not acknowledged as new")
    require(remote_heads().get(ref) == tip, "remote branch changed during creation")
    receipt["published"] = tip
    save_receipt(marker, receipt)
    return {"published": branch, "tip": tip}


def run(action, branch, base, expected=None):
    repo = Path(git("rev-parse", "--show-toplevel")).resolve()
    require(repo == Path.cwd().resolve(), "run from the checkout root")
    require(profile(repo) == PRIVATE, "automatic branch lifecycle requires the private development profile")
    require(re.fullmatch(r"milestone/[a-z0-9][a-z0-9._-]*", branch), "expected a task-owned milestone branch")
    git("check-ref-format", "--branch", branch)
    oid(base)
    ref = f"refs/heads/{branch}"
    common = Path(git("rev-parse", "--path-format=absolute", "--git-common-dir"))
    marker = common / ("orchestrix-task-" + branch.split("/")[1] + ".json")
    ownership = {"branch": branch, "base": base, "origin": origin()}
    if action == "begin":
        remote = check_main(base, ref)
        require(ref not in remote and ref not in refs(), "branch already exists")
        check_host(branch, False)
        require(not marker.exists(), "a task receipt already exists")
        inventory = {"local": refs(), "remote": sorted(remote), "worktrees": worktrees()}
        # A crash before Git confirms creation must leave no ownership grant.
        git("switch", "-c", branch, base)
        with marker.open("x") as stream:
            json.dump(ownership, stream)
        return {"created": branch, "base": base, "starting_inventory": inventory}

    receipt = json.loads(marker.read_text())
    require(all(receipt[key] == value for key, value in ownership.items()), "creation receipt differs")
    if action == "publish":
        return publish(branch, base, ref, marker, receipt)
    oid(expected)
    require("published" in receipt, "missing acknowledged remote branch creation")
    published = oid(receipt["published"])
    git("merge-base", "--is-ancestor", published, expected)
    prior = receipt.get("deleting")
    require(prior is None or prior == expected, "prior deletion intent was for another tip")
    remote = check_main(base, ref, expected)
    local_exists = ref in refs()
    require((local_exists and git("rev-parse", "--verify", ref) == expected)
            or (not local_exists and prior == expected), "local branch differs from inspected tip")
    remote_tip = remote.get(ref)
    require(remote_tip == expected or (remote_tip is None and prior == expected),
            "remote branch differs from inspected tip")
    check_host(branch, remote_tip is not None)
    opts = hook_options(ref, expected) if local_exists else []
    if prior is None:
        receipt["deleting"] = expected
        save_receipt(marker, receipt)
    if remote_tip is not None:
        git("-c", "remote.origin.mirror=false", "-c", "push.followTags=false", "push", "--no-follow-tags",
            f"--force-with-lease={ref}:{expected}", "origin", f":{ref}")
    if local_exists:
        check_main(base, ref, expected)
        git(*opts, "branch", "-d", "--", branch)
    git("-c", "fetch.writeCommitGraph=false", "fetch", "--prune", "--no-tags", "--no-prune-tags",
        "--no-auto-maintenance", "origin", "refs/heads/*:refs/remotes/origin/*")
    remote = check_main(base, ref, expected)
    local = refs()
    require(ref not in remote and ref not in local, "branch reappeared during cleanup")
    check_host(branch, False)
    marker.unlink()
    return {"local_main": git("rev-parse", MAIN), "remote_main": remote[MAIN], "local": sorted(local),
            "remote": sorted(remote), "worktrees": worktrees(), "retired": branch}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["begin", "publish", "finish"])
    parser.add_argument("branch")
    parser.add_argument("base")
    parser.add_argument("expected", nargs="?")
    args = parser.parse_args()
    require((args.action == "finish") == (args.expected is not None), "finish requires the inspected branch tip")
    print(json.dumps(run(args.action, args.branch, args.base, args.expected), indent=2))


if __name__ == "__main__":
    try:
        if sys.argv[1:2] == ["_guard"]:
            guard_local(*sys.argv[2:])
        else:
            main()
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as error:
        sys.exit(f"Milestone branch operation stopped: {error}")
