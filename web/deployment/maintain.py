"""Resume an approved content-only update to the existing Confluxor website."""
import argparse
import base64
from datetime import datetime, timezone
from hashlib import sha1
import json
import os
from pathlib import Path
import subprocess
import time
from tempfile import NamedTemporaryFile
from urllib.parse import quote

from artifact import DIGEST, DOMAIN, REVISION, inspect, json_bytes, require, sha
from publish import AWS, OPERATOR, OPERATOR_ID, ORGANISATION_ID, REPOSITORY, REPOSITORY_ID
from readiness import readiness

WEB = Path(__file__).resolve().parents[1]
API = "repos/" + REPOSITORY
WORKFLOWS = ("website-qualify.yml", "website-publish.yml")
DELIVERY_SHA = "4b687b0692c4d887b2647fcb555cd3a4f88474e4"
SUBJECT_KEYS = ["repo", "actor_id", "event_name", "workflow_ref", "workflow_sha"]
VARIABLES = ("CONTENT_BUCKET", "ARCHIVE_BUCKET", "DISTRIBUTION_ID", "DEPLOY_ROLE_ARN", "AWS_REGION")
ISSUER = "token.actions.githubusercontent.com"


def run(*command, data=None):
    result = subprocess.run(command, cwd=WEB.parent, input=data, stdout=subprocess.PIPE, check=True)
    return result.stdout


def gh(endpoint, body=None):
    words = ["gh", "api", "-H", "X-GitHub-Api-Version: 2026-03-10", endpoint]
    if body is not None:
        words += ["--method", "POST", "--input", "-"]
    return json.loads(run(*words, data=json_bytes(body) if body is not None else None) or b"{}")


def atomic(path, body):
    with NamedTemporaryFile(dir=path.parent, delete=False) as file:
        file.write(json_bytes(body))
        file.flush()
        os.fsync(file.fileno())
    Path(file.name).replace(path)


def public_summary(website):
    # Git blobs in this repository are public. Neither logs nor arbitrary local
    # browser diagnostic fields may be copied to the published native receipt.
    stages = ("typecheck", "lint", "format:check", "lock", "unit", "deployment-contracts",
              "visual-receipts", "audit", "registry-signatures", "build", "output:check",
              "test:publication", "browser-preflight", "playwright")
    expected = {"passed": 135, "failed": 0, "skipped": 0, "blocked": 0}
    browser = website["browserTests"]
    require(website["os"] == "darwin-arm64" and tuple(step["name"] for step in website["stages"]) == stages
            and all(step["status"] == "passed" and step["exit"] == 0 for step in website["stages"])
            and all(type(browser[key]) is int and browser[key] == value for key, value in expected.items()),
            "Native acceptance is incomplete")
    return {"os": website["os"], "browserTests": {key: browser[key] for key in expected},
            "stages": [{"name": step["name"], "status": step["status"]} for step in website["stages"]]}


def load_candidate(report):
    revision = run("git", "rev-parse", "HEAD").decode().strip()
    tree = run("git", "rev-parse", "HEAD^{tree}").decode().strip()
    require(not run("git", "status", "--porcelain") and REVISION.fullmatch(revision)
            and REVISION.fullmatch(tree), "Use a clean, qualified candidate")
    archive = report / "final-envelope/site.zip"
    artifact = sha(archive.read_bytes())
    inspect(archive.read_bytes(), artifact, revision)
    proposal_path = WEB / "tests/visual/refined-hybrid-v1-portal/proposal.json"
    proposal = sha(proposal_path.read_bytes())
    require(proposal_path.with_name("owner-approved.sha256").read_text().strip() == proposal,
            "Exact visual approval is required")
    raw_report = (report / "verify.json").read_bytes()
    website = public_summary(json.loads(raw_report))
    infrastructure = (report / "infra-final.log").read_bytes()
    require(all(check in infrastructure for check in (
        b"Generated IAM Terraform mock passed: owner-plan",
        b"Generated IAM Terraform mock passed: owner-apply",
        b"Trivy reported 9 findings.")), "Website infrastructure receipt is incomplete")
    receipt = json_bytes({"revision": revision, "tree": tree, "artifact": artifact, "proposal": proposal,
                          "website": website, "website_sha256": sha(raw_report), "infrastructure_sha256": sha(infrastructure)})
    return revision, artifact, archive, receipt


def check_identity(meta, actor):
    require(meta["private"] is False and meta["full_name"] == REPOSITORY and meta["id"] == REPOSITORY_ID
            and meta["owner"]["type"] == "Organization" and meta["owner"]["id"] == ORGANISATION_ID
            and meta["owner"]["login"] == REPOSITORY.split("/")[0] and meta["permissions"]["admin"] is True
            and actor["id"] == OPERATOR_ID and actor["login"] == OPERATOR,
            "Use the approved operator account for the public Confluxor repository")


