"""Prove a pre-cutover CloudFront request reached the configured v2 S3 log destination."""
import argparse
from datetime import datetime, timedelta, timezone
from email.parser import BytesHeaderParser
import gzip
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from tempfile import TemporaryDirectory
import time
from urllib.parse import unquote


HOST = "confluxor.io"
FIELDS = {"date", "time", "cs-method", "sc-status", "sc-bytes", "time-taken",
          "x-edge-result-type", "x-edge-request-id"}
MAX_COMPRESSED = 16 * 1024 * 1024
MAX_EXPANDED = 96 * 1024 * 1024


def require(condition, message):
    if not condition:
        raise ValueError(message)


def aws(region, service, command, *args):
    result = subprocess.run(
        ["aws", "--no-cli-pager", "--output", "json", "--region", region, service, command, *args],
        capture_output=True, timeout=90,
    )
    require(result.returncode == 0, f"AWS {service} {command} failed. Check the operator profile and scope.")
    return json.loads(result.stdout)


def require_auditor(account):
    profile = os.environ.get("AWS_PROFILE", "")
    reserved = {"", "default", "orchestrix-operator", "orchestrix-upload", "orchestrix-verify",
                "orchestrix-retention", "orchestrix-app", "confluxor-website-infra"}
    require(profile not in reserved, "Select the independent website audit role profile before checking log delivery.")
    require(not any(k in os.environ for k in ("AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_SESSION_TOKEN",
                "AWS_SECURITY_TOKEN", "AWS_ROLE_ARN", "AWS_WEB_IDENTITY_TOKEN_FILE", "AWS_DEFAULT_PROFILE")),
            "Clear credentials and profile overrides in the independent audit session.")
    identity = aws("eu-west-2", "sts", "get-caller-identity")
    require(identity["Account"] == account and identity["Arn"].startswith(
            f"arn:aws:sts::{account}:assumed-role/confluxor-website-audit-role/"),
            "Website log evidence requires the independent audit role in the approved account.")


def delivery_edge(args):
    distribution = aws("us-east-1", "cloudfront", "get-distribution",
                       "--id", args.distribution_id)["Distribution"]
    distribution_arn = f"arn:aws:cloudfront::{args.account}:distribution/{args.distribution_id}"
    edge = distribution["DomainName"]
    config = distribution["DistributionConfig"]
    require(distribution["ARN"] == distribution_arn and distribution["Status"] == "Deployed"
            and config["Enabled"] and HOST in config["Aliases"]["Items"]
            and re.fullmatch(r"d[a-z0-9]+\.cloudfront\.net", edge), "Wrong distribution, alias or deployment status.")

    delivery = aws("us-east-1", "logs", "get-delivery", "--id", args.delivery_id)["delivery"]
    dest_arn = delivery["deliveryDestinationArn"]
    dest_prefix = f"arn:aws:logs:us-east-1:{args.account}:delivery-destination:"
    require(delivery["id"] == args.delivery_id and dest_arn.startswith(dest_prefix),
            "Unexpected v2 delivery or destination account.")
    source = aws("us-east-1", "logs", "get-delivery-source",
                 "--name", delivery["deliverySourceName"])["deliverySource"]
    dest = aws("us-east-1", "logs", "get-delivery-destination",
               "--name", dest_arn[len(dest_prefix):])["deliveryDestination"]
    require(source["resourceArns"] == [distribution_arn] and source["logType"] == "ACCESS_LOGS"
            and source.get("status") != "INACTIVE", "Delivery source does not log this distribution.")
    require(dest["arn"] == dest_arn and dest["deliveryDestinationType"] == "S3"
            and dest["outputFormat"] == "w3c"
            and dest["deliveryDestinationConfiguration"]["destinationResourceArn"] == f"arn:aws:s3:::{args.bucket}",
            "The W3C destination does not match the approved bucket.")
    fields = delivery["recordFields"]
    require(len(fields) == len(FIELDS) and set(fields) == FIELDS and delivery.get("fieldDelimiter", "\t") == "\t",
            "The delivery differs from the minimized, tab-separated field contract.")
    return edge


