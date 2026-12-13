#!/usr/bin/env python3
"""Verify the installed macOS Docker executor with a disposable privilege-refusal check."""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import platform
import re
import shutil
import stat
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[3]
INSTALLATION = Path("/Applications/Confluxor")
PROJECT = ROOT / "tests/independent/distribution/InstalledExecutorPrivilege/InstalledExecutorPrivilege.csproj"
DIGEST = re.compile(r"[0-9a-f]{64}")
OWNERSHIP = "label=org.orchestrix.build.owner"
PASS = "PASS installed executor refuses UID elevation, strips capabilities and credentials, and exposes no host mount or engine socket"


def need(condition, error):
    if not condition:
        raise RuntimeError(error)


def identity(path, owner, kind):
    need(path.is_absolute() and path.resolve(strict=True) == path, "A fixture input is absent or redirected.")
    value = path.lstat()
    need(kind(value.st_mode) and value.st_uid == owner and not stat.S_IMODE(value.st_mode) & 0o022,
         "Unverified fixture input ownership or type.")
    return value


def digest(path):
    with path.open("rb") as handle:
        return hashlib.file_digest(handle, "sha256").hexdigest()


def fields(entries):
    result = dict(entries)
    need(len(result) == len(entries), "Duplicate verification manifest field.")
    return result


def read_manifest(path, pin, owner, maximum):
    state = identity(path, owner, stat.S_ISREG)
    need(state.st_nlink == 1 and 0 < state.st_size <= maximum and DIGEST.fullmatch(pin),
         "Invalid guarded manifest length or identity.")
    data = path.read_bytes()
    need(hashlib.sha256(data).hexdigest() == pin, "Independent manifest pin mismatch.")
    return json.loads(data, object_pairs_hook=fields)


def installed_assets(pin):
    identity(INSTALLATION, 0, stat.S_ISDIR)
    manifest = read_manifest(INSTALLATION / "distribution.json", pin, 0, 1024 * 1024)
    need(manifest["product"] == "runtime" and manifest["rid"] == "osx-arm64" and
         manifest["schemaVersion"] == 1 and re.fullmatch(r"[a-f0-9]{40}", manifest["sourceRevision"]),
         "Expected the installed Apple Silicon runtime manifest.")
    assets = {}
    for row in manifest["files"]:
        name = row["path"]
        relative = PurePosixPath(name)
        need(relative.parts and relative.as_posix() == name and not relative.is_absolute() and
             ".." not in relative.parts and name not in assets and DIGEST.fullmatch(row["sha256"]),
             "Installed payload contains an ambiguous manifest entry.")
        file = INSTALLATION.joinpath(*relative.parts)
        state = identity(file, 0, stat.S_ISREG)
        need(state.st_nlink == 1 and state.st_size == row["size"] and digest(file) == row["sha256"],
             "Installed runtime bytes differ from the independently pinned payload.")
        assets[name] = row["sha256"]
    need({"Confluxor.Worker.dll", "Confluxor.Core.dll"} <= assets.keys(), "Missing installed executor assemblies.")
    return manifest["sourceRevision"], assets


