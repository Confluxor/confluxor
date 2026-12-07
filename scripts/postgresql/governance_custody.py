"""Verify independent custody of an already sealed governance archive."""
import argparse
from dataclasses import dataclass
from datetime import datetime, timezone
import hashlib
import hmac
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
from typing import Protocol

# Read the existing recovery adapter through the same directory under python -I.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from backup_archive import private_input, private_parent


@dataclass(frozen=True)
class RetainedVersion:
    version: str
    retain_until: datetime
    non_shortenable: bool


class CustodyStore(Protocol):
    """Only the separately administered custodian uses this versioned read boundary."""

    def get_retention(self, key: str, version: str) -> RetainedVersion: ...
    def retrieve(self, key: str, version: str, destination: Path) -> str: ...


def verify_custody(store: CustodyStore, key: str, version: str, approved_sha256: str,
                   minimum_retention: datetime, private_directory: Path) -> RetainedVersion:
    if not version or version == "null" or not re.fullmatch("[0-9a-f]{64}", approved_sha256):
        raise ValueError("A fixed object version and independently approved SHA-256 digest are required.")
    if minimum_retention.utcoffset() is None or minimum_retention <= datetime.now(timezone.utc):
        raise ValueError("A future, timezone-qualified minimum retention date is required.")
    private_parent(private_directory / "check")
    policy = store.get_retention(key, version)
    if (policy.version != version or not policy.non_shortenable or policy.retain_until.utcoffset() is None
            or policy.retain_until < minimum_retention):
        raise ValueError("The exact version is missing sufficient immutable retention.")
    with tempfile.TemporaryDirectory(prefix="custody-", dir=private_directory) as temporary:
        candidate = Path(temporary) / "object"
        candidate.touch(mode=0o600, exist_ok=False)
        actual_version = store.retrieve(key, version, candidate)
        if actual_version != version:
            raise ValueError("Retrieved object version differs from the approved version.")
        with private_input(candidate) as source:
            if not hmac.compare_digest(hashlib.file_digest(source, "sha256").hexdigest(), approved_sha256):
                raise ValueError("The object bytes differ from the independently approved digest.")
    return policy


class S3CustodyStore:
    """Optional read-only adapter. Upload stays under the independent operator's authority."""

    def __init__(self, bucket, owner, region, profile):
        executable = shutil.which("aws")
        if executable is None:
            raise ValueError("AWS CLI is unavailable.")
        if not re.fullmatch(r"[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]", bucket) or ".." in bucket:
            raise ValueError("An approved bucket name is required.")
        if not re.fullmatch(r"[0-9]{12}", owner) or not re.fullmatch(r"[a-z]{2}(?:-[a-z0-9]+)+-[0-9]", region):
            raise ValueError("The independently approved bucket owner and region are required.")
        self.command = [executable, "--region", region, "--profile", profile,
                        "--no-cli-pager", "--output", "json", "s3api"]
        self.bucket = bucket
        self.owner = owner

    def _read(self, operation, key, version, *extra):
        if not re.fullmatch(r"governance/[a-zA-Z0-9._-]{1,160}", key):
            raise ValueError("An approved governance object key is required.")
        result = subprocess.run([*self.command, operation, "--bucket", self.bucket, "--key", key,
                                 "--version-id", version, "--expected-bucket-owner", self.owner, *extra],
                                capture_output=True, text=True, timeout=300,
                                env={**os.environ, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS": "true"})
        if result.returncode:
            raise ValueError("The custody provider rejected the exact-version request.")
        data = json.loads(result.stdout)
        if not isinstance(data, dict):
            raise ValueError("The custody provider returned an invalid response.")
        return data

    def get_retention(self, key, version):
        retention = self._read("get-object-retention", key, version)["Retention"]
        return RetainedVersion(version, datetime.fromisoformat(retention["RetainUntilDate"]),
                               retention["Mode"] == "COMPLIANCE")

    def retrieve(self, key, version, destination):
        return self._read("get-object", key, version, str(destination))["VersionId"]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bucket", required=True)
    parser.add_argument("--owner", required=True)
    parser.add_argument("--region", required=True)
    parser.add_argument("--profile", required=True)
    parser.add_argument("--key", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--approved-sha256", required=True)
    parser.add_argument("--retain-through", required=True)
    parser.add_argument("--private-directory", type=Path, required=True)
    args = parser.parse_args()
    try:
        store = S3CustodyStore(args.bucket, args.owner, args.region, args.profile)
        result = verify_custody(store, args.key, args.version, args.approved_sha256,
                                datetime.fromisoformat(args.retain_through), args.private_directory)
    except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError):
        print("Custody verification failed; no verified version was recorded.", file=sys.stderr)
        return 1
    print(json.dumps(dict(version=1, objectKey=args.key, objectVersion=result.version,
                          sha256=args.approved_sha256, retainUntil=result.retain_until.isoformat())))
    return 0


if __name__ == "__main__":
    sys.exit(main())
