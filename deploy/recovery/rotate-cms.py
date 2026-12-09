"""Resume a custody-authorized CMS recipient migration on private POSIX scratch storage."""
import argparse
from contextlib import contextmanager
import fcntl
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile


ARCHIVE = Path(__file__).resolve().parents[2] / "scripts/postgresql/backup_archive.py"
spec = importlib.util.spec_from_file_location("orchestrix_backup_archive", ARCHIVE)
archive = importlib.util.module_from_spec(spec)
spec.loader.exec_module(archive)
PLAN_PINS = ("sourceCiphertextSha256", "sourcePlaintextSha256",
             "previousKeySpkiSha256", "replacementCertificateSha256")


def sha256(file):
    return hashlib.file_digest(file, "sha256").hexdigest()


def file_pin(path):
    # The archive adapter publishes an exclusive hard link before removing its
    # staging name. The approved bytes remain readable after interruption there.
    with archive.private_input(path) as file:
        return sha256(file)


def present(path):
    return os.path.lexists(path)


def read_json(path):
    with archive.private_input(path, single_link=True) as file:
        data = file.read(8193)
    if not 0 < len(data) <= 8192:
        raise ValueError("rotation metadata size is invalid")
    return data


def decode(data):
    def unique(pairs):
        value = dict(pairs)
        if len(value) != len(pairs):
            raise ValueError("rotation metadata contains duplicate fields")
        return value

    return json.loads(data, object_pairs_hook=unique)


def encoded(value):
    return (json.dumps(value, sort_keys=True) + "\n").encode()


def write_json(path, value):
    # The verified private directory and exclusive rotation lock serialize writers.
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as pending:
        temporary = Path(pending.name)
        try:
            pending.write(encoded(value))
            pending.flush()
            os.fsync(pending.fileno())
            temporary.rename(path)
            sync(path.parent)
        finally:
            temporary.unlink(missing_ok=True)


def sync(path):
    descriptor = os.open(path, os.O_DIRECTORY)
    try:
        os.fsync(descriptor)
    finally:
        os.close(descriptor)


@contextmanager
def rotation_lock(root, name="rotation.lock"):
    path = root / name
    archive.private_parent(path)
    descriptor = os.open(path, os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
    try:
        info = os.fstat(descriptor)
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid() or
                info.st_nlink != 1 or info.st_mode & 0o077):
            raise ValueError("rotation lock requires verified private ownership")
        fcntl.flock(descriptor, fcntl.LOCK_EX | fcntl.LOCK_NB)
        yield
    finally:
        os.close(descriptor)


def public_key_pin(path, certificate=False, approved=None):
    with archive.private_input(path, single_link=True) as key:
        pem = key.read(65537)
    if not 0 < len(pem) <= 65536:
        raise ValueError("rotation key material size is invalid")
    if approved is not None:
        archive.check_digest(hashlib.sha256(pem).hexdigest(), approved)
    executable = shutil.which("openssl")
    if executable is None:
        raise ValueError("OpenSSL CMS is required")
    if certificate:
        pem = openssl(executable, ["x509", "-pubkey", "-noout"], pem)
    public = openssl(executable, ["pkey", "-pubout", "-outform", "DER",
                                  *(["-pubin"] if certificate else []),
                                  *([] if certificate else ["-passin", "pass:"])], pem)
    return hashlib.sha256(public).hexdigest()


def openssl(executable, arguments, pem):
    result = subprocess.run([executable, *arguments], input=pem, stdout=subprocess.PIPE,
                            stderr=subprocess.DEVNULL, timeout=15, check=False)
    if result.returncode or not result.stdout:
        raise ValueError("OpenSSL could not verify the rotation key identity")
    return result.stdout


