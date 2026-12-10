"""Exercise the published Worker trust projection across real TLS, signed identity and PostgreSQL."""
import base64
import hashlib
import http.client
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location("installed_engineering", ROOT / "tests/independent/engineering/test_installed_runtime.py")
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
ROUTE = "/api/v1/platform/trust"
OPERATION = "installation.trust.read"
SCOPE = "platform:trust:read"


class InstalledTrust(fixture.InstalledEngineeringWorker):
    log_directory = "v06-1/installation-trust"

    def jwt(self, subject, trust=True):
        signed = super().jwt(subject)
        header, claims, _ = signed.split(".")
        payload = json.loads(base64.urlsafe_b64decode(claims + "=" * (-len(claims) % 4)))
        payload["scope"] += " identity:read" + (" " + SCOPE if trust else "")
        body = header + "." + fixture.b64(json.dumps(payload).encode())
        return body + "." + fixture.b64(self.openssl("dgst", "-sha256", "-sign", str(self.signer), data=body.encode()))

    def fetch(self, path, bearer=None, ingress=False):
        headers = {"Authorization": "Bearer " + bearer} if bearer else {}
        if ingress:
            headers["X-Orchestrix-Ingress-Version"] = "1"
        conn = http.client.HTTPSConnection("127.0.0.1", self.web_port, context=self.tls, timeout=6)
        try:
            conn.connect()
            worker_tls = {"TLSv1.2": "TLS 1.2", "TLSv1.3": "TLS 1.3"}[conn.sock.version()]
            conn.request("GET", path, headers=headers)
            response = conn.getresponse()
            raw = response.read(1024)
            if path == ROUTE and response.status == 200:
                self.assertEqual("no-store", response.getheader("Cache-Control"))
                self.assertEqual(len(raw), int(response.getheader("Content-Length")))
            return response.status, raw, worker_tls
        finally:
            conn.close()

    def test_installed_trust_uses_negotiation_and_retained_status_counters(self):
        deployment = str(uuid.uuid4())
        directory = self.root / "trust-observations"
        directory.mkdir(mode=0o700)
        grants = directory / "grants.json"
        sampler = directory / "sampler.json"
        approval = "uninitialized"
        env = {"HOME": str(self.root), "PATH": os.defpath, "DOTNET_CLI_TELEMETRY_OPTOUT": "1"}

        def private(path, value):
            with path.open("xb") as stream:
                os.fchmod(stream.fileno(), 0o600)
                stream.write(json.dumps(value).encode())

        def activate(principals):
            nonlocal approval
            staged = directory / "staged.json"
            private(staged, {"version": 1, "deployment": deployment,
                "grants": [{"principal": principal, "operation": OPERATION} for principal in principals]})
            staged.replace(grants)
            digest = hashlib.sha256(grants.read_bytes()).hexdigest()
            result = subprocess.run([self.tools["dotnet"], str(self.root / "worker/Orchestrix.Worker.dll"),
                "installation-grants", "activate", str(grants), deployment, approval, digest],
                capture_output=True, cwd=self.root, env=env, timeout=20)
            self.assertEqual(0, result.returncode)
            approval = str(uuid.UUID(result.stdout.decode().strip()))

        private(sampler, {"version": 1, "sampleSeconds": 1, "historySamples": 8, "traceCapacity": 16,
            "retentionDays": 1, "batchSize": 1, "deployment": deployment, "export": None})
        activate([self.owner])
        # .NET 10 supports the native macOS TLS 1.3 client, while Kestrel uses the classical server listener.
        expected_protocol = "TLS 1.2" if sys.platform == "darwin" else "TLS 1.3"
        settings = {"INSTALLATION_GRANTS_FILE": str(grants), "GOVERNANCE_DEPLOYMENT_ID": deployment,
            "OBSERVABILITY_FILE": str(sampler), "ADMISSION": "disabled", "DISPATCH": "disabled", "MIN_TLS": expected_protocol.rsplit(" ", 1)[1]}
        self.start_worker(engineering_env={"ORCHESTRIX_MANAGEMENT_" + key: value for key, value in settings.items()})
        operator = self.jwt("owner")
        status, raw, protocol = self.fetch("/health/identity-crypto")
        self.assertEqual(200, status)
        profile = json.loads(raw)
        self.assertEqual(expected_protocol, protocol)
        self.assertEqual("Unverified", profile["tokenSignature"])

        self.assertEqual(401, self.fetch(ROUTE, self.jwt("owner", trust=False))[0])
        self.assertEqual(401, self.fetch(ROUTE)[0])
        self.assertEqual(403, self.fetch(ROUTE, self.jwt("admin"))[0])
        self.assertEqual(403, self.fetch(ROUTE, operator, ingress=True)[0])

        for _ in range(40):
            status, raw, protocol = self.fetch(ROUTE, self.jwt("owner"))
            self.assertEqual(200, status)
            body = json.loads(raw)
            access = body["access"]
            if (access["http401"], access["http403"]) == ("2", "1"):
                break
            time.sleep(0.1)
        else:
            self.fail("post-handler 401/403 totals did not match exact observed responses")
        self.assertEqual({"version", "policy", "transport", "access", "requestTokenSignatureAssessment"}, set(body))
        self.assertEqual(profile["policyVersion"], body["policy"]["version"])
        self.assertEqual("MeetsPolicy", body["requestTokenSignatureAssessment"])
        self.assertEqual({"source": "worker-listener", "keyEstablishmentEvidence": "VerifiedClassical",
            "policyAssessment": profile["transportKeyEstablishment"], "workerTlsVersion": protocol}, body["transport"])
        self.assertEqual((body["policy"]["transportRequirement"], body["policy"]["signatureRequirement"]), ("Classical", "Classical"))

        response_digest = hashlib.sha256(raw).hexdigest()
        query = f"""SELECT count(DISTINCT governance->>'outcome') FROM observability.governance_archive
            WHERE governance->>'deployment'='{deployment}' AND governance->>'actor'='{self.owner}'
              AND governance->>'artifactDigest'='{response_digest}' AND governance->>'outcome' IN ('4','5')"""
        for _ in range(20):
            if self.sql("orchestrix_test", query).stdout.strip() == "2":
                break
            time.sleep(0.1)
        else:
            self.fail("missing durable intent or handoff for exact trust response")

        cli = subprocess.run([self.tools["dotnet"], str(self.root / "cli/OrchestrixCli.dll"),
            "--loopback-ca", str(self.tls_cert), "--origin", f"https://127.0.0.1:{self.web_port}",
            "--token-stdin", "--json", "platform", "trust"], input=self.jwt("owner") + "\n", text=True,
            capture_output=True, cwd=self.root, env=env, timeout=15)
        self.assertEqual(0, cli.returncode)
        shown = json.loads(cli.stdout)["data"]
        self.assertEqual(body["transport"], shown["transport"])
        self.assertEqual(("2", "1"), (shown["access"]["http401"], shown["access"]["http403"]))
        activate([])
        self.assertEqual(403, self.fetch(ROUTE, self.jwt("owner"))[0])


if __name__ == "__main__":
    unittest.main(argv=[__file__, "InstalledTrust.test_installed_trust_uses_negotiation_and_retained_status_counters"], verbosity=2)
