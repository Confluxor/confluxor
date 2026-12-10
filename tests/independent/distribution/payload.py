#!/usr/bin/env python3
"""Verify staged files, portable archives, and standalone tool identity."""

import hashlib
import json
from pathlib import Path, PurePosixPath
import stat
import sys
import tarfile
import xml.etree.ElementTree as ET
import zipfile


def checksum(stream):
    digest = hashlib.sha256()
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        digest.update(block)
    return digest.hexdigest()


def decode(path):
    return json.loads(path.read_text(encoding="utf-8"))


def verify_members(members, open_member, prefix, expected):
    names = set()
    for name, size, mode, member in members:
        relative = PurePosixPath(name).relative_to(prefix)
        assert ".." not in relative.parts and not relative.is_absolute(), name
        key = relative.as_posix()
        assert key not in names, name
        assert size == expected[key]["size"] and mode == int(expected[key]["mode"], 8), name
        with open_member(member) as stream:
            assert checksum(stream) == expected[key]["sha256"], name
        names.add(key)
    assert names == set(expected), names ^ set(expected)


def verify_archive(path, prefix, expected):
    if path.suffix == ".zip":
        with zipfile.ZipFile(path) as archive:
            members = archive.infolist()
            assert all(stat.S_ISREG(item.external_attr >> 16) for item in members)
            verify_members(
                [(item.filename, item.file_size, stat.S_IMODE(item.external_attr >> 16), item) for item in members],
                archive.open, prefix, expected,
            )
        return
    with tarfile.open(path) as archive:
        members = archive.getmembers()
        assert all(item.isfile() and item.uid == item.gid == 0 for item in members)
        verify_members(
            [(item.name, item.size, item.mode, item) for item in members],
            archive.extractfile, prefix, expected,
        )


def verify(root, source_revision, license_path):
    artifacts = root / "artifacts"
    identity = decode(artifacts / "distribution.json")
    assert identity["sourceRevision"] == source_revision
    assert identity["signature"] == "unsigned-private-development"
    lines = (artifacts / "SHA256SUMS").read_text(encoding="utf-8").splitlines()
    artifact_names = {item["path"] for item in identity["artifacts"]}
    assert len(lines) == len(artifact_names) + 1
    assert {line[66:] for line in lines} == artifact_names | {"distribution.json"}
    for line in lines:
        with (artifacts / line[66:]).open("rb") as stream:
            assert checksum(stream) == line[:64], line[66:]

    stage_count = 0
    for rid in identity["rids"]:
        for product in ("runtime", "cli"):
            stage = root / product / rid
            metadata = decode(stage / "distribution.json")
            assert metadata["sourceRevision"] == source_revision
            assert metadata["product"] == product and metadata["rid"] == rid
            assert (stage / "LICENSE").read_bytes() == license_path.read_bytes()
            expected = {item["path"]: item for item in metadata["files"]}
            assert set(expected) == {
                p.relative_to(stage).as_posix() for p in stage.rglob("*")
                if p.is_file() and p != stage / "distribution.json"
            }
            for name, record in expected.items():
                file = stage / name
                assert not file.is_symlink() and file.stat().st_size == record["size"], name
                with file.open("rb") as stream:
                    assert checksum(stream) == record["sha256"], name
            suffix = ".exe" if rid.startswith("win-") else ""
            if product == "cli":
                assert not metadata["portal"]
                assert not (stage / "console").exists()
                graph = decode(stage / "confluxor.dependencies.json")
                assert graph["projects"] == [f"confluxor/{identity['version']}"]
                assert all(item["type"] in {"runtimepack", "apphost"} for item in graph["packages"])
                assert (stage / f"confluxor{suffix}").is_file()
            else:
                for assembly in ("Confluxor.Worker", "host/ConfluxorHost", "database/DatabaseOperations"):
                    graph = decode(stage / f"{assembly}.dependencies.json")
                    assert graph["runtimeTarget"].endswith(f"/{rid}")
                    assert any(item["name"] == "Npgsql" and item["notices"] for item in graph["packages"])
                    assert (stage / f"{assembly}{suffix}").is_file()
                assert (stage / "console" / "index.html").is_file() == metadata["portal"]
            if not suffix:
                launch = "confluxor" if product == "cli" else "Confluxor.Worker"
                assert int(expected[launch]["mode"], 8) == 0o755
            manifest = stage / "distribution.json"
            with manifest.open("rb") as stream:
                expected[manifest.name] = {
                    "size": manifest.stat().st_size,
                    "mode": "0644",
                    "sha256": checksum(stream),
                }
            prefix = f"confluxor-{product}-{identity['version']}-{rid}"
            archive = artifacts / (prefix + (".zip" if suffix else ".tar.gz"))
            verify_archive(archive, prefix, expected)
            stage_count += 1
    package, = artifacts.glob("*.nupkg")
    with zipfile.ZipFile(package) as archive:
        names = archive.namelist()
        assert "NOTICE" in names and any(name.endswith("/confluxor.dll") for name in names)
        assert not any("Confluxor.Worker" in name or "console/" in name for name in names)
        nuspec, = (name for name in names if name.endswith(".nuspec"))
        metadata = ET.fromstring(archive.read(nuspec)).find("{*}metadata")
        assert metadata.findtext("{*}id") == "Confluxor.Engineer.Cli"
        assert metadata.findtext("{*}version") == identity["version"]
    print(f"Verified {stage_count} portable archives, one NuGet tool, and all {len(lines)} SHA-256 entries.")


if __name__ == "__main__":
    verify(Path(sys.argv[1]), sys.argv[2], Path(__file__).resolve().parents[3] / "LICENSE")
