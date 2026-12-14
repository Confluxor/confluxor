#!/usr/bin/env python3
"""Read-only initialization gate for persistent Confluxor sessions and handoffs."""

import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import tomllib

sys.path.insert(0, str(Path(__file__).resolve().parent))
from engineering_custody import CustodyError, verify, verification_checkout

POLICY = b"DURABLE_ENGINEERING_CUSTODY_V1"
SHA = re.compile(r"[0-9a-f]{40}")
REQUIRED = (
    "milestone", "approvedScope", "candidate", "worktree", "backups", "completedRequirements",
    "outstandingRequirements", "decisions", "verification", "approvals", "limitations",
    "interruptedOperations", "nextActions", "runtime", "humanReadable",
)


def require(test, message):
    if not test:
        raise CustodyError(message)


def command(root, *args):
    return subprocess.run(args, cwd=root, capture_output=True, text=True, check=True, timeout=30).stdout.strip()


def read_checkpoint(path, root):
    verify(root, [path])
    require(path.is_file(), "The durable milestone checkpoint is absent.")
    document = json.loads(path.read_bytes())
    require(isinstance(document, dict) and document.get("schema") == 1 and all(key in document for key in REQUIRED),
            "The checkpoint is missing required context fields.")
    require(document.get("state") == "ready", "The checkpoint is recovery-only or otherwise blocked.")
    require(document["interruptedOperations"] == [], "Reconcile interrupted operations before engineering.")
    require(bool(document["milestone"]) and bool(document["approvedScope"]) and bool(document["nextActions"]),
            "The milestone scope or next actions are unspecified.")
    return document


def read_instructions(repo, target):
    home = Path(os.environ.get("CODEX_HOME", str(Path.home() / ".codex"))).resolve()
    config_path = home / "config.toml"
    config = tomllib.loads(config_path.read_text()) if config_path.is_file() else {}
    limit = int(config.get("project_doc_max_bytes", 32768))
    require(limit > 0, "Codex project instruction discovery is disabled.")
    global_path = next((p for p in (home / "AGENTS.override.md", home / "AGENTS.md")
                        if p.is_file() and p.read_bytes().strip()), None)
    require(global_path is not None and POLICY in global_path.read_bytes(), "Effective global custody policy is absent.")
    canonical = repo / "docs/operating-rules.md"
    require(b"Durable engineering custody" in canonical.read_bytes(), "Canonical custody rule is absent.")
    repository = repo / "AGENTS.md"
    require(POLICY in repository.read_bytes() and not (repo / "AGENTS.override.md").exists(),
            "A root override or missing direct repository policy prevents verified discovery.")
    require(repository.stat().st_size < limit, "Repository instructions exceed the effective Codex project byte limit.")
    candidates = {"AGENTS.md", "AGENTS.override.md", *config.get("project_doc_fallback_filenames", [])}
    require(target.is_dir() and target.is_relative_to(repo), "The instruction target is outside the checkout.")
    for directory in (target, *target.parents):
        if directory == repo:
            break
        require(not any((directory / name).exists() or (directory / name).is_symlink() for name in candidates),
                "A nested instruction file needs explicit policy review before engineering.")
    tracked = command(repo, "git", "ls-files", "-z").split("\0")
    require(not any(Path(name).name in candidates and Path(name).parent != Path(".") for name in tracked),
            "A nested instruction file needs explicit policy review before engineering.")
    return {str(p): sha256(p.read_bytes()).hexdigest() for p in (global_path, repository, canonical)}


def verify_bundle_restore(repo, bundle, expected):
    # Only this independently reproducible readback is scratch. The bundle
    # remains retained and verified under the owner's custody directory.
    with tempfile.TemporaryDirectory(prefix="confluxor-bundle-readback-") as directory:
        restored = Path(directory) / "source.git"
        command(repo, "git", "clone", "--mirror", "--", str(bundle), str(restored))
        commit = expected["commit"]
        tree = command(restored, "git", "--no-replace-objects", "rev-parse", f"{commit}^{{tree}}")
        require(tree == expected["tree"], "Restored bundle tree does not match the candidate.")
        command(restored, "git", "--no-replace-objects", "fsck", "--full", "--no-reflogs")


def verify_private_ref(repo, ref):
    require(re.fullmatch(r"refs/heads/[A-Za-z0-9][A-Za-z0-9/_.-]*", ref) and ref != "refs/heads/main",
            "The private backup ref is invalid.")
    result = subprocess.run(["git", "check-ref-format", ref], cwd=repo, capture_output=True, timeout=30)
    require(result.returncode == 0, "The private backup ref is malformed.")


