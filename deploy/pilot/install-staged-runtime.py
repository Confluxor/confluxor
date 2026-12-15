#!/usr/bin/env python3
"""Select an already staged Confluxor Linux ARM64 release while its unit is fenced."""
import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import platform
import re
import shutil
import stat
import subprocess
import tarfile
import tempfile
import uuid
from datetime import datetime, timedelta, timezone

HOST_ID = Path("/etc/machine-id")
SYSTEMCTL = "/usr/bin/systemctl"
MANIFEST = "distribution.json"
RID = "linux-arm64"
MAX_ARCHIVE = 512 * 1024 * 1024
MAX_PAYLOAD = 2 * 1024 * 1024 * 1024
MAX_METADATA = 1024 * 1024
HEX = re.compile(r"[a-f0-9]{64}\Z")
REVISION = re.compile(r"[a-f0-9]{40}\Z")
VERSION = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[a-zA-Z0-9.-]+)?\Z")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def physical(path):
    require(path.is_absolute() and path.resolve(strict=True) == path, "A physical absolute path is required.")
    return path


def open_regular(path):
    physical(path)
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as stream:
        observed = os.fstat(stream.fileno())
        require(stat.S_ISREG(observed.st_mode) and observed.st_uid in (0, os.getuid()) and not observed.st_mode & 0o022,
                "Unsafe release or evidence input.")
        return os.fdopen(os.dup(stream.fileno()), "rb")


def digest(path):
    with open_regular(path) as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_pinned(path, expected):
    with open_regular(path) as stream:
        data = stream.read(MAX_METADATA + 1)
    require(len(data) <= MAX_METADATA and hashlib.sha256(data).hexdigest() == expected,
            "Evidence digest differs or exceeds the input limit.")
    return data


def strict_json(data):
    def pairs(items):
        result = dict(items)
        require(len(result) == len(items), "Duplicate JSON field.")
        return result
    return json.loads(data, object_pairs_hook=pairs)


def require_keys(obj, keys):
    require(isinstance(obj, dict) and set(obj) == set(keys.split()), "Malformed release or operation evidence.")


def exact_release(release):
    require_keys(release, "sha256 manifestSha256 sourceRevision version")
    require(all(isinstance(release[key], str) and HEX.fullmatch(release[key])
                for key in ("sha256", "manifestSha256")) and
            isinstance(release["sourceRevision"], str) and REVISION.fullmatch(release["sourceRevision"]) and
            isinstance(release["version"], str) and VERSION.fullmatch(release["version"]),
            "Incomplete release identity.")


def validate_plan(plan, root, unit_file, drain_file):
    require_keys(plan, "operation target unit unitSha256 expiresUtc action fromRelease toRelease drainEvidenceSha256")
    require(isinstance(plan["operation"], str) and str(uuid.UUID(plan["operation"])) == plan["operation"] and
            isinstance(plan["target"], str) and HEX.fullmatch(plan["target"]) and
            isinstance(plan["unit"], str) and re.fullmatch(r"confluxor[-a-z0-9]*\.service", plan["unit"]) and
            isinstance(plan["unitSha256"], str) and HEX.fullmatch(plan["unitSha256"]) and
            plan["action"] in ("activate", "rollback"), "Incomplete operation identity.")
    expires = datetime.fromisoformat(plan["expiresUtc"])
    require(expires.utcoffset() == timezone.utc.utcoffset(expires) and datetime.now(timezone.utc) < expires,
            "Operation evidence expired or has no UTC deadline.")
    exact_release(plan["toRelease"])
    if plan["fromRelease"] is not None:
        exact_release(plan["fromRelease"])
        require(plan["fromRelease"]["sha256"] != plan["toRelease"]["sha256"], "Release transition is unchanged.")
    require(plan["action"] != "rollback" or plan["fromRelease"] is not None, "Rollback needs the exact current release.")
    require(isinstance(plan["drainEvidenceSha256"], str) and HEX.fullmatch(plan["drainEvidenceSha256"]),
            "No exact drain evidence identity.")
    observation = strict_json(read_pinned(drain_file, plan["drainEvidenceSha256"]))
    require_keys(observation, "operation target unit currentReleaseSha256 observedUtc controls")
    expected_previous = plan["fromRelease"]["sha256"] if plan["fromRelease"] is not None else None
    require((observation["operation"], observation["target"], observation["unit"], observation["currentReleaseSha256"]) ==
            (plan["operation"], plan["target"], plan["unit"], expected_previous),
            "Drain evidence does not describe the reviewed operation and release.")
    observed_at = datetime.fromisoformat(observation["observedUtc"])
    require(observed_at.utcoffset() == timezone.utc.utcoffset(observed_at), "Drain evidence needs a UTC observation.")
    require(timedelta(0) <= datetime.now(timezone.utc) - observed_at < timedelta(minutes=5),
            "Drain evidence is stale or has a future observation.")
    expires = min(expires, observed_at + timedelta(minutes=5))
    controls = observation["controls"]
    require_keys(controls, "admissionDisabled dispatchDisabled publicationDisabled activeLeases uncertainEffects schemaCompatible")
    require(all(controls[key] is True for key in
                ("admissionDisabled", "dispatchDisabled", "publicationDisabled", "schemaCompatible")) and
            all(type(controls[key]) is int and controls[key] == 0 for key in ("activeLeases", "uncertainEffects")),
            "Operation evidence does not establish a compatible, drained release.")
    unit_bytes = read_pinned(unit_file, plan["unitSha256"]).decode("utf-8")
    require([line for line in unit_bytes.splitlines() if line.startswith("WorkingDirectory=")] ==
            [f"WorkingDirectory={root}/current"] and
            [line for line in unit_bytes.splitlines() if line.startswith("ExecStart=")] ==
            [f"ExecStart={root}/current/Confluxor.Worker manage"], "Reviewed supervisor is not bound to this release pointer.")
    return expires