def review(ref, revision, artifact, receipt, *, resume=False):
    meta = gh(API)
    check_identity(meta, gh("user"))
    require(ref == "main" == meta["default_branch"] and
            gh(f"{API}/git/ref/heads/{quote(ref, safe='/')}")["object"]["sha"] == revision,
            "Public main must point to the exact reviewed revision")
    subject = gh(f"{API}/actions/oidc/customization/sub")
    require(subject.get("use_default") is False and subject.get("use_immutable_subject") is True
            and subject.get("include_claim_keys") == SUBJECT_KEYS, "Repository OIDC claims differ")
    require(gh(f"{API}/actions/permissions")["enabled"], "Website Actions must be enabled")
    # Website maintenance does not set repository-wide workflow state.
    for workflow in WORKFLOWS:
        require(gh(f"{API}/actions/workflows/{workflow}")["state"] == "active",
                f"{workflow} must be registered on the default branch")
    settings = {name: gh(f"{API}/actions/variables/WEBSITE_{name}")["value"] for name in VARIABLES}
    api = AWS(settings["CONTENT_BUCKET"], settings["ARCHIVE_BUCKET"], settings["DISTRIBUTION_ID"])
    account = api.cli("sts", "get-caller-identity")["Account"]
    role = api.cli("iam", "get-role", "--role-name", settings["DEPLOY_ROLE_ARN"].rsplit("/", 1)[-1])["Role"]
    require(role["Arn"] == settings["DEPLOY_ROLE_ARN"] ==
            f"arn:aws:iam::{account}:role/confluxor-website-deployment-role", "Unexpected website role")
    prior, _ = api.journal()
    pending = prior.get("pending")
    require(DIGEST.fullmatch(prior.get("current") or "") and "staged" not in prior and
            (pending is None or (resume and (pending["action"], pending["revision"], pending["digest"]) ==
                                 ("publish", revision, artifact))),
            "Resolve any unrelated pending operation before a website update")
    org, repo = REPOSITORY.split("/")
    expected_subject = (f"repo:{org}@{ORGANISATION_ID}/{repo}@{REPOSITORY_ID}"
                        f":actor_id:{OPERATOR_ID}:event_name:workflow_dispatch:workflow_ref:"
                        f"{REPOSITORY}/.github/workflows/website-publish.yml@refs/heads/{ref}:workflow_sha:" + "?" * 40)
    expected_trust = {"Version": "2012-10-17", "Statement": [{
        "Effect": "Allow", "Principal": {"Federated": f"arn:aws:iam::{account}:oidc-provider/{ISSUER}"},
        "Action": "sts:AssumeRoleWithWebIdentity",
        "Condition": {"StringEquals": {ISSUER + ":aud": "sts.amazonaws.com",
                                        ISSUER + ":job_workflow_ref":
                                        f"{REPOSITORY}/.github/workflows/website-delivery.yml@{DELIVERY_SHA}"},
                          "StringLike": {ISSUER + ":sub": expected_subject}}}]}
    return {"domain": DOMAIN, "repository": REPOSITORY, "ref": ref, "revision": revision,
            "artifact": artifact, "native_receipt": sha(receipt), "previous": prior["current"],
            "settings": settings, "actor": OPERATOR_ID, "account": account,
            "trust_before": role["AssumeRolePolicyDocument"], "trust_after": expected_trust}


def save_blob(payload):
    # Git object IDs identify the content-addressed upload. SHA-256 still
    # authenticates the approved release and native receipt bytes.
    expected = sha1(f"blob {len(payload)}\0".encode() + payload, usedforsecurity=False).hexdigest()
    remote = gh(f"{API}/git/blobs", {"content": base64.b64encode(payload).decode(), "encoding": "base64"})
    require(remote["sha"] == expected, "Public Git blob differs from reviewed bytes")
    return expected


def ensure_run(journal, path, phase, name, title, inputs, approved):
    entry = journal.get(phase)
    if entry is None:
        entry = {"started": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), "id": None}
        journal[phase] = entry
        atomic(path, journal)
        reply = gh(f"{API}/actions/workflows/{name}/dispatches", {"ref": approved["ref"], "inputs": inputs})
        entry["id"] = reply["workflow_run_id"]
        atomic(path, journal)
    if entry["id"] is None:
        # An interrupted HTTP request may already have dispatched the run.
        history = gh(f"{API}/actions/workflows/{name}/runs?head_sha={approved['revision']}&event=workflow_dispatch")
        matches = [row["id"] for row in history["workflow_runs"] if row["display_title"] == title
                   and row["created_at"] >= entry["started"] and row["actor"]["id"] == approved["actor"]]
        require(len(matches) == 1, "Dispatch outcome uncertain. Inspect GitHub before retrying.")
        entry["id"] = matches[0]
        atomic(path, journal)
    for _ in range(160):
        row = gh(f"{API}/actions/runs/{entry['id']}")
        require(row["head_sha"] == approved["revision"] and row["head_branch"] == approved["ref"] and
                row["path"] == f".github/workflows/{name}" and
                row["event"] == "workflow_dispatch" and row["run_attempt"] == 1 and
                row["actor"]["id"] == approved["actor"] == row["triggering_actor"]["id"],
                "The GitHub run does not match the approved operator, workflow and exact ref")
        if row["status"] == "completed":
            require(row["conclusion"] == "success", f"GitHub run {entry['id']} failed. Review journal and rollback status.")
            return entry["id"]
        time.sleep(15)
    raise ValueError("GitHub run is still pending. Resume using the same approved review.")


