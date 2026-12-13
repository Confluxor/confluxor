#!/usr/bin/env python3
"""Exercise pre-credential refusals in an exact standalone installed CLI."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import socket
import subprocess
import tempfile

INSTALLATION = Path("/usr/local/lib/confluxor/cli")
BUILD = "6254c888-8412-4e14-8439-878df72f01d2"
TASK = "798e8c26-9032-4fef-913d-b8336c008a00"
WORKSPACE = "51ad5c33-aeaa-4db6-beb5-f743f4b65d55"


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest-sha256", required=True)
    args = parser.parse_args()
    require(platform.system() == "Darwin" and platform.machine() == "arm64" and os.getuid() != 0,
            "The qualification fixture requires the ordinary Apple Silicon macOS user.")
    manifest = INSTALLATION / "distribution.json"
    binary = INSTALLATION / "confluxor"
    require(INSTALLATION.resolve() == INSTALLATION and manifest.resolve() == manifest and binary.resolve() == binary,
            "The standalone installation and its identity files must be direct paths.")
    require(re.fullmatch(r"[0-9a-f]{64}", args.manifest_sha256) and digest(manifest) == args.manifest_sha256,
            "The installed CLI manifest differs from the independently pinned artifact.")
    metadata = json.loads(manifest.read_text())
    records = [row for row in metadata["files"] if row["path"] == "confluxor"]
    require(metadata["product"] == "cli" and metadata["rid"] == "osx-arm64" and not metadata["portal"] and
            len(records) == 1 and digest(binary) == records[0]["sha256"], "The verified standalone client payload is missing.")

    with tempfile.TemporaryDirectory(prefix="confluxor-v07-cli-refusals-", dir="/private/tmp") as directory, \
            socket.socket() as network_witness:
        network_witness.bind(("127.0.0.1", 0))
        network_witness.listen()
        network_witness.setblocking(False)
        port = network_witness.getsockname()[1]
        env = {"PATH": "/usr/bin:/bin", "HOME": directory, "DOTNET_CLI_HOME": directory,
               "DOTNET_ROOT": directory + "/unavailable-sdk"}
        exact = subprocess.run([binary, "--version"], cwd=directory, env=env, capture_output=True,
                               text=True, timeout=5, check=True)
        require(exact.stdout.strip() == metadata["version"] + "+" + metadata["sourceRevision"],
                "The running CLI revision differs from its verified manifest.")

        def refusal(label, command, code=2, status="invalid-or-unavailable", http=0, close_input=False):
            with subprocess.Popen([binary, *command], cwd=directory, env=env, stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True) as child:
                if close_input:
                    child.stdin.close()
                try:
                    exited = child.wait(timeout=5)
                    output = child.stdout.read()
                    errors = child.stderr.read()
                except subprocess.TimeoutExpired:
                    child.kill()
                    child.wait()
                    raise RuntimeError(label + " awaited credentials or contacted the listener.") from None
            require(exited == code and not errors and json.loads(output) ==
                    {"version": 1, "status": status, "httpStatus": http, "data": None}, label)
            witness = network_witness.getsockname()
            try:
                connection, _ = network_witness.accept()
            except BlockingIOError:
                pass
            else:
                connection.close()
                raise RuntimeError(f"{label}: refused command still connected to {witness[0]}.")
            print("PASS " + label)

        public_anchor = Path(directory) / "fixture-ca.pem"
        subprocess.run(["/usr/bin/openssl", "req", "-x509", "-newkey", "rsa:2048",
                        "-nodes", "-days", "1", "-subj", "/CN=Confluxor V07 fixture",
                        "-keyout", str(Path(directory) / "fixture-only.key"), "-out", str(public_anchor)],
                       cwd=directory, env=env, capture_output=True, timeout=10, check=True)
        origin = ["--origin", f"https://127.0.0.1:{port}"]
        refusal("publication approval requires interactive authorization even with stdin held open",
                [*origin, "--workspace", WORKSPACE, "--token-stdin", "--json", "candidate", "approve", TASK, BUILD],
                code=5, status="interactive-approval-required", http=403)
        refusal("plain HTTP management origin refuses before credential input",
                ["--origin", f"http://127.0.0.1:{port}", "--token-stdin", "--json", "platform", "capabilities"])
        refusal("an explicit private trust root cannot be selected for a hostname alias",
                ["--loopback-ca", str(public_anchor), "--origin", f"https://localhost:{port}",
                 "--token-stdin", "--json", "platform", "capabilities"])
        refusal("an empty credential stream never contacts the authenticated management API",
                [*origin, "--token-stdin", "--json", "platform", "capabilities"], close_input=True)
    print("V07 installed CLI refusals: 4 passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    main()
