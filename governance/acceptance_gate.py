"""Authenticate exact-candidate assurance and final acceptance from independent evidence."""

import base64
import csv
from datetime import datetime, timezone
import grp
import hashlib
import io
import json
import os
import stat
from pathlib import Path
import re
import subprocess
import sys
import tempfile

from integrity import git, unique_fields


NAMESPACE = "v1-acceptance@confluxor.org"
ROLES = ("reviewer", "verifier")
REPOSITORY = "mmeshref/confluxor"
TRUST_FILE = "governance/strict-v1/acceptance-trust.json"
EXTERNAL = {"strict-codex-live", "hosted-draft", "production-database"}
GATES = {f"L121-{number:02}" for number in range(1, 12)}
CONTROL_EVIDENCE = {
    "predecessor-engineering", "strict-remote-enforcement", "protected-integrity",
    "source-artifact-correspondence", "assurance-freeze",
}


def require(predicate, explanation):
    if not predicate:
        raise ValueError(explanation)


def digest(payload):
    return hashlib.sha256(payload).hexdigest()


def is_digest(value):
    return isinstance(value, str) and re.fullmatch("[a-f0-9]{64}", value) and value != "0" * 64


def passed(value):
    return isinstance(value, dict) and set(value) == {"status", "receiptSha256"} and (
        value["status"] == "passed" and is_digest(value["receiptSha256"]))


def read_bytes(path, limit):
    if path.is_symlink() or not path.is_file():
        raise ValueError("evidence input must be a regular file")
    with path.open("rb") as stream:
        result = stream.read(limit + 1)
    require(len(result) <= limit, "evidence input exceeds its bound")
    return result


def exact_scope(repo, revision):
    inventory = subprocess.check_output(
        [sys.executable, "-I", "-B", str(repo / "scripts/verify-v02.py"), "--cumulative", "--list"],
        cwd=repo,
    )
    ids = [line.split()[0] for line in inventory.decode().splitlines()]
    require(len(ids) == len(set(ids)) and EXTERNAL <= set(ids), "invalid mandatory suite inventory")
    required = {line.split()[0] for line in inventory.decode().splitlines() if " withdrawn: " not in line} - EXTERNAL
    matrix = git(repo, "show", f"{revision}:docs/audit/v12.1-acceptance-transfers.csv")
    rows = list(csv.DictReader(io.StringIO(matrix.decode())))
    transfers = {f"{row['Original milestone']}:{row['Requirement ID']}" for row in rows}
    assigned = {gate.strip() for row in rows for gate in row["V12.1 gate"].split(",")}
    require(len(transfers) == len(rows) and assigned == GATES and required, "invalid V12.1 transfer inventory")
    canonical = git(repo, "show", f"{revision}:docs/audit/v1-requirements-matrix.csv")
    requirements = [row["id"] for row in csv.DictReader(io.StringIO(canonical.decode()))]
    require(requirements and len(requirements) == len(set(requirements)), "invalid canonical requirement inventory")
    return required, transfers, set(requirements), {
        "registrationSha256": digest(inventory), "transferSha256": digest(matrix),
        "requirementsSha256": digest(canonical),
    }


def trusted_github_cli():
    # Use installed tooling, independent of the repository and caller's PATH.
    administrator_group = grp.getgrnam("admin").gr_gid if sys.platform == "darwin" else None
    for name in ("/usr/bin/gh", "/opt/homebrew/bin/gh", "/usr/local/bin/gh"):
        path = Path(name)
        if not path.is_file():
            continue
        executable = path.resolve(strict=True)
        for candidate in {executable, *executable.parents, *path.parents}:
            info = candidate.stat()
            require(info.st_uid in {0, os.geteuid()} and not info.st_mode & stat.S_IWOTH
                    and (not info.st_mode & stat.S_IWGRP or info.st_gid == administrator_group),
                    "GitHub CLI is writable outside the trusted OS identities")
        return executable
    raise ValueError("trusted installed GitHub CLI is unavailable")