def publish(args, revision, artifact, archive, receipt):
    approved = json.loads(args.review.read_bytes())
    require(DIGEST.fullmatch(args.approve) and sha(args.review.read_bytes()) == args.approve and
            (approved["revision"], approved["artifact"], approved["native_receipt"]) == (revision, artifact, sha(receipt)),
            "Exact publication review and candidate approval are required")
    current = review(args.ref, revision, artifact, receipt, resume=True)
    require(current["trust_before"] == approved["trust_after"] and
            all(current[k] == approved[k] for k in ("settings", "actor", "account", "ref", "trust_after")) and
            current["previous"] in (approved["previous"], artifact),
            "Website identity, trust or live release changed. Review again.")
    filename = args.review.with_suffix(".run.json")
    journal = json.loads(filename.read_bytes()) if filename.exists() else {"approval": args.approve}
    require(journal["approval"] == args.approve, "Resume with the same reviewed plan")
    var = "WEBSITE_PUBLICATION_ENABLED"
    try:
        if current["previous"] != artifact:
            inputs = {"revision": revision, "artifact_sha": artifact, "receipt_sha": sha(receipt)}
            if "blobs" not in journal:
                payload = archive.read_bytes()
                require(sha(payload) == artifact, "Reviewed website bytes changed before upload")
                journal["blobs"] = {"artifact_blob": save_blob(payload), "receipt_blob": save_blob(receipt)}
                atomic(filename, journal)
            qualified = ensure_run(journal, filename, "qualification", WORKFLOWS[0],
                                   f"Seal website {revision}", inputs | journal["blobs"], approved)
            run("gh", "variable", "set", var, "--repo", REPOSITORY, "--body", "true")
            ensure_run(journal, filename, "publication", WORKFLOWS[1], f"Website publish {revision}", {
                "operation": "publish", "revision": revision, "digest": artifact, "qualification_run": str(qualified),
                "approval": f"approve publish {DOMAIN} {revision} {artifact}"}, approved)
        settings = approved["settings"]
        api = AWS(settings["CONTENT_BUCKET"], settings["ARCHIVE_BUCKET"], settings["DISTRIBUTION_ID"])
        journal["verified"] = readiness(api, "live", revision, artifact, settings["AWS_REGION"], approved["account"])
        atomic(filename, journal)
    finally:
        # A dispatched run remains fenced by the exact OIDC trust and owner actor.
        # Disable dispatch again even when polling, smoke or delivery failed.
        run("gh", "variable", "set", var, "--repo", REPOSITORY, "--body", "false")
    print(f"Verified https://{DOMAIN} at {revision} with ZIP SHA-256 {artifact}")


def main():
    import fcntl

    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=["review", "publish"])
    parser.add_argument("--ref", choices=["main"], default="main", help="Public main at the qualified revision")
    parser.add_argument("--review", required=True, type=Path, help="Private review JSON outside the checkout")
    parser.add_argument("--approve", help="Owner-approved SHA-256 of the exact review JSON")
    parser.add_argument("--report", type=Path, default=WEB / ".reports/prelaunch")
    args = parser.parse_args()
    args.review = args.review.absolute()
    require(not args.review.resolve().is_relative_to(WEB.parent), "Store the review outside the repository")
    require(args.review.parent.is_dir() and args.review.parent.stat().st_mode & 0o077 == 0,
            "Use a private review directory (0700)")
    revision, artifact, archive, receipt = load_candidate(args.report)
    with args.review.with_suffix(".lock").open("a") as lock:
        fcntl.flock(lock.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        if args.operation == "review":
            require(not args.review.exists(), "Choose a fresh review file")
            body = review(args.ref, revision, artifact, receipt)
            atomic(args.review, body)
            atomic(args.review.with_suffix(".trust-before.json"), body["trust_before"])
            atomic(args.review.with_suffix(".trust.json"), body["trust_after"])
            print(f"Review {args.review}\nSHA-256 {sha(args.review.read_bytes())}")
        else:
            require(args.approve, "Owner approval digest is required")
            publish(args, revision, artifact, archive, receipt)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.SubprocessError) as error:
        raise SystemExit(str(error))
