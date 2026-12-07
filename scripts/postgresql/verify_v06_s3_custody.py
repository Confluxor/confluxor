#!/usr/bin/env python3
"""Owner-run, revision-pinned synthetic S3 Object Lock custody qualification."""
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import traceback
from datetime import datetime, timedelta, timezone


REVISION = "c16835d1cb647f79ea75db1a2f86aad6dfcd6f8f"
BUCKET = "orchestrix-v06-custody-test"
REGION = "us-east-1"
KEY = "governance/v06-custody-verification.cms"
PROFILES = {
    "operator": "orchestrix-operator",
    "upload": "orchestrix-upload",
    "verify": "orchestrix-verify",
    "retention": "orchestrix-retention",
    "app": "orchestrix-app",
}


STAGE = "startup"


def stage(value):
    global STAGE
    STAGE = value


class Stop(Exception):
    pass


def run(argv, *, expected=0, timeout=180, stdin=None):
    try:
        p = subprocess.run(argv, input=stdin, stdout=subprocess.PIPE,
                           stderr=subprocess.PIPE, text=True, timeout=timeout,
                           env={**os.environ, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS": "true",
                                "AWS_PAGER": "", "AWS_MAX_ATTEMPTS": "1"})
    except subprocess.TimeoutExpired as exc:
        raise Stop(f"command timed out; no automatic retry: {Path(argv[0]).name}") from exc
    if p.returncode != expected:
        # Never print or persist provider diagnostics or command arguments.
        raise Stop(f"command returned {p.returncode} ({error_code(p)}); output withheld")
    return p.stdout


def error_code(result):
    match = re.search(r"An error occurred \(([A-Za-z0-9]+)\)", result.stderr)
    known = {"AccessDenied", "PreconditionFailed", "InvalidRequest", "ExpiredToken",
             "NoSuchVersion", "InvalidAccessKeyId"}
    return match[1] if match and match[1] in known else "unknown"


def negative(profile, args, codes, *, lock=False):
    result = subprocess.run([AWS, "--profile", PROFILES[profile], "--region", REGION,
                             "--no-cli-pager", "--output", "json", "s3api", *args],
                            capture_output=True, text=True, timeout=180,
                            env={**os.environ, "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS": "true",
                                 "AWS_MAX_ATTEMPTS": "1", "AWS_PAGER": ""})
    code = error_code(result)
    if result.returncode != 254 or code not in codes:
        raise Stop(f"unexpected negative-test result: exit {result.returncode}, {code}")
    if lock:
        message = result.stderr.lower()
        specific = re.search(r"worm.protected|retention (period|date).*"
                             r"(cannot|can not|can't|may not).*shorten|"
                             r"cannot shorten.*retention|"
                             r"cannot (delete|overwrite).*object lock", message)
        if not specific or re.search(r"explicit deny|no .*policy allows|not authorized to perform", message):
            return False
    return True


def aws(profile, *args, expected=0, timeout=180):
    return run([AWS, "--profile", PROFILES[profile], "--region", REGION,
                "--no-cli-pager", "--output", "json", *args], expected=expected, timeout=timeout)


def json_call(profile, *args, expected=0):
    try:
        return json.loads(aws(profile, *args, expected=expected))
    except json.JSONDecodeError as exc:
        raise Stop("AWS CLI returned invalid JSON; output withheld") from exc


