"""Require durable, owner-private custody for retained engineering work."""

import argparse
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import tempfile


class CustodyError(ValueError):
    """A required custody boundary could not be established."""


def _volatile_mount(path, mountinfo):
    matches = []
    for line in mountinfo.splitlines():
        options, filesystem = line.split(" - ", 1)
        mount_path = Path(re.sub(r"\\([0-7]{3})", lambda match: chr(int(match[1], 8)), options.split()[4]))
        if path.is_relative_to(mount_path):
            matches.append((len(mount_path.parts), filesystem.split()[0]))
    if not matches:
        raise CustodyError("Cannot identify the mount holding the custody path.")
    return max(matches)[1] in {"aufs", "devtmpfs", "overlay", "ramfs", "tmpfs"}


def persistent(path):
    if not Path(path).is_absolute():
        raise CustodyError("Custody requires absolute paths.")
    physical = Path(path).resolve()
    volatile_roots = {
        Path("/tmp").resolve(), Path("/private/tmp"), Path("/private/var/folders"), Path("/var/tmp").resolve(),
        Path("/run").resolve(), Path("/dev"), Path(tempfile.gettempdir()).resolve(),
    }
    for name in ("TMPDIR", "TEMP", "TMP", "XDG_CACHE_HOME"):
        if os.environ.get(name):
            volatile_roots.add(Path(os.environ[name]).resolve())
    if any(physical.is_relative_to(root) for root in volatile_roots) or any(
        part.casefold() in {".cache", "caches", "cachestorage"} for part in physical.parts
    ):
        raise CustodyError("Temporary and cache paths cannot hold retained engineering work.")
    if sys.platform.startswith("linux") and _volatile_mount(physical, Path("/proc/self/mountinfo").read_text()):
        raise CustodyError("A volatile or container writable filesystem cannot hold retained engineering work.")
    return physical


def verify(root, paths):
    owner_root = persistent(root)
    info = owner_root.stat()
    if not stat.S_ISDIR(info.st_mode) or info.st_uid != os.getuid() or info.st_mode & 0o077:
        raise CustodyError("The custody root must be a current-owner directory with no group or other access.")
    verified = []
    for path in paths:
        physical = persistent(path)
        if not physical.is_relative_to(owner_root):
            raise CustodyError("Retained engineering paths must be inside the owner-private custody root.")
        verified.append(physical)
    return verified


def verification_checkout(checkout):
    root = os.environ.get("CONFLUXOR_ENGINEERING_CUSTODY")
    if not root:
        raise CustodyError("Set CONFLUXOR_ENGINEERING_CUSTODY to a persistent, owner-private engineering directory.")
    checkout = Path(checkout).resolve(strict=True)
    common = subprocess.check_output(
        ["git", "rev-parse", "--path-format=absolute", "--git-common-dir"],
        cwd=checkout, encoding="utf-8",
    ).strip()
    verify(root, [checkout, Path(common), checkout / "diagnostics"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--path", type=Path, action="append", required=True)
    args = parser.parse_args()
    try:
        verify(args.root, args.path)
    except (OSError, ValueError) as error:
        parser.exit(1, f"Engineering custody rejected: {error}\n")
    print("Engineering custody preflight passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
