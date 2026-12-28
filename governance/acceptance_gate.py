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
REMOTE_GATE = "V13-G01"
CONTROL_EVIDENCE = {
    "predecessor-engineering", "protected-integrity",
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
    require(len(transfers) == len(rows) and assigned == GATES and required
            and all(all(isinstance(value, str) and value.strip() for value in row.values()) for row in rows),
            "invalid V12.1 transfer inventory")
    governance = git(repo, "show", f"{revision}:docs/audit/v13-governance-transfer.csv")
    governance_rows = list(csv.DictReader(io.StringIO(governance.decode())))
    require([(row.get("Original requirement"), row.get("V13 gate")) for row in governance_rows] == [
                ("F11-02", REMOTE_GATE), ("F11-03", REMOTE_GATE)]
            and all(all(isinstance(value, str) and value.strip() for value in row.values()) for row in governance_rows),
            "invalid V13 remote governance transfer inventory")
    canonical = git(repo, "show", f"{revision}:docs/audit/v1-requirements-matrix.csv")
    requirements = [row["id"] for row in csv.DictReader(io.StringIO(canonical.decode()))]
    require(requirements and len(requirements) == len(set(requirements)), "invalid canonical requirement inventory")
    return required, transfers, set(requirements), {
        "registrationSha256": digest(inventory), "transferSha256": digest(matrix),
        "requirementsSha256": digest(canonical), "governanceTransferSha256": digest(governance),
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


def authorized_trust(repo, stage, revision):
    """Read the separately adopted trust, and verify actual remote rules for release."""
    root = f"repos/{REPOSITORY}"
    cli = trusted_github_cli()

    def read(path):
        return json.loads(subprocess.check_output(
            [str(cli), "api", "--hostname", "github.com", root + (f"/{path}" if path else "")],
            cwd=repo, timeout=20,
        ), object_pairs_hook=unique_fields)

    require(stage in {"freeze", "release"}, "unknown acceptance stage")
    entry = read(f"contents/{TRUST_FILE}?ref=refs/heads/main")
    require(entry.get("encoding") == "base64" and entry.get("type") == "file" and entry.get("path") == TRUST_FILE,
            "the approved trust policy is missing from strict main")
    policy = base64.b64decode("".join(entry["content"].split()), validate=True)
    authority = json.loads(policy, object_pairs_hook=unique_fields)
    require(isinstance(authority, dict) and authority.get("repository") == REPOSITORY,
            "the approved trust roots target a different repository")
    if stage == "freeze":
        # The private trust anchor is separate from any claim of remote enforcement.
        return policy

    repository = read("")
    require(repository.get("full_name") == REPOSITORY and repository.get("private") is False
            and repository.get("default_branch") == "main" and read("branches/main").get("commit", {}).get("sha") == revision,
            "actual public main does not match the authorized exact release candidate")
    expected = json.loads((repo / "governance/main-ruleset.json").read_bytes(), object_pairs_hook=unique_fields)
    definitions = read("rulesets?includes_parents=false&per_page=100")

    def active_ruleset(name):
        applicable = [row["id"] for row in definitions if row.get("name") == name and row.get("target") == "branch"]
        require(len(applicable) == 1, "canonical remote ruleset was not uniquely established")
        actual = read(f"rulesets/{applicable[0]}")
        require(actual.get("id") == applicable[0] and actual.get("source") == REPOSITORY
                and actual.get("enforcement") == "active"
                and actual.get("conditions", {}).get("ref_name") == expected["conditions"]["ref_name"],
                "strict main enforcement or unauthorized bypass remains unresolved")
        return actual

    actual = active_ruleset(expected["name"])
    require(actual.get("bypass_actors") == [], "canonical ruleset has unauthorized bypass")
    access = active_ruleset("Orchestrix main update access")
    owner = repository.get("owner", {})
    require(owner.get("type") == "User" and type(owner.get("id")) is int and owner["id"] > 0
            and access.get("bypass_actors") == [{"actor_type": "User", "actor_id": owner["id"],
                                                  "bypass_mode": "pull_request"}]
            and access.get("rules") == [{"type": "update", "parameters": {"update_allows_fetch_and_merge": False}}],
            "main update access is not restricted to the authorized PR-only owner")
    environment = read("environments/trusted-integrity")
    require(environment.get("deployment_branch_policy") == {"protected_branches": False, "custom_branch_policies": True},
            "trusted-integrity environment branch policy is not selected")
    branch_policies = read("environments/trusted-integrity/deployment-branch-policies?per_page=100")
    require(branch_policies.get("total_count") == 1
            and [(row.get("name"), row.get("type")) for row in branch_policies.get("branch_policies", [])] == [("main", "branch")],
            "trusted-integrity must admit only the main branch")
    workflow_policy = read("actions/permissions/workflow")
    require(workflow_policy.get("default_workflow_permissions") == "read"
            and workflow_policy.get("can_approve_pull_request_reviews") is False,
            "workflow token permissions differ from the trusted cutover policy")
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
    require({row["type"] for row in branch_rules if row.get("ruleset_id") == actual["id"]} >= set(rules)
            and any(row.get("ruleset_id") == access["id"] and row.get("type") == "update" for row in branch_rules),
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
    require(isinstance(receipt, dict) and receipt.get("schema") == 2 and receipt.get("repository") == repository
            and receipt.get("phase") == stage and receipt.get("commit") == revision and receipt.get("tree") == tree
            and receipt.get("policySha256") == policy_sha256 and receipt.get("inputs") == inputs,
            "receipt revision, repository, phase or policy differs")
    issued, expires = (receipt.get(key) for key in ("issuedUtc", "expiresUtc"))
    require(all(isinstance(value, str) and re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ", value)
                for value in (issued, expires)), "receipt validity window is missing")
    require(datetime.fromisoformat(issued) <= now < datetime.fromisoformat(expires), "receipt validity window expired or not started")
    controls = receipt.get("controls")
    expected_controls = CONTROL_EVIDENCE | ({"strict-remote-enforcement", "v12-security-assurance",
                                             "v12.1-independent-final-acceptance"} if stage == "release"
                                            else {"strict-local-enforcement"})
    require(isinstance(controls, dict) and set(controls) == expected_controls and all(map(is_digest, controls.values())),
            "required engineering, strict remote, artifact or final acceptance evidence is incomplete")
    remote = receipt.get("remoteGovernance")
    require(isinstance(remote, dict) and set(remote) == {REMOTE_GATE},
            "V13 remote governance disposition is missing")
    if stage == "freeze":
        require(remote[REMOTE_GATE] == "pending", "V11 freeze cannot claim actual V13 remote governance")
    else:
        require(passed(remote[REMOTE_GATE])
                and remote[REMOTE_GATE]["receiptSha256"] == controls["strict-remote-enforcement"],
                "verified V13 remote governance evidence is required for final release")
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


PRIVATE_REBINDS = {"blocked_run", "mixed_review", "resumable_run", "terminal_run",
                   "uncertain_stage_run", "unresolved_run", "waiting_revision_run"}


def verify_qualification(repo, receipt, revision):
    # The signed packet binds both offline evidence and the exact hosted run.
    proof = receipt.get("qualification")
    require(isinstance(proof, dict) and set(proof) == {"runId", "attempt", "privateRebinds", "packageInstallUpgrade"},
            "release qualification evidence is incomplete")
    private = proof["privateRebinds"]
    require(isinstance(private, dict) and set(private) == PRIVATE_REBINDS and all(map(passed, private.values()))
            and passed(proof["packageInstallUpgrade"]), "private or package qualification is incomplete")
    run_id, attempt = proof["runId"], proof["attempt"]
    require(all(type(value) is int and value > 0 for value in (run_id, attempt)), "invalid qualification run")
    root = f"repos/{REPOSITORY}/actions/runs/{run_id}"

    def read(suffix):
        return json.loads(subprocess.check_output(
            [str(trusted_github_cli()), "api", "--hostname", "github.com", root + suffix],
            cwd=repo, timeout=20), object_pairs_hook=unique_fields)

    run = read("")
    require(run.get("id") == run_id and run.get("run_attempt") == attempt and
            run.get("path") == ".github/workflows/offline-regression.yml" and
            run.get("head_sha") == revision and run.get("head_branch") == "main" and
            run.get("event") == "workflow_dispatch" and run.get("status") == "completed" and
            run.get("conclusion") == "success", "hosted qualification failed or is stale")
    payload = read("/jobs?filter=latest&per_page=100")
    jobs = payload.get("jobs")
    expected = {"Verify change scope", "Orchestrix Core dependencies", "Level 1 governance",
                "Orchestrix offline regression", "Orchestrix independent tests"}
    for prefix, count in (("Level 2 independent offline", 4), ("Level 3 integration", 16),
                          ("Level 3 qualified journeys", 8)):
        expected.update(f"{prefix} ({i})" for i in range(count))
    expected.update(f"Orchestrix portable host ({host})" for host in
                    ("macos-15", "macos-15-intel", "ubuntu-24.04", "ubuntu-24.04-arm", "windows-2025", "windows-11-arm"))
    require(isinstance(jobs, list) and len(jobs) == payload.get("total_count") == len(expected)
            and all(isinstance(job, dict) and job.get("head_sha") == revision and job.get("run_id") == run_id
                    and job.get("run_attempt") == attempt and job.get("status") == "completed"
                    and job.get("conclusion") == "success" for job in jobs)
            and {job.get("name") for job in jobs} == expected, "missing or unsuccessful qualification jobs")


def check(repo, stage, evidence, trust, policy, candidate, strict_receipt):
    require(policy == digest(authorized_trust(repo, stage, candidate[0])),
            "approved trust policy digest differs from separately adopted strict main policy")
    receipt, repository = signed_evidence(evidence, trust, policy)
    validate(repo, stage, receipt, repository, policy, candidate, datetime.now(timezone.utc))
    control = "strict-remote-enforcement" if stage == "release" else "strict-local-enforcement"
    require(receipt["controls"][control] == digest(strict_receipt),
            "strict verification record is not bound to the authenticated packet")
    if stage == "release":
        verify_qualification(repo, receipt, candidate[0])
        from release_completeness import verify
        total = verify(repo, evidence, receipt)
        require(total > 0, "release requires executed test cases")
    return {"candidate": candidate[0], "tree": candidate[1], "profile": "strict",
            **({"verifiedTestCases": total} if stage == "release" else {}),
            "status": "assurance-freeze-eligible" if stage == "freeze" else "eligible-for-v13-operator-review",
            "remoteEnforcement": "verified" if stage == "release" else "pending-v13",
            "releaseAuthorized": False}
