"""Exercise a staged Confluxor CLI against a disposable pinned HTTPS export fixture."""

import base64
import hashlib
import hmac
import http.server
import json
from pathlib import Path
import secrets
import shutil
import ssl
import struct
import subprocess
import sys
import tempfile
import threading
import uuid


def certificate(openssl, root, name):
    pem = root / (name + ".pem")
    key = root / (name + ".key")
    subprocess.run(
        [openssl, "req", "-x509", "-newkey", "rsa:3072", "-nodes", "-days", "1",
         "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1",
         "-addext", "basicConstraints=critical,CA:TRUE",
         "-addext", "keyUsage=critical,digitalSignature,keyCertSign,cRLSign",
         "-addext", "extendedKeyUsage=serverAuth", "-out", str(pem), "-keyout", str(key)],
        stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        check=True, timeout=15,
    )
    pem.chmod(0o600)
    key.chmod(0o600)
    return pem, key


def verify(cli, scratch):
    dotnet = shutil.which("dotnet")
    openssl = shutil.which("openssl")
    if None in (dotnet, openssl) or not cli.is_file() or not scratch.is_dir():
        raise RuntimeError("Provide an isolated build of the CLI, private scratch, dotnet and OpenSSL.")

    workspace, operation = uuid.uuid4(), uuid.uuid4()
    membership = f"/api/v1/workspaces/{workspace}/membership"
    route = f"/api/v1/workspaces/{workspace}/engineering/intents/{operation}/candidate/export"
    bearer = secrets.token_hex(32)
    changed = b"docs/getting-started/help.md"
    before, after = b"old help\n", b"new help\n"
    diff = (struct.pack("<iiB", 1, 1, len(changed)) + changed +
            struct.pack("<i", len(before)) + before + struct.pack("<i", len(after)) + after)
    export = {
        "version": 1,
        "baseCommit": "a" * 40,
        "baseTree": "b" * 40,
        "fileMode": "100644",
        "reportDigest": "A" * 64,
        "evidence": {
            "run": str(uuid.uuid4()),
            "taskRevision": "fixture-revision",
            "changedFiles": [changed.decode()],
            "diffDigest": hashlib.sha256(diff).hexdigest().upper(),
        },
        "diff": base64.b64encode(diff).decode(),
    }
    requests = []

    class Handler(http.server.BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def do_GET(self):
            if not hmac.compare_digest(self.headers.get("Authorization", ""), "Bearer " + bearer):
                self.send_error(401)
                return
            if self.path not in (membership, route):
                self.send_error(404)
                return
            requests.append(self.path)
            body = b"{}" if self.path == membership else json.dumps(export).encode()
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *_):
            pass

    with tempfile.TemporaryDirectory(dir=scratch) as temporary:
        trust, key = certificate(openssl, Path(temporary), "export")
        unrelated, _ = certificate(openssl, Path(temporary), "unrelated")
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.minimum_version = ssl.TLSVersion.TLSv1_2
        tls.load_cert_chain(trust, key)
        with http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
            server.socket = tls.wrap_socket(server.socket, server_side=True)
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()

            def request(anchor):
                completed = subprocess.run(
                    [dotnet, str(cli), "--loopback-ca", str(anchor), "--origin",
                     f"https://127.0.0.1:{server.server_port}/", "--workspace", str(workspace),
                     "--token-stdin", "--json", "run", "export-intent", str(operation)],
                    input=bearer + "\n", capture_output=True, text=True, timeout=25,
                )
                return completed.returncode, json.loads(completed.stdout)

            try:
                code, result = request(trust)
                assert code == 0 and result["httpStatus"] == 200 and result["data"] == export
                received = base64.b64decode(result["data"]["diff"], validate=True)
                assert received == diff, "CLI changed the reviewed bytes"
                assert requests == [membership, route], "CLI did not first validate membership"
                code, result = request(unrelated)
                assert code != 0 and result["data"] is None, "Unrelated anchor allowed export"
                assert requests == [membership, route], "Untrusted TLS connection reached an HTTP route"
            finally:
                server.shutdown()
                thread.join(timeout=5)
                if thread.is_alive():
                    raise RuntimeError("Disposable HTTPS fixture did not stop.")
    print("Pinned CLI export TLS: 5 passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit("usage: test_cli_export_tls.py <staged confluxor.dll> <private fixture directory>")
    verify(Path(sys.argv[1]).resolve(strict=True), Path(sys.argv[2]).resolve(strict=True))
