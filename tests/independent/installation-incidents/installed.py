"""Verify the published Worker incident engine, authorized read, CLI and PostgreSQL evidence."""
import base64
import datetime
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

    def jwt(self, subject, include_incident_scope=True, extra_scopes=""):
        signed = super().jwt(subject)
        header, claims, _ = signed.split(".")
        payload = json.loads(base64.urlsafe_b64decode(claims + "=" * (-len(claims) % 4)))
        payload["scope"] += " identity:read" + (" " + SCOPE if include_incident_scope else "") + extra_scopes
        body = header + "." + fixture.b64(json.dumps(payload).encode())
        return body + "." + fixture.b64(self.openssl("dgst", "-sha256", "-sign", str(self.signer), data=body.encode()))

    def fetch(self, bearer, route=ROUTE):
        connection = http.client.HTTPSConnection("127.0.0.1", self.web_port, context=self.tls, timeout=6)
        try:
            connection.request("GET", route, headers={"Authorization": "Bearer " + bearer})
            response = connection.getresponse()
            raw = response.read(8192)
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

        def activate(principals, operations=(OPERATION,)):
            nonlocal approval
            staged = directory / "staged.json"
            private(staged, {"version": 1, "deployment": deployment,
                "grants": [{"principal": principal, "operation": operation} for principal in principals for operation in operations]})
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

        self.stop()
        self.retained_evaluation(deployment, directory, settings, private, activate, sql, env)

    def retained_evaluation(self, deployment, directory, settings, private, activate, sql, env):
        rule, tenant = str(uuid.uuid4()), str(uuid.uuid4())
        source = [rule, tenant, self.task, str(int(time.time()) - 300)]

        def produce(action):
            return self.command("dotnet", str(self.seed), "installation-evaluation", *self.seed_args, action,
                                *source, data=self.password + "\n").stdout.strip()

        pin = produce("enroll")
        self.assertRegex(pin, r"^[0-9a-f]{64}$")
        enrollment = directory / "evaluation.json"
        private(enrollment, {"version": 1, "deployment": deployment, "workspace": self.workspace,
            "rules": [{"rule": rule, "version": 1, "policySha256": pin, "drift": drift} for drift in (False, True)]})
        operations = tuple("installation.telemetry." + view + ".read" for view in ("quality", "drift"))
        profile_operations = ("installation.telemetry.profiles.read", "installation.telemetry.profiles.manage",
                              "installation.runtime.read", "installation.observability.read")
        activate([self.owner], operations + profile_operations)
        launch = {**settings, "INSTALLATION_EVALUATION_FILE": str(enrollment),
                  "INSTALLATION_EVALUATION_SHA256": hashlib.sha256(enrollment.read_bytes()).hexdigest()}
        baseline, alternate = uuid.uuid4(), uuid.uuid4()
        baseline_file, alternate_file = (directory / (item.hex + ".json") for item in (baseline, alternate))
        settings_body = json.loads(Path(settings["OBSERVABILITY_FILE"]).read_bytes())
        private(baseline_file, settings_body)
        private(alternate_file, {**settings_body, "sampleSeconds": 3, "traceSamplePercent": 0})
        inventory_file = directory / "sampling-profiles.json"
        private(inventory_file, {"version": 1, "deployment": deployment, "default": str(baseline),
            "profiles": [{"id": str(profile), "revision": hashlib.sha256(path.read_bytes()).hexdigest()}
                         for profile, path in ((baseline, baseline_file), (alternate, alternate_file))]})
        inventory = hashlib.sha256(inventory_file.read_bytes()).hexdigest()
        launch.update(ADMISSION="enabled", OBSERVABILITY_FILE=str(baseline_file), TELEMETRY_PROFILES_FILE=str(inventory_file),
                      TELEMETRY_PROFILES_SHA256=inventory)
        self.start_worker(engineering_env={"ORCHESTRIX_MANAGEMENT_" + key: value for key, value in launch.items()})
        scopes = " workspace:admin platform:telemetry:quality:read platform:telemetry:drift:read"
        token = self.jwt("owner", include_incident_scope=False, extra_scopes=scopes +
                         " platform:telemetry:profiles:read platform:telemetry:profiles:manage platform:observe")
        prefix = "/api/v1/platform/observability/"

        def observation(view, bearer=token, expected=200):
            status, raw = self.fetch(bearer, prefix + view)
            self.assertIn(status, expected if isinstance(expected, tuple) else (expected,))
            if status != 200:
                self.assertEqual(b"", raw)
                return None
            body = json.loads(raw)
            self.assertEqual((1, "installation-purpose", view, "enrolled"),
                             (body["version"], body["scope"], body["view"], body["coverage"]))
            for identity in (self.workspace, tenant, self.owner, self.admin, self.task, rule, pin, "fixture-model"):
                self.assertNotIn(identity.encode(), raw)
            return raw, body["series"]

        def point(coverage, observed=None, value=None, samples=None, drift=None):
            return [dict(metric="VerificationPassRate", coverage=coverage, evaluatedAtUtc=observed,
                         value=value, samples=samples, classification=drift)]

        observation("quality", expected=403)  # Administrator in the other workspace only.
        produce("grant-role")
        observation("quality", self.jwt("owner", False, " platform:telemetry:quality:read"), expected=403)
        self.assertEqual(400, self.fetch(token, prefix + "quality?workspace=" + tenant)[0])
        def retain(view, action, coverage):
            # Stock workers can evaluate every five seconds. Re-produce the exact fixture sample
            # if the live evaluator makes it incomparable before the read begins.
            for _ in range(3):
                produce(action)
                observed = observation(view, expected=(200, 403))
                if observed is not None and observed[1][0]["coverage"] == coverage:
                    return observed
            self.fail("The published read did not observe the synthetic source at the expected coverage")

        for view in ("quality", "drift"):
            self.assertEqual(point("insufficient-evidence"), retain(view, "insufficient", "insufficient-evidence")[1])

        def check_current(view, compare_cli=False):
            raw, series = retain(view, "evaluate", "current")
            observed = series[0]["evaluatedAtUtc"]
            self.assertIsInstance(observed, str)
            expected = point("current", observed, 0.8 if view == "quality" else None, 5,
                             "ConfirmedDrift" if view == "drift" else None)
            self.assertEqual(expected, series)
            if compare_cli:
                command = [self.tools["dotnet"], str(self.root / "cli/OrchestrixCli.dll"),
                    "--loopback-ca", str(self.tls_cert), "--origin", f"https://127.0.0.1:{self.web_port}",
                    "--token-stdin", "--json", "platform", view]
                for attempt in range(3):
                    if attempt:
                        expected = retain(view, "evaluate", "current")[1]
                    cli = subprocess.run(command, input=token + "\n", text=True,
                                         capture_output=True, cwd=self.root, env=env, timeout=15)
                    result = json.loads(cli.stdout)
                    if cli.returncode != 0:
                        self.assertEqual(403, result["httpStatus"])
                        continue
                    if result["data"]["series"] == expected:
                        break
                else:
                    self.fail("Published CLI did not observe the same retained evaluation as the API")
            digest = hashlib.sha256(raw).hexdigest()
            query = f"""SELECT count(DISTINCT governance->>'outcome') FROM observability.governance_archive
                WHERE governance->>'deployment'='{deployment}' AND governance->>'actor'='{self.owner}'
                  AND governance->>'recipient'='{self.owner}' AND governance->>'artifactDigest'='{digest}'
                  AND governance->>'outcome' IN ('4','5') AND NOT (governance ? 'workspace')"""
            for _ in range(25):
                if sql(query) == "2":
                    break
                time.sleep(0.1)
            else:
                self.fail("missing durable intent or handoff for exact evaluation bytes")

        for view in ("quality", "drift"):
            check_current(view, compare_cli=True)
            self.assertEqual(point("awaiting-evaluation"), retain(view, "acknowledge", "awaiting-evaluation")[1])
            check_current(view)  # Same acknowledged incident with a newer retained observation.
        self.assert_sampling_restart(launch, baseline, alternate, inventory, token, env)
        check_current("quality")
        activate([], operations)
        observation("quality", expected=403)  # Membership alone is insufficient.
        activate([self.owner], operations)
        check_current("quality")
        produce("withdraw-role")
        observation("quality", expected=403)
        produce("grant-role")
        check_current("drift")
        produce("withdraw-membership")
        observation("drift", expected=403)


    def assert_sampling_restart(self, launch, baseline, alternate, inventory, token, env):
        profile_path = "/api/v1/configuration/installation/telemetry/operations"
        runtime_path = "/api/v1/platform/runtime"

        def read(path):
            code, raw = self.fetch(token, path)
            self.assertEqual(200, code)
            return json.loads(raw)

        def selected(running, pending, version, loaded, seconds, trace):
            target = read(profile_path)
            self.assertEqual("managed", target["owner"])
            self.assertEqual((str(running), str(pending), version, loaded),
                (target["runningGeneration"], target["selectedGeneration"], target["version"], target["loadedVersion"]))
            self.assertEqual(dict(sampleSeconds=seconds, traceSamplePercent=trace, retentionDays=1, exportConfigured=False),
                             target["running"])

        def sample_after(cutoff, interval):
            deadline = time.monotonic() + 16
            while time.monotonic() < deadline:
                observed = read(runtime_path)
                self.assertEqual(interval, observed["sampleIntervalSeconds"])
                timestamps = sorted(datetime.datetime.fromisoformat(row["observedAtUtc"])
                                    for row in observed["samples"])
                recent = [value for value in timestamps if value > cutoff]
                if len(recent) >= 2:
                    self.assertGreaterEqual((recent[-1] - recent[-2]).total_seconds(), interval * 0.75)
                    return recent[-1]
                time.sleep(0.2)
            self.fail("No two new bounded runtime observations from the selected sampler")

        def change(*args):
            command = [self.tools["dotnet"], str(self.root / "cli/OrchestrixCli.dll"), "--loopback-ca", str(self.tls_cert),
                       "--origin", f"https://127.0.0.1:{self.web_port}", "--token-stdin", "--json", "platform",
                       "telemetry-profile", *args]
            result = subprocess.run(command, input=token + "\n", text=True, capture_output=True,
                                    cwd=self.root, env=env, timeout=15)
            self.assertEqual(0, result.returncode)

        def restart():
            self.stop()
            self.start_worker(engineering_env={"ORCHESTRIX_MANAGEMENT_" + key: value for key, value in launch.items()})

        def confirm_trace(interval, expected):
            # Admission tracing happens before the explicitly disabled dispatch fence.
            run = str(uuid.uuid4())
            route = f"/api/v1/workspaces/{self.workspace}/backlog/{self.task}/runs/{run}?mode=Analyze"
            status, denial = self.api("POST", route)
            self.assertEqual((422, "Denied", "PolicyDeferred"), (status, denial["status"], denial["reason"]))
            sample = sample_after(datetime.datetime.now(datetime.timezone.utc), interval)
            path = self.root / "state/operations-v1.json"
            for _ in range(20):
                history = json.loads(path.read_bytes()) if path.is_file() else {"samples": []}
                if any(datetime.datetime.fromisoformat(row["observedAt"]) >= sample for row in history["samples"]):
                    break
                time.sleep(0.1)
            else:
                self.fail("Worker did not persist its post-probe observation")
            spans = [row for row in history["spans"] if row["job"] == run]
            self.assertEqual(["Admission"] if expected else [], [row["operation"] for row in spans])
            for span in spans:
                self.assertEqual((self.workspace, self.task), (span["workspace"], span["task"]))
            self.assertEqual("0", self.sql("orchestrix_test",
                f"SELECT count(*) FROM orchestration.scheduled_jobs WHERE job_id='{run}'").stdout.strip())

        selected(baseline, baseline, 0, 0, 1, 100)
        confirm_trace(1, expected=True)
        change("stage", str(uuid.uuid4()), "0", inventory, str(alternate))
        change("activate", str(uuid.uuid4()), "1", inventory, "1")
        selected(baseline, alternate, 2, 0, 1, 100)
        restart()
        selected(alternate, alternate, 2, 2, 3, 0)
        confirm_trace(3, expected=False)
        change("rollback", str(uuid.uuid4()), "2", inventory, "0")
        selected(alternate, baseline, 3, 2, 3, 0)
        restart()
        selected(baseline, baseline, 3, 3, 1, 100)
        confirm_trace(1, expected=True)


if __name__ == "__main__":
    unittest.main(argv=[__file__, "InstalledIncidents.test_installed_worker_evaluates_authorized_incident_aggregate"], verbosity=2)
