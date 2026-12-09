"""Observe application request bytes at an independent synthetic IPv4 TLS peer."""
import concurrent.futures
from pathlib import Path
import shutil
import socket
import ssl
import subprocess
import tempfile
import unittest


PROJECT = Path(__file__).with_name("SourceInvocation.csproj")


class CompatibleWorkSourceTls(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.dotnet = shutil.which("dotnet")
        openssl = shutil.which("openssl")
        if not cls.dotnet or not openssl:
            raise RuntimeError("The fixture needs the .NET SDK and OpenSSL.")
        cls.directory = Path(cls.enterClassContext(tempfile.TemporaryDirectory()))
        cls.certificate = cls.directory / "public.pem"
        private_key = cls.directory / "private.pem"
        subprocess.run([openssl, "req", "-x509", "-newkey", "rsa:2048", "-noenc", "-days", "1",
                        "-subj", "/CN=api.atlassian.com", "-addext", "subjectAltName=DNS:api.atlassian.com",
                        "-keyout", str(private_key), "-out", str(cls.certificate)],
                       capture_output=True, check=True, timeout=15)
        cls.tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        cls.tls.set_alpn_protocols(["http/1.1"])
        cls.tls.load_cert_chain(cls.certificate, private_key)
        build = subprocess.run([cls.dotnet, "build", "-m:1", "-p:NuGetAudit=false", str(PROJECT)],
                               capture_output=True, text=True, timeout=60)
        if build.returncode:
            raise RuntimeError(build.stdout + build.stderr)

    def run_peer(self, mode):
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
            listener.bind(("127.0.0.1", 0))
            listener.listen(1)
            listener.settimeout(20)
            port = listener.getsockname()[1]
            with concurrent.futures.ThreadPoolExecutor(max_workers=1) as executor:
                future = executor.submit(subprocess.run,
                    [self.dotnet, "run", "--no-build", "--project", str(PROJECT),
                     "--", "loopback-tls", str(port), str(self.certificate), mode],
                    capture_output=True, text=True, timeout=40)
                accepted, _ = listener.accept()
                with accepted:
                    accepted.settimeout(15)
                    with self.tls.wrap_socket(accepted, server_side=True) as connection:
                        self.assertIn(connection.selected_alpn_protocol(), (None, "http/1.1"))
                        request = bytearray()
                        while len(request) < 4096 and not request.endswith(b"\r\n\r\n"):
                            packet = connection.recv(4096 - len(request))
                            if not packet:
                                break
                            request.extend(packet)
                        if mode == "allowed":
                            self.assertTrue(request.startswith(b"GET /ex/jira/"))
                            self.assertIn(b"\r\nauthorization: bearer synthetic-loopback-only\r\n", request.lower())
                            body = b'{"issues":[],"isLast":true}'
                            connection.sendall(b"HTTP/1.1 200 OK\r\nContent-Length: " + str(len(body)).encode("ascii") +
                                               b"\r\nConnection: close\r\n\r\n" + body)
                        else:
                            self.assertEqual(0, len(request), "peer received application bytes after withdrawal")
                run = future.result()
                self.assertEqual(0, run.returncode, run.stderr)
                self.assertIn("Work source invocation checks: 12 passed, 0 failed, 0 skipped.", run.stdout)

    def test_current_scope_emits_one_stock_request(self):
        self.run_peer("allowed")

    def test_withdrawal_before_tls_completion_withholds_all_http_bytes(self):
        self.run_peer("withdrawn")


if __name__ == "__main__":
    unittest.main()
