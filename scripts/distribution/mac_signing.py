#!/usr/bin/env python3
"""Developer ID signing and notarisation of the macOS release. See docs/deployment/macos-signing.md."""

import argparse
import hashlib
import json
import os
import plistlib
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DOTNET_ENTITLEMENTS = ROOT / "deploy/distribution/native/dotnet.entitlements"
MACH_O = (b"\xcf\xfa\xed\xfe", b"\xca\xfe\xba\xbe")


def execute(*command):
    return subprocess.run([str(part) for part in command], check=True, stdout=subprocess.PIPE, text=True).stdout


def header(path):
    with path.open("rb") as stream:
        return stream.read(16)


def sign_tree(root, identity, run=execute):
    """Sign every Mach-O file below root with the hardened runtime, inner files before their app bundle."""
    root = Path(root)
    bundles = sorted(root.rglob("*.app"), key=lambda path: len(path.parts), reverse=True)
    # Signing a bundle signs its main executable, so that file is not signed on its own.
    main = {bundle / "Contents/MacOS" /
            plistlib.loads((bundle / "Contents/Info.plist").read_bytes())["CFBundleExecutable"] for bundle in bundles}
    files = sorted((path for path in root.rglob("*")
                    if path.is_file() and not path.is_symlink() and path not in main and header(path)[:4] in MACH_O),
                   key=lambda path: (-len(path.parts), path.as_posix()))
    options = ["--force", "--options", "runtime", "--sign", identity]
    if identity != "-":
        options.append("--timestamp")
    for path in [*files, *bundles]:
        # A .NET program is an executable beside its managed assembly. Only these may compile code at run time.
        managed = path.is_file() and header(path)[12:16] == b"\x02\0\0\0" and path.with_name(path.name + ".dll").is_file()
        run("/usr/bin/codesign", *options, *(["--entitlements", DOTNET_ENTITLEMENTS] if managed else []), path)
    return [*files, *bundles]


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def write_json(path, value):
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def sign_packages(packages, output, identity, run=execute):
    """Sign copies of the built packages and record the hashes the owner approves for submission."""
    sources = sorted(Path(packages).glob("*.pkg"))
    if not sources:
        raise ValueError(f"no packages in {packages}")
    signed = Path(output) / "signed"
    signed.mkdir(parents=True)
    hashes = {}
    for source in sources:
        target = signed / source.name
        run("/usr/bin/productsign", "--sign", identity, "--timestamp", source, target)
        run("/usr/sbin/pkgutil", "--check-signature", target)
        hashes[source.name] = digest(target)
    write_json(Path(output) / "signed-packages.json", hashes)
    return hashes


def notarize(output, manifest, profile, run=execute):
    """Submit the approved packages to Apple, then staple and assess copies of them."""
    output = Path(output)
    approved = json.loads(Path(manifest).read_text(encoding="utf-8"))
    signed, journal, stapled = output / "signed", output / "submissions", output / "stapled"
    for name, expected in approved.items():
        if not (signed / name).is_file() or digest(signed / name) != expected:
            raise ValueError(f"{name} differs from the approved package")
    journal.mkdir(exist_ok=True)
    stapled.mkdir(exist_ok=True)

    def notary(*command):
        return json.loads(run("/usr/bin/xcrun", "notarytool", *command,
                              "--keychain-profile", profile, "--output-format", "json"))

    for name, expected in approved.items():
        record = journal / f"{name}.json"
        entry = json.loads(record.read_text(encoding="utf-8")) if record.is_file() else {}
        if entry.get("sha256") == expected:
            status = notary("info", entry["id"])["status"]
        else:
            # The identifier is kept before waiting, so an interrupted wait never uploads the package again.
            entry = {"sha256": expected, "id": notary("submit", signed / name)["id"]}
            write_json(record, entry)
            status = notary("wait", entry["id"])["status"]
        write_json(record, {**entry, "status": status})
        if status != "Accepted":
            raise ValueError(f"{name}: notarisation status {status}; submission {entry['id']}")

    final = {}
    for name in approved:
        target = stapled / name
        shutil.copyfile(signed / name, target)
        try:
            run("/usr/bin/xcrun", "stapler", "staple", target)
            run("/usr/bin/xcrun", "stapler", "validate", target)
            run("/usr/sbin/pkgutil", "--check-signature", target)
            run("/usr/sbin/spctl", "--assess", "--type", "install", "--verbose=4", target)
        except BaseException:
            target.unlink()
            raise
        final[name] = digest(target)
    write_json(output / "stapled-packages.json", final)
    return final


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    signing = commands.add_parser("sign-packages", help="sign the built packages with the Developer ID Installer identity")
    signing.add_argument("--packages", required=True, type=Path)
    signing.add_argument("--identity", required=True)
    notary = commands.add_parser("notarize", help="submit the approved packages, staple and assess them")
    notary.add_argument("--approved", required=True, type=Path, help="The approved signed-packages.json")
    notary.add_argument("--keychain-profile", required=True)
    for command in (signing, notary):
        command.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    try:
        sys.path.insert(0, str(ROOT / "scripts"))
        from engineering_custody import verification_checkout, verify
        verification_checkout(ROOT)
        verify(os.environ["CONFLUXOR_ENGINEERING_CUSTODY"], [args.output.absolute()])
        if args.command == "sign-packages":
            sign_packages(args.packages, args.output, args.identity)
            print(args.output / "signed-packages.json")
        else:
            notarize(args.output, args.approved, args.keychain_profile)
            print(args.output / "stapled-packages.json")
    except (KeyError, TypeError, ValueError, OSError, subprocess.CalledProcessError) as failure:
        parser.exit(1, f"error: {failure}\n")


if __name__ == "__main__":
    main()
