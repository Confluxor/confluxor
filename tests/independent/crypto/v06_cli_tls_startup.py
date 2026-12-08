"""Exercise the published standalone CLI against a TLS 1.3-only synthetic peer."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import socket
import ssl
import subprocess
import tempfile
import threading
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[3]
SWITCH = "System.Net.Security.UseNetworkFramework"
OVERRIDE = "DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK"


class PublishedCliTls(unittest.TestCase):
    def test_peer_authentication_waiting_conflict_and_interruption(self):
        with tempfile.TemporaryDirectory(prefix="orchestrix-cli-tls-") as temporary:
            root = Path(temporary).resolve()
            env = {k: v for k, v in os.environ.items() if k != OVERRIDE}
            cli = root / "cli"
            self.command("dotnet", "publish", ROOT / "tools/OrchestrixCli/OrchestrixCli.csproj",
                         "-c", "Release", "--no-self-contained", "-o", cli,
                         "--disable-build-servers", "-m:1", env=env)
            config = json.loads((cli / "OrchestrixCli.runtimeconfig.json").read_text())
            self.assertIs(True, config["runtimeOptions"]["configProperties"][SWITCH])
            for name in ("trusted", "unrelated"):
                self.command("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                             "-subj", "/CN=" + name, "-addext", "subjectAltName=IP:127.0.0.1",
                             "-keyout", root / (name + ".key"), "-out", root / (name + ".pem"))
            worker = root / "worker"
            self.command("dotnet", "publish", ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj",
                         "-c", "Release", "--no-self-contained", "-o", worker,
                         "--disable-build-servers", "-m:1", env=env)
            workspace, task, run = (str(uuid.uuid4()) for _ in range(3))
            secret = uuid.uuid4().hex
            outcome = "waiting"
            paths = []
            release = threading.Event()

            class Handler(BaseHTTPRequestHandler):
                protocol_version = "HTTP/1.1"

                def log_message(self, *_):
                    pass

                def do_GET(self):
                    if self.path == "/health/ready":
                        if self.headers.get("Authorization") is not None:
                            self.send_error(400)
                            return
                        paths.append((self.path, self.connection.version()))
                        self.reply(200, b"{}")
                        return
                    if self.headers.get("Authorization") != "Bearer " + secret:
                        self.send_error(401)
                        return
                    paths.append((self.path, self.connection.version()))
                    if self.path.endswith("/membership"):
                        self.reply(200, b"{}")
                    elif outcome == "waiting":
                        self.reply(200, b'{"state":"AwaitingClarification"}')
                    elif outcome == "conflict":
                        self.reply(409, b"{}")
                    elif outcome == "truncated":
                        self.reply(200, b"{", length=100)
                        self.connection.shutdown(socket.SHUT_RDWR)
                    elif outcome == "stalled":
                        self.reply(200, b"{", length=100)
                        release.wait(20)
                        self.close_connection = True
                    else:
                        self.reply(200, b'{"availableUsd":2}')

                def reply(self, status, body, length=None):
                    self.send_response(status)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(body) if length is None else length))
                    self.end_headers()
                    self.wfile.write(body)

            with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
                tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
                tls.minimum_version = tls.maximum_version = ssl.TLSVersion.TLSv1_3
                tls.load_cert_chain(root / "trusted.pem", root / "trusted.key")
                server.socket = tls.wrap_socket(server.socket, server_side=True)
                thread = threading.Thread(target=server.serve_forever, daemon=True)
                thread.start()

                def invoke(expected, status, *command, ca="trusted"):
                    result = subprocess.run(["dotnet", str(cli / "OrchestrixCli.dll"), "--loopback-ca",
                        str(root / (ca + ".pem")), "--origin", f"https://127.0.0.1:{server.server_port}",
                        "--workspace", workspace, "--token-stdin", "--json", *command],
                        input=secret + "\n", capture_output=True, text=True, env=env, timeout=25)
                    self.assertNotIn(secret, result.stdout + result.stderr)
                    body = json.loads(result.stdout)
                    self.assertEqual(expected, result.returncode, f"Status {body['status']}, HTTPS requests {len(paths)}")
                    self.assertEqual(status, body["status"])
                    return body

                try:
                    invoke(2, "invalid-or-unavailable", "balance", ca="unrelated")
                    invoke(5, "interactive-approval-required", "candidate", "approve", task, run)
                    self.assertEqual([], paths)
                    readiness = {**env, "ORCHESTRIX_MANAGEMENT_PORT": str(server.server_port),
                                 "ORCHESTRIX_MANAGEMENT_MIN_TLS": "1.3",
                                 "ORCHESTRIX_MANAGEMENT_PROBE_CA_PEM": str(root / "trusted.pem")}
                    self.command("dotnet", worker / "Orchestrix.Worker.dll", "ready", env=readiness)
                    invoke(3, "waiting", "run", "show", task, run)
                    outcome = "conflict"
                    invoke(4, "conflict", "run", "show", task, run)
                    outcome = "truncated"
                    invoke(2, "unavailable-or-invalid-input", "balance")
                    outcome = "stalled"
                    invoke(2, "unavailable-or-invalid-input", "balance")
                    release.set()
                    outcome = "balance"
                    self.assertEqual({"availableUsd": 2}, invoke(0, "ok", "balance")["data"])
                    self.assertEqual(11, len(paths))
                    self.assertEqual({"TLSv1.3"}, {version for _, version in paths})
                finally:
                    release.set()
                    server.shutdown()
                    thread.join(timeout=5)

    def command(self, *args, env=None):
        result = subprocess.run(args, cwd=ROOT, env=env, capture_output=True, timeout=180)
        self.assertEqual(0, result.returncode, f"{args[0]} exited {result.returncode}")
