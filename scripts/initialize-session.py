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
INTEGRATED = "refs/heads/main"
REPOSITORY_API = "repos/mmeshref/confluxor"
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


def read_checkpoint(path, root, offline_engineering=None):
    verify(root, [path])
    require(path.is_file(), "The durable milestone checkpoint is absent.")
    checkpoint_bytes = path.read_bytes()
    document = json.loads(checkpoint_bytes)
    require(isinstance(document, dict) and document.get("schema") == 1 and all(key in document for key in REQUIRED),
            "The checkpoint is missing required context fields.")
    require(document.get("state") == "ready", "The checkpoint is recovery-only or otherwise blocked.")
    interrupted = document["interruptedOperations"]
    require(isinstance(interrupted, list), "Invalid interrupted-operation inventory.")
    if offline_engineering is None:
        require(interrupted == [], "Reconcile interrupted operations before engineering.")
    else:
        verify_offline_scope(root, offline_engineering, checkpoint_bytes, interrupted)
    require(bool(document["milestone"]) and bool(document["approvedScope"]) and bool(document["nextActions"]),
            "The milestone scope or next actions are unspecified.")
    return document


def verify_offline_scope(root, record_path, checkpoint_bytes, interrupted):
    verify(root, [record_path])
    record = json.loads(record_path.read_bytes())
    require(isinstance(record, dict) and record.get("schema") == 1 and
            record.get("scope") == "repository-engineering-only" and
            record.get("checkpointSha256") == sha256(checkpoint_bytes).hexdigest(),
            "Offline engineering scope or checkpoint binding differs.")
    pins = record.get("interruptedEvidence")
    require(isinstance(pins, dict) and all(isinstance(operation, dict) and
            isinstance(operation.get("evidence"), str) for operation in interrupted),
            "Offline engineering requires evidence for every interrupted operation.")
    require(set(pins) == {operation["evidence"] for operation in interrupted},
            "Offline engineering evidence does not match the interrupted operations.")
    for location, digest in pins.items():
        evidence = Path(location)
        verify(root, [evidence])
        require(evidence.is_file() and sha256(evidence.read_bytes()).hexdigest() == digest,
                "Interrupted-operation evidence digest differs.")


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


def verify_integrated_assurance(repo, custody, context):
    """Verify post-consolidation source custody for the V12 assurance entry."""
    require(context["milestone"] == "V12", "Integrated main custody is limited to V12 assurance.")
    branch = command(repo, "git", "symbolic-ref", "HEAD")
    common = Path(command(repo, "git", "rev-parse", "--path-format=absolute", "--git-common-dir"))
    require(branch == "refs/heads/main" and common.resolve() == repo / ".git",
            "Integrated assurance requires the primary main checkout.")
    local = command(repo, "git", "for-each-ref", "--format=%(refname)", "refs/heads")
    require(local == "refs/heads/main", "Consolidate local branches before V12 assurance.")
    worktrees = command(repo, "git", "worktree", "list", "--porcelain")
    require(worktrees.splitlines() == [f"worktree {repo}", f"HEAD {context['candidate']['commit']}",
                                      "branch refs/heads/main"],
            "Consolidate primary worktrees before V12 assurance.")
    remote = command(repo, "git", "ls-remote", "--heads", "origin")
    require(remote.split() == [context["candidate"]["commit"], "refs/heads/main"],
            "Verify exactly one integrated private main branch for V12 assurance.")

    from datetime import datetime, timezone
    sys.path.insert(0, str(repo / "governance"))
    from acceptance_gate import read_bytes, signed_evidence, validate
    from development import release_check
    assurance = context["backups"]["integratedAssurance"]
    packet = Path(assurance["freezePacket"])
    trust = Path(assurance["trustPolicy"])
    strict = Path(assurance["strictLocalReceipt"])
    verify(custody, [packet, trust, strict, *(packet.with_name(packet.name + "." + role + ".sig")
                                             for role in ("reviewer", "verifier"))])
    expected = context["candidate"]
    pin = assurance["trustPolicySha256"]
    trusted = subprocess.check_output(["git", "show", f"{expected['commit']}:governance/strict-v1/acceptance-trust.json"],
                                      cwd=repo, timeout=30)
    require(sha256(trusted).hexdigest() == pin, "The freeze policy differs from integrated private main.")
    receipt, repository = signed_evidence(packet, trust, pin)
    issued = datetime.fromisoformat(receipt["issuedUtc"])
    require(issued.tzinfo is not None and issued <= datetime.now(timezone.utc),
            "Historical freeze issuance follows the current time.")
    # Verify a historical freeze at its signed issuance. This confers no new
    # signing, enforcement, integration or release authority.
    validate(repo, "freeze", receipt, repository, pin, (expected["commit"], expected["tree"]), issued)
    snapshot = read_bytes(strict, 128 * 1024)
    require(receipt["controls"]["strict-local-enforcement"] == sha256(snapshot).hexdigest(),
            "The retained strict-local receipt differs from the signed freeze.")
    release_check(repo, strict, snapshot=snapshot, remote_required=False)


