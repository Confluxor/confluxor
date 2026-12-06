"""Exercise signed access tokens and live trust withdrawal through the stock HTTPS worker."""
import base64
from contextlib import ExitStack
import http.client
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import ssl
import subprocess
import tempfile
import time
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[3]
ISSUER = "https://identity.fixture.invalid/"
RESOURCE = "https://worker.fixture.invalid"


def b64(data):
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode("ascii")


class IssuerLifecycle(unittest.TestCase):
    def test_stock_https(self):
        self.exercise_requests(stock_tls=True)

    def test_routes_with_synthetic_handshake(self):
        self.exercise_requests(stock_tls=False)

    def exercise_requests(self, stock_tls):
        dotnet = shutil.which("dotnet")
        openssl = shutil.which("openssl")
        self.assertTrue(dotnet and openssl)
        with tempfile.TemporaryDirectory(prefix="orch-v05-identity-") as temp, ExitStack() as cleanup:
            root = Path(temp).resolve()
            def crypto(*args, data=None):
                return subprocess.run([openssl, *args], input=data, stdout=subprocess.PIPE,
                                      stderr=subprocess.DEVNULL, cwd=root, check=True, timeout=30).stdout
            crypto("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=127.0.0.1",
                   "-addext", "subjectAltName=IP:127.0.0.1", "-keyout", "tls.key", "-out", "tls.pem")
            (root / "tls.key").chmod(0o600)
            keys = []
            for key in ("first", "next"):
                crypto("genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048", "-out", key)
                keys.append({"Id": key, "PublicKeyPem": crypto("pkey", "-pubout", "-in", key).decode()})
            user, service = str(uuid.uuid4()), str(uuid.uuid4())
            revocations = root / "revoked.json"
            def install(**entries):
                value = {"Version": 1, "Issuers": [], "Keys": [], "Principals": [], **entries}
                temporary = root / "next.json"
                temporary.write_text(json.dumps(value))
                temporary.replace(revocations)
            install()
            config = {"PolicyVersion": 1, "Resource": RESOURCE, "MaximumLifetimeSeconds": 300,
                      "Transport": "Classical", "Signature": "Classical", "RevocationFile": str(revocations),
                      "Issuers": [{"Issuer": ISSUER, "Provider": "auth0", "Clients": ["cli"], "Keys": keys}],
                      "Links": [{"Issuer": ISSUER, "Subject": subject, "PrincipalId": principal, "Kind": kind}
                                for subject, principal, kind in (("user", user, "User"), ("machine", service, "Service"))]}
            (root / "identity.json").write_text(json.dumps(config))
            (root / "state").mkdir(mode=0o700)
            with socket.socket() as probe:
                probe.bind(("127.0.0.1", 0))
                port = probe.getsockname()[1]
            settings = dict(CREDENTIAL_BACKEND="environment", READ_TOKEN=secrets.token_hex(32),
                            SUBMIT_TOKEN=secrets.token_hex(32), IDENTITY_FILE=str(root / "identity.json"),
                            CERT_PEM=str(root / "tls.pem"), KEY_PEM=str(root / "tls.key"),
                            STATE_DIR=str(root / "state"), PORT=str(port), PORTAL="disabled")
            project = ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj" if stock_tls else Path(__file__).with_name("IdentityApiFixture.csproj")
            subprocess.run([dotnet, "build", str(project),
                            "--disable-build-servers", "-m:1", "--artifacts-path", str(root / "artifacts")],
                           cwd=ROOT, check=True, timeout=180)
            dll = root / "artifacts/bin" / project.stem / "debug" / (project.stem + ".dll")
            arguments = ["manage"] if stock_tls else [str(root / "identity.json"), str(port)]
            log = cleanup.enter_context((root / "worker.log").open("w+b"))
            worker = subprocess.Popen([dotnet, str(dll), *arguments], cwd=root, stdin=subprocess.DEVNULL,
                                      env={"HOME": temp, "PATH": os.defpath, "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
                                           **{"ORCHESTRIX_MANAGEMENT_" + k: v for k, v in settings.items()}},
                                      stdout=log, stderr=subprocess.STDOUT)
            def stop():
                if worker.poll() is None:
                    worker.terminate()
                    try:
                        worker.wait(timeout=20)
                    except subprocess.TimeoutExpired:
                        worker.kill()
                        worker.wait(timeout=5)
                        self.fail("Identity fixture worker exceeded graceful shutdown deadline")
            cleanup.callback(stop)
            tls = ssl.create_default_context(cafile=str(root / "tls.pem"))
            def request(path, token=None):
                connection = (http.client.HTTPSConnection("127.0.0.1", port, context=tls, timeout=5)
                              if stock_tls else http.client.HTTPConnection("127.0.0.1", port, timeout=5))
                try:
                    connection.request("GET", path, headers={"Authorization": "Bearer " + token} if token else {})
                    response = connection.getresponse()
                    return response.status, response.read()
                finally:
                    connection.close()
            last_readiness = "unobserved"
            for _ in range(100):
                self.assertIsNone(worker.poll(), "Worker exited before identity route was ready")
                try:
                    last_readiness = request("/health/identity-crypto")[0]
                    if last_readiness == 200:
                        break
                except OSError as error:
                    last_readiness = type(error).__name__
                time.sleep(.1)
            else:
                log.seek(0)
                stages = [line.strip().decode() for line in log if line.startswith(b"fixture-stage ")]
                self.fail(f"Worker readiness deadline exceeded ({last_readiness}, {stages})")

            def mint(key="first", header=None, **claims):
                now = int(time.time())
                fields = {"iss": ISSUER, "sub": "user", "aud": RESOURCE, "scope": "identity:read service:identify",
                          "iat": now-5, "exp": now+120, "client_id": "cli", **claims}
                protected = {"alg": "RS256", "kid": key, "typ": "at+jwt", **(header or {})}
                message = ".".join(b64(json.dumps(o).encode()) for o in (protected, fields))
                return message + "." + b64(crypto("dgst", "-sha256", "-sign", key, data=message.encode()))

            route = "/api/v1/identity"
            first, following, machine = mint(), mint("next"), mint(sub="machine")
            self.assertEqual(request(route, first)[0], 200)
            self.assertEqual(request(route, following)[0], 200)
            self.assertEqual(request("/api/v1/service-identity", machine)[0], 200)
            self.assertEqual(request("/api/v1/service-identity", first)[0], 401)
            now = int(time.time())
            for token in (machine, mint(iss=ISSUER + "other"), mint(aud="other"), mint(client_id="other"),
                          mint(scope="other"), mint(sub="unlinked"), mint(exp=now-1), mint(nbf=now+60),
                          mint(header={"typ":"JWT"}), mint(header={"alg":"PS256"}), mint(header={"kid":"unknown"}),
                          mint("next", header={"kid":"first"})):
                self.assertEqual(request(route, token)[0], 401)
            self.assertEqual(json.loads(request("/health/identity-crypto")[1])["policyVersion"], 1)
            install(Keys=[{"Issuer": ISSUER, "Id": "first"}])
            self.assertEqual(request(route, first)[0], 401)
            self.assertEqual(request(route, following)[0], 200)
            install(Principals=[user])
            self.assertEqual(request(route, following)[0], 401)
            self.assertEqual(request("/api/v1/service-identity", machine)[0], 200)
            install(Issuers=[ISSUER])
            self.assertEqual(request("/api/v1/service-identity", machine)[0], 401)
            revocations.unlink()
            self.assertEqual(request(route, following)[0], 401)
            stop()
            log.seek(0)
            output = log.read()
            self.assertFalse(any(value.encode() in output for value in (first, following, machine)),
                             "Worker log included a synthetic bearer")


if __name__ == "__main__":
    unittest.main()
