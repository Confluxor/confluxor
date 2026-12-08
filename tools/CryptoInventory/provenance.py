"""Inventory exact cryptographic review inputs supplied outside the candidate."""
import argparse
import hashlib
import hmac
import json
from pathlib import Path, PurePosixPath
import re
import stat
import sys
import zipfile


SURFACES = {
    "compiler-inventory", "dependency-graph", "managed-runtime", "native-runtime",
    "published-binary", "package", "notice", "deployment-tooling",
    "provisioned-tool", "runtime-observation",
}
DIGEST = re.compile(r"[0-9a-f]{64}", re.ASCII)
PROFILE = re.compile(r"[a-z0-9][a-z0-9-]{0,63}", re.ASCII)
MAXIMUM_FILE = 2 * 1024**3


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def byte_digest(stream, limit=MAXIMUM_FILE):
    hasher = hashlib.sha256()
    total = 0
    while block := stream.read(1024 * 1024):
        total += len(block)
        if total > limit:
            raise ValueError("Input exceeds the inventory limit.")
        hasher.update(block)
    return hasher.hexdigest(), total


def object_fields(entries):
    result = dict(entries)
    if len(result) != len(entries):
        raise ValueError("Duplicate inventory fields.")
    return result


def relative(value):
    path = PurePosixPath(value)
    if path.is_absolute() or not path.parts or value != path.as_posix() or ".." in path.parts or "\\" in value:
        raise ValueError("Invalid relative inventory path.")
    return path


def package_members(stream):
    stream.seek(0)
    with zipfile.ZipFile(stream) as package:
        entries = package.infolist()
        if len(entries) > 20000 or sum(entry.file_size for entry in entries) > MAXIMUM_FILE:
            raise ValueError("Package exceeds the inventory limits.")
        names = set()
        rows = []
        for member in entries:
            name = relative(member.filename.rstrip("/")).as_posix()
            if (name.casefold() in names or stat.S_ISLNK(member.external_attr >> 16) or
                    member.flag_bits & 1):
                raise ValueError("Ambiguous package member.")
            names.add(name.casefold())
            if member.is_dir():
                continue
            with package.open(member) as contents:
                digest, size = byte_digest(contents, member.file_size)
            if size != member.file_size:
                raise ValueError("Incomplete package member.")
            rows.append({"id": sha256(name.encode()), "sha256": digest, "bytes": size})
        return sorted(rows, key=lambda row: row["id"])


def inventory(root, raw_manifest, pin):
    if not DIGEST.fullmatch(pin) or not hmac.compare_digest(sha256(raw_manifest), pin):
        raise ValueError("Independent manifest identity differs.")
    manifest = json.loads(raw_manifest, object_pairs_hook=object_fields)
    if (set(manifest) != {"version", "revision", "profile", "inputs"} or type(manifest["version"]) is not int or
            manifest["version"] != 1 or not re.fullmatch(r"[0-9a-f]{40}", manifest["revision"]) or
            not PROFILE.fullmatch(manifest["profile"]) or not 1 <= len(manifest["inputs"]) <= 20000):
        raise ValueError("Invalid inventory manifest.")

    rows = []
    seen = set()
    for entry in manifest["inputs"]:
        if set(entry) != {"surface", "path", "sha256", "provenanceSha256"}:
            raise ValueError("Invalid inventory input.")
        surface = entry["surface"]
        path = relative(entry["path"])
        key = (surface, path.as_posix())
        if (surface not in SURFACES or key in seen or not DIGEST.fullmatch(entry["sha256"]) or
                not DIGEST.fullmatch(entry["provenanceSha256"])):
            raise ValueError("Invalid inventory identity.")
        seen.add(key)
        absolute = root.joinpath(*path.parts)
        if absolute.resolve(strict=True) != absolute or not absolute.is_file():
            raise ValueError("Inventory input must be a regular, unredirected file.")
        with absolute.open("rb") as stream:
            digest, size = byte_digest(stream)
            if not hmac.compare_digest(digest, entry["sha256"]):
                raise ValueError("Inventory input digest differs.")
            row = {"surface": surface, "id": sha256(path.as_posix().encode()), "sha256": digest,
                   "bytes": size, "provenanceSha256": entry["provenanceSha256"]}
            if surface == "package" and path.suffix.lower() in (".zip", ".nupkg"):
                row["members"] = package_members(stream)
                stream.seek(0)
                if byte_digest(stream) != (digest, size):
                    raise ValueError("Package bytes changed during inventory.")
            rows.append(row)

    missing = sorted(SURFACES - {row["surface"] for row in rows})
    return {"version": 1, "revision": manifest["revision"], "profileId": sha256(manifest["profile"].encode()),
            "manifestSha256": pin, "inputs": sorted(rows, key=lambda row: (row["surface"], row["id"])),
            "missingSurfaces": missing, "independentReview": "pending"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("manifest_sha256")
    args = parser.parse_args()
    try:
        root = args.root.resolve(strict=True)
        with args.manifest.open("rb") as source:
            raw = source.read(16 * 1024 * 1024 + 1)
        if not root.is_dir() or len(raw) > 16 * 1024 * 1024:
            raise ValueError("Invalid inventory input root or manifest.")
        report = inventory(root, raw, args.manifest_sha256)
        print(json.dumps(report, sort_keys=True))
        return 1 if report["missingSurfaces"] else 0
    except (OSError, ValueError, KeyError, TypeError, RuntimeError, NotImplementedError, zipfile.BadZipFile):
        print("Provenance inventory refused.", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
