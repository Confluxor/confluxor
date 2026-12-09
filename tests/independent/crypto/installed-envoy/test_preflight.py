import importlib.util
from pathlib import Path
import socket
import subprocess
import tempfile
import time
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("installed_envoy", Path(__file__).with_name("verify.py"))
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)


class Preflight(unittest.TestCase):
    def test_unavailable_target_is_blocked(self):
        with tempfile.TemporaryDirectory() as d, patch.object(fixture.platform, "system", return_value="Darwin"):
            with self.assertRaises(fixture.Missing):
                fixture.prepare_binary(None, Path(d))

    def test_missing_linux_binary_is_blocked(self):
        with tempfile.TemporaryDirectory() as d, patch.object(fixture.platform, "system", return_value="Linux"), \
                patch.object(fixture.platform, "machine", return_value="aarch64"):
            with self.assertRaises(fixture.Missing):
                fixture.prepare_binary(None, Path(d))

    def test_altered_binary_is_never_executed(self):
        with tempfile.TemporaryDirectory() as d, patch.object(fixture.platform, "system", return_value="Linux"), \
                patch.object(fixture.platform, "machine", return_value="x86_64"):
            root = Path(d)
            source = root / "invalid"
            source.write_bytes(b"altered fixture bytes")
            with patch.object(fixture, "run", side_effect=AssertionError("Unverified code executed")):
                with self.assertRaisesRegex(ValueError, "signed upstream"):
                    fixture.prepare_binary(source, root)

    def test_hybrid_client_probes_actual_group_and_peer(self):
        openssl = fixture.tool("openssl")
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            fixture.certificate_material(root, openssl)
            port = fixture.port()
            server = subprocess.Popen([openssl, "s_server", "-accept", f"127.0.0.1:{port}", "-tls1_3",
                "-groups", "X25519MLKEM768", "-cert", root/"public-chain.pem", "-key", root/"public-key.pem",
                "-www", "-quiet"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            self.addCleanup(fixture.stop,server)
            end = time.monotonic()+5
            while True:
                try:
                    with socket.create_connection(("127.0.0.1",port),timeout=.1): break
                except OSError:
                    if server.poll() is not None or time.monotonic()>end: self.fail("TLS fixture could not bind")
                    time.sleep(.05)
            ok = fixture.handshake(root,openssl,port,port,"X25519MLKEM768","public",[])
            self.assertIn(b"X25519MLKEM768",ok.stderr)
            self.assertIn(b"TLSv1.3",ok.stderr)
            self.assertIn(b"HTTP/1.0 200",ok.stdout)
            wrong = fixture.handshake(root,openssl,port,port,"X25519","public",[])
            self.assertNotEqual(0,wrong.returncode)
            self.assertNotIn(b"HTTP/",wrong.stdout)
            wrong_peer = fixture.handshake(root,openssl,port,port,"X25519MLKEM768","worker",[])
            self.assertNotEqual(0,wrong_peer.returncode)
            self.assertNotIn(b"HTTP/",wrong_peer.stdout)


if __name__=="__main__":
    unittest.main()