def authorized_trust(repo):
    """Read the separately adopted public trust roots from actual enforced main."""
    root = f"repos/{REPOSITORY}/"
    cli = trusted_github_cli()

    def read(path):
        return json.loads(subprocess.check_output(
            [str(cli), "api", "--hostname", "github.com", root + path], cwd=repo, timeout=20),
            object_pairs_hook=unique_fields)

    expected = json.loads((repo / "governance/main-ruleset.json").read_bytes(), object_pairs_hook=unique_fields)
    definitions = read("rulesets?includes_parents=false&per_page=100")
    applicable = [row["id"] for row in definitions if row.get("name") == expected["name"] and row.get("target") == "branch"]
    require(len(applicable) == 1, "canonical remote ruleset was not uniquely established")
    actual = read(f"rulesets/{applicable[0]}")
    require(actual.get("source") == REPOSITORY and actual.get("enforcement") == "active"
            and actual.get("bypass_actors") == []
            and actual.get("conditions", {}).get("ref_name") == expected["conditions"]["ref_name"],
            "strict main enforcement or unauthorized bypass remains unresolved")
    entry = read(f"contents/{TRUST_FILE}?ref=refs/heads/main")
    require(entry.get("encoding") == "base64" and entry.get("type") == "file" and entry.get("path") == TRUST_FILE,
            "the approved trust policy is missing from strict main")
    policy = base64.b64decode("".join(entry["content"].split()), validate=True)
    authority = json.loads(policy, object_pairs_hook=unique_fields)
    require(isinstance(authority, dict) and authority.get("repository") == REPOSITORY,
            "the approved trust roots target a different repository")
    publishers = authority.get("publishers")
    rules = {row["type"]: row.get("parameters", {}) for row in actual["rules"]}
    for row in expected["rules"]:
        name = row["type"]
        parameters = row.get("parameters", {})
        observed = rules.get(name)
        require(observed is not None, f"required remote rule is missing: {name}")
        if name == "required_status_checks":
            actual_checks = {check["context"]: check.get("integration_id") for check in observed["required_status_checks"]}
            contexts = {check["context"] for check in parameters["required_status_checks"]}
            require(isinstance(publishers, dict) and set(publishers) == contexts
                    and all(type(app) is int and app > 0 and actual_checks.get(context) == app
                            for context, app in publishers.items()),
                    "mandatory remote checks differ from the authorized publisher identities")
        require(all(observed.get(key) == value for key, value in parameters.items() if key != "required_status_checks"),
                f"required remote rule parameters differ: {name}")
    branch_rules = read("rules/branches/main")
    require({row["type"] for row in branch_rules if row.get("ruleset_id") == applicable[0]} >= set(rules),
            "the canonical ruleset is not effective on main")
    workflows = {row["path"]: row["state"] for row in read("actions/workflows?per_page=100")["workflows"]}
    require(all(workflows.get(path) == "active" for path in
                (".github/workflows/test-integrity.yml", ".github/workflows/offline-regression.yml")),
            "required remote workflows are inactive")

    return policy