def load_config(path, pin):
    approved = read_manifest(path, pin, os.getuid(), 65536)["verification"]
    need(approved["backend"] == "docker" and approved["containmentApproved"] is True and
         re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._/:-]*@sha256:[a-f0-9]{64}", approved["image"]) and
         re.fullmatch(r"[a-zA-Z0-9:_-]{8,128}", approved["engineId"]),
         "The verification policy does not authorize an exact disposable local Docker backend.")
    keys = ("dockerExecutable", "dockerSocket", "engineId", "image")
    return {key: approved[key] for key in keys}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime-manifest-sha256", required=True)
    parser.add_argument("--verification", required=True, type=Path)
    parser.add_argument("--verification-sha256", required=True)
    args = parser.parse_args()

    need(platform.system() == "Darwin" and platform.machine() == "arm64" and os.getuid() != 0 and
         os.getuid() == os.geteuid(), "Requires the ordinary Apple Silicon macOS account.")
    dotnet = shutil.which("dotnet")
    need(dotnet is not None, "The repository .NET SDK must already be installed.")
    revision, assets = installed_assets(args.runtime_manifest_sha256)
    config = load_config(args.verification, args.verification_sha256)
    executable, socket = (Path(config[key]) for key in ("dockerExecutable", "dockerSocket"))
    tool = identity(executable, executable.stat().st_uid, stat.S_ISREG)
    need(tool.st_uid in (0, os.getuid()) and tool.st_mode & stat.S_IXUSR and tool.st_nlink == 1,
         "The pinned Docker executable is not a trusted local executable.")
    socket_file = identity(socket, os.getuid(), stat.S_ISSOCK)
    tool_hash = digest(executable)

    os.umask(0o077)
    scratch = Path(tempfile.mkdtemp(prefix="confluxor-installed-executor-", dir="/private/tmp"))
    scratch_identity = scratch.stat()
    try:
        docker_config = scratch / "docker-config"
        docker_config.mkdir(mode=0o700)
        config.update(workerSha256=assets["Confluxor.Worker.dll"], coreSha256=assets["Confluxor.Core.dll"])
        (scratch / "probe.json").write_text(json.dumps(config, sort_keys=True))

        def check_engine(*command):
            result = subprocess.run([str(executable), "--config", str(docker_config), "--host", "unix://" + str(socket),
                                     *command], env={}, cwd=scratch, capture_output=True, text=True, timeout=8)
            need(result.returncode == 0, "The pinned disposable Docker engine or image is unavailable.")
            return result.stdout.strip()

        def ready_engine():
            need(check_engine("info", "--format", "{{.ID}} {{.OSType}}") == config["engineId"] + " linux",
                 "The approved local engine identity differs.")
            needed = check_engine("image", "inspect", "--format", "{{.Os}} {{.Architecture}}", config["image"])
            need(needed == "linux arm64", "The cached approved check image is unavailable for ARM64.")
            need(check_engine("ps", "-aq", "--filter", OWNERSHIP) == "",
                 "An executor already has ownership on this engine. Stop without interfering with active work.")

        ready_engine()
        target = scratch / "artifacts"
        env = {"PATH": os.environ.get("PATH", os.defpath), "HOME": os.environ["HOME"],
               "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false"}
        build = subprocess.run([dotnet, "build", "-c", "Release", "-m:1", "--disable-build-servers",
                                "--artifacts-path", str(target), str(PROJECT)], cwd=ROOT, env=env,
                               capture_output=True, text=True, timeout=90)
        (scratch / "build.log").write_text(build.stdout + build.stderr)
        # The build arguments contain only the repository project and disposable paths.
        print(build.stdout + build.stderr, end="", flush=True)
        print(f"Installed privilege witness build exit: {build.returncode}", flush=True)
        need(build.returncode == 0, "The allowed installed-reference witness did not build.")

        assembly = target / "bin/InstalledExecutorPrivilege/release/InstalledExecutorPrivilege.dll"
        need(assembly.is_file(), "Missing witness executable after build.")
        for binary in assembly.parent.glob("*.dll"):
            if binary == assembly:
                continue
            need(binary.name in assets and digest(binary) == assets[binary.name],
                 "Witness would load a different assembly from the installed runtime.")
        ready_engine()
        child_env = {"DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false",
                     **dict.fromkeys(("AWS_ACCESS_KEY_ID", "GITHUB_TOKEN", "CONFLUXOR_WORK_SOURCE_TOKEN_V09"),
                                     "disposable-canary")}
        executed = subprocess.run([dotnet, str(assembly), str(scratch)], cwd=scratch, env=child_env,
                                  capture_output=True, text=True, timeout=55)
        (scratch / "probe.log").write_text(executed.stdout + executed.stderr)
        print(f"Installed privilege witness process exit: {executed.returncode}", flush=True)
        need(executed.returncode == 0 and executed.stdout.splitlines() == [PASS] and not executed.stderr,
             "The exact platform probe did not satisfy containment and cleanup.")
        ready_engine()
        need((revision, assets) == installed_assets(args.runtime_manifest_sha256) and
             load_config(args.verification, args.verification_sha256) == {key: config[key] for key in
                 ("dockerExecutable", "dockerSocket", "engineId", "image")} and
             os.path.samestat(tool, identity(executable, tool.st_uid, stat.S_ISREG)) and digest(executable) == tool_hash and
             os.path.samestat(socket_file, identity(socket, os.getuid(), stat.S_ISSOCK)),
             "Installed or fixture identity changed during verification.")
        need(os.path.samestat(scratch_identity, identity(scratch, os.getuid(), stat.S_ISDIR)),
             "Disposable scratch custody changed.")
        shutil.rmtree(scratch)
        print(PASS)
        print("V09 installed executor privilege refusal: 1 passed, 0 failed, 0 skipped.")
    except Exception as error:
        raise SystemExit(f"Installed executor privilege verification stopped. Private scratch retained at {scratch}. {error}") from None


if __name__ == "__main__":
    main()
