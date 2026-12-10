#!/usr/bin/env python3
"""Exercise extracted Apple Silicon bundles in a disposable directory, without a checkout or SDK."""
import argparse
from contextlib import contextmanager
import hashlib
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import tarfile
import tempfile
import time


def command(arguments, *, cwd, env, **kwargs):
    return subprocess.run(arguments, cwd=cwd, env=env, check=True, text=True, **kwargs)


def extract(archive, destination):
    destination.mkdir()
    with tarfile.open(archive) as stream:
        members = stream.getmembers()
        assert members and all(member.isfile() or member.isdir() for member in members)
        stream.extractall(destination, filter="data")
    return next(destination.iterdir())


def verify_inventory(directory, revision):
    manifest = json.loads((directory / "distribution.json").read_text())
    assert manifest["sourceRevision"] == revision
    assert manifest["signature"] == "unsigned-private-development"
    for item in manifest["files"]:
        file = directory / item["path"]
        assert file.stat().st_size == item["size"]
        with file.open("rb") as content:
            assert hashlib.file_digest(content, "sha256").hexdigest() == item["sha256"]


@contextmanager
def runtime(worker, frames, cwd, env):
    with frames.open("rb") as stdin:
        process = subprocess.Popen([worker, "manage"], cwd=cwd, stdin=stdin, env=env,
                                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        yield process
    finally:
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("artifact_directory", type=Path)
    args = parser.parse_args()
    artifacts = args.artifact_directory.resolve()
    manifest = json.loads((artifacts / "distribution.json").read_text())
    version, revision = manifest["version"], manifest["sourceRevision"]
    for line in (artifacts / "SHA256SUMS").read_text().splitlines():
        expected, name = line.split("  ", 1)
        with (artifacts / name).open("rb") as content:
            assert hashlib.file_digest(content, "sha256").hexdigest() == expected
    print("PASS versioned artifacts and fixture checksum manifest")

    os.umask(0o077)
    with tempfile.TemporaryDirectory(prefix="confluxor-package-smoke-", dir="/private/tmp") as temporary:
        root = Path(temporary)
        home = root / "home"
        home.mkdir()
        env = {"PATH": "/usr/bin:/bin", "HOME": str(home), "DOTNET_CLI_HOME": str(home)}
        cli = extract(artifacts / f"confluxor-cli-{version}-osx-arm64.tar.gz", root / "cli")
        verify_inventory(cli, revision)
        assert not (cli / "console").exists()
        help_output = command([cli / "confluxor", "--help"], cwd=root, env=env, capture_output=True).stdout
        assert "confluxor login" in help_output
        actual = command([cli / "confluxor", "--version"], cwd=root, env=env, capture_output=True).stdout.strip()
        assert actual.startswith(version + "+") and revision in actual
        print("PASS standalone CLI without source, SDK, Node.js or web assets")

        package = artifacts / f"confluxor-runtime-{version}-osx-arm64.tar.gz"
        release = extract(package, root / "runtime")
        verify_inventory(release, revision)
        worker = release / "Confluxor.Worker"
        command([release / "host/ConfluxorHost", "check"], cwd=root, env=env, capture_output=True)
        onboarding = (release / "onboarding.html").read_text()
        assert "Connect to an existing installation" in onboarding and "Run a local installation" in onboarding
        print("PASS packaged configuration probe and both onboarding paths")

        state = root / "operator-state"
        state.mkdir()
        marker = state / "preserved.txt"
        marker.write_text("retained\n")
        frames = state / "grants"
        frames.write_text(secrets.token_hex(32) + "\n" + secrets.token_hex(32) + "\n")
        certificate, key = state / "tls.pem", state / "tls.key"
        command(["/usr/bin/openssl", "req", "-x509", "-newkey", "rsa:2048", "-sha256", "-nodes", "-days", "1",
                 "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1",
                 "-keyout", key, "-out", certificate], cwd=root, env=env, capture_output=True)
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            port = listener.getsockname()[1]
        env.update({"CONFLUXOR_MANAGEMENT_" + key: str(value) for key, value in {
            "PORT": port, "CREDENTIAL_BACKEND": "stdin", "CERT_PEM": certificate, "KEY_PEM": key,
            "PROBE_CA_PEM": certificate, "STATE_DIR": state, "PORTAL": "disabled",
            "ADMISSION": "disabled", "DISPATCH": "disabled", "PUBLICATION": "disabled",
        }.items()})
        for attempt in range(2):
            if attempt:
                shutil.rmtree(root / "runtime")
                assert extract(package, root / "runtime") == release
            with runtime(worker, frames, root, env) as process:
                deadline = time.monotonic() + 15
                while time.monotonic() < deadline and process.poll() is None:
                    if subprocess.run([worker, "ready"], cwd=root, env=env, check=False).returncode == 0:
                        break
                    time.sleep(0.2)
                else:
                    raise RuntimeError(f"Installed management runtime did not become TLS-ready ({process.poll()=})")
            assert process.returncode == 0
            assert subprocess.run([worker, "ready"], cwd=root, env=env, check=False).returncode == 1
        print("PASS installed runtime start, TLS readiness, stop, reinstall and restart")
        shutil.rmtree(root / "runtime")
        shutil.rmtree(root / "cli")
        assert marker.read_text() == "retained\n" and frames.exists() and key.exists()
        print("PASS staged removal preserves data and credential fixture")


if __name__ == "__main__":
    main()
