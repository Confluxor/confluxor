"""Offline public-plan contracts. Does not provision or resolve a secret reference."""
import copy
import hashlib
import importlib.util
import json
import pathlib
import subprocess
import sys
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[3]
SPEC = importlib.util.spec_from_file_location("pilot_plan", ROOT / "scripts/pilot_plan.py")
PLAN = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(PLAN)


class PilotPlanChecks(unittest.TestCase):
    def setUp(self):
        self.api = json.loads((ROOT / "deploy/pilot/api.json").read_text())

    def rejected(self, value):
        with self.assertRaises(PLAN.InvalidPlan):
            PLAN.validate(value)

    def run_cli(self, command, content):
        with tempfile.TemporaryDirectory(prefix="orchestrix-pilot-plan-") as folder:
            path = pathlib.Path(folder) / "public.json"
            path.write_text(content)
            return subprocess.run([sys.executable, "-I", "-B", str(ROOT / "scripts/pilot_plan.py"), command, str(path)],
                                  capture_output=True, text=True, timeout=10)

    def test_three_profiles_validate_and_preserve_headless_option(self):
        for name in ("api", "team", "local-rehearsal"):
            with self.subTest(profile=name):
                value = PLAN.load(ROOT / f"deploy/pilot/{name}.json")
                result = PLAN.render(value)
                self.assertEqual(result["profile"], name)
                self.assertFalse(result["deploymentReady"])
                self.assertTrue(value["publicConfiguration"]["cliAvailable"])
                self.assertEqual(value["publicConfiguration"]["portal"], "team" if name == "team" else "disabled")
                self.assertEqual(result["mutations"], 0)
                self.assertEqual(result["credentialsResolved"], 0)
                self.assertEqual(result["networkCalls"], 0)

    def test_digest_is_order_independent_and_covers_changes(self):
        reversed_plan = dict(reversed(list(self.api.items())))
        expected = hashlib.sha256(json.dumps(self.api, sort_keys=True, separators=(",", ":"), ensure_ascii=True).encode()).hexdigest()
        self.assertEqual(PLAN.render(reversed_plan)["configurationSha256"], expected)
        changed = copy.deepcopy(self.api)
        changed["backup"]["retentionDays"] = 8
        self.assertNotEqual(PLAN.render(changed)["configurationSha256"], expected)

    def test_runtime_controls_cannot_be_enabled_by_plan(self):
        for name in self.api["controls"]:
            with self.subTest(control=name):
                changed = copy.deepcopy(self.api)
                changed["controls"][name] = True
                self.rejected(changed)
        environment = PLAN.render(self.api)["runtimeEnvironment"]
        for name in ("ADMISSION", "DISPATCH", "PUBLICATION"):
            self.assertEqual(environment["ORCHESTRIX_MANAGEMENT_" + name], "disabled")

    def test_security_invariants_fail_closed(self):
        for section, name, value in (
            ("database", "tls", "prefer"), ("database", "productionAccess", True),
            ("target", "metadataTokensRequired", False), ("target", "encryptedVolumes", False),
            ("target", "metadataHopLimit", 2), ("target", "sshEnabled", True),
            ("workers", "network", "host"), ("workers", "hostDaemonSocket", True),
            ("workers", "serviceCredentialAccess", True), ("workers", "metadataAccess", True),
            ("workers", "readOnlyRoot", False), ("workers", "noNewPrivileges", False),
            ("publisher", "exactRevisionApproval", False), ("publisher", "draftOnly", False),
            ("publisher", "noAutomaticClaimReset", False), ("backup", "encrypted", False),
            ("telemetry", "rawPayloads", True), ("telemetry", "credentialValues", True),
            ("ingress", "publicEnabled", True), ("ingress", "verifyBackendCertificate", False),
            ("ingress", "forwardedIdentityTrusted", True), ("inference", "maximumUsd", "0.000001"),
        ):
            with self.subTest(section=section, field=name):
                changed = copy.deepcopy(self.api)
                changed[section][name] = value
                self.rejected(changed)

    def test_separate_identities_and_credentials_required(self):
        changed = copy.deepcopy(self.api)
        changed["identities"]["publisher"] = changed["identities"]["worker"]
        self.rejected(changed)
        changed = copy.deepcopy(self.api)
        changed["database"]["migratorCredentialRef"] = changed["database"]["runtimeCredentialRef"]
        self.rejected(changed)

    def test_publisher_and_inference_credentials_cannot_share_reference(self):
        self.api["publisher"]["credentialRef"] = self.api["inference"]["credentialRef"]
        self.rejected(self.api)

    def test_reference_values_never_expand_or_echo(self):
        for secret in ("secret-literal-do-not-echo", "file:///private/not-a-public-config", "${PASSWORD}", "https://secrets.invalid/token"):
            changed = copy.deepcopy(self.api)
            changed["inference"]["credentialRef"] = secret
            result = self.run_cli("plan", json.dumps(changed))
            self.assertEqual(result.returncode, 2)
            self.assertNotIn(secret, result.stdout + result.stderr)
            self.assertEqual(json.loads(result.stdout)["field"], "inference-reference")
        result = PLAN.render(self.api)
        self.assertNotIn(self.api["inference"]["credentialRef"], json.dumps(result))

    def test_duplicate_unknown_and_missing_properties_denied(self):
        duplicate = json.dumps(self.api).replace('"schema": 1', '"schema": 1, "schema": 1')
        self.assertEqual(self.run_cli("plan", duplicate).returncode, 2)
        for section in (None, "database", "workers"):
            changed = copy.deepcopy(self.api)
            (changed if section is None else changed[section])["operatorApproved"] = True
            self.rejected(changed)
        del self.api["backup"]
        self.rejected(self.api)

    def test_size_and_json_parser_bounds(self):
        for invalid in ("x" * 65537, "{", "[" * 2000 + "]" * 2000, "{\"schema\":NaN}"):
            with self.subTest(length=len(invalid)):
                result = self.run_cli("plan", invalid)
                self.assertEqual(result.returncode, 2)
                self.assertNotIn("Traceback", result.stderr)

    def test_exact_types_resource_limits_and_scope(self):
        for section, name, value in ((None, "schema", True), ("target", "metadataHopLimit", True),
                                     ("backup", "retentionDays", 0), ("ingress", "backendOrigin", "https://public.invalid:8443"),
                                     ("inference", "model", "arn:aws:bedrock:*")):
            changed = copy.deepcopy(self.api)
            (changed if section is None else changed[section])[name] = value
            self.rejected(changed)
        self.api["workers"]["resources"]["pids"] = 99999
        self.rejected(self.api)

    def test_pins_do_not_self_attest_readiness(self):
        for artifact in self.api["artifacts"].values():
            artifact["sha256"] = "a" * 64
        result = self.run_cli("require-ready", json.dumps(self.api))
        self.assertEqual(result.returncode, 3)
        output = json.loads(result.stdout)
        self.assertEqual(output["unresolvedArtifactPins"], 0)
        self.assertFalse(output["deploymentReady"])
        self.assertEqual(len(output["gates"]), 11)
        self.assertTrue(all(gate["state"] == "open" and gate["ownerRole"] and gate["requiredEvidence"] for gate in output["gates"]))
        self.assertIn("production-composition", [gate["id"] for gate in output["gates"]])

    def test_migration_order_immutable_and_no_apply_command(self):
        changed = copy.deepcopy(self.api)
        changed["migrationOrder"] = list(reversed(changed["migrationOrder"]))
        self.rejected(changed)
        result = self.run_cli("apply", json.dumps(self.api))
        self.assertEqual(result.returncode, 2)
        self.assertNotIn('"deploymentReady":true', result.stdout)

    def test_concrete_service_template_retains_real_entrypoint_and_disabled_state(self):
        unit = (ROOT / "deploy/pilot/management.service.in").read_text()
        self.assertIn("Orchestrix.Worker.dll manage", unit)
        self.assertIn("User=orchestrix-api", unit)
        self.assertIn("StandardInput=file:", unit)
        self.assertIn("IPAddressDeny=any", unit)
        self.assertIn("IPAddressAllow=localhost", unit)
        self.assertNotIn("[Install]\n", unit)
        public = (ROOT / "deploy/pilot/management-public.env.example").read_text()
        for name in ("ADMISSION", "DISPATCH", "PUBLICATION"):
            self.assertIn("ORCHESTRIX_MANAGEMENT_" + name + "=disabled", public)
        self.assertNotIn("TOKEN=", public)
        self.assertNotIn("PASSWORD=", public)


if __name__ == "__main__":
    unittest.main()
