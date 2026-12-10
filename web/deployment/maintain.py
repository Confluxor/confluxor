"""Resume an approved content-only update to the existing Confluxor website."""
import argparse
import base64
from datetime import datetime, timezone
import fcntl
from hashlib import sha1
import json
import os
from pathlib import Path
import subprocess
import time
from tempfile import NamedTemporaryFile
from urllib.parse import quote

from artifact import DIGEST, DOMAIN, HASHED_ASSET, REVISION, inspect, json_bytes, require, sha
from focused import PRIOR_ARTIFACT, PRIOR_REVISION, validate as validate_focused
from publish import AWS
from readiness import readiness

WEB = Path(__file__).resolve().parents[1]
REPOSITORY = "mmeshref/orchestrix"
API = "repos/" + REPOSITORY
WORKFLOWS = ("website-qualify.yml", "website-publish.yml")
DELIVERY_SHA = "a264c4954e037d6842030a5693e3b1c6ef741489"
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


def load_candidate(report):
    revision = run("git", "rev-parse", "HEAD").decode().strip()
    tree = run("git", "rev-parse", "HEAD^{tree}").decode().strip()
    require(not run("git", "status", "--porcelain") and REVISION.fullmatch(revision), "Use a clean, qualified candidate")
    archive = report / "final-envelope/site.zip"
    artifact = sha(archive.read_bytes())
    inspect(archive.read_bytes(), artifact, revision)
    focused = report / "focused.json"
    if run("git", "rev-parse", "HEAD:web/src/pages/roadmap.astro").decode().strip() == "4079d0118938e6fd6e1f1719c80d697e3d37fed2":
        require(focused.is_file(), "The corrected roadmap requires a completed focused receipt")
    if focused.exists():
        receipt = focused.read_bytes()
        validate_focused(json.loads(receipt), revision, tree, artifact)
        return revision, artifact, archive, receipt
    proposal_path = WEB / "tests/visual/refined-hybrid-v1-portal/proposal.json"
    proposal = sha(proposal_path.read_bytes())
    require(proposal_path.with_name("owner-approved.sha256").read_text().strip() == proposal,
            "Exact visual approval is required")
    website = json.loads((report / "verify.json").read_bytes())
    browser = website["browserTests"]
    require(website["os"] == "darwin-arm64" and len(website["stages"]) == 14 and
            all(step["status"] == "passed" for step in website["stages"]) and
            {key: browser[key] for key in ("passed", "failed", "skipped", "blocked")} ==
            {"passed": 135, "failed": 0, "skipped": 0, "blocked": 0}, "Native acceptance is incomplete")
    infrastructure = (report / "infra-final.log").read_bytes()
    require(all(check in infrastructure for check in (
        b"Generated IAM Terraform mock passed: owner-plan",
        b"Generated IAM Terraform mock passed: owner-apply",
        b"Trivy reported 9 findings.")), "Website infrastructure receipt is incomplete")
    receipt = json_bytes({"revision": revision, "tree": tree, "artifact": artifact, "proposal": proposal,
                          "website": website, "infrastructure_sha256": sha(infrastructure)})
    return revision, artifact, archive, receipt