def rotate(args):
    root = args.scratch
    with rotation_lock(root):
        plan_bytes = read_json(args.plan)
        archive.check_digest(hashlib.sha256(plan_bytes).hexdigest(), args.approved_plan_sha256)
        plan = decode(plan_bytes)
        if (not isinstance(plan, dict) or set(plan) != {"version", "profile", "purpose", *PLAN_PINS} or
                type(plan["version"]) is not int or plan["version"] != 1 or plan["profile"] != archive.PROFILE or
                plan["purpose"] not in ("database", "runtime-state", "governance-evidence") or
                any(not isinstance(plan[field], str) or not re.fullmatch(r"[a-f0-9]{64}", plan[field])
                    for field in PLAN_PINS)):
            raise ValueError("rotation plan is unsupported")
        binding = {"version": 1, "planSha256": args.approved_plan_sha256}
        intent = root / "intent.json"
        candidate = root / "replacement.cms"
        staged = root / "staged.json"
        verified = root / "verified.json"
        plain = root / "source.private"
        check = root / "replacement.private"

        if present(intent):
            if read_json(intent) != encoded(binding):
                raise ValueError("rotation intent differs from the approved plan")
        elif args.action != "stage" or any(map(present, (plain, candidate, staged, verified, check))):
            raise ValueError("rotation progress has no approved intent")
        else:
            write_json(intent, binding)

        replacement_key = public_key_pin(args.replacement_certificate, certificate=True,
                                         approved=plan["replacementCertificateSha256"])
        if replacement_key == plan["previousKeySpkiSha256"]:
            raise ValueError("rotation requires a distinct replacement key")

        # Historical ciphertext and its approval remain under the prior custody policy.
        archive.check_digest(file_pin(args.source), plan["sourceCiphertextSha256"])
        ciphertext = file_pin(candidate) if present(candidate) else None
        statement = {**binding, "replacementCiphertextSha256": ciphertext, "replacementKeySpkiSha256": replacement_key}
        if present(staged) and (ciphertext is None or read_json(staged) != encoded(statement)):
            raise ValueError("staged rotation metadata or ciphertext differs")
        if present(verified):
            if not present(staged) or read_json(verified) != encoded(statement):
                raise ValueError("verified rotation metadata differs")
            if args.action == "stage":
                return {**statement, "state": "verified"}

        if args.action == "stage":
            archive.check_digest(public_key_pin(args.recovery_key), plan["previousKeySpkiSha256"])
            if ciphertext is not None and not present(staged):
                raise ValueError("replacement exists without a staging receipt; confirm its exact bytes with the custodian")
            if not present(staged):
                if not present(plain):
                    archive.transform("recover", args.source, plain, args.recovery_key, plan["sourceCiphertextSha256"])
                archive.check_digest(file_pin(plain), plan["sourcePlaintextSha256"])
                statement["replacementCiphertextSha256"] = archive.transform("protect", plain, candidate,
                    args.replacement_certificate, plan["replacementCertificateSha256"])
                write_json(staged, statement)
        else:
            archive.check_digest(public_key_pin(args.recovery_key), replacement_key)
            if ciphertext is None:
                raise ValueError("rotation has no replacement ciphertext")
            archive.check_digest(ciphertext, args.approved_replacement_sha256)
            # Always exercise the replacement key, even if a prior confirmation
            # stopped after publishing either the plaintext or the receipt.
            if present(check):
                archive.check_digest(file_pin(check), plan["sourcePlaintextSha256"])
                check.unlink()
                sync(root)
            archive.transform("recover", candidate, check, args.recovery_key, ciphertext)
            archive.check_digest(file_pin(check), plan["sourcePlaintextSha256"])
            if not present(staged):
                write_json(staged, statement)
            if not present(verified):
                write_json(verified, statement)
            check.unlink()
            sync(root)

        if present(plain):
            archive.check_digest(file_pin(plain), plan["sourcePlaintextSha256"])
            plain.unlink()
            sync(root)
        return {**statement, "state": "verified" if args.action == "confirm" else "staged"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("stage", "confirm"))
    for field in ("scratch", "plan", "source", "replacement-certificate", "recovery-key"):
        parser.add_argument("--" + field, required=True, type=Path)
    parser.add_argument("--approved-plan-sha256", required=True)
    parser.add_argument("--approved-replacement-sha256")
    args = parser.parse_args()
    if (args.action == "confirm") != (args.approved_replacement_sha256 is not None):
        parser.error("confirmation requires a separately approved replacement digest")
    try:
        print(json.dumps(rotate(args), sort_keys=True))
    except (OSError, ValueError, subprocess.TimeoutExpired):
        print("CMS rotation refused or interrupted. Review the private custody plan and progress.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
