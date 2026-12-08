"""Exercise the production qualified gateway against a fully framed HTTP/1.1 TLS 1.3 peer."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import ssl
import subprocess
import tempfile
import threading
import unittest

ROOT = Path(__file__).resolve().parents[3]
PROJECT = Path(__file__).with_name("GatewayTransport")


class FramedGatewayTransport(unittest.TestCase):
    def test_authenticated_tls13_and_wrong_name(self):
        with tempfile.TemporaryDirectory(prefix="orchestrix-framed-gateway-") as directory:
            root = Path(directory).resolve()
            artifacts = root / "artifacts"
            self.command("dotnet", "build", PROJECT, "--artifacts-path", artifacts,
                         "-m:1", "--disable-build-servers", "--nologo")
            dll = artifacts / "bin/GatewayTransport/debug/GatewayTransport.dll"
            for mode, san, expected in (("tls13", "IP:127.0.0.1", ["TLSv1.3"]),
                                        ("wrong-name", "DNS:unrelated.invalid", [])):
                with self.subTest(mode=mode):
                    self.command("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes",
                                 "-days", "1", "-subj", "/CN=peer", "-addext", "subjectAltName=" + san,
                                 "-keyout", root / "leaf.key", "-out", root / "leaf.pem")
                    observed = []

                    class Peer(BaseHTTPRequestHandler):
                        protocol_version = "HTTP/1.1"

                        def log_message(self, *_):
                            pass

                        def do_POST(self):
                            size = int(self.headers["Content-Length"])
                            if self.path != "/v1/dispatch" or not 0 < size <= 4096 or len(self.rfile.read(size)) != size:
                                self.send_error(400)
                                return
                            observed.append(self.connection.version())
                            self.send_response(429)
                            self.send_header("Content-Length", "0")
                            self.end_headers()

                    with ThreadingHTTPServer(("127.0.0.1", 0), Peer) as server:
                        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
                        tls.minimum_version = tls.maximum_version = ssl.TLSVersion.TLSv1_3
                        tls.load_cert_chain(root / "leaf.pem", root / "leaf.key")
                        server.socket = tls.wrap_socket(server.socket, server_side=True)
                        thread = threading.Thread(target=server.serve_forever, daemon=True)
                        thread.start()
                        try:
                            result = self.command("dotnet", dll, root, mode, str(server.server_port))
                            self.assertEqual("PASS " + mode, result.stdout.strip())
                            self.assertEqual(expected, observed)
                        finally:
                            server.shutdown()
                            thread.join(timeout=5)

    def command(self, *args):
        result = subprocess.run(args, cwd=ROOT, capture_output=True, text=True, timeout=180)
        self.assertEqual(0, result.returncode, f"{args[0]} exited {result.returncode}")
        return result