def review(ref, revision, artifact, archive, receipt, *, resume=False):
    meta = gh(API)
    owner = gh("user")
    require(meta["private"] and meta["full_name"] == REPOSITORY and owner["id"] == meta["owner"]["id"],
            "Use the owner session for the private website repository")
    require(ref == "main" == meta["default_branch"] and
            gh(f"{API}/git/ref/heads/{quote(ref, safe='/')}")["object"]["sha"] == revision,
            "Private main must point to the exact reviewed revision")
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
    expected_subject = (f"repo:{owner['login']}@{owner['id']}/{meta['name']}@{meta['id']}"
                        f":actor_id:{owner['id']}:event_name:workflow_dispatch:workflow_ref:"
                        f"{REPOSITORY}/.github/workflows/website-publish.yml@refs/heads/{ref}:workflow_sha:" + "?" * 40)
    expected_trust = {"Version": "2012-10-17", "Statement": [{
        "Effect": "Allow", "Principal": {"Federated": f"arn:aws:iam::{account}:oidc-provider/{ISSUER}"},
        "Action": "sts:AssumeRoleWithWebIdentity",
        "Condition": {"StringEquals": {ISSUER + ":aud": "sts.amazonaws.com",
                                        ISSUER + ":job_workflow_ref":
                                        f"{REPOSITORY}/.github/workflows/website-delivery.yml@{DELIVERY_SHA}"},
                          "StringLike": {ISSUER + ":sub": expected_subject}}}]}
    if json.loads(receipt).get("profile"):
        require(prior["current"] == PRIOR_ARTIFACT or (resume and prior["current"] == artifact),
                "Focused qualification applies only to the recorded prior deployment")
        _, previous = inspect(api.load_artifact(PRIOR_ARTIFACT), PRIOR_ARTIFACT, PRIOR_REVISION)
        _, candidate = inspect(archive.read_bytes(), artifact, revision)
        changed = {key for key in previous.keys() & candidate.keys() if previous[key] != candidate[key]}
        expected_pages = {"index.html", "features/index.html", "roadmap/index.html", "docs/index.html"}
        require(changed == expected_pages and previous.keys() <= candidate.keys(),
                "Unexpected change to the deployed site files")
        additions = [HASHED_ASSET.fullmatch(key) for key in candidate.keys() - previous.keys()]
        require(all(additions) and {match[2] for match in additions} ==
                {"diagrams/policy-routing.svg", "diagrams/roadmap-v1.png", "diagrams/roadmap-v2.png",
                 "diagrams/roadmap-v3.png"}, "Unexpected additions to the deployed site")
        condition = expected_trust["Statement"][0]["Condition"]
        condition["StringEquals"][ISSUER + ":sub"] = expected_subject[:-40] + revision
        del condition["StringLike"]
    return {"domain": DOMAIN, "repository": REPOSITORY, "ref": ref, "revision": revision,
            "artifact": artifact, "native_receipt": sha(receipt), "previous": prior["current"],
            "settings": settings, "owner": owner["id"], "account": account,
            "trust_before": role["AssumeRolePolicyDocument"], "trust_after": expected_trust}


def save_blob(payload):
    # Git object IDs identify the content-addressed upload. SHA-256 still
    # authenticates the approved release and native receipt bytes.
    expected = sha1(f"blob {len(payload)}\0".encode() + payload, usedforsecurity=False).hexdigest()
    remote = gh(f"{API}/git/blobs", {"content": base64.b64encode(payload).decode(), "encoding": "base64"})
    require(remote["sha"] == expected, "Private Git blob differs from reviewed bytes")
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
                   and row["created_at"] >= entry["started"] and row["actor"]["id"] == approved["owner"]]
        require(len(matches) == 1, "Dispatch outcome uncertain. Inspect GitHub before retrying.")
        entry["id"] = matches[0]
        atomic(path, journal)
    for _ in range(160):
        row = gh(f"{API}/actions/runs/{entry['id']}")
        require(row["head_sha"] == approved["revision"] and row["head_branch"] == approved["ref"] and
                row["path"] == f".github/workflows/{name}" and
                row["event"] == "workflow_dispatch" and row["run_attempt"] == 1 and
                row["actor"]["id"] == approved["owner"] == row["triggering_actor"]["id"],
                "The GitHub run does not match the approved owner, workflow and exact ref")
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
    current = review(args.ref, revision, artifact, archive, receipt, resume=True)
    require(current["trust_before"] == approved["trust_after"] and
            all(current[k] == approved[k] for k in ("settings", "owner", "account", "ref", "trust_after")) and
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
                journal["blobs"] = {"artifact_blob": save_blob(archive.read_bytes()), "receipt_blob": save_blob(receipt)}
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
    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=["review", "publish"])
    parser.add_argument("--ref", choices=["main"], default="main", help="Private main at the qualified revision")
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
            body = review(args.ref, revision, artifact, archive, receipt)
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
