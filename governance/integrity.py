"""Compare protected test assets using Git trees supplied by a trusted caller."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import unicodedata

CHECK = "Orchestrix test integrity"
APPROVAL_PREFIX = "orchestrix-test-integrity-v1\n"
OID = re.compile(r"(?:[a-f0-9]{40}|[a-f0-9]{64})\Z")
INITIAL_ADDITIONS = {
    ".github/workflows/test-integrity.yml",
    ".github/workflows/offline-regression.yml",
    "governance/integrity.py",
    "governance/github_gate.py",
    "governance/architecture.py",
    "governance/main-ruleset.json",
}
RUNNERS = {
    ".gitattributes", ".gitignore", "global.json", ".gitmodules", "license",
    "scripts/verify.sh", "scripts/verify-milestone-offline.sh",
    "scripts/check-portable.py", "scripts/check-portable-p2.py",
    "tools/orchestrixhost/orchestrixhost.cs",
    "src/orchestrix.persistence.postgresql/portableverificationaccess.cs",
    "scripts/verify-v02.py", "scripts/v1-additive-registrations.json",
    "scripts/ci-registered-host.py", "scripts/v1_reference_extensions.py",
    "scripts/platform/v1-reference-probe.py", "scripts/browser_tools.py",
    "scripts/distribution/prepare-cli-verifier.sh",
    "tools/confluxorhost/confluxorhost.cs",
    "src/confluxor.persistence.postgresql/portableverificationaccess.cs",
    "scripts/milestone_report.py", "scripts/postgresql/verify-milestone.sh",
    "scripts/postgresql/verify-security.sh",
}
BUILD_INPUT = re.compile(
    r"(?:.*\.(?:[a-z]*proj|slnx?|slnf|props|targets|rsp|runsettings|testsettings)"
    r"|nuget\.config|packages\.config|packages\.lock\.json|global\.json)\Z"
)
INDEPENDENT_TEST = re.compile(r"tests/independent/[a-z0-9_-]+/test_[a-z0-9_]+\.py\Z")

PORTABLE_TEST = re.compile(r"tools/(?:Orchestrix|Confluxor)Host/tests/[A-Z][A-Za-z0-9]*Checks\.cs\Z")


def independently_added_test(path):
    return INDEPENDENT_TEST.fullmatch(path) or PORTABLE_TEST.fullmatch(path)


def normalized(path):
    return unicodedata.normalize("NFC", path).casefold()


def governance(path):
    name = normalized(path)
    return name == "agents.md" or name.startswith((".github/", "governance/"))


def protected(path, previous):
    name = normalized(path)
    if governance(path) or name in RUNNERS or BUILD_INPUT.fullmatch(name.rsplit("/", 1)[-1]):
        return True
    if name.startswith(("tools/orchestrixhost/verification/", "tools/confluxorhost/verification/")):
        return True
    if name.startswith(("tests/", "tools/orchestrixhost/tests/", "tools/confluxorhost/tests/")):
        # Isolated files are launched separately. Once accepted, they are protected too.
        return previous is not None or independently_added_test(path) is None
    if name.startswith("scripts/postgresql/"):
        # setup.py and the operational wrappers are application code exercised by test_offline.py.
        return name not in POSTGRESQL_APPLICATION
    return False


POSTGRESQL_APPLICATION = {
    "scripts/postgresql/" + name for name in (
        "configure-databases.sh", "configure-roles.sh", "harden-authentication.sh",
        "inspect.sh", "prepare-recovery.sh", "provision-credentials.sh", "setup.py",
        "keychain.swift", "readme.md",
    )
}


def git(repo, *args):
    return subprocess.check_output(["git", "--no-replace-objects", "-C", str(repo), *args])


def commit_tree(repo, revision):
    if not OID.fullmatch(revision) or git(repo, "cat-file", "-t", revision) != b"commit\n":
        raise ValueError("expected an exact Git commit object ID")
    result = {}
    for record in git(repo, "ls-tree", "-rz", "--full-tree", revision).split(b"\0"):
        if record:
            meta, path = record.split(b"\t", 1)
            mode, _, blob = meta.decode("ascii").split()
            result[path.decode("utf-8")] = {"mode": mode, "blob": blob}
    return result


def worktree(repo, base, revision):
    algorithm = git(repo, "rev-parse", "--show-object-format").strip().decode("ascii")
    paths = git(repo, "ls-files", "-z", "--cached", "--others", "--exclude-standard")
    # MSBuild and NuGet can consume local override files even if Git ignores them.
    for directory, children, files in os.walk(repo):
        children[:] = [name for name in children if name not in {
            ".git", "bin", "obj", "diagnostics", "logs", "workspaces", "__pycache__",
        }]
        for name in files:
            if BUILD_INPUT.fullmatch(normalized(name)):
                paths += os.fsencode(Path(directory, name).relative_to(repo)) + b"\0"
    candidates = sorted({entry.decode("utf-8") for entry in paths.split(b"\0") if entry}
                        | {path for path in base if protected(path, base[path])})
    candidates = [path for path in candidates
                  if protected(path, base.get(path)) or independently_added_test(path)]
    attributes = subprocess.check_output(
        ["git", "--no-replace-objects", "-C", str(repo), "check-attr", f"--source={revision}",
         "-z", "--stdin", "eol"],
        input=b"".join(os.fsencode(path) + b"\0" for path in candidates),
    ).split(b"\0")
    textual = {path.decode("utf-8") for path, _, value in
               zip(attributes[::3], attributes[1::3], attributes[2::3]) if value in {b"lf", b"crlf"}}
    result = {}
    for path in candidates:
        candidate = repo / path
        # Never follow a replacement symlink in an ancestor of a protected file.
        if any(parent.is_symlink() for parent in candidate.parents if parent != repo and repo in parent.parents):
            result[path] = {"mode": "invalid", "blob": "symlink-ancestor"}
            continue
        try:
            mode = candidate.lstat().st_mode
        except (FileNotFoundError, NotADirectoryError):
            continue
        if stat.S_ISLNK(mode):
            data = os.fsencode(os.readlink(candidate))
            git_mode = "120000"
        elif stat.S_ISREG(mode):
            data = candidate.read_bytes()
            if path in textual:
                data = data.replace(b"\r\n", b"\n")
            git_mode = "100755" if mode & stat.S_IXUSR else "100644"
        else:
            result[path] = {"mode": "invalid", "blob": "non-file"}
            continue
        header = f"blob {len(data)}\0".encode("ascii")
        result[path] = {"mode": git_mode, "blob": hashlib.new(algorithm, header + data).hexdigest()}
    return result


def changes(base, head, *, initial_audit=False):
    result = []
    for path in sorted(base.keys() | head.keys()):
        old, new = base.get(path), head.get(path)
        if old == new:
            continue
        # Bootstrap inventory only. The CI evaluation never enables this option.
        if initial_audit and (
            (path == "AGENTS.md" and old is not None and new is not None)
            or (old is None and path in INITIAL_ADDITIONS)
        ):
            continue
        unexpected_test_mode = (
            independently_added_test(path) is not None
            and new is not None and new["mode"] != "100644"
        )
        if protected(path, old) or unexpected_test_mode:
            result.append({"path": path, "before": old, "after": new})
    return result


def approval_scope(repository_id, number, pull_request_id, base, head, delta):
    return {
        "repository_id": repository_id, "pull_request": number,
        "pull_request_id": pull_request_id, "base": base, "head": head, "changes": delta,
    }


def unique_fields(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError("duplicate approval field")
    return result


def authorised(scope, reviews, operator_ids, pr_author_id):
    """Reviews and operator IDs must come from the trusted GitHub caller."""
    decided = set()
    for review in sorted(reviews, key=lambda item: item["id"], reverse=True):
        user = review.get("user") or {}
        user_id = user.get("id")
        if (user.get("type") != "User" or user_id not in operator_ids
                or user_id == pr_author_id or user_id in decided):
            continue
        if review.get("state") not in {"APPROVED", "CHANGES_REQUESTED", "DISMISSED"}:
            continue
        decided.add(user_id)
        body = review.get("body") or ""
        if (review["state"] != "APPROVED" or review.get("commit_id") != scope["head"]
                or not body.startswith(APPROVAL_PREFIX)):
            continue
        try:
            payload = json.loads(body[len(APPROVAL_PREFIX):], object_pairs_hook=unique_fields)
        except ValueError:
            continue
        if not isinstance(payload, dict):
            continue
        reason = payload.pop("reason", None)
        if (isinstance(reason, str) and reason.strip()
                and json.dumps(payload, sort_keys=True) == json.dumps(scope, sort_keys=True)):
            return True
    return False


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", type=Path, default=Path.cwd())
    parser.add_argument("--base", required=True, help="operator-selected trusted Git commit")
    candidate = parser.add_mutually_exclusive_group(required=True)
    candidate.add_argument("--head", help="proposed Git commit")
    candidate.add_argument("--worktree", action="store_true")
    parser.add_argument("--initial-audit", action="store_true",
                        help="local bootstrap audit excluding new governance and the authorised AGENTS.md edit")
    args = parser.parse_args()
    if args.initial_audit and not args.worktree:
        parser.error("--initial-audit requires --worktree")
    try:
        base = commit_tree(args.repo, args.base)
        head = (worktree(args.repo.resolve(), base, args.base)
                if args.worktree else commit_tree(args.repo, args.head))
        delta = changes(base, head, initial_audit=args.initial_audit)
    except (OSError, ValueError, subprocess.CalledProcessError) as exc:
        print(f"Integrity evaluation failed: {exc}", file=sys.stderr)
        return 2
    print(json.dumps(delta, indent=2, ensure_ascii=True))
    return int(bool(delta))


if __name__ == "__main__":
    sys.exit(main())
