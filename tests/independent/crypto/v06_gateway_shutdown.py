"""Exercise production receipt handling across authenticated TLS and TCP shutdowns."""
import hashlib
import io
import json
import os
from pathlib import Path
import socket
import ssl
import subprocess
import sys
import tempfile
import threading
import unittest

ROOT = Path(__file__).resolve().parents[3]
PROJECT = Path(__file__).with_name("V06GatewayShutdown")


class GatewayShutdown(unittest.TestCase):
    @unittest.skipUnless(sys.platform == "darwin", "Requires the macOS Network.framework backend")
    def test_http10_completion_and_receipt_binding(self):
        with tempfile.TemporaryDirectory(prefix="orchestrix-tls-shutdown-") as directory:
            root = Path(directory).resolve()
            artifacts = root / "artifacts"
            self.command("dotnet", "build", PROJECT, "--artifacts-path", artifacts,
                         "-m:1", "--disable-build-servers", "--nologo")
            dll = artifacts / "bin/V06GatewayShutdown/debug/V06GatewayShutdown.dll"
            self.command("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                         "-subj", "/CN=peer", "-addext", "subjectAltName=IP:127.0.0.1",
                         "-keyout", root / "leaf.key", "-out", root / "leaf.pem")
            tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            tls.minimum_version = tls.maximum_version = ssl.TLSVersion.TLSv1_3
            tls.load_cert_chain(root / "leaf.pem", root / "leaf.key")
            for mode, expected in (
                ("length-and-fin", {"Succeeded"}),
                ("close-alert", {"Succeeded"}),
                ("no-close-alert", {"TimedOut", "InvalidOutput"}),
                ("short-body", {"TimedOut", "InvalidOutput"}),
                ("wrong-receipt", {"InvalidOutput"}),
            ):
                with self.subTest(mode=mode), socket.create_server(("127.0.0.1", 0)) as listener:
                    listener.settimeout(8)
                    evidence = []
                    peer = threading.Thread(target=self.serve, args=(listener, tls, mode, evidence), daemon=True)
                    peer.start()
                    env = {**os.environ, "DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK": "1"}
                    reply = self.command("dotnet", dll, root, str(listener.getsockname()[1]), env=env, timeout=15)
                    peer.join(9)
                    self.assertEqual(["request-complete", "response-written"], evidence)
                    self.assertIn(reply.stdout.strip(), expected)
                    listener.setblocking(False)
                    # A completed or uncertain effect cannot initiate another connection.
                    with self.assertRaises(BlockingIOError):
                        listener.accept()

    def serve(self, listener, tls, mode, evidence):
        try:
            raw, _ = listener.accept()
            with raw:
                raw.settimeout(5)
                with tls.wrap_socket(raw, server_side=True) as peer:
                    with peer.makefile("rb", buffering=4096) as request:
                        self.write_reply(request, peer, mode, evidence)
                    if mode == "close-alert":
                        try:
                            with peer.unwrap():
                                pass
                        except ssl.SSLEOFError:
                            # A client can dispose once it has consumed the peer's alert.
                            pass
                    else:
                        peer.shutdown(socket.SHUT_WR)
        except (OSError, ValueError, KeyError):
            evidence.append("peer-io-or-request-failed")

    def write_reply(self, request: io.BufferedReader, peer, mode, evidence):
        if request.readline(4096) != b"POST /v1/dispatch HTTP/1.1\r\n":
            raise ValueError("Unexpected request line")
        size = None
        for _ in range(20):
            line = request.readline(4096)
            if line.lower().startswith(b"content-length:"):
                size = int(line.split(b":", 1)[1])
            if line == b"\r\n":
                break
        else:
            raise ValueError("Missing header terminator")
        if size is None or not 3000 < size <= 4096:
            raise ValueError("Unexpected request length")
        wire = request.read(size)
        if len(wire) != size or peer.version() != "TLSv1.3":
            raise ValueError("Incomplete request or wrong TLS version")
        call = json.loads(wire)
        evidence.append("request-complete")
        fingerprint = hashlib.sha256(wire).hexdigest().upper() if mode != "wrong-receipt" else "0" * 64
        receipt = json.dumps(dict(dispatch=call["scope"]["dispatch"], version=1, model=call["model"],
                                  requestSha256=fingerprint, funding="local", priceVersion="fixture-v1",
                                  currency="USD", actualUsd=0, text="verified receipt",
                                  inputTokens=7, outputTokens=3, cachedInputTokens=0,
                                  cacheWriteInputTokens=None, reasoningOutputTokens=None)).encode()
        headers = b"HTTP/1.0 200 OK\r\nContent-Type: application/json\r\n"
        if mode not in ("close-alert", "no-close-alert"):
            length = len(receipt) + (1 if mode == "short-body" else 0)
            headers += f"Content-Length: {length}\r\n".encode()
        peer.sendall(headers + b"\r\n" + receipt)
        evidence.append("response-written")

    def command(self, *args, **options):
        result = subprocess.run(args, cwd=ROOT, capture_output=True, text=True,
                                timeout=options.pop("timeout", 180), **options)
        self.assertEqual(0, result.returncode, f"{args[0]} exited {result.returncode}")
        return result
