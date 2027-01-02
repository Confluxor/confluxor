"""Transactional publication using immutable artifacts, a versioned journal and owner dispatch."""

import argparse
import json
import os
import re
import subprocess
import tempfile
import time
import uuid
from pathlib import Path

import smoke
from artifact import DIGEST, REVISION, inspect, json_bytes, metadata, mutable, require, sha


REPOSITORY = "Confluxor/confluxor"
REPOSITORY_ID = 1481393647
ORGANISATION_ID = 373548068
OPERATOR = "mmeshref"
OPERATOR_ID = 635129


def inspect_archived(api, digest, revision=None):
    """Only stored journal artifacts may use the former source availability labels."""
    return inspect(api.load_artifact(digest), digest, revision, archived=True)


class AWS:
    def __init__(self, bucket, archive, distribution):
        valid_bucket = r"[a-z0-9][a-z0-9-]{1,61}[a-z0-9]"
        require(re.fullmatch(valid_bucket, bucket) and re.fullmatch(valid_bucket, archive)
                and bucket != archive, "Two dedicated DNS-safe S3 buckets required")
        require(re.fullmatch(r"[A-Z0-9]{8,32}", distribution), "Invalid distribution")
        self.site, self.archive, self.distribution = bucket, archive, distribution

    @staticmethod
    def cli(*args, allowed=()):
        result = subprocess.run(["aws", "--no-cli-pager", "--output", "json", *args], capture_output=True)
        if result.returncode:
            error = result.stderr.decode(errors="replace")
            for code in allowed:
                if "(" + code + ")" in error:
                    return None
            raise RuntimeError(f"AWS {args[0]} {args[1]} failed (exit {result.returncode})")
        return json.loads(result.stdout or b"{}")

    def read(self, bucket, key, optional=False):
        with tempfile.TemporaryDirectory() as work:
            file = Path(work) / "object"
            result = self.cli("s3api", "get-object", "--bucket", bucket, "--key", key, str(file),
                              allowed=("NoSuchKey",) if optional else ())
            return (file.read_bytes(), result["ETag"]) if result else (None, None)

    def put(self, bucket, key, data, *, options=(), allow_exists=False):
        with tempfile.TemporaryDirectory() as work:
            file = Path(work) / "object"
            file.write_bytes(data)
            result = self.cli("s3api", "put-object", "--bucket", bucket, "--key", key, "--body",
                              str(file), "--checksum-algorithm", "SHA256", *options,
                              allowed=("PreconditionFailed",) if allow_exists else ())
        if result is None:
            require(self.read(bucket, key)[0] == data, f"Immutable key collision: {key}")
            return None
        return result["ETag"]

    def distribution_info(self):
        distribution = self.cli("cloudfront", "get-distribution", "--id", self.distribution)["Distribution"]
        require(distribution["Id"] == self.distribution and distribution["Status"] == "Deployed"
                and distribution["DistributionConfig"]["Enabled"], "Expected an enabled, deployed distribution")
        smoke.edge_name(distribution["DomainName"])
        return distribution

    def check_initial_origin(self):
        config = self.distribution_info()["DistributionConfig"]
        origin = f"{self.site}.s3.{os.environ['AWS_REGION']}.amazonaws.com"
        origins = config["Origins"]["Items"]
        require(len(origins) == 1 and origins[0]["DomainName"] == origin and origins[0]["OriginAccessControlId"]
                and config["DefaultCacheBehavior"]["TargetOriginId"] == origins[0]["Id"]
                and set(config["Aliases"]["Items"]) == {smoke.DOMAIN, "www." + smoke.DOMAIN},
                "Initial content bucket or production names differ from the distribution")
        response = self.cli("s3api", "list-objects-v2", "--bucket", self.site, "--no-paginate")
        require(response["KeyCount"] == 0 and not response.get("Contents"),
                "Initial staging requires an empty dedicated content bucket")

    def save_artifact(self, digest, data):
        self.put(self.archive, f"releases/{digest}.zip", data, options=("--if-none-match", "*"), allow_exists=True)

    def load_artifact(self, digest):
        require(DIGEST.fullmatch(digest), "Invalid archived identity")
        return self.read(self.archive, f"releases/{digest}.zip")[0]

    def journal(self):
        data, etag = self.read(self.archive, "control/current.json", optional=True)
        return (json.loads(data) if data is not None else {"current": None, "previous": None}, etag)

    def save_journal(self, state, etag):
        condition = ("--if-match", etag) if etag else ("--if-none-match", "*")
        return self.put(self.archive, "control/current.json", json_bytes(state), options=condition)

    def record(self, key, data):
        self.put(self.archive, f"records/{key}.json", json_bytes(data), options=("--if-none-match", "*"),
                 allow_exists=True)

    def load_record(self, key):
        require(re.fullmatch(r"[a-f0-9]{32}-activated", key), "Unexpected activation record key")
        data, _ = self.read(self.archive, f"records/{key}.json")
        return json.loads(data)

    def sync(self, files, displaced, *, purge=False):
        # Existing non-HTML URLs are durable immutable names for older cached HTML.
        for path in sorted(files, key=lambda p: (mutable(p), p == "index.html", p)):
            info = metadata(path)
            conditions = () if mutable(path) else ("--if-none-match", "*")
            self.put(self.site, path, files[path], options=("--content-type", info["type"],
                     "--cache-control", info["cache"], *conditions), allow_exists=not mutable(path))
        for path in sorted(displaced.keys() - files.keys()):
            if mutable(path) or purge:
                self.cli("s3api", "delete-object", "--bucket", self.site, "--key", path)
        result = self.cli("cloudfront", "create-invalidation", "--distribution-id", self.distribution,
                          "--paths", "/*")
        self.cli("cloudfront", "wait", "invalidation-completed", "--distribution-id", self.distribution,
                 "--id", result["Invalidation"]["Id"])