def stopped_and_masked(unit):
    status = subprocess.run([SYSTEMCTL, "show", "--no-pager", "--all", "--property=Id,LoadState,ActiveState,SubState,MainPID,ControlPID,Job", unit],
                            capture_output=True, timeout=5, check=True, text=True,
                            env={"PATH": "/usr/bin:/bin", "LC_ALL": "C"}).stdout
    values = dict(row.split("=", 1) for row in status.splitlines())
    return all(values.get(key) == value for key, value in {
        "Id": unit, "LoadState": "masked", "ActiveState": "inactive", "SubState": "dead",
        "MainPID": "0", "ControlPID": "0"
    }.items()) and values.get("Job") in ("", "0")


def root_check(root):
    physical(root)
    for directory in (root, *root.parents):
        info = directory.stat()
        require(stat.S_ISDIR(info.st_mode) and info.st_uid in (0, os.getuid()) and not info.st_mode & 0o022,
                "Release directory ancestry is writable by another identity.")
    entry = root.stat()
    require(entry.st_uid == os.getuid() and stat.S_IMODE(entry.st_mode) == 0o755,
            "The release directory must be installer-owned and traversable by the dedicated service.")


def validate_payload(path, release):
    manifest = strict_json(read_pinned(path / MANIFEST, release["manifestSha256"]))
    require(manifest.get("schemaVersion") == 1 and manifest.get("product") == "runtime" and
            manifest.get("rid") == RID and manifest.get("sourceRevision") == release["sourceRevision"] and
            manifest.get("version") == release["version"], "Linux ARM64 release manifest identity differs.")
    expected = {}
    for item in manifest["files"]:
        require_keys(item, "path sha256 size mode")
        name = item["path"]
        require(name not in expected and name != MANIFEST and HEX.fullmatch(item["sha256"]) and
                item["mode"] in ("0644", "0755") and type(item["size"]) is int and item["size"] >= 0,
                "Invalid payload inventory row.")
        expected[name] = item
    actual = {}
    for entry in path.rglob("*"):
        info = entry.lstat()
        require(info.st_uid == os.getuid() and not info.st_mode & 0o022 and
                (stat.S_ISDIR(info.st_mode) or stat.S_ISREG(info.st_mode)), "Unexpected payload object.")
        name = entry.relative_to(path).as_posix()
        if stat.S_ISREG(info.st_mode) and name != MANIFEST:
            actual[name] = (info.st_size, f"{stat.S_IMODE(info.st_mode):04o}", digest(entry))
    require(actual == {name: (item["size"], item["mode"], item["sha256"]) for name, item in expected.items()} and
            actual.get("Confluxor.Worker", (None, None))[1] == "0755", "Payload bytes, modes or entry point differ.")


def stage_archive(root, archive, release):
    release_path = root / release["sha256"]
    prefix = f"confluxor-runtime-{release['version']}-{RID}"
    with open_regular(archive) as stream:
        require(os.fstat(stream.fileno()).st_size <= MAX_ARCHIVE and
                hashlib.file_digest(stream, "sha256").hexdigest() == release["sha256"],
                "Staged archive digest differs or exceeds the input limit.")
        if release_path.exists() or release_path.is_symlink():
            validate_payload(physical(release_path), release)
            return
        stream.seek(0)
        with tempfile.TemporaryDirectory(prefix=".incoming-", dir=root) as scratch:
            candidate = Path(scratch) / "release"
            candidate.mkdir(mode=0o755)
            total = 0
            count = 0
            with tarfile.open(fileobj=stream, mode="r|gz") as package:
                for item in package:
                    name = PurePosixPath(item.name)
                    require(item.isreg() and not item.sparse and not name.is_absolute() and
                            name.parts[:1] == (prefix,) and len(name.parts) >= 2 and
                            ".." not in name.parts and item.name == name.as_posix() and
                            item.mode in (0o644, 0o755), "Unsafe release archive member.")
                    total += item.size
                    count += 1
                    require(total <= MAX_PAYLOAD and count <= 20000, "Release archive exceeds payload limits.")
                    destination = candidate.joinpath(*name.parts[1:])
                    destination.parent.mkdir(parents=True, exist_ok=True, mode=0o755)
                    with package.extractfile(item) as content, destination.open("xb") as target:
                        shutil.copyfileobj(content, target)
                        target.flush()
                        os.fchmod(target.fileno(), item.mode)
                        os.fsync(target.fileno())
            validate_payload(candidate, release)
            for directory, _, _ in os.walk(candidate, topdown=False):
                path = Path(directory)
                path.chmod(0o755)
                fsync_directory(path)
            candidate.rename(release_path)
            fsync_directory(root)


