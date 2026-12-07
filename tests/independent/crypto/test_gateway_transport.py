"""Real TLS handshakes with ephemeral fixture identities and the production gateway adapter."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import ssl
import subprocess
import tempfile
import threading
import unittest

ROOT = Path(__file__).resolve().parents[3]
PROJECT = Path(__file__).with_name("GatewayTransport")


class GatewayTransport(unittest.TestCase):
    def test_allowed_and_denied_peers(self):
        subprocess.run(["dotnet", "build", str(PROJECT), "-m:1", "--nologo"], cwd=ROOT, check=True)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            def openssl(*args):
                subprocess.run(["openssl", *args], cwd=root, capture_output=True, check=True, timeout=15)
            openssl("req", "-new", "-newkey", "rsa:2048", "-nodes", "-subj", "/CN=peer",
                    "-out", "peer.csr", "-keyout", "peer.key")
            (root / "index").touch()
            (root / "serial").write_text("01\n")
            (root / "ca.conf").write_text("[ca]\ndefault_ca=fixture\n[fixture]\ndatabase=index\nserial=serial\n"
                                           "new_certs_dir=.\nprivate_key=peer.key\n"
                                           "default_md=sha256\npolicy=p\n[p]\ncommonName=supplied\n")
            for mode in ("valid", "tls13", "wrong-name", "expired", "floor", "hybrid", "unknown"):
                with self.subTest(mode=mode):
                    san = "DNS:unrelated.invalid" if mode == "wrong-name" else "IP:127.0.0.1"
                    (root / "ext").write_text(f"basicConstraints=CA:FALSE\nextendedKeyUsage=serverAuth\nsubjectAltName={san}\n")
                    if mode == "expired":
                        openssl("ca", "-batch", "-selfsign", "-config", "ca.conf", "-notext", "-startdate", "20000101000000Z",
                                "-enddate", "20000102000000Z", "-extfile", "ext", "-in", "peer.csr", "-out", "leaf.pem")
                    else:
                        openssl("x509", "-req", "-in", "peer.csr", "-signkey", "peer.key",
                                "-set_serial", "2", "-days", "1", "-extfile", "ext", "-out", "leaf.pem")
                    observed = []
                    class Handler(BaseHTTPRequestHandler):
                        def do_POST(self):
                            observed.append(self.connection.version())
                            self.send_response(429)
                            self.end_headers()

                        def log_message(self, *unused):
                            pass
                    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
                        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
                        tls.maximum_version = ssl.TLSVersion.TLSv1_3 if mode == "tls13" else ssl.TLSVersion.TLSv1_2
                        tls.load_cert_chain(root / "leaf.pem", root / "peer.key")
                        server.socket = tls.wrap_socket(server.socket, server_side=True)
                        thread = threading.Thread(target=server.serve_forever, daemon=True)
                        thread.start()
                        try:
                            result = subprocess.run(["dotnet", str(PROJECT / "bin/Debug/net10.0/GatewayTransport.dll"),
                                str(root), mode, str(server.server_port)], capture_output=True, text=True, timeout=15)
                            self.assertEqual(result.returncode, 0, str(observed) + result.stderr)
                            unsupported = mode == "tls13" and result.stdout.strip() == "PASS tls13 unsupported-backend-denied"
                            if not unsupported:
                                self.assertEqual(result.stdout.strip(), "PASS " + mode)
                            expected = ["TLSv1.2"] if mode == "valid" else ["TLSv1.3"] if mode == "tls13" and not unsupported else []
                            if unsupported:
                                print("TLS 1.3 required: native backend explicitly unsupported; no request reached peer.")
                            self.assertEqual(observed, expected)
                        finally:
                            server.shutdown()
                            thread.join(timeout=5)


if __name__ == "__main__":
    unittest.main()