def transition(api, action, revision, digest, check, payload=None, *, snapshot=None):
    """Global workflow concurrency serializes writers. CAS fences uncertain/interrupted runs."""
    require(REVISION.fullmatch(revision) and DIGEST.fullmatch(digest), "Exact revision and digest required")
    require(action in {"stage", "publish", "rollback", "recover"}, "Unsupported action")
    state, etag = snapshot if snapshot is not None else api.journal()
    current = state["current"]
    require("staged" not in state, "A staged candidate is frozen for traffic activation")
    if action == "stage":
        require(current is None, "Initial staging requires an empty deployment journal")
    if action == "recover":
        pending = state.get("pending", {})
        require(pending.get("digest") == digest and pending.get("revision") == revision,
                "Recovery must identify the interrupted candidate")
        _, displaced = inspect_archived(api, digest, revision)
        restore(api, state, etag, displaced, check, "interrupted")
        return
    require("pending" not in state, "Interrupted transaction requires exact recover dispatch")
    if action == "rollback":
        require(state["previous"] == digest, "Rollback target must be the previous verified deployment")
        payload = api.load_artifact(digest)
    doc, files = inspect(payload, digest, revision, archived=action == "rollback")
    _, prior_files = inspect_archived(api, current) if current else (None, {})
    if digest == current:
        check(doc)
        return
    api.save_artifact(digest, payload)
    pending = {"digest": digest, "revision": revision, "action": action, "id": uuid.uuid4().hex,
               "run": os.getenv("GITHUB_RUN_ID", "local"), "started": int(time.time())}
    state["pending"] = pending
    etag = api.save_journal(state, etag)
    try:
        api.sync(files, prior_files)
        check(doc)
    except Exception:
        restore(api, state, etag, files, check, "failed")
        raise
    # A failed/lost final CAS response is ambiguous. Do not undo a verified live site.
    api.record(pending["id"] + "-verified", {**pending, "prior": current, "status": "verified"})
    committed = {"current": digest, "previous": current}
    if action == "stage":
        committed["staged"] = {"revision": revision, "digest": digest}
    api.save_journal(committed, etag)


def restore(api, state, etag, displaced, check, reason):
    pending = state["pending"]
    current = state["current"]
    prior_doc, prior_files = inspect_archived(api, current) if current else (None, {})
    api.sync(prior_files, displaced, purge=not current)
    if prior_doc:
        check(prior_doc)
    else:
        check(None)
    api.record(pending["id"] + "-restored", {**pending, "restored": current, "status": "restored", "reason": reason})
    api.save_journal({k: v for k, v in state.items() if k != "pending"}, etag)


def require_staged(state, revision, digest):
    require(state == {"current": digest, "previous": None, "staged": {"revision": revision, "digest": digest}},
            "Journal does not bind this frozen initial stage to the approved revision and digest")


