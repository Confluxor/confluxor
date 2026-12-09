"""Verify the published Worker incident engine, authorized read, CLI and PostgreSQL evidence."""
import base64
import hashlib
import http.client
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import time
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location("installed_support", ROOT / "tests/independent/engineering/test_installed_runtime.py")
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
ROUTE = "/api/v1/platform/observability/incidents"
OPERATION = "installation.incidents.read"
SCOPE = "platform:incidents:read"


class InstalledIncidents(fixture.InstalledEngineeringWorker):
    log_directory = "v06-1/installed-installation-incidents"

    def jwt(self, subject, include_incident_scope=True):
        signed = super().jwt(subject)
        header, claims, _ = signed.split(".")
        payload = json.loads(base64.urlsafe_b64decode(claims + "=" * (-len(claims) % 4)))
        payload["scope"] += " identity:read" + (" " + SCOPE if include_incident_scope else "")
        body = header + "." + fixture.b64(json.dumps(payload).encode())
        return body + "." + fixture.b64(self.openssl("dgst", "-sha256", "-sign", str(self.signer), data=body.encode()))

    def fetch(self, bearer):
        connection = http.client.HTTPSConnection("127.0.0.1", self.web_port, context=self.tls, timeout=6)
        try:
            connection.request("GET", ROUTE, headers={"Authorization": "Bearer " + bearer})
            response = connection.getresponse()
            raw = response.read(1024)
            if response.status == 200:
                self.assertEqual("no-store", response.getheader("Cache-Control"))
                self.assertEqual(len(raw), int(response.getheader("Content-Length")))
            return response.status, raw
        finally:
            connection.close()

    def test_installed_worker_evaluates_authorized_incident_aggregate(self):
        deployment = str(uuid.uuid4())
        instance_rule = str(uuid.uuid4())
        tenant_rule = str(uuid.uuid4())
        directory = self.root / "installation-incident-observation"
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
            "retentionDays": 1, "batchSize": 1, "deployment": deployment, "export": None,
            "operationsWorkspace": self.workspace})
        activate([self.owner])
        settings = {"INSTALLATION_GRANTS_FILE": str(grants), "GOVERNANCE_DEPLOYMENT_ID": deployment,
            "OBSERVABILITY_FILE": str(sampler), "ADMISSION": "disabled", "DISPATCH": "disabled"}
        self.start_worker(engineering_env={"ORCHESTRIX_MANAGEMENT_" + key: value for key, value in settings.items()})
        self.assertEqual(401, self.fetch(self.jwt("owner", include_incident_scope=False))[0])
        self.assertEqual(403, self.fetch(self.jwt("admin"))[0])

        def put_policy(rule, metric):
            policy = {"rule": rule, "version": 1, "metric": metric, "enabled": True, "windowSeconds": 120,
                "minimumSamples": 1, "threshold": 0, "atOrAbove": True, "severity": 1, "escalateSeconds": 120}
            status, _ = self.api("POST", f"/api/v1/workspaces/{self.workspace}/observability/policies/{rule}",
                                 policy, subject="admin")
            self.assertEqual(204, status)

        put_policy(tenant_rule, "FailureRate")
        status, raw = self.fetch(self.jwt("owner"))
        self.assertEqual(200, status)
        suppressed = json.loads(raw)
        self.assertEqual("awaiting-evaluation", suppressed["coverage"])
        self.assertEqual("withheld", suppressed["suppression"])
        self.assertIsNone(suppressed["series"][0]["value"])

        put_policy(instance_rule, "ServiceUnavailable")
        observation = None
        for _ in range(120):
            status, raw = self.fetch(self.jwt("owner"))
            if status == 200:
                body = json.loads(raw)
                if body["coverage"] == "current":
                    observation = body
                    break
            else:
                self.assertEqual(409, status)
            time.sleep(0.15)
        self.assertIsNotNone(observation, "stock incident engine did not retain eligible installation evidence")
        self.assertEqual([{"name": "active-incidents", "value": 1}], observation["series"])
        self.assertEqual("none", observation["suppression"])
        self.assertEqual([], observation["evidenceLinks"])
        for identifier in (self.workspace, self.owner, self.admin, instance_rule, tenant_rule):
            self.assertNotIn(identifier.encode(), raw)

        def sql(query):
            return self.sql("orchestrix_test", query).stdout.strip()

        self.assertEqual("Open|NormalVariation|1", sql(f"""SELECT i.state || '|' || i.drift_state || '|' || i.policy_version
            FROM observability.incidents i JOIN observability.incident_policies p
            ON p.workspace_id=i.workspace_id AND p.rule_id=i.rule_id AND p.version=i.policy_version
            WHERE i.workspace_id='{self.workspace}' AND i.rule_id='{instance_rule}' AND p.policy->>'metric'='ServiceUnavailable'
            AND i.evaluated_at>=clock_timestamp() - interval '2 minutes'"""))
        self.assertEqual("1", sql(f"""SELECT count(*) FROM observability.incident_policies
            WHERE workspace_id='{self.workspace}' AND rule_id='{tenant_rule}' AND policy->>'metric'='FailureRate'"""))

        response_digest = hashlib.sha256(raw).hexdigest()
        query = f"""SELECT count(DISTINCT governance->>'outcome') FROM observability.governance_archive
            WHERE governance->>'deployment'='{deployment}' AND governance->>'actor'='{self.owner}'
              AND governance->>'recipient'='{self.owner}' AND governance->>'artifactDigest'='{response_digest}'
              AND governance->>'outcome' IN ('4','5') AND NOT (governance ? 'workspace')"""
        for _ in range(20):
            if sql(query) == "2":
                break
            time.sleep(0.1)
        else:
            self.fail("missing durable intent or completed server handoff for exact incident response")

        def run_cli():
            return subprocess.run([self.tools["dotnet"], str(self.root / "cli/OrchestrixCli.dll"),
                "--loopback-ca", str(self.tls_cert), "--origin", f"https://127.0.0.1:{self.web_port}",
                "--token-stdin", "--json", "platform", "incidents"], input=self.jwt("owner") + "\n", text=True,
                capture_output=True, cwd=self.root, env=env, timeout=15)

        for _ in range(5):
            cli = run_cli()
            result = json.loads(cli.stdout)
            if cli.returncode == 0:
                break
            self.assertEqual(409, result["httpStatus"])
            time.sleep(0.15)
        self.assertEqual(0, cli.returncode)
        self.assertEqual(observation["series"], result["data"]["series"])
        activate([])
        self.assertEqual(403, self.fetch(self.jwt("owner"))[0])


if __name__ == "__main__":
    unittest.main(argv=[__file__, "InstalledIncidents.test_installed_worker_evaluates_authorized_incident_aggregate"], verbosity=2)
