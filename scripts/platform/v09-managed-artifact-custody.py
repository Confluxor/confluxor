"""Compare the complete managed Build snapshot with its archive and restored bytes."""

import hashlib
from pathlib import Path, PurePosixPath
import sys
import tarfile


REQUIRED = ("artifacts", "outputs")


def file_digest(stream):
    return hashlib.file_digest(stream, "sha256").hexdigest()


def inventory(root):
    entries = {}
    for name in REQUIRED:
        directory = root / name
        if directory.is_symlink() or not directory.is_dir():
            raise ValueError(f"Invalid managed Build snapshot directory: {name}")
        contents = {}
        for path in directory.rglob("*"):
            if path.is_symlink() or not (path.is_dir() or path.is_file()):
                raise ValueError("Unexpected link or special file in managed Build snapshot")
            if path.is_file():
                with path.open("rb") as stream:
                    contents[path.relative_to(root).as_posix()] = file_digest(stream)
        if not contents:
            raise ValueError(f"Managed Build snapshot directory is empty: {name}")
        entries.update(contents)
    return entries


def archive_inventory(path):
    entries = {}
    seen = set()
    with tarfile.open(path, "r:*") as archive:
        for member in archive:
            name = PurePosixPath(member.name)
            if (not name.parts or name.parts[0] not in REQUIRED or ".." in name.parts
                    or name.as_posix() != member.name.rstrip("/")
                    or any(part.startswith("._") for part in name.parts)
                    or name in seen or not (member.isdir() or member.isreg())):
                raise ValueError("Unexpected archive path, duplicate entry, sidecar or file type")
            seen.add(name)
            if member.isreg():
                with archive.extractfile(member) as stream:
                    entries[name.as_posix()] = file_digest(stream)
    return entries


def verify(original, archive, restored):
    snapshot = inventory(original)
    if archive_inventory(archive) != snapshot:
        raise ValueError("Archive paths or bytes differ from the original source and candidate snapshot")
    if inventory(restored) != snapshot:
        raise ValueError("Restored paths or bytes differ from the original source and candidate snapshot")
    return len(snapshot)


if __name__ == "__main__":
    try:
        original, archive, restored = map(Path, sys.argv[1:])
        files = verify(original, archive, restored)
    except (OSError, ValueError, tarfile.TarError) as error:
        print(f"Managed artifact verification failed: {error}", file=sys.stderr)
        sys.exit(1)
    print(f"Verified {files} source and candidate files in original, archive and restored snapshots.")