def fsync_directory(directory):
    descriptor = os.open(directory, os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        os.fsync(descriptor)
    finally:
        os.close(descriptor)


def claim_operation(root, operation, approval_sha256):
    records = root / ".operations"
    records.mkdir(mode=0o700, exist_ok=True)
    info = records.lstat()
    require(stat.S_ISDIR(info.st_mode) and info.st_uid == os.geteuid() and
            stat.S_IMODE(info.st_mode) == 0o700, "Invalid operation receipt directory.")
    fsync_directory(root)
    try:
        descriptor = os.open(records / operation, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    except FileExistsError as error:
        raise ValueError("Operation was already claimed. Reconcile selection before a new approval.") from error
    with os.fdopen(descriptor, "w", encoding="ascii") as record:
        record.write(approval_sha256 + "\n")
        record.flush()
        os.fsync(record.fileno())
    fsync_directory(records)


def select_release(root, archive, plan_file, plan_sha256, unit_file, drain_file, *, target, is_fenced):
    root_check(root)
    plan = strict_json(read_pinned(plan_file, plan_sha256))
    expires = validate_plan(plan, root, unit_file, drain_file)
    require(plan["target"] == target, "Target identity differs from the reviewed operation.")
    previous = plan["fromRelease"]
    selected = plan["toRelease"]
    current = root / "current"

    def confirm_fence():
        require(datetime.now(timezone.utc) < expires and is_fenced(plan["unit"]),
                "Service must be inactive and masked under current operation evidence.")
        if previous is None:
            require(not current.exists() and not current.is_symlink(), "An existing release selection must be reconciled.")
        else:
            require(current.is_symlink() and os.readlink(current) == previous["sha256"],
                    "Current release differs from expected source release.")

    with os.fdopen(os.open(root / ".activation.lock", os.O_CREAT | os.O_NOFOLLOW | os.O_RDWR | os.O_NONBLOCK, 0o600), "rb") as lock:
        lock_info = os.fstat(lock.fileno())
        require(stat.S_ISREG(lock_info.st_mode) and lock_info.st_uid == os.getuid() and
                lock_info.st_nlink == 1 and stat.S_IMODE(lock_info.st_mode) == 0o600, "Invalid activation lock.")
        fcntl.flock(lock.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        confirm_fence()
        if previous is not None:
            validate_payload(physical(root / previous["sha256"]), previous)
        stage_archive(root, archive, selected)
        confirm_fence()
        claim_operation(root, plan["operation"], plan_sha256)
        confirm_fence()
        with tempfile.TemporaryDirectory(prefix=".selection-", dir=root) as scratch:
            pointer = Path(scratch) / "current"
            pointer.symlink_to(selected["sha256"])
            os.replace(pointer, current)
        fsync_directory(root)
        require(os.readlink(current) == selected["sha256"] and is_fenced(plan["unit"]),
                "Release pointer or stopped service readback differs.")
        return {"status": "SELECTED_SERVICE_REMAINS_FENCED", "operation": plan["operation"],
                "action": plan["action"], "releaseSha256": selected["sha256"]}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("release_root", type=Path)
    parser.add_argument("archive", type=Path)
    parser.add_argument("approved_operation", type=Path)
    parser.add_argument("approved_sha256")
    parser.add_argument("reviewed_unit", type=Path)
    parser.add_argument("drain_readback", type=Path)
    args = parser.parse_args()
    try:
        require(platform.system() == "Linux" and platform.machine() in ("aarch64", "arm64"),
                "Release selection requires the reviewed native Linux ARM64 target.")
        require(HEX.fullmatch(args.approved_sha256), "Exact operation digest is required.")
        result = select_release(args.release_root, args.archive, args.approved_operation, args.approved_sha256,
                                args.reviewed_unit, args.drain_readback, target=digest(HOST_ID), is_fenced=stopped_and_masked)
    except (OSError, TypeError, KeyError, ValueError, tarfile.TarError, subprocess.SubprocessError):
        print(json.dumps({"status": "REFUSED_OR_UNCONFIRMED", "reconcileBeforeRetry": True}))
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