def require_activated(api, state, revision, digest):
    key = state.get("activation_record", "")
    require(re.fullmatch(r"[a-f0-9]{32}-activated", key)
            and state == {"current": digest, "previous": None, "activation_record": key},
            "No recorded initial public activation matches this artifact")
    record = api.load_record(key)
    require(record["action"] == "activate" and record["status"] == "public-verified"
            and record["digest"] == digest and record["revision"] == revision,
            "Archived public activation identity differs")


def dispatch(api, action, revision, digest, public_check, edge_check, payload=None):
    """Single observed journal generation governs every external workflow operation."""
    require(REVISION.fullmatch(revision) and DIGEST.fullmatch(digest), "Invalid release identity")
    state, etag = api.journal()
    if action == "activate" or (action == "stage" and "staged" in state):
        if action == "activate" and "activation_record" in state:
            require_activated(api, state, revision, digest)
            doc, _ = inspect_archived(api, digest, revision)
            public_check(doc)
            return
        require_staged(state, revision, digest)
        doc, _ = inspect_archived(api, digest, revision)
        if action == "stage":
            edge_check(doc)
            return
        # DNS is already active under independent infrastructure authority.
        # Check the public route before allowing any subsequent content writes.
        public_check(doc)
        record = uuid.uuid4().hex + "-activated"
        api.record(record, {"action": action, "status": "public-verified",
                   "revision": revision, "digest": digest, "run": os.getenv("GITHUB_RUN_ID", "local")})
        api.save_journal({"current": digest, "previous": None, "activation_record": record}, etag)
        return
    require("staged" not in state, "The staged artifact is frozen until verified public activation")
    if action == "stage":
        require(not state["current"] and "pending" not in state, "Initial stage requires an unused journal")
        api.check_initial_origin()
    if action == "publish":
        require(state["current"] is not None, "Initial deployment requires stage before traffic activation")
    recovery = state.get("pending", {}).get("action") if action == "recover" else None
    check = edge_check if action == "stage" or recovery == "stage" else public_check
    transition(api, action, revision, digest, check, payload, snapshot=(state, etag))


def authorize_dispatch(env, event, action, revision, digest):
    """Guard the live entry point; AWS separately verifies the signed job identity."""
    require(env.get("GITHUB_ACTIONS") == "true" and env.get("GITHUB_EVENT_NAME") == "workflow_dispatch"
            and env.get("GITHUB_RUN_ATTEMPT") == "1" and env.get("GITHUB_REF") == "refs/heads/main"
            and env.get("GITHUB_REPOSITORY") == REPOSITORY
            and env.get("GITHUB_REPOSITORY_ID") == str(REPOSITORY_ID)
            and env.get("GITHUB_REPOSITORY_OWNER_ID") == str(ORGANISATION_ID)
            and env.get("GITHUB_ACTOR") == env.get("GITHUB_TRIGGERING_ACTOR") == OPERATOR
            and env.get("GITHUB_ACTOR_ID") == str(OPERATOR_ID), "Fresh operator dispatch required")
    inputs = event.get("inputs", {})
    require(inputs.get("operation") == action and inputs.get("revision") == revision and inputs.get("digest") == digest
            and inputs.get("approval") == f"approve {action} confluxor.io {revision} {digest}",
            "Exact owner authority does not match requested publication")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=["stage", "activate", "publish", "rollback", "recover"])
    parser.add_argument("revision")
    parser.add_argument("digest")
    parser.add_argument("--artifact", type=Path)
    args = parser.parse_args()
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_bytes())
    authorize_dispatch(os.environ, event, args.action, args.revision, args.digest)
    region = os.environ["AWS_REGION"]
    api = AWS(os.environ["CONTENT_BUCKET"], os.environ["ARCHIVE_BUCKET"], os.environ["DISTRIBUTION_ID"])
    origin = f"{api.site}.s3.{region}.amazonaws.com"

    def edge_check(doc):
        edge = api.distribution_info()["DomainName"]
        smoke.check_endpoint(doc, origin, edge=edge)

    dispatch(api, args.action, args.revision, args.digest,
             lambda doc: smoke.check_endpoint(doc, origin), edge_check,
             args.artifact.read_bytes() if args.artifact else None)
    print(f"{args.action} verified for {args.revision} ({args.digest})")


if __name__ == "__main__":
    main()