def read_private_head(repo, ref):
    result = subprocess.run(["git", "ls-remote", "--exit-code", "origin", ref], cwd=repo,
                            capture_output=True, text=True, timeout=30)
    if result.returncode == 2 and not result.stdout and not result.stderr:
        return None
    result.check_returncode()
    fields = result.stdout.split()
    require(len(fields) == 2 and fields[1] == ref and SHA.fullmatch(fields[0]),
            "Private backup ref returned an invalid remote identity.")
    return fields[0]


def verify_remote_custody(repo, ref, commit):
    """The exact private ref holds the candidate, or its retired per-commit ref is contained in private main."""
    head = read_private_head(repo, ref)
    if head == commit:
        return
    require(head is None and ref == f"refs/heads/codex/backup-v1-{commit[:12]}",
            "Private backup ref does not match the candidate.")
    head = read_private_head(repo, INTEGRATED)
    require(head is not None, "Private main is unavailable.")
    comparison = json.loads(command(repo, "gh", "api", f"{REPOSITORY_API}/compare/{commit}...{head}", "--jq",
                                    "{status,base:.base_commit.sha,merge_base:.merge_base_commit.sha}"))
    require(comparison["status"] in ("ahead", "identical") and comparison["base"] == commit
            and comparison["merge_base"] == commit, "Private main does not contain the retired candidate.")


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
    integrated = ref == "refs/heads/main" and "integratedAssurance" in backup
    if not integrated:
        verify_private_ref(repo, ref)
    remote = command(repo, "git", "remote", "get-url", "origin")
    require(remote == "https://github.com/mmeshref/confluxor.git", "The backup remote is not the authorized repository.")
    privacy = command(repo, "gh", "api", "repos/mmeshref/confluxor", "--jq", ".private")
    require(privacy == "true", "Private repository visibility was not established.")
    verify_remote_custody(repo, ref, commit)
    remote_tree = command(repo, "gh", "api", f"repos/mmeshref/confluxor/git/commits/{commit}", "--jq", ".tree.sha")
    require(remote_tree == context["candidate"]["tree"], "Private backup tree does not match the candidate.")
    if integrated:
        verify_integrated_assurance(repo, custody, context)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--checkout", type=Path, required=True)
    parser.add_argument("--checkpoint", type=Path, required=True)
    parser.add_argument("--offline-engineering", type=Path,
                        help="Owner-approved repository-only scope record. Confers no live authority.")
    parser.add_argument("--target-directory", type=Path, help="Instruction target if starting outside the checkout.")
    args = parser.parse_args()
    try:
        custody = os.environ.get("CONFLUXOR_ENGINEERING_CUSTODY")
        require(custody is not None, "CONFLUXOR_ENGINEERING_CUSTODY is missing.")
        repo = args.checkout.resolve(strict=True)
        verification_checkout(repo)
        checkpoint = read_checkpoint(args.checkpoint, custody, args.offline_engineering)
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
                      "scope": "repository-engineering-only" if args.offline_engineering else "standard",
                      "interruptedOperations": len(checkpoint["interruptedOperations"]),
                      "outstanding": checkpoint["outstandingRequirements"], "nextActions": checkpoint["nextActions"]}, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
