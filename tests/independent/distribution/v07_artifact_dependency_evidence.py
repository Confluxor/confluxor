"""Reconcile exact private release payload notices with the actual dependency graphs."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys


ROOT = Path(__file__).resolve().parents[3]
DIGEST = re.compile(r"[0-9a-f]{64}")
NOTICE_SUFFIX = re.compile(r"(?:licen[cs]e|notice|third[-_ ]?party[-_ ]?notices|copyright)(?:\..+)?", re.I)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def unique_fields(pairs):
    fields = dict(pairs)
    require(len(fields) == len(pairs), "Duplicate dependency evidence field.")
    return fields


def read(path):
    return json.loads(path.read_bytes(), object_pairs_hook=unique_fields)


def bind(directory, pin, product, revision):
    manifest = directory / "distribution.json"
    require(DIGEST.fullmatch(pin) and hashlib.sha256(manifest.read_bytes()).hexdigest() == pin,
            "Unverified distribution manifest.")
    data = read(manifest)
    require(data["product"] == product and data["sourceRevision"] == revision, "Wrong release payload.")
    files = {row["path"]: row for row in data["files"]}
    require(len(files) == len(data["files"]), "Duplicate distribution path.")
    return files


def verified_file(directory, files, name):
    file = directory / name
    expected = files[name]
    require(file.is_absolute() and file.resolve(strict=True) == file and file.is_relative_to(directory)
            and file.is_file() and file.stat().st_size == expected["size"] and expected["size"] > 0,
            "Missing, empty or redirected dependency evidence.")
    require(hashlib.sha256(file.read_bytes()).hexdigest() == expected["sha256"], "Changed dependency evidence.")
    return file


def check_notices(directory, files, packages, owner, prefix, identity, expected_path):
    declared = set()
    for package in packages:
        notices = package["notices"]
        require(package["license"] and notices, f"Undeclared license or notice for {identity(package)}.")
        for notice in notices:
            short = Path(notice)
            require(short.parent.as_posix() == expected_path(package) and NOTICE_SUFFIX.fullmatch(short.name)
                    and notice not in declared, "Unowned or repeated notice path.")
            declared.add(notice)
            verified_file(directory, files, str(owner / notice))
    actual = {name for name in files if name.startswith(prefix)}
    require(actual == {str(owner / path) for path in declared}, "Undeclared or missing notice in payload.")


def dotnet_graph(directory, files, base, assembly, rid):
    expected = read(verified_file(directory, files, str(base / f"{assembly}.deps.json")))
    inventory = read(verified_file(directory, files, str(base / f"{assembly}.dependencies.json")))
    require(expected["runtimeTarget"]["name"] == inventory["runtimeTarget"] and
            inventory["runtimeTarget"].endswith(f"/{rid}"), "Runtime dependency target mismatch.")
    packages = inventory["packages"]
    def identity(package):
        return f"{package['name']}/{package['version']}"

    reported = {identity(package): package["type"] for package in packages if package["type"] != "apphost"}
    resolved = {key.removeprefix("runtimepack."): row["type"] for key, row in expected["libraries"].items()
                if row["type"] in ("package", "runtimepack")}
    require(reported == resolved and len({identity(entry) for entry in packages}) == len(packages),
            "Selected .NET graph differs from the published runtime.")
    require(inventory["projects"] == sorted(key for key, row in expected["libraries"].items()
                                             if row["type"] == "project"), "Resolved project reference mismatch.")
    require(all(DIGEST.fullmatch(package["archiveSha256"]) for package in packages), "Missing NuGet archive identity.")
    require(not inventory["nugetAuditMessages"], "Published NuGet graph carries unresolved audit diagnostics.")
    check_notices(directory, files, packages, base, str(base / "third-party") + "/", identity,
                  lambda entry: f"third-party/{entry['name'].lower()}/{entry['version']}")


def portal_graph(directory, files, locked):
    inventory = read(verified_file(directory, files, "console/portal.dependencies.json"))
    packages = inventory["packages"]
    observed = {p["name"]: (p["version"], p["license"], p["integrity"]) for p in packages}
    expected = {name.removeprefix("node_modules/"): (p["version"], p["license"], p["integrity"])
                for name, p in locked["packages"].items() if name and not p.get("dev")}
    require(observed == expected and len(observed) == len(packages), "Portal production lock graph differs.")
    check_notices(directory, files, packages, Path("console"), "console/third-party/", lambda entry: entry["name"],
                  lambda entry: f"third-party/{entry['name']}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cli", type=Path, required=True)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--cli-pin", required=True)
    parser.add_argument("--runtime-pin", required=True)
    parser.add_argument("--source", required=True)
    args = parser.parse_args()
    require(re.fullmatch("[0-9a-f]{40}", args.source), "Require a full exact product source.")
    if not args.cli.is_dir() or not args.runtime.is_dir():
        return 77
    cli, runtime = args.cli.resolve(strict=True), args.runtime.resolve(strict=True)
    cli_files = bind(cli, args.cli_pin, "cli", args.source)
    runtime_files = bind(runtime, args.runtime_pin, "runtime", args.source)
    rid = read(runtime / "distribution.json")["rid"]
    dotnet_graph(cli, cli_files, Path("."), "confluxor", rid)
    print("PASS published CLI dependency identities and exact notices match the runtime graph")
    for base, assembly in ((".", "Confluxor.Worker"), ("host", "ConfluxorHost"), ("database", "DatabaseOperations")):
        dotnet_graph(runtime, runtime_files, Path(base), assembly, rid)
    print("PASS Worker host and database dependency identities and notices match their published graphs")
    lock = subprocess.check_output(["git", "show", args.source + ":frontend/portal/package-lock.json"], cwd=ROOT)
    portal_graph(runtime, runtime_files, json.loads(lock, object_pairs_hook=unique_fields))
    print("PASS portal package identities and exact notices match the product source lock")
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, KeyError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"Artifact evidence refused: {error}")