def signed_evidence(packet_path, trust_path, policy_sha256):
    require(is_digest(policy_sha256), "owner-approved trust policy digest is required")
    policy_bytes = read_bytes(trust_path, 64 * 1024)
    require(digest(policy_bytes) == policy_sha256, "trust policy differs from the approved digest")
    policy = json.loads(policy_bytes, object_pairs_hook=unique_fields)
    require(isinstance(policy, dict) and set(policy) == {"schema", "repository", "publishers", *ROLES}
            and policy["schema"] == 1 and isinstance(policy["repository"], str), "invalid trust policy")
    keys = [policy[role] for role in ROLES]
    require(all(isinstance(key, str) and re.fullmatch(r"ssh-ed25519 [A-Za-z0-9+/]{68}", key) for key in keys)
            and len(set(keys)) == len(ROLES), "distinct role-specific signing keys are required")
    packet = read_bytes(packet_path, 1024 * 1024)
    with tempfile.TemporaryDirectory(prefix="confluxor-acceptance-public-") as scratch:
        allowed = Path(scratch) / "allowed_signers"
        allowed.write_text("".join(f'{role} namespaces="{NAMESPACE}" {key}\n' for role, key in zip(ROLES, keys)))
        for role in ROLES:
            signature = Path(scratch) / f"{role}.sig"
            signature.write_bytes(read_bytes(packet_path.with_name(f"{packet_path.name}.{role}.sig"), 8192))
            verified = subprocess.run(["/usr/bin/ssh-keygen", "-Y", "verify", "-f", str(allowed),
                                       "-I", role, "-n", NAMESPACE, "-s", str(signature)],
                                      input=packet, capture_output=True, timeout=15)
            require(verified.returncode == 0, f"{role} signature could not be authenticated")
    return json.loads(packet, object_pairs_hook=unique_fields), policy["repository"]


def validate(repo, stage, receipt, repository, policy_sha256, candidate, now):
    revision, tree = candidate
    required, transfers, requirements, inputs = exact_scope(repo, revision)
    require(isinstance(receipt, dict) and receipt.get("schema") == 1 and receipt.get("repository") == repository
            and receipt.get("phase") == stage and receipt.get("commit") == revision and receipt.get("tree") == tree
            and receipt.get("policySha256") == policy_sha256 and receipt.get("inputs") == inputs,
            "receipt revision, repository, phase or policy differs")
    issued, expires = (receipt.get(key) for key in ("issuedUtc", "expiresUtc"))
    require(all(isinstance(value, str) and re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ", value)
                for value in (issued, expires)), "receipt validity window is missing")
    require(datetime.fromisoformat(issued) <= now < datetime.fromisoformat(expires), "receipt validity window expired or not started")
    controls = receipt.get("controls")
    expected_controls = CONTROL_EVIDENCE | ({"v12-security-assurance", "v12.1-independent-final-acceptance"}
                                           if stage == "release" else set())
    require(isinstance(controls, dict) and set(controls) == expected_controls and all(map(is_digest, controls.values())),
            "required engineering, strict remote, artifact or final acceptance evidence is incomplete")
    verification = receipt.get("retainedSuites")
    require(isinstance(verification, dict) and set(verification) == required and all(map(passed, verification.values())),
            "canonical mandatory suite verification is incomplete")
    engineering = receipt.get("canonicalRequirements")
    require(isinstance(engineering, dict) and set(engineering) == requirements and all(map(is_digest, engineering.values())),
            "canonical requirement disposition evidence is incomplete")
    live = receipt.get("transferred")
    require(isinstance(live, dict) and set(live) == transfers | GATES | EXTERNAL, "transferred obligation inventory is incomplete")
    for key, disposition in live.items():
        if stage == "freeze":
            require(disposition in ("pending", "not-run", "blocked"), f"invalid pre-deployment disposition for {key}")
        else:
            require(passed(disposition), f"actual final acceptance evidence absent for {key}")


def check(repo, stage, evidence, trust, policy, candidate, strict_receipt):
    require(policy == digest(authorized_trust(repo)),
            "approved trust policy digest differs from separately adopted strict main policy")
    receipt, repository = signed_evidence(evidence, trust, policy)
    validate(repo, stage, receipt, repository, policy, candidate, datetime.now(timezone.utc))
    require(receipt["controls"]["strict-remote-enforcement"] == digest(strict_receipt),
            "strict verification record is not bound to the authenticated packet")
    return {"candidate": candidate[0], "tree": candidate[1], "profile": "strict",
            "status": "assurance-freeze-eligible" if stage == "freeze" else "eligible-for-v13-operator-review",
            "releaseAuthorized": False}