def verify_backup(repo, custody, context):
    backup = context["backups"]
    bundle = Path(backup["bundle"])
    verify(custody, [bundle])
    require(sha256(bundle.read_bytes()).hexdigest() == backup["bundleSha256"], "Recovery bundle digest differs.")
    with bundle.open("rb") as stream:
        lines = iter(stream.readline, b"")
        for line in lines:
            if line == b"\n":
                break
            require(not line.startswith(b"-"), "The recovery bundle requires objects from another repository.")
    command(repo, "git", "bundle", "verify", str(bundle))
    advertised = command(repo, "git", "bundle", "list-heads", str(bundle))
    commit = context["candidate"]["commit"]
    require(any(line.split()[0] == commit for line in advertised.splitlines()), "Backup bundle lacks the exact candidate ref.")
    verify_bundle_restore(repo, bundle, context["candidate"])
    ref = backup["privateRef"]
    verify_private_ref(repo, ref)
    remote = command(repo, "git", "remote", "get-url", "origin")
    require(remote == "https://github.com/mmeshref/confluxor.git", "The backup remote is not the authorized repository.")
    privacy = command(repo, "gh", "api", "repos/mmeshref/confluxor", "--jq", ".private")
    require(privacy == "true", "Private repository visibility was not established.")
    remote_head = command(repo, "git", "ls-remote", "--exit-code", "origin", ref)
    require(remote_head.split() == [commit, ref], "Private backup ref does not match the candidate.")
    remote_tree = command(repo, "gh", "api", f"repos/mmeshref/confluxor/git/commits/{commit}", "--jq", ".tree.sha")
    require(remote_tree == context["candidate"]["tree"], "Private backup tree does not match the candidate.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--checkout", type=Path, required=True)
    parser.add_argument("--checkpoint", type=Path, required=True)
    parser.add_argument("--target-directory", type=Path, help="Instruction target if starting outside the checkout.")
    args = parser.parse_args()
    try:
        custody = os.environ.get("CONFLUXOR_ENGINEERING_CUSTODY")
        require(custody is not None, "CONFLUXOR_ENGINEERING_CUSTODY is missing.")
        repo = args.checkout.resolve(strict=True)
        verification_checkout(repo)
        checkpoint = read_checkpoint(args.checkpoint, custody)
        cwd = Path.cwd().resolve()
        target = args.target_directory.resolve(strict=True) if args.target_directory else (cwd if cwd.is_relative_to(repo) else repo)
        instructions = read_instructions(repo, target)
        human = Path(checkpoint["humanReadable"])
        verify(custody, [human, Path(checkpoint["worktree"])])
        require(human.is_file() and Path(checkpoint["worktree"]).resolve() == repo,
                "Human context or worktree identity differs.")
        expected = checkpoint["candidate"]
        observed = command(repo, "git", "rev-parse", "HEAD", "HEAD^{tree}").splitlines()
        require(all(SHA.fullmatch(v) for v in (expected["commit"], expected["tree"])) and
                observed == [expected["commit"], expected["tree"]], "Candidate commit or tree differs from the checkpoint.")
        require(not command(repo, "git", "status", "--porcelain"), "Uncommitted state requires a durable recovery checkpoint.")
        verify_backup(repo, custody, checkpoint)
        for item in checkpoint["runtime"]:
            port = int(item["port"])
            require(0 < port < 65536 and item["state"] in ("listening", "stopped"), "Invalid runtime checkpoint.")
            probe = subprocess.run(["lsof", "-nP", f"-iTCP:{port}", "-sTCP:LISTEN"], capture_output=True, timeout=5)
            require(not probe.stderr and probe.returncode in (0, 1) and
                    (probe.returncode == 0) == (item["state"] == "listening"), "Observed runtime differs from the checkpoint.")
    except (OSError, ValueError, TypeError, KeyError, subprocess.SubprocessError) as error:
        print(f"STOP session initialization: {error}", file=sys.stderr)
        return 1
    print(json.dumps({"ready": True, "instructions": instructions, "checkpoint": str(args.checkpoint.resolve()),
                      "milestone": checkpoint["milestone"], "candidate": expected,
                      "outstanding": checkpoint["outstandingRequirements"], "nextActions": checkpoint["nextActions"]}, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
