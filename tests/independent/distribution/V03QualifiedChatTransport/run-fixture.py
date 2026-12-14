"""Verify production qualified Chat Completions transport on isolated TLS loopback."""
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import shutil
import ssl
import subprocess
import sys
import tempfile
import threading

API = "/v1/chat/completions"
PASS_LINES = (
    "PASS actual TLS qualified chat delivers one bounded tool-free request without ambient credentials or tracing",
    "PASS wrong credential recipient and an otherwise trusted leaf with the wrong pin receive zero prompt bytes",
    "PASS actual method-preserving TLS redirect cannot forward to another local receiver",
    "PASS V03 qualified chat transport (3 checks)",
)


def prepare(root, openssl):
    def run(*arguments):
        subprocess.run([openssl, *arguments], cwd=root, capture_output=True, check=True, timeout=15)

    for name in ("peer", "alternate"):
        run("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-subj", "/CN=127.0.0.1",
            "-days", "1", "-keyout", f"{name}.key", "-out", f"{name}.pem",
            "-addext", "basicConstraints=critical,CA:FALSE", "-addext", "keyUsage=critical,digitalSignature",
            "-addext", "extendedKeyUsage=serverAuth", "-addext", "subjectAltName=IP:127.0.0.1")
        run("verify", "-CAfile", f"{name}.pem", "-verify_ip", "127.0.0.1", f"{name}.pem")


@contextmanager
def listener(tls, requests, redirect=None):
    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        # A refusal must not leak requests, secrets or other protocol details to verification output.
        def log_message(self, *unused):
            pass

        def do_POST(self):
            valid = False
            try:
                expected = {"max_tokens": 8, "messages": [{"role": "user", "content": "Approved synthetic context"}],
                            "model": "fixture-chat-v1", "n": 1, "stream": False}
                length = int(self.headers.get("Content-Length", "0"))
                if 0 < length <= 4096:
                    supplied = json.loads(self.rfile.read(length))
                    valid = (
                        self.path == API and supplied == expected and supplied["stream"] is False
                        and type(supplied["max_tokens"]) is int and type(supplied["n"]) is int
                        and self.headers.get("Authorization") == "Bearer loopback-only-fixture"
                        and all(name not in self.headers for name in ("traceparent", "baggage", "Cookie", "Proxy-Authorization"))
                    )
            except (ValueError, TypeError):
                pass
            requests.append(valid)
            if not valid or redirect is None or len(requests) > 2:
                self.send_response(400)
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            if len(requests) == 2:
                self.send_response(307)
                self.send_header("Location", redirect)
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            body = json.dumps({"object": "chat.completion", "model": "fixture-chat-v1",
                               "choices": [{"finish_reason": "stop", "message":
                                            {"role": "assistant", "content": "deterministic outcome"}}],
                               "usage": {"prompt_tokens": 4, "completion_tokens": 2, "total_tokens": 6}}).encode()
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        server.socket = tls.wrap_socket(server.socket, server_side=True)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            yield server.server_port
        finally:
            server.shutdown()
            thread.join(timeout=5)
            if thread.is_alive():
                raise RuntimeError("Could not stop the owned disposable TLS fixture.")


def main():
    if len(sys.argv) != 2 or not Path(sys.argv[1]).is_file():
        raise SystemExit("Supply the exact built fixture assembly.")
    dotnet, openssl = shutil.which("dotnet"), shutil.which("openssl")
    if not dotnet or not openssl:
        raise SystemExit(77)
    os.umask(0o077)
    trap_requests, requests = [], []
    with tempfile.TemporaryDirectory(prefix="confluxor-qualified-chat-", dir="/private/tmp" if sys.platform == "darwin" else None) as temporary:
        root = Path(temporary).resolve(strict=True)
        prepare(root, openssl)
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.minimum_version = ssl.TLSVersion.TLSv1_2
        tls.load_cert_chain(root / "peer.pem", root / "peer.key")
        with listener(tls, trap_requests) as trap:
            with listener(tls, requests, f"https://127.0.0.1:{trap}{API}") as receiver:
                result = subprocess.run([dotnet, str(Path(sys.argv[1]).resolve(strict=True)), str(root), str(receiver), str(trap)],
                                        capture_output=True, text=True, timeout=45)
        if result.returncode != 0:
            sys.stderr.write(result.stderr)
            print(f"Fixture observed approved requests={requests.count(True)}, invalid requests={requests.count(False)}, "
                  f"redirected requests={len(trap_requests)}", file=sys.stderr)
            return 1
        if tuple(result.stdout.splitlines()) != PASS_LINES or requests != [True, True] or trap_requests:
            raise RuntimeError("Exact TLS recipient, request, no-redirect, or count evidence differs.")
    print("\n".join(PASS_LINES))
    return 0


if __name__ == "__main__":
    sys.exit(main())