def probe(edge):
    # The URL supplies both TLS SNI and Host. Only the TCP destination changes.
    sent = datetime.now(timezone.utc)
    reply = subprocess.run(
        ["curl", "--disable", "--noproxy", "*", "--http1.1", "--proto", "=https", "--max-time", "20",
         "--silent", "--show-error", "--dump-header", "-", "--output", os.devnull,
         "--connect-to", f"{HOST}:443:{edge}:443", f"https://{HOST}/robots.txt"],
        check=True, capture_output=True, timeout=25,
    )
    first, headers = reply.stdout.split(b"\r\n", 1)
    require(re.fullmatch(rb"HTTP/1\.[01] 200(?: .*)?", first), "Edge probe requires HTTP 200 over verified TLS.")
    ids = BytesHeaderParser().parsebytes(headers).get_all("X-Amz-Cf-Id", [])
    require(len(ids) == 1 and re.fullmatch(r"[A-Za-z0-9_+/=-]{12,256}", ids[0]), "Missing or ambiguous edge request ID.")
    return sent, ids[0]


def log_matches(path, request_id, sent):
    with path.open("rb") as raw:
        compressed = raw.read(2) == b"\x1f\x8b"
    opener = gzip.open if compressed else open
    observed = False
    fields = None
    with opener(path, "rb") as stream:
        total = 0
        while line := stream.readline(8193):
            total += len(line)
            require(len(line) <= 8192 and total <= MAX_EXPANDED, "Log verification size limit exceeded.")
            text = line.decode("ascii").strip()
            if text.startswith("#Fields:"):
                fields = text.removeprefix("#Fields:").split()
                require(len(fields) == len(FIELDS) and set(fields) == FIELDS, "Unexpected log fields in delivered object.")
            elif text and not text.startswith("#"):
                parts = text.split("\t")
                require(fields and len(parts) == len(fields), "Malformed W3C access log.")
                row = dict(zip(fields, parts))
                if unquote(row["x-edge-request-id"]) == request_id:
                    stamp = datetime.fromisoformat(row["date"] + "T" + row["time"] + "+00:00")
                    require(row["cs-method"] == "GET" and row["sc-status"] == "200"
                            and abs((stamp - sent).total_seconds()) <= 60, "Matched ID has the wrong time or response.")
                    observed = True
    return observed


def log_prefix(account):
    return f"AWSLogs/{account}/CloudFront/"


def list_recent(args, sent):
    token = None
    # Bound work even if a wrong or unexpectedly busy destination is supplied.
    for _ in range(25):
        cmd = ["--no-paginate", "--bucket", args.bucket, "--expected-bucket-owner", args.account,
               "--prefix", log_prefix(args.account), "--max-keys", "1000"]
        if token:
            cmd += ["--continuation-token", token]
        page = aws(args.region, "s3api", "list-objects-v2", *cmd)
        for obj in page.get("Contents", []):
            modified = datetime.fromisoformat(obj["LastModified"].replace("Z", "+00:00"))
            if modified >= sent - timedelta(seconds=60) and obj["Size"]:
                yield obj["Key"], obj["ETag"]
        if not page.get("IsTruncated"):
            return
        token = page["NextContinuationToken"]
    raise ValueError("Log listing exceeded 25,000 objects. Review the destination before retrying.")


