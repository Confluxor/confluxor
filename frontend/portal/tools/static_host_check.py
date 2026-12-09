"""Verify static hosting through a separately built Worker proposal in a disposable profile."""
import argparse
from contextlib import closing
from hashlib import sha256
import http.client
import json
import os
from pathlib import Path
import secrets
import shutil
import signal
import socket
import ssl
import subprocess
import tempfile
import sys
import time
from uuid import uuid4


def run(binary, dist):
    with tempfile.TemporaryDirectory(prefix="orchestrix-console-host-", dir="/private/tmp" if sys.platform == "darwin" else None) as workspace:
        root = Path(workspace).resolve()
        state = root / "state"
        state.mkdir(mode=0o700)
        cert, key = root / "cert.pem", root / "key.pem"
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                        "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1",
                        "-keyout", str(key), "-out", str(cert)], check=True, capture_output=True)
        key.chmod(0o600)
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            port = listener.getsockname()[1]
        tls = ssl.create_default_context(cafile=str(cert))
        reader, submitter = secrets.token_hex(32), secrets.token_hex(32)
        base = {"CREDENTIAL_BACKEND": "environment", "READ_TOKEN": reader, "SUBMIT_TOKEN": submitter,
                "PORT": str(port), "CERT_PEM": str(cert), "KEY_PEM": str(key), "STATE_DIR": str(state), "POLL_MS": "250"}

        def request(path, method="GET", token=None, host=None):
            headers = {}
            if token:
                headers["Authorization"] = "Bearer " + token
            if host:
                headers["Host"] = host
            with closing(http.client.HTTPSConnection("127.0.0.1", port, context=tls, timeout=3)) as conn:
                conn.request(method, path, headers=headers)
                result = conn.getresponse()
                return result.status, {key.lower(): val for key, val in result.getheaders()}, result.read(2_097_153)

        def controlled(settings, exercise):
            env = {"PATH": os.environ["PATH"], "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false",
                   **{"ORCHESTRIX_MANAGEMENT_" + name: value for name, value in (base | settings).items()}}
            with subprocess.Popen([shutil.which("dotnet"), str(binary), "manage"], cwd=root, env=env,
                                  stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT) as worker:
                try:
                    deadline = time.monotonic() + 15
                    while time.monotonic() < deadline:
                        if worker.poll() is not None:
                            diagnostic = worker.stdout.read().decode(errors="replace").splitlines()
                            raise RuntimeError("Disposable Worker exited before readiness: " + " ".join(diagnostic[:4]))
                        try:
                            if request("/health/ready")[0] == 200:
                                break
                        except (ConnectionError, OSError):
                            pass
                        time.sleep(0.1)
                    else:
                        raise RuntimeError("Disposable Worker readiness deadline")
                    exercise()
                finally:
                    if worker.poll() is None:
                        worker.terminate()
                        try:
                            worker.wait(timeout=20)
                        except subprocess.TimeoutExpired:
                            worker.kill()
                            worker.wait(timeout=5)
                            raise

        check = str(uuid4())

        def portal():
            page, headers, body = request("/console/admin")
            assert page == 200 and body == (dist / "index.html").read_bytes()
            assert headers.get("cache-control") == "no-store"
            csp = headers["content-security-policy"]
            assert "default-src 'none'" in csp and "frame-ancestors 'none'" in csp
            assert "unsafe-inline" not in csp and "unsafe-eval" not in csp
            assert request("/console/user/" + str(uuid4()) + "/runs/" + str(uuid4()) + "/" + str(uuid4()))[0] == 200
            assert request("/console/admin/unapproved")[0] == 404
            assert request("/console/assets/index.html")[0] == 404
            assert request("/console/registration")[0] == 404
            assert request("/console/admin", host="other.invalid:" + str(port))[0] == 400
            for asset in (dist / "assets").iterdir():
                status, asset_headers, content = request("/console/assets/" + asset.name)
                assert status == 200 and sha256(content).digest() == sha256(asset.read_bytes()).digest()
                assert "immutable" in asset_headers["cache-control"] and asset_headers["x-content-type-options"] == "nosniff"
            assert request("/")[2] == body
            assert request("/console/platform/overview")[2] == body
            assert request("/dashboard.js")[0] == 404 and request("/team")[0] == 404
            assert request("/console/admin/" + str(uuid4()) + "/setup")[0] == 200
            path = "/api/v1/tasks/" + check
            assert request(path, "PUT", reader)[0] == 403
            assert request(path, "GET", reader)[0] == 404
            assert request(path, "PUT", submitter)[0] == 202
            deadline = time.monotonic() + 5
            while time.monotonic() < deadline:
                status, _, result = request(path, "GET", reader)
                assert status == 200 and json.loads(result)["id"] == check
                if json.loads(result)["state"] == "completed":
                    break
                time.sleep(0.1)
            else:
                raise AssertionError("Queue diagnostic did not reach its persisted terminal state")

        def api_only():
            for path in ("/", "/console/admin", "/console/user", "/console/registration",
                         "/console/callback", "/console/assets/" + next((dist / "assets").iterdir()).name):
                assert request(path)[0] == 404
            status, _, result = request("/api/v1/tasks/" + check, token=reader)
            assert status == 200 and json.loads(result)["state"] == "completed"

        controlled({"PORTAL": "operations", "CONSOLE_ASSETS": str(dist)}, portal)
        controlled({"PORTAL": "disabled", "CONSOLE_ASSETS": str(dist),
                    "CONSOLE_REGISTRATION": str(root / "unavailable-registration.json")}, api_only)
        print("Static Worker proposal: 2 scenarios passed, 0 failed, 0 skipped.")


def stop(_signum, _frame):
    signal.signal(signal.SIGINT, signal.SIG_IGN)
    signal.signal(signal.SIGTERM, signal.SIG_IGN)
    raise InterruptedError("Static hosting verification interrupted")


if __name__ == "__main__":
    signal.signal(signal.SIGINT, stop)
    signal.signal(signal.SIGTERM, stop)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("worker", type=Path)
    parser.add_argument("assets", type=Path)
    args = parser.parse_args()
    run(args.worker.resolve(strict=True), args.assets.resolve(strict=True))
