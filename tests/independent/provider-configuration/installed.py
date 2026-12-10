"""Run a signed, enrollment-only provider lifecycle through published Worker and CLI."""
import base64
from datetime import datetime, timedelta, timezone
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location("installed_engineering", ROOT / "tests/independent/engineering/test_installed_runtime.py")
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
spec = importlib.util.spec_from_file_location("qualified_runtime", ROOT / "tests/independent/engineering/qualified_runtime.py")
qualification_fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(qualification_fixture)
OPERATIONS = ("providers.read", "providers.configure", "engineering.read", "engineering.stage", "engineering.activate", "engineering.rollback")
ROUTE = "/api/v1/platform/provider-configuration"


class InstalledProviderConfiguration(fixture.InstalledEngineeringWorker):
    log_directory = "v06-1/provider-configuration"

    def jwt(self, subject):
        header, claims, _ = super().jwt(subject).split(".")
        payload = json.loads(base64.urlsafe_b64decode(claims + "=" * (-len(claims) % 4)))
        payload["scope"] += " " + " ".join("platform:" + operation.replace(".", ":") for operation in OPERATIONS)
        body = header + "." + fixture.b64(json.dumps(payload).encode())
        return body + "." + fixture.b64(self.openssl("dgst", "-sha256", "-sign", str(self.signer), data=body.encode()))

    def test_installed_provider_configuration_loads_signed_model_and_rollback(self):
        root = self.root / "approved-provider-configurations"
        root.mkdir(mode=0o700)
        deployment, default, alternate = (str(uuid.uuid4()) for _ in range(3))
        provider, model, revision = "fixture-local", "fixture-model", "fixture-model-v1"
        worker = str(self.root / "worker/Orchestrix.Worker.dll")
        env = {"HOME": str(self.root), "PATH": os.defpath, "DOTNET_CLI_TELEMETRY_OPTOUT": "1"}
        now = datetime.now(timezone.utc)
        def stamp(seconds):
            return (now + timedelta(seconds=seconds)).isoformat()

        def private(name, value):
            path = root / name
            with path.open("xb") as stream:
                os.fchmod(stream.fileno(), 0o600)
                stream.write(json.dumps(value).encode())
            return path, hashlib.sha256(path.read_bytes()).hexdigest()

        key, anchor = root / "assessment-key.pem", root / "assessment-trust.der"
        self.openssl("genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", str(key))
        anchor.write_bytes(self.openssl("pkey", "-in", str(key), "-pubout", "-outform", "DER"))
        self.addCleanup(key.unlink, missing_ok=True)
        evidence = dict(version=1, contract="orchestrix-inference-v1", provider=provider, model=model, modelRevision=revision,
            funding="local", endpoint="https://127.0.0.1:1/v1/dispatch", certificateSha256="1"*64, recipient="fixture-recipient",
            location="inside", enforcement="contained-offline-v1", healthy=True, modelReady=True, assessmentSha256="2"*64,
            localMemoryMiB=128, maximumConcurrent=1, priceVersion="fixture-price", currency="USD", maximumUsd=0, prepaidBalanceUsd=None,
            inputBytes=4096, inputTokens=4096, outputTokens=64, outputBytes=256, verifiedAt=stamp(-1), statusExpiresAt=stamp(900),
            expiresAt=stamp(1800), observations=[dict(fixture=f, reviewVersion="fixture-review", reviewedAt=stamp(-2),
                latencyMs=1, totalTokens=5, passed=True) for f in ("one","two")])
        payload = json.dumps(evidence).encode()
        signature = qualification_fixture.p1363(self.openssl("dgst", "-sha256", "-sign", str(key), data=payload))
        signed, _ = private("qualification.json", dict(version=1, algorithm="ES256",
            payload=base64.b64encode(payload).decode(), signature=base64.b64encode(signature).decode()))
        base = dict(self.base_catalog, version=2, profile="subscription-first", readPaths=[self.source_path],
            writablePaths=[self.source_path], checks=["source-sha256"], expectedSourceSha256={self.source_path:hashlib.sha256(self.after.encode()).hexdigest()})
        for name in ("jsonCheckPath","jsonCheckProperty","jsonCheckExpected","context"):
            base.pop(name, None)
        before, before_digest = private(uuid.UUID(default).hex + ".json", base)
        run = dict(run=str(uuid.uuid4()), member=self.owner, task=self.task, revision="fixture-source", mode="Analyze",
            provider=provider, model=model, funding="Local", recipient=evidence["recipient"],
            qualificationSha256=hashlib.sha256(payload).hexdigest().upper(), maximumRunUsd=0, expiresAt=stamp(600))
        selected = dict(base, profile="qualified-inference", gateways=dict(evidenceFiles=[str(signed)], runs=[run,
            dict(run, run=str(uuid.uuid4()), fallbackFrom=run["run"])]))
        _, selected_digest = private(uuid.UUID(alternate).hex + ".json", selected)
        inventory, digest = private("inventory.json", dict(version=1, deployment=deployment, default=default,
            generations=[dict(id=default, revision=before_digest), dict(id=alternate, revision=selected_digest)]))
        grants, grant_digest = private("grants.json", dict(version=1, deployment=deployment,
            grants=[dict(principal=self.owner, operation="installation." + name) for name in OPERATIONS]))
        accepted = subprocess.run([self.tools["dotnet"], worker, "installation-grants", "activate", str(grants),
            deployment, "uninitialized", grant_digest], cwd=self.root, env=env, timeout=20, capture_output=True)
        self.assertEqual(0, accepted.returncode)
        settings = dict(GOVERNANCE_DEPLOYMENT_ID=deployment, INSTALLATION_GRANTS_FILE=str(grants),
            ENGINEERING_FILE=str(before), ENGINEERING_GENERATIONS_FILE=str(inventory), ENGINEERING_GENERATIONS_SHA256=digest,
            ADMISSION="disabled", DISPATCH="disabled", PUBLICATION="disabled")
        environment = {"ORCHESTRIX_MANAGEMENT_"+name:value for name,value in settings.items()}
        environment["ORCHESTRIX_ENGINEERING_GATEWAY_TRUST_KEY"] = str(anchor)
        self.start_worker(engineering_env=environment)

        def registry():
            status, body = self.api("GET", "/api/v1/platform/providers")
            if status != 200:
                raise self.http_failure("provider-registry", 200, status)
            return {entry["id"]: entry for entry in body["providers"]}

        def cli(*args):
            result = subprocess.run([self.tools["dotnet"], str(self.root / "cli/OrchestrixCli.dll"),
                "--loopback-ca", str(self.tls_cert), "--origin", f"https://127.0.0.1:{self.web_port}", "--token-stdin",
                "--json", "platform", "provider-config", *args], input=self.jwt("owner")+"\n", text=True,
                capture_output=True, cwd=self.root, env=env, timeout=15)
            self.assertEqual(0,result.returncode)
            return json.loads(result.stdout)["data"]

        self.assertFalse(any(entry["enabled"] for entry in registry().values()))
        body = dict(version=1, expectedInventory=digest, expectedVersion=0, generation=alternate)
        self.assertEqual(403, self.api("POST", ROUTE+"/plan", body, subject="admin")[0])
        status, plan = self.api("POST", ROUTE+"/plan", body)
        self.assertEqual(200, status)
        op = str(uuid.uuid4())
        stage = cli("stage", op, "0", digest, alternate, plan["planDigest"])
        self.assertEqual(stage, cli("stage", op, "0", digest, alternate, plan["planDigest"]))
        activation = cli("activate", str(uuid.uuid4()), "1", digest, "1")
        self.assertEqual(default, cli()["runningGeneration"])
        self.assertNotIn(provider, registry())
        self.stop()
        self.start_worker(engineering_env=environment)
        running = registry()[provider]
        self.assertEqual((True, model), (running["enabled"], running["configuredModel"]))
        selected_view = next(item for item in cli()["generations"] if item["generation"] == alternate)
        self.assertTrue(selected_view["hasEnrolledFallback"])
        self.assertEqual(revision, selected_view["providers"][0]["modelRevision"])
        rollback = cli("rollback", str(uuid.uuid4()), "2", digest, "0")
        self.stop()
        self.start_worker(engineering_env=environment)
        self.assertNotIn(provider, registry())
        self.assertEqual(default, cli()["runningGeneration"])
        rows = self.sql("orchestrix_test", f"""SELECT version,operation_id,actor_id,generation_id
            FROM orchestration.engineering_generation WHERE deployment_id='{deployment}' ORDER BY version""").stdout.strip().splitlines()
        self.assertEqual([f"{event['version']}|{event['operation']}|{self.owner}|{event['generation']}"
            for event in (stage, activation, rollback)], rows)


if __name__ == "__main__":
    unittest.main(argv=[__file__, "InstalledProviderConfiguration.test_installed_provider_configuration_loads_signed_model_and_rollback"], verbosity=2)
