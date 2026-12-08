"""Environment B adapter for the unmodified V06 Worker and disposable fixture."""
import base64
import hashlib
import importlib.util
from contextlib import closing
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import ssl
import subprocess
import threading
import unittest
from urllib.parse import parse_qs, urlencode, urlsplit

PORTAL = Path(__file__).resolve().parents[1]
ROOT = PORTAL.parents[1]
BASE = "dcf70bbb828b9ea9cdd0004fffb6576071ab81de"
fixture = ROOT / "tests/independent/engineering/test_installed_runtime.py"
spec = importlib.util.spec_from_file_location("v061_installed", fixture)
installed = importlib.util.module_from_spec(spec)
spec.loader.exec_module(installed)
PID_SCOPE = installed.SCOPES + " identity:read"
CSP = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; object-src 'none'"


class BaselineBrowser(installed.InstalledEngineeringWorker):
    log_directory = "v06-1/portal-baseline"

    def exercise_browser(self):
        revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
        worker_delta = subprocess.check_output(["git", "status", "--porcelain", "--", "src", "tests", "config", "deploy"], cwd=ROOT, text=True)
        joined_delta = subprocess.check_output(["git", "diff", "--name-only", BASE, revision, "--", "src", "tests", "config", "deploy"], cwd=ROOT, text=True)
        self.assertFalse(worker_delta or joined_delta, "Environment B requires the exact baseline backend tree")

        original_jwt = self.jwt

        def signed(subject):
            # The fixture signs its short-lived synthetic identities on demand. Request the existing identity scope.
            token = original_jwt(subject)
            heading, payload, _ = token.split(".")
            claims = json.loads(base64.urlsafe_b64decode(payload + "=" * (-len(payload) % 4)))
            claims["scope"] += " identity:read"
            body = heading + "." + installed.b64(json.dumps(claims).encode())
            signature = self.openssl("dgst", "-sha256", "-sign", str(self.signer), data=body.encode())
            return body + "." + installed.b64(signature)

        self.start_worker()
        original_token = self.jwt
        self.jwt = signed
        self.addCleanup(setattr, self, "jwt", original_token)
        app = self
        challenge = {}
        lock = threading.Lock()

        class Bridge(BaseHTTPRequestHandler):
            def log_message(self, *_parts):
                return

            def reply(self, status, body=None, content_type="application/json", location=None):
                self.send_response(status)
                self.send_header("Content-Security-Policy", CSP)
                self.send_header("Cache-Control", "no-store")
                self.send_header("Referrer-Policy", "no-referrer")
                self.send_header("X-Content-Type-Options", "nosniff")
                if location:
                    self.send_header("Location", location)
                if body is not None:
                    self.send_header("Content-Type", content_type)
                    self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                if body is not None:
                    self.wfile.write(body)

            def json(self, status, value):
                self.reply(status, json.dumps(value).encode())

            def handle_route(self):
                path = urlsplit(self.path)
                origin = "https://127.0.0.1:" + str(self.server.server_port)
                if self.headers.get("Host") != origin.removeprefix("https://"):
                    return self.reply(400)
                issuer = origin + "/issuer"
                callback = origin + "/console/callback"
                if path.path == "/console/registration":
                    return self.json(200, dict(issuer=issuer, discovery=issuer + "/metadata", authorizationEndpoint=issuer + "/authorize",
                                               tokenEndpoint=issuer + "/token", clientId="fixture-cli", redirectUri=callback,
                                               resourceParameter="resource", resource=installed.RESOURCE, scope=PID_SCOPE))
                if path.path == "/issuer/metadata":
                    return self.json(200, dict(issuer=issuer, authorization_endpoint=issuer + "/authorize", token_endpoint=issuer + "/token",
                                               code_challenge_methods_supported=["S256"]))
                if path.path == "/issuer/authorize" and self.command == "GET":
                    values = parse_qs(path.query)
                    expected = dict(redirect_uri=[callback], client_id=["fixture-cli"], resource=[installed.RESOURCE],
                                    response_type=["code"], code_challenge_method=["S256"])
                    if any(values.get(name) != exact for name, exact in expected.items()):
                        return self.reply(400)
                    if not all(len(values.get(name, [])) == 1 and len(values[name][0]) == 43 for name in ("state", "code_challenge")):
                        return self.reply(400)
                    code = installed.secrets.token_urlsafe(24)
                    with lock:
                        challenge[code] = values["code_challenge"][0]
                    return self.reply(302, location=callback + "?" + urlencode({"code": code, "state": values["state"][0]}))
                if path.path == "/issuer/token" and self.command == "POST":
                    fields = parse_qs(self.rfile.read(min(8192, int(self.headers.get("Content-Length", "0")))).decode())
                    if fields.get("redirect_uri") != [callback] or fields.get("client_id") != ["fixture-cli"]:
                        return self.reply(400)
                    code = fields.get("code", [""])[0]
                    verifier = fields.get("code_verifier", [""])[0]
                    with lock:
                        expected = challenge.pop(code, "")
                    if installed.b64(hashlib.sha256(verifier.encode()).digest()) != expected:
                        return self.reply(400)
                    return self.json(200, {"token_type": "Bearer", "access_token": signed("owner"), "expires_in": 240})
                if path.path == "/console" or path.path.startswith("/console/"):
                    index = PORTAL / "dist/index.html"
                    if path.path.startswith("/console/assets/"):
                        name = path.path.removeprefix("/console/assets/")
                        asset = PORTAL / "dist/assets" / name
                        if asset.parent != PORTAL / "dist/assets" or asset.suffix not in (".js", ".css") or not asset.is_file():
                            return self.reply(404)
                        return self.reply(200, asset.read_bytes(), "text/css" if asset.suffix == ".css" else "text/javascript")
                    return self.reply(200, index.read_bytes(), "text/html; charset=utf-8")
                if not (path.path.startswith("/api/v1/") or path.path.startswith("/health/")):
                    return self.reply(404)
                length = int(self.headers.get("Content-Length", "0"))
                if length > 8192:
                    return self.reply(413)
                headers = {name: self.headers[name] for name in ("Authorization", "Content-Type") if name in self.headers}
                with closing(installed.http.client.HTTPSConnection("127.0.0.1", app.web_port, context=app.tls, timeout=15)) as upstream:
                    upstream.request(self.command, self.path, body=self.rfile.read(length) if length else None, headers=headers)
                    result = upstream.getresponse()
                    raw = result.read(1_048_577)
                    if len(raw) > 1_048_576:
                        return self.reply(502)
                    return self.reply(result.status, raw if raw else None, result.getheader("Content-Type", "application/json"))

            do_GET = handle_route
            do_POST = handle_route
            do_PUT = handle_route

        with ThreadingHTTPServer(("127.0.0.1", 0), Bridge) as bridge:
            tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            tls.load_cert_chain(str(self.tls_cert), str(self.tls_key))
            bridge.socket = tls.wrap_socket(bridge.socket, server_side=True)
            thread = threading.Thread(target=bridge.serve_forever, daemon=True)
            thread.start()
            try:
                public = self.openssl("x509", "-in", str(self.tls_cert), "-pubkey", "-noout")
                der = self.openssl("pkey", "-pubin", "-outform", "DER", data=public)
                data = dict(origin="https://127.0.0.1:" + str(bridge.server_port), workspace=self.workspace, task=self.task,
                            spki=base64.b64encode(hashlib.sha256(der).digest()).decode())
                result = subprocess.run(["node", str(PORTAL / "tools/baseline-journey.mjs")],
                                        input=json.dumps(data), text=True, capture_output=True, timeout=150)
                self.assertEqual(0, result.returncode, "Baseline browser failed: " + result.stderr[:300])
                observed = json.loads(result.stdout)["runs"]
                self.assertEqual({"Analyze", "Assist", "Build"}, set(observed))
                base = f"/api/v1/workspaces/{self.workspace}"
                verified_questions = self.api("GET", base + "/questions")[1]
                for mode, run in observed.items():
                    run_path = f"{base}/backlog/{self.task}/runs/{run}"
                    status, authoritative = self.api("GET", run_path)
                    self.assertEqual(200, status)
                    self.assertEqual(self.task, authoritative["task"])
                    self.assertEqual(mode, authoritative["mode"])
                    self.assertIn("terminal=1", self.state(run))
                    self.assertIn("dispatches=" + ("2" if mode == "Build" else "1"), self.state(run))
                    self.assertEqual(404, self.api("GET", run_path, subject="outsider")[0])
                    self.assertEqual([], [row for row in verified_questions if row["run"] == run])
                    if mode == "Build":
                        status, review = self.api("GET", run_path + "/candidate/review")
                        self.assertEqual(200, status)
                        self.assertEqual(self.base, review["evidence"]["baseRevisions"]["release"])
                        self.assertEqual(["src/settings.json"], review["evidence"]["changedFiles"])
                        self.assertIn(self.expected, json.dumps(review["changes"]))
            finally:
                bridge.shutdown()
                thread.join(timeout=10)


if __name__ == "__main__":
    result = unittest.TextTestRunner(verbosity=2).run(unittest.TestSuite([BaselineBrowser("exercise_browser")]))
    raise SystemExit(0 if result.wasSuccessful() and result.testsRun == 1 else 1)
