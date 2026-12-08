"""Check the product handler with synthetic signed requests and an independent TLS peer."""
import hashlib
import hmac
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile


def signature(host, body):
    timestamp = "20261208T000000Z"
    scope = "20261208/eu-west-2/bedrock/aws4_request"
    signed = "host;x-amz-date;x-amz-security-token"
    fields = f"host:{host}\nx-amz-date:{timestamp}\nx-amz-security-token:synthetic-session\n"
    canonical = f"POST\n/model/fixture/converse\n\n{fields}\n{signed}\n{hashlib.sha256(body).hexdigest()}"
    material = f"AWS4-HMAC-SHA256\n{timestamp}\n{scope}\n{hashlib.sha256(canonical.encode()).hexdigest()}"
    secret = b"AWS4synthetic-secret-key"
    for field in scope.split("/"):
        secret = hmac.digest(secret, field.encode(), "sha256")
    signed_value = hmac.digest(secret, material.encode(), "sha256").hex()
    return f"AWS4-HMAC-SHA256 Credential=SYNTHETICKEY/{scope}, SignedHeaders={signed}, Signature={signed_value}"


def exercise(peer, openssl, dotnet, assembly):
    with tempfile.TemporaryDirectory(prefix="ox-hybrid-wire-") as directory:
        root = Path(directory)
        cert, key, wrong = (root / name for name in ("peer.pem", "peer.key", "wrong.pem"))
        for subject, public, private in (("localhost", cert, key), ("wrong", wrong, root / "wrong.key")):
            subprocess.run([openssl, "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-sha256",
                            "-subj", f"/CN={subject}", "-addext", f"subjectAltName=DNS:{subject}",
                            "-keyout", private, "-out", public], check=True, capture_output=True, timeout=20)
        for outcome, group, host, trust in (
            ("success", "X25519MLKEM768", "localhost", cert),
            ("classical", "X25519", "localhost", cert),
            ("wrong-host", "X25519MLKEM768", "127.0.0.1", cert),
            ("wrong-root", "X25519MLKEM768", "localhost", wrong),
            ("wrong-pin", "X25519MLKEM768", "localhost", cert),
        ):
            with socket.socket() as listener:
                listener.bind(("127.0.0.1", 0))
                listener.listen()
                port = listener.getsockname()[1]
                server = subprocess.Popen([peer, str(listener.fileno()), cert, key, group],
                                          pass_fds=(listener.fileno(),), stdout=subprocess.PIPE)
                try:
                    endpoint = f"https://{host}:{port}/model/fixture/converse"
                    subprocess.run([dotnet, assembly, endpoint, cert, trust, outcome], check=True, timeout=12)
                    request, _ = server.communicate(timeout=10)
                    assert server.returncode == 0, "independent TLS peer failed"
                finally:
                    if server.poll() is None:
                        server.kill()
                        server.communicate(timeout=4)
            if outcome != "success":
                assert not request, f"protected request crossed the {outcome} refusal"
                continue
            fields, content = request.split(b"\r\n\r\n", 1)
            method, *headers = fields.decode("ascii").split("\r\n")
            observed = {name.lower(): value.strip() for name, value in (field.split(":", 1) for field in headers)}
            assert method == "POST /model/fixture/converse HTTP/1.1"
            assert content == b'{"fixture":true}'
            assert observed["host"] == f"{host}:{port}"
            assert observed["authorization"] == signature(observed["host"], content)
            assert observed["x-amz-security-token"] == "synthetic-session"
        print("Strict HTTPS wire checks: 5 passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    exercise(*(os.path.abspath(path) for path in sys.argv[1:]))