def sha256(path):
    h = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def main():
    global AWS
    stage("candidate and CLI checks")
    repo = Path(__file__).resolve().parents[2]
    AWS = shutil.which("aws")
    if not AWS:
        raise Stop("AWS CLI is unavailable")
    if any(os.environ.get(k) for k in ("AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY",
                                        "AWS_SESSION_TOKEN", "AWS_PROFILE", "AWS_DEFAULT_PROFILE")) or any(
            k.startswith("AWS_ENDPOINT_URL") and os.environ.get(k) for k in os.environ):
        raise Stop("clear AWS credential/profile environment overrides; this script uses named profiles only")
    if run(["git", "-C", str(repo), "rev-parse", "HEAD"]).strip() != REVISION:
        raise Stop(f"checkout must be exactly {REVISION}")
    for relative in ("scripts/postgresql/backup_archive.py", "scripts/postgresql/governance_custody.py"):
        tracked = run(["git", "-C", str(repo), "show", f"{REVISION}:{relative}"])
        if (repo / relative).read_text() != tracked:
            raise Stop(f"candidate source is modified: {relative}")

    stage("private evidence directory")
    store = Path.home() / "Library" / "Application Support" / "Orchestrix" / "V06Custody"
    store = store.resolve()
    if any(part in ("Mobile Documents", "CloudStorage") for part in store.parts):
        raise Stop("evidence directory resolves under a synchronized iCloud location")
    store.mkdir(parents=True, exist_ok=True, mode=0o700)
    if store.stat().st_uid != os.getuid() or store.stat().st_mode & 0o077:
        raise Stop("evidence directory is not private to the current owner")
    work = Path(tempfile.mkdtemp(prefix="run-", dir=store))
    work.chmod(0o700)
    evidence = {
        "schema": 1, "candidate": REVISION, "bucket": BUCKET, "region": REGION,
        "objectKey": KEY, "profiles": {k: v for k, v in PROFILES.items()},
        "organizationallyIndependentCustody": False,
        "privateEvidenceDirectory": "owner-only local nonsynchronized storage", "awsOperations": [],
    }
    evidence_path = work / "evidence.json"

    def persist():
        staged = work / "evidence.pending"
        with staged.open("w") as stream:
            json.dump(evidence, stream, indent=2, sort_keys=True)
            stream.write("\n")
            stream.flush()
            os.fsync(stream.fileno())
        staged.replace(evidence_path)
        fd = os.open(work, os.O_RDONLY)
        try:
            os.fsync(fd)
        finally:
            os.close(fd)

    persist()

    def record(name, result):
        evidence["awsOperations"].append({"check": name, "result": result})
        persist()

    stage("named profile identity checks")
    ids, roles = {}, {}
    for purpose, profile in PROFILES.items():
        stage(f"STS identity for {profile}")
        identity = json_call(purpose, "sts", "get-caller-identity")
        arn, account = identity["Arn"], identity["Account"]
        if not re.fullmatch(r"[0-9]{12}", account):
            raise Stop("invalid STS account")
        session = re.fullmatch(rf"arn:aws:sts::{account}:assumed-role/([\w+=,.@-]+)/[\w+=,.@-]+", arn)
        user = re.fullmatch(rf"arn:aws:iam::{account}:user/[\w+=,.@/-]+", arn)
        if purpose == "operator":
            if not (session or user):
                raise Stop("operator must be a non-root IAM user or assumed role")
        else:
            stage(f"configured role check for {profile}")
            role = run([AWS, "--profile", profile, "configure", "get", "role_arn"]).strip()
            if not session or not re.fullmatch(rf"arn:aws:iam::{account}:role/[\w+=,.@/-]+", role):
                raise Stop("expected the configured non-root role session")
            if role.rsplit("/", 1)[1] != session[1]:
                raise Stop("effective role does not match configured role ARN")
            if purpose == "verify" and session[1] != "orchestrix-custody-verifier":
                raise Stop("unexpected verifier role")
            roles[purpose] = role
        ids[purpose] = (account, arn)
    if len({account for account, _ in ids.values()}) != 1 or len(set(roles.values())) != 4:
        raise Stop("expected four distinct roles in the operator account")
    if any(ids["operator"][1].split(":assumed-role/")[-1].split("/")[0] ==
           role.rsplit("/", 1)[1] for role in roles.values()):
        raise Stop("operator must be separate from the four test roles")
    owner = ids["operator"][0]
    evidence["sameAccount"] = True
    record("identity", "five designated non-root identities verified")
    stage("verifier bucket preflight")
    # Confirm the pre-existing bucket; this script never creates or changes AWS resources.
    versioning = json_call("verify", "s3api", "get-bucket-versioning", "--bucket", BUCKET,
                           "--expected-bucket-owner", owner)
    lock = json_call("verify", "s3api", "get-object-lock-configuration", "--bucket", BUCKET,
                     "--expected-bucket-owner", owner)["ObjectLockConfiguration"]
    encryption = json_call("verify", "s3api", "get-bucket-encryption", "--bucket", BUCKET,
                           "--expected-bucket-owner", owner)
    public = json_call("verify", "s3api", "get-public-access-block", "--bucket", BUCKET,
                       "--expected-bucket-owner", owner)["PublicAccessBlockConfiguration"]
    ownership = json_call("verify", "s3api", "get-bucket-ownership-controls", "--bucket", BUCKET,
                          "--expected-bucket-owner", owner)
    if versioning.get("Status") != "Enabled":
        raise Stop("designated bucket versioning is not enabled")
    retention = lock.get("Rule", {}).get("DefaultRetention", {})
    if lock.get("ObjectLockEnabled") != "Enabled" or retention != {"Mode": "COMPLIANCE", "Days": 1}:
        raise Stop("bucket does not have the approved one-day Compliance default")
    algorithms = [x.get("ApplyServerSideEncryptionByDefault", {}).get("SSEAlgorithm")
                  for x in encryption.get("ServerSideEncryptionConfiguration", {}).get("Rules", [])]
    if "AES256" not in algorithms or not all(public.get(k) is True for k in
            ("BlockPublicAcls", "IgnorePublicAcls", "BlockPublicPolicy", "RestrictPublicBuckets")):
        raise Stop("bucket encryption or public-access configuration differs from the approved profile")
    if ownership.get("OwnershipControls", {}).get("Rules", [{}])[0].get("ObjectOwnership") != "BucketOwnerEnforced":
        raise Stop("bucket ownership is not BucketOwnerEnforced")
    record("existing bucket configuration", "versioned; one-day Compliance; SSE-S3; public access blocked; owner enforced")

    # Refuse to reuse a version or delete marker; one conditional archive only.
    stage("verifier exact-prefix listing")
    before = json_call("verify", "s3api", "list-object-versions", "--bucket", BUCKET,
                       "--prefix", KEY, "--expected-bucket-owner", owner)
    if any(x.get("Key") == KEY for group in ("Versions", "DeleteMarkers") for x in before.get(group, [])):
        raise Stop("designated key already has a version or delete marker; no upload attempted")

    # Owner-only persistent nonsynchronized directory; synthetic plaintext is bounded to 1 MiB.
    stage("local CMS protect and recovery preflight")
    plain = work / "synthetic.json"
    cert, private_key = work / "cms-recipient.pem", work / "cms-recovery-private.pem"
    cipher, recovered = work / "synthetic.cms", work / "recovered.json"
    payload = json.dumps({"purpose": "synthetic V06 custody verification", "candidate": REVISION,
                          "nonce": os.urandom(16).hex(), "createdUtc": datetime.now(timezone.utc).isoformat()},
                         sort_keys=True, separators=(",", ":")).encode()
    if len(payload) > 1024 * 1024:
        raise Stop("synthetic source exceeds 1 MiB")
    plain.write_bytes(payload)
    plain.chmod(0o600)
    run(["openssl", "genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:3072",
         "-out", str(private_key)], timeout=60)
    private_key.chmod(0o600)
    run(["openssl", "req", "-new", "-x509", "-key", str(private_key), "-out", str(cert),
         "-days", "3", "-subj", "/CN=Orchestrix synthetic V06 custody test"], timeout=60)
    cert.chmod(0o600)
    archive = repo / "scripts/postgresql/backup_archive.py"
    cert_digest = sha256(cert)
    run([sys.executable, "-I", "-B", str(archive), "protect", "--profile",
         "cms-rsa-oaep-sha256-aes256gcm-v1", "--input", str(plain), "--output", str(cipher),
         "--key-material", str(cert), "--approved-sha256", cert_digest])
    cipher_digest = sha256(cipher)
    if cipher.stat().st_size > 1024 * 1024:
        raise Stop("encrypted archive exceeds 1 MiB")
    cipher_sha_b64 = base64.b64encode(bytes.fromhex(cipher_digest)).decode()
    run_id = os.urandom(16).hex()
    run([sys.executable, "-I", "-B", str(archive), "recover", "--profile",
         "cms-rsa-oaep-sha256-aes256gcm-v1", "--input", str(cipher),
         "--output", str(recovered), "--key-material", str(private_key),
         "--approved-sha256", cipher_digest])
    if recovered.read_bytes() != payload:
        raise Stop("local CMS round trip failed")
    recovered.unlink()

    # The test role must be authorized for both operations according to IAM simulation.
    stage("verifier IAM simulation")
    resource = f"arn:aws:s3:::{BUCKET}/{KEY}"
    actions = {"s3:DeleteObjectVersion", "s3:PutObjectRetention"}
    simulation = json_call("verify", "iam", "simulate-principal-policy",
                           "--policy-source-arn", roles["retention"],
                           "--action-names", *sorted(actions), "--resource-arns", resource,
                           "--context-entries",
                           "ContextKeyName=aws:SecureTransport,ContextKeyValues=true,ContextKeyType=boolean")
    results = simulation["EvaluationResults"]
    if (len(results) != len(actions) or {x["EvalActionName"] for x in results} != actions
            or any(x.get("EvalResourceName") != resource or x["EvalDecision"] != "allowed"
                   or x.get("MissingContextValues") for x in results)):
        raise Stop("IAM simulation did not allow both exact-object mutations without missing context")
    record("retention role policy simulation", "both exact-object actions allowed; session and resource policy effects require live evidence")

    # Conditional single PUT. A timeout/error is reconciled by version metadata; never retry.
    upload_args = [AWS, "--profile", PROFILES["upload"], "--region", REGION, "--no-cli-pager",
                   "--output", "json", "s3api", "put-object", "--bucket", BUCKET, "--key", KEY,
                   "--body", str(cipher), "--content-type", "application/pkcs7-mime",
                   "--metadata", f"verification-id={run_id}", "--checksum-algorithm", "SHA256",
                   "--checksum-sha256", cipher_sha_b64, "--if-none-match", "*",
                   "--expected-bucket-owner", owner]
    stage("conditional upload and read-only reconciliation")
    try:
        with (store / "synthetic-upload.intent").open("x") as intent:
            intent.write(work.name + "\n")
            intent.flush()
            os.fsync(intent.fileno())
    except FileExistsError as exc:
        raise Stop("prior local upload intent exists; reconcile its evidence before any new upload") from exc
    fd = os.open(store, os.O_RDONLY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)
    upload_start = datetime.now(timezone.utc).replace(microsecond=0)
    evidence.update(uploadOutcome="pending or unknown until exact version is confirmed",
                    verificationId=run_id, ciphertextSha256=cipher_digest)
    persist()
    try:
        version_id = json.loads(run(upload_args, timeout=300)).get("VersionId")
    except (Stop, ValueError, AttributeError, OSError):
        version_id = None
    if not version_id or version_id == "null":
        listing = json_call("verify", "s3api", "list-object-versions", "--bucket", BUCKET,
                            "--prefix", KEY, "--expected-bucket-owner", owner)
        matches = []
        for item in listing.get("Versions", []):
            if item.get("Key") == KEY:
                head = json_call("verify", "s3api", "head-object", "--bucket", BUCKET, "--key", KEY,
                                 "--version-id", item["VersionId"], "--expected-bucket-owner", owner)
                if head.get("Metadata", {}).get("verification-id") == run_id:
                    matches.append(item["VersionId"])
        if len(matches) != 1:
            raise Stop("upload outcome unresolved; no retry performed")
        version_id = matches[0]
    evidence["uploadOutcome"] = "version pinned"
    evidence["objectVersion"] = version_id
    evidence["ciphertextSha256"] = cipher_digest
    record("conditional upload", "one version accepted; exact version pinned")

    stage("verifier exact-version metadata and retention")
    head = json_call("verify", "s3api", "head-object", "--bucket", BUCKET, "--key", KEY,
                     "--version-id", version_id, "--expected-bucket-owner", owner)
    if head.get("Metadata", {}).get("verification-id") != run_id or head.get("ContentLength") != cipher.stat().st_size or head.get("ServerSideEncryption") != "AES256":
        raise Stop("exact version metadata or size does not match this run")
    lock_info = json_call("verify", "s3api", "get-object-retention", "--bucket", BUCKET,
                          "--key", KEY, "--version-id", version_id, "--expected-bucket-owner", owner)["Retention"]
    if lock_info.get("Mode") != "COMPLIANCE":
        raise Stop("uploaded version is not Compliance locked")
    expiry = datetime.fromisoformat(lock_info["RetainUntilDate"].replace("Z", "+00:00"))
    if expiry < upload_start + timedelta(days=1):
        raise Stop("actual retention does not meet one day from the recorded upload start")
    evidence["retentionMode"] = "COMPLIANCE"
    evidence["retainUntilUtc"] = expiry.astimezone(timezone.utc).isoformat()
    record("actual version retention", evidence["retainUntilUtc"])

    stage("conditional duplicate and restricted role negatives")
    negative("upload", upload_args[upload_args.index("s3api") + 1:], {"PreconditionFailed"})
    record("conditional duplicate", "PreconditionFailed")
    object_args = ["--bucket", BUCKET, "--key", KEY, "--expected-bucket-owner", owner]
    version_args = [*object_args, "--version-id", version_id]
    short = (datetime.now(timezone.utc) + timedelta(minutes=5)).replace(microsecond=0)
    if not datetime.now(timezone.utc) < short < expiry:
        raise Stop("shortening test requires a strictly earlier future deadline")
    shorten = ["put-object-retention", *version_args, "--retention",
               f"Mode=COMPLIANCE,RetainUntilDate={short.isoformat().replace('+00:00', 'Z')}"]
    delete = ["delete-object", *version_args]
    for profile in ("upload", "app"):
        destination = work / f"denied-{profile}"
        negative(profile, ["get-object", *version_args, str(destination)], {"AccessDenied"})
        if destination.exists():
            raise Stop("denied read produced an output file")
        negative(profile, ["get-object-retention", *version_args], {"AccessDenied"})
        record(f"{profile} read negatives", "exact-version bytes and retention denied")
    put = upload_args[upload_args.index("s3api") + 1:]
    for profile in ("verify", "app"):
        for request in (put, delete, shorten):
            negative(profile, request, {"AccessDenied"})
        record(f"{profile} mutation negatives", "conditional PUT, delete and shortening denied")

    stage("custody digest checks")
    # Wrong digest must fail; right digest must verify exact bytes and retention through existing adapter.
    verifier = repo / "scripts/postgresql/governance_custody.py"
    common = [sys.executable, "-I", "-B", str(verifier), "--bucket", BUCKET, "--owner", owner,
              "--region", REGION, "--profile", PROFILES["verify"], "--key", KEY,
              "--version", version_id, "--retain-through", evidence["retainUntilUtc"],
              "--private-directory", str(work)]
    wrong = "0" * 64 if cipher_digest != "0" * 64 else "1" * 64
    wrong_result = subprocess.run(common + ["--approved-sha256", wrong], stdout=subprocess.PIPE,
                                  stderr=subprocess.PIPE, text=True, timeout=300)
    if (wrong_result.returncode != 1 or wrong_result.stderr.strip() !=
            "Custody verification failed; no verified version was recorded."):
        raise Stop("wrong-digest verifier did not return its expected rejection")
    if wrong_result.stdout:
        raise Stop("custody adapter accepted an incorrect ciphertext digest")
    record("incorrect digest", "existing custody verifier rejected the synthetic wrong digest")
    good_result = run(common + ["--approved-sha256", cipher_digest], timeout=300)
    verified = json.loads(good_result)
    if verified.get("objectVersion") != version_id or verified.get("sha256") != cipher_digest:
        raise Stop("custody verifier did not attest the exact approved version and digest")
    record("exact-version custody verification", "retention and ciphertext digest verified")

    stage("exact-version Object Lock mutation negatives")
    attributed = []
    for name, request, codes in (
            ("shortening", shorten, {"AccessDenied", "InvalidRequest"}),
            ("deletion", delete, {"AccessDenied"})):
        lock_specific = negative("retention", request, codes, lock=True)
        retained = json_call("verify", "s3api", "get-object-retention", *version_args)["Retention"]
        if retained["Mode"] != "COMPLIANCE" or datetime.fromisoformat(retained["RetainUntilDate"]) != expiry:
            raise Stop("exact version Compliance retention changed after denied mutation")
        attributed.append(lock_specific)
        record(f"retention role {name}", "Object Lock specific denial" if lock_specific else
               "denial observed; cause inconclusive despite identity-policy simulation")
    listing = json_call("verify", "s3api", "list-object-versions", "--bucket", BUCKET,
                        "--prefix", KEY, "--expected-bucket-owner", owner)
    if ([x["VersionId"] for x in listing.get("Versions", []) if x.get("Key") == KEY] != [version_id]
            or any(x.get("Key") == KEY for x in listing.get("DeleteMarkers", []))):
        raise Stop("unexpected version or delete marker after negative operations")

    stage("exact-version recovery")
    # Retrieve the pinned version, then restore those exact downloaded bytes through the existing adapter.
    remote_cipher = work / "retained-version.cms"
    download = json_call("verify", "s3api", "get-object", "--bucket", BUCKET, "--key", KEY,
                         "--version-id", version_id, "--expected-bucket-owner", owner,
                         str(remote_cipher))
    if download.get("VersionId") != version_id or sha256(remote_cipher) != cipher_digest:
        raise Stop("downloaded bytes do not match the exact retained version and approved digest")
    remote_cipher.chmod(0o600)
    run([sys.executable, "-I", "-B", str(archive), "recover", "--profile",
         "cms-rsa-oaep-sha256-aes256gcm-v1", "--input", str(remote_cipher), "--output", str(recovered),
         "--key-material", str(private_key), "--approved-sha256", cipher_digest], timeout=180)
    if recovered.read_bytes() != plain.read_bytes():
        raise Stop("recovered synthetic bytes differ from original")
    record("authorized CMS recovery", "byte-for-byte plaintext match")
    evidence["syntheticPlaintextSha256"] = sha256(plain)
    evidence["ciphertextSha256"] = cipher_digest
    evidence["retainUntilUtc"] = expiry.astimezone(timezone.utc).isoformat()
    evidence["objectVersion"] = version_id
    evidence["result"] = ("passed; single-account technical custody only" if all(attributed)
                          else "inconclusive Object Lock attribution; exact version and recovery verified")
    evidence["cleanup"] = "preserve exact object version until retainUntilUtc; then authorized custodian may delete this exact version"
    result_path = evidence_path
    persist()
    print(json.dumps({"result": evidence["result"], "candidate": REVISION, "bucket": BUCKET,
                      "objectKey": KEY, "objectVersion": version_id,
                      "ciphertextSha256": cipher_digest, "retainUntilUtc": evidence["retainUntilUtc"],
                      "evidence": str(result_path), "privateRecoveryMaterialRetained": True,
                      "organizationallyIndependentCustody": False}, indent=2))
    return 0 if all(attributed) else 4


if __name__ == "__main__":
    os.umask(0o077)
    try:
        sys.exit(main())
    except Exception as exc:
        frame = next(frame for frame in reversed(traceback.extract_tb(exc.__traceback__))
                     if Path(frame.filename).name == Path(__file__).name)
        cause = exc.__cause__ or exc
        detail = f" - {exc}" if isinstance(exc, Stop) else ""
        print(f"Stopped at {STAGE} [{type(cause).__name__}, "
              f"{Path(frame.filename).name}:{frame.lineno}]{detail}", file=sys.stderr)
        sys.exit(2 if isinstance(exc, Stop) else 3)
