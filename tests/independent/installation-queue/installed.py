"""Exercise the published Worker, real queue, signed identity, CLI and PostgreSQL journal."""
import base64
import hashlib
import http.client
import importlib.util
import json
import os
from pathlib import Path
import secrets
import subprocess
import time
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location("installed_engineering", ROOT / "tests/independent/engineering/test_installed_runtime.py")
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
ROUTE = "/api/v1/platform/queue"
OPERATION = "installation.queue.read"
SCOPE = "platform:queue:read"


class InstalledQueue(fixture.InstalledEngineeringWorker):
    log_directory = "v06-1/installation-queue"

    def jwt(self, subject):
        signed = super().jwt(subject)
        if subject == "outsider":
            return signed
        header, claims, _ = signed.split(".")
        payload = json.loads(base64.urlsafe_b64decode(claims + "=" * (-len(claims) % 4)))
        payload["scope"] += " identity:read " + SCOPE
        body = header + "." + fixture.b64(json.dumps(payload).encode())
        return body + "." + fixture.b64(self.openssl("dgst", "-sha256", "-sign", str(self.signer), data=body.encode()))

    def fetch(self, method, path, bearer):
        conn = http.client.HTTPSConnection("127.0.0.1", self.web_port, context=self.tls, timeout=6)
        try:
            conn.request(method, path, headers={"Authorization": "Bearer " + bearer})
            response = conn.getresponse()
            raw = response.read(256)
            if path == ROUTE and response.status == 200:
                self.assertEqual("no-store", response.getheader("Cache-Control"))
                self.assertEqual(len(raw), int(response.getheader("Content-Length")))
            return response.status, raw
        finally:
            conn.close()

    def test_installed_queue_observation_preserves_machine_authority(self):
        deployment = str(uuid.uuid4())
        check = str(uuid.uuid4())
        check_route = "/api/v1/tasks/" + check
        directory = self.root / "queue-grants"
        directory.mkdir(mode=0o700)
        grant_file = directory / "grants.json"
        approval = "uninitialized"
        env = {"HOME": str(self.root), "PATH": os.defpath, "DOTNET_CLI_TELEMETRY_OPTOUT": "1"}

        def activate(principals):
            nonlocal approval
            pending = directory / "new.json"
            with pending.open("xb") as stream:
                os.fchmod(stream.fileno(), 0o600)
                stream.write(json.dumps({"version": 1, "deployment": deployment,
                    "grants": [{"principal": p, "operation": OPERATION} for p in principals]}).encode())
            pending.replace(grant_file)
            digest = hashlib.sha256(grant_file.read_bytes()).hexdigest()
            result = subprocess.run([self.tools["dotnet"], str(self.root / "worker/Orchestrix.Worker.dll"),
                "installation-grants", "activate", str(grant_file), deployment, approval, digest],
                capture_output=True, cwd=self.root, env=env, timeout=20)
            self.assertEqual(0, result.returncode, "disposable grant activation")
            approval = str(uuid.UUID(result.stdout.decode().strip()))

        activate([self.owner])
        reader, submitter = secrets.token_hex(32), secrets.token_hex(32)
        settings = {"INSTALLATION_GRANTS_FILE": str(grant_file), "GOVERNANCE_DEPLOYMENT_ID": deployment,
            "READ_TOKEN": reader, "SUBMIT_TOKEN": submitter, "ADMISSION": "enabled", "DISPATCH": "disabled",
            "CAPACITY": "2", "TELEMETRY_RETENTION_SECONDS": "60", "TELEMETRY_CAPACITY": "8"}
        worker = {"ORCHESTRIX_MANAGEMENT_" + key: value for key, value in settings.items()}
        self.start_worker(engineering_env=worker)

        operator = self.jwt("owner")
        self.assertEqual(401, self.fetch("PUT", check_route, operator)[0])
        self.assertEqual(401, self.fetch("GET", check_route, operator)[0])
        self.assertEqual(401, self.fetch("GET", check_route + "/telemetry", operator)[0])
        self.assertEqual(403, self.fetch("PUT", check_route, reader)[0])
        self.assertEqual(202, self.fetch("PUT", check_route, submitter)[0])
        self.assertEqual(200, self.fetch("GET", check_route, reader)[0])
        self.assertEqual(200, self.fetch("GET", check_route + "/telemetry", reader)[0])
        self.assertEqual(401, self.fetch("GET", ROUTE, reader)[0])
        self.assertEqual(401, self.fetch("GET", ROUTE, self.jwt("outsider"))[0])
        self.assertEqual(403, self.fetch("GET", ROUTE, self.jwt("admin"))[0])

        def observation():
            status, raw = self.fetch("GET", ROUTE, self.jwt("owner"))
            if status != 200:
                raise self.http_failure("installation-queue", 200, status)
            body = json.loads(raw)
            self.assertEqual({"version", "observedAtUtc", "ready", "capacity", "queuedChecks", "completedChecks"}, set(body))
            self.assertEqual((1, True, 2), (body["version"], body["ready"], body["capacity"]))
            return raw, (body["queuedChecks"], body["completedChecks"])

        raw, counts = observation()
        self.assertEqual((1, 0), counts)
        response_digest = hashlib.sha256(raw).hexdigest()
        query = f"""SELECT count(DISTINCT governance->>'outcome')
            FROM observability.governance_archive
            WHERE governance->>'deployment'='{deployment}' AND governance->>'actor'='{self.owner}'
              AND governance->>'artifactDigest'='{response_digest}' AND governance->>'outcome' IN ('4','5')"""
        for _ in range(20):
            if self.sql("orchestrix_test", query).stdout.strip() == "2":
                break
            time.sleep(0.1)
        else:
            self.fail("missing durable intent or server-side handoff for the exact response digest")

        cli = subprocess.run([self.tools["dotnet"], str(self.root / "cli/OrchestrixCli.dll"),
            "--loopback-ca", str(self.tls_cert), "--origin", f"https://127.0.0.1:{self.web_port}",
            "--token-stdin", "--json", "platform", "queue"], input=self.jwt("owner") + "\n", text=True,
            capture_output=True, cwd=self.root, env=env, timeout=15)
        self.assertEqual(0, cli.returncode)
        shown = json.loads(cli.stdout)["data"]
        self.assertEqual(counts, (shown["queuedChecks"], shown["completedChecks"]))

        self.stop()
        worker["ORCHESTRIX_MANAGEMENT_DISPATCH"] = "enabled"
        self.start_worker(engineering_env=worker)
        for _ in range(40):
            if observation()[1] == (0, 1):
                break
            time.sleep(0.1)
        else:
            self.fail("retained machine diagnostic did not complete after restart")
        activate([])
        self.assertEqual(403, self.fetch("GET", ROUTE, self.jwt("owner"))[0])
        self.assertEqual(200, self.fetch("GET", check_route, reader)[0])


if __name__ == "__main__":
    unittest.main(argv=[__file__, "InstalledQueue.test_installed_queue_observation_preserves_machine_authority"], verbosity=2)