def inspect_object(args, key, etag, sent, request_id, version=None):
    require(key.startswith(log_prefix(args.account)), "Object is outside the expected edge delivery prefix.")
    request = ["--bucket", args.bucket, "--expected-bucket-owner", args.account, "--key", key, "--if-match", etag]
    if version:
        request += ["--version-id", version]
    head = aws(args.region, "s3api", "head-object", *request)
    size = head["ContentLength"]
    version_id = head.get("VersionId")
    require(0 < size <= MAX_COMPRESSED and version_id and version_id != "null"
            and (not version or version_id == version), "Expected a bounded, versioned log object.")
    kms = head.get("SSEKMSKeyId", "")
    require(head.get("ServerSideEncryption") == "aws:kms"
            and re.fullmatch(rf"arn:aws:kms:{re.escape(args.region)}:{args.account}:key/[a-zA-Z0-9-]+", kms)
            and (not args.kms_key_arn or kms == args.kms_key_arn), "Unexpected log encryption key.")
    if not version:
        request += ["--version-id", version_id]
    with TemporaryDirectory() as workspace:
        path = Path(workspace) / "record"
        aws(args.region, "s3api", "get-object", *request, str(path))
        require(path.stat().st_size == size, "Incomplete S3 log download.")
        if log_matches(path, request_id, sent):
            return {"key": key, "version": version_id, "etag": etag, "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}
    return None


def verify(args):
    require(re.fullmatch(r"[0-9]{12}", args.account), "Expected a 12-digit AWS account.")
    require(re.fullmatch(r"[A-Za-z0-9]{1,64}", args.delivery_id)
            and re.fullmatch(r"[A-Z0-9]{1,64}", args.distribution_id), "Invalid delivery or distribution ID.")
    edge = delivery_edge(args)
    binding = {"schema": 1, "distribution": args.distribution_id, "delivery": args.delivery_id,
               "bucket": args.bucket, "account": args.account, "region": args.region, "edge": edge}
    if args.recheck:
        entry = json.loads(args.recheck.read_text())
        require(entry["binding"] == binding, "Evidence belongs to another deployment.")
        require(isinstance(entry["object"], dict) and set(entry["object"]) == {"key", "version", "etag", "sha256"},
                "Evidence lacks the versioned S3 object identity.")
        sent = datetime.fromisoformat(entry["sent"])
        age = datetime.now(timezone.utc) - sent
        require(timedelta(0) <= age <= timedelta(days=1), "Probe evidence must be less than 24 hours old.")
        obj = entry["object"]
        fresh = inspect_object(args, obj["key"], obj["etag"], sent, entry["request"], obj["version"])
        require(fresh is not None and fresh == obj, "Evidence differs from the immutable, live S3 log version.")
        return
    require(not args.receipt.exists(), "Supply a fresh private receipt path.")
    sent, request_id = probe(edge)
    deadline = time.monotonic() + args.wait_minutes * 60
    visited = set()
    while True:
        for key, etag in list_recent(args, sent):
            if (key, etag) in visited:
                continue
            require(len(visited) < 2000, "Reached the maximum number of checked log objects.")
            visited.add((key, etag))
            obj = inspect_object(args, key, etag, sent, request_id)
            if obj:
                receipt = {"binding": binding, "request": request_id, "sent": sent.isoformat(), "object": obj}
                with args.receipt.open("x", encoding="utf-8") as out:
                    json.dump(receipt, out, indent=2)
                    out.write("\n")
                return
        remaining = deadline - time.monotonic()
        require(remaining > 0, "The v2 destination has not delivered the probe. Keep website traffic unchanged.")
        time.sleep(min(60, remaining))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("distribution-id", "delivery-id", "bucket", "account"):
        parser.add_argument("--" + name, required=True)
    parser.add_argument("--region", default="eu-west-2")
    parser.add_argument("--kms-key-arn")
    parser.add_argument("--wait-minutes", type=int, choices=range(1, 1441), metavar="1..1440", default=90)
    output = parser.add_mutually_exclusive_group(required=True)
    output.add_argument("--receipt", type=Path)
    output.add_argument("--recheck", type=Path)
    os.umask(0o077)
    try:
        args = parser.parse_args()
        require_auditor(args.account)
        verify(args)
        print("CloudFront v2 delivery verified against a correlated TLS request and the versioned S3 record.")
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as err:
        sys.exit(str(err))
