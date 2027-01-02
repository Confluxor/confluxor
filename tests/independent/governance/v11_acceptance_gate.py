"""Offline V11 assurance-freeze and release eligibility with disposable signing roots."""

import base64
from contextlib import redirect_stderr, redirect_stdout
import copy
import csv
from datetime import datetime, timedelta, timezone
import hashlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "governance"))
import acceptance_gate
import development
import release_completeness as completeness

REPOSITORY = "mmeshref/confluxor"
NAMESPACE = "v1-acceptance@confluxor.org"
EXTERNAL = {"strict-codex-live", "hosted-draft", "production-database"}
TRANSFER_FILE = "docs/audit/v12.1-acceptance-transfers.csv"
GOVERNANCE_TRANSFER_FILE = "docs/audit/v13-governance-transfer.csv"
REQUIREMENT_FILE = "docs/audit/v1-requirements-matrix.csv"
POLICY_FILE = "governance/development-profile.json"
BASELINE_FILE = "governance/strict-v1/baseline.json"
RULESET_FILE = "governance/main-ruleset.json"
TRUST_FILE = "governance/strict-v1/acceptance-trust.json"
real_command = subprocess.check_output


def digest(value):
    return hashlib.sha256(value).hexdigest()


def wire(value):
    return json.dumps(value, sort_keys=True).encode()


def git(repo, *args):
    return real_command(["git", "-C", str(repo), *args], timeout=20)


def committed(name, revision="HEAD"):
    return git(ROOT, "show", f"{revision}:{name}")


class AcceptanceGateTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.scratch = tempfile.TemporaryDirectory(prefix="confluxor-v11-synthetic-")
        cls.addClassCleanup(cls.scratch.cleanup)
        cls.path = Path(cls.scratch.name).resolve()
        cls.repo = cls.path / "candidate"
        cls.repo.mkdir()
        git(cls.repo, "init", "-q")
        inventory = real_command([sys.executable, "-I", "-B", str(ROOT / "scripts/verify-v02.py"),
                                  "--cumulative", "--list"], cwd=ROOT, timeout=30)
        inventory_rows = inventory.decode().splitlines()
        cls.retained = {row.split()[0] for row in inventory_rows if " withdrawn: " not in row} - EXTERNAL
        matrix = committed(TRANSFER_FILE)
        requirements = committed(REQUIREMENT_FILE)
        governance = committed(GOVERNANCE_TRANSFER_FILE)
        transfers = list(csv.DictReader(io.StringIO(matrix.decode())))
        cls.transferred = {f"{row['Original milestone']}:{row['Requirement ID']}" for row in transfers}
        cls.transferred.update(EXTERNAL)
        cls.transferred.update(f"L121-{number:02}" for number in range(1, 12))
        cls.requirements = {row["id"] for row in csv.DictReader(io.StringIO(requirements.decode()))}
        cls.inputs = {"registrationSha256": digest(inventory), "transferSha256": digest(matrix),
                      "requirementsSha256": digest(requirements), "governanceTransferSha256": digest(governance)}
        baseline = json.loads(committed(BASELINE_FILE))
        # A disposable clean candidate carries the real canonical inventory and restored
        # historical policy bytes. It never has a remote or executes any workflow.
        profile = json.loads(committed(POLICY_FILE))
        profile["profile"] = "strict"
        synthetic_counts = wire({line.split()[0]: 1 for line in inventory_rows})
        files = {TRANSFER_FILE: matrix, REQUIREMENT_FILE: requirements, GOVERNANCE_TRANSFER_FILE: governance,
                 POLICY_FILE: wire(profile),
                 BASELINE_FILE: committed(BASELINE_FILE),
                 "scripts/verify-v02.py": f"import sys\nsys.stdout.buffer.write({synthetic_counts!r} if '--release-counts' in sys.argv else {inventory!r})\n".encode()}
        for name, expected in baseline["sha256"].items():
            original = committed(name, baseline["baseline"])
            if digest(original) != expected:
                raise AssertionError(f"Preserved strict policy differs: {name}")
            files[name] = (committed(name) if name in baseline.get("approvedReplacements", {}) or
                           name in baseline.get("ownerApprovedReplacements", {}) else original)
            if digest(files[name]) != development.strict_baseline_hashes(baseline)[name]:
                raise AssertionError(f"Approved strict policy differs: {name}")
        files["governance/release_completeness.py"] = committed("governance/release_completeness.py")
        files["tests/test_synthetic.py"] = b"def test_sample(): pass"
        files.update({path: b"# synthetic pilot check" for path in completeness.PRIVATE.values()})
        for name, contents in files.items():
            target = cls.repo / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(contents)
        git(cls.repo, "add", ".")
        git(cls.repo, "-c", "user.name=Acceptance fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "core.hooksPath=/dev/null", "commit", "--no-gpg-sign", "-qm", "synthetic strict candidate")
        cls.candidate = tuple(git(cls.repo, "rev-parse", "HEAD", "HEAD^{tree}").decode().splitlines())
        cls.keys = {}
        for role in ("reviewer", "verifier"):
            key = cls.path / role
            subprocess.run(["/usr/bin/ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-f", str(key)],
                           check=True, timeout=15)
            cls.keys[role] = key
        rules = json.loads((cls.repo / RULESET_FILE).read_bytes())["rules"]
        checks = next(rule["parameters"]["required_status_checks"] for rule in rules
                      if rule["type"] == "required_status_checks")
        publishers = {check["context"]: publisher for publisher, check in enumerate(checks, 4242)}
        cls.policy = {"schema": 1, "repository": REPOSITORY, "publishers": publishers, **{
            role: " ".join(path.with_suffix(".pub").read_text().split()[:2]) for role, path in cls.keys.items()}}
        cls.policy_bytes = wire(cls.policy)
        cls.strict_receipt = wire({"candidate": cls.candidate[0], "profile": "strict", "result": "verified",
                                   "reviewer": "synthetic reviewer", "implementer": "synthetic implementer",
                                   "evidence_reference": "fixture-only", "remote_enforcement_verified": True})

    def setUp(self):
        self.directory = Path(tempfile.mkdtemp(dir=self.path))
        self.packet = self.directory / "packet.json"
        self.trust = self.directory / "trust.json"
        self.strict = self.directory / "strict.json"
        self.trust.write_bytes(self.policy_bytes)
        self.strict.write_bytes(self.strict_receipt)
        self.remote_policy = self.policy_bytes
        self.remote_rules = copy.deepcopy(json.loads((self.repo / RULESET_FILE).read_bytes()))
        self.remote_rules.update(source=REPOSITORY, id=11)
        for rule in self.remote_rules["rules"]:
            if rule["type"] == "required_status_checks":
                for check in rule["parameters"]["required_status_checks"]:
                    check["integration_id"] = self.policy["publishers"][check["context"]]
        self.run_sha = self.candidate[0]
        self.job_status = "success"
        self.workflows_active = True
        self.public = True
        self.access = {"name": "Orchestrix main update access", "id": 12, "source": REPOSITORY,
                       "target": "branch", "enforcement": "active",
                       "conditions": self.remote_rules["conditions"],
                       "bypass_actors": [{"actor_type": "User", "actor_id": 42, "bypass_mode": "pull_request"}],
                       "rules": [{"type": "update", "parameters": {"update_allows_fetch_and_merge": False}}]}
        self.branch_policies = {"total_count": 1, "branch_policies": [{"name": "main", "type": "branch"}]}

    def offline_command(self, command, **options):
        if Path(command[0]).name != "gh":
            return real_command(command, **options)
        self.assertTrue(Path(command[0]).is_absolute(), "remote policy must use an approved absolute CLI")
        self.assertEqual(command[1:4], ["api", "--hostname", "github.com"])
        if command[4] == f"repos/{REPOSITORY}":
            return wire({"full_name": REPOSITORY, "private": not self.public, "default_branch": "main",
                         "owner": {"type": "User", "id": 42}})
        request = command[4].removeprefix(f"repos/{REPOSITORY}/")
        self.assertEqual(command[4], f"repos/{REPOSITORY}/{request}")
        if request == "rulesets?includes_parents=false&per_page=100":
            return wire([{"id": 11, "name": self.remote_rules["name"], "target": "branch"},
                         {"id": 12, "name": self.access["name"], "target": "branch"}])
        if request == "rulesets/11":
            return wire(self.remote_rules)
        if request == "rulesets/12":
            return wire(self.access)
        if request == "actions/runs/987":
            return wire({"id": 987, "run_attempt": 1, "path": ".github/workflows/offline-regression.yml",
                         "head_sha": self.run_sha, "head_branch": "main", "event": "workflow_dispatch",
                         "status": "completed", "conclusion": "success"})
        if request == "actions/runs/987/jobs?filter=latest&per_page=100":
            names = ["Verify change scope", "Orchestrix Core dependencies", "Level 1 governance",
                     "Orchestrix offline regression", "Orchestrix independent tests"]
            names.extend(f"Level 2 independent offline ({i})" for i in range(4))
            names.extend(f"Level 3 integration ({i})" for i in range(16))
            names.extend(f"Level 3 qualified journeys ({i})" for i in range(8))
            names.extend(f"Orchestrix portable host ({os})" for os in
                         ("macos-15", "ubuntu-24.04", "ubuntu-24.04-arm", "windows-2025", "windows-11-arm"))
            if getattr(self, "omit_arm", False):
                names.remove("Orchestrix portable host (macos-15)")
            return wire({"total_count": len(names), "jobs": [
                {"name": name, "head_sha": self.run_sha, "run_id": 987, "run_attempt": 1,
                 "status": "completed", "conclusion": self.job_status if i == 6 else "success"}
                for i, name in enumerate(names)]})
        if request == "branches/main":
            return wire({"commit": {"sha": self.candidate[0]}})
        if request == "rules/branches/main":
            return wire([{"type": rule["type"], "ruleset_id": 11} for rule in self.remote_rules["rules"]]
                        + [{"type": "update", "ruleset_id": 12}])
        if request == "environments/trusted-integrity":
            return wire({"deployment_branch_policy": {"protected_branches": False, "custom_branch_policies": True}})
        if request == "environments/trusted-integrity/deployment-branch-policies?per_page=100":
            return wire(self.branch_policies)
        if request == "actions/permissions/workflow":
            return wire({"default_workflow_permissions": "read", "can_approve_pull_request_reviews": False})
        if request == "actions/workflows?per_page=100":
            return wire({"workflows": [{"path": path, "state": "active" if self.workflows_active else "disabled_manually"}
                         for path in (".github/workflows/test-integrity.yml", ".github/workflows/offline-regression.yml")]})
        self.assertEqual(request, f"contents/{TRUST_FILE}?ref=refs/heads/main")
        return wire({"encoding": "base64", "type": "file", "path": TRUST_FILE,
                     "content": base64.b64encode(self.remote_policy).decode()})

    def evidence_bytes(self, stage):
        if stage == "release":
            return self.strict_receipt
        return wire({**json.loads(self.strict_receipt), "remote_enforcement_verified": False})

    def receipt(self, stage):
        now = datetime.now(timezone.utc)
        timestamp = "%Y-%m-%dT%H:%M:%SZ"
        controls = {"predecessor-engineering", "protected-integrity",
                    "source-artifact-correspondence", "assurance-freeze"}
        if stage == "release":
            controls.update({"v12-security-assurance", "v12.1-independent-final-acceptance"})
        passed = {"status": "passed", "receiptSha256": digest(b"synthetic case evidence")}
        evidence = {name: digest(name.encode()) for name in controls}
        enforced = "strict-remote-enforcement" if stage == "release" else "strict-local-enforcement"
        evidence[enforced] = digest(self.evidence_bytes(stage))
        remote = {"status": "passed", "receiptSha256": evidence[enforced]} if stage == "release" else "pending"
        extra = {}
        if stage == "release":
            extra["qualification"] = {"runId": 987, "attempt": 1, "packageInstallUpgrade": passed.copy(),
                "privateRebinds": {name: passed.copy() for name in ("blocked_run", "mixed_review", "resumable_run",
                    "terminal_run", "uncertain_stage_run", "unresolved_run", "waiting_revision_run")}}
        receipt = {**extra, "schema": 2, "remoteGovernance": {"V13-G01": remote}, "repository": REPOSITORY, "phase": stage, "commit": self.candidate[0],
                "tree": self.candidate[1], "policySha256": digest(self.trust.read_bytes()),
                "inputs": copy.deepcopy(self.inputs), "issuedUtc": (now - timedelta(minutes=1)).strftime(timestamp),
                "expiresUtc": (now + timedelta(minutes=5)).strftime(timestamp), "controls": evidence,
                "retainedSuites": {name: passed.copy() for name in self.retained},
                "canonicalRequirements": {name: digest(name.encode()) for name in self.requirements},
                "transferred": {name: "pending" if stage == "freeze" else passed.copy() for name in self.transferred}}

        if stage == "release":
            self.attach_execution(receipt)
        return receipt

    def attach_execution(self, receipt):
        plan = completeness.candidate_plan(self.repo, self.candidate[0])
        catalog, reports = {}, {}
        directory = self.packet.with_name("packet.json.evidence")
        directory.mkdir(exist_ok=True)
        for suite in plan["suites"]:
            path = completeness.PRIVATE.get(suite, "tests/test_synthetic.py::test_sample")
            catalog[suite] = {path: [path]}
            header = dict(suite=suite, commit=plan["commit"], tree=plan["tree"], runId=987, attempt=1,
                          discoverySha256=completeness.fingerprint(catalog[suite]))
            artifact = b"\n".join(map(wire, [header, dict(case=path, status="passed"),
                                               dict(status="completed", exitCode=0)]))
            (directory / digest(artifact)).write_bytes(artifact)
            reports[suite] = completeness.parse_events(artifact)
        proof = receipt["qualification"]
        def passed(name):
            return dict(status="passed", receiptSha256=reports[name]["evidenceSha256"])

        for name in receipt["retainedSuites"]:
            receipt["retainedSuites"][name] = passed(name)
        for name in EXTERNAL:
            receipt["transferred"][name] = passed(name)
        for name in proof["privateRebinds"]:
            proof["privateRebinds"][name] = passed("private/" + name)
        proof["packageInstallUpgrade"] = passed("package/install-upgrade")
        bundle = wire(dict(inventorySha256=completeness.fingerprint(plan), catalog=catalog, reports=reports))
        self.packet.with_name("packet.json.tests.json").write_bytes(bundle)
        receipt["testCompletenessSha256"] = digest(bundle)

    def test_release_rejects_unverified_case_evidence(self):
        receipt = self.receipt("release")
        self.sign(receipt)
        path = self.packet.with_name("packet.json.tests.json")
        data = path.read_bytes()
        cli = [sys.executable, "-I", "-B", str(self.repo / "governance/release_completeness.py")]
        catalog = self.directory / "catalog.json"
        catalog.write_bytes(wire(json.loads(data)["catalog"]))
        inventory = self.directory / "inventory.json"
        assembled = self.directory / "assembled.json.tests.json"
        real_command(cli + ["inventory", "--output", str(inventory)], cwd=self.repo, timeout=30)
        self.assertEqual(completeness.fingerprint(json.loads(inventory.read_bytes())),
                         json.loads(data)["inventorySha256"])
        real_command(cli + ["assemble", "--output", str(assembled), "--catalog", str(catalog),
                            "--events", str(self.directory / "packet.json.evidence"),
                            "--run", "987", "--attempt", "1"], cwd=self.repo, timeout=30)
        self.assertEqual(json.loads(assembled.read_bytes()), json.loads(data))
        private = receipt["qualification"]["privateRebinds"]["blocked_run"]
        artifact = self.packet.with_name("packet.json.evidence") / private["receiptSha256"]
        original = artifact.read_bytes()
        start, event, finish = original.splitlines()
        with self.assertRaisesRegex(ValueError, "duplicate"):
            completeness.parse_events(b"\n".join([start, event, event, finish]))
        with self.assertRaises(ValueError):
            completeness.parse_events(b"\n".join([start, event]))
        artifact.write_bytes(b"substituted")
        with self.assertRaisesRegex(ValueError, "altered execution artifact"):
            self.check("release")
        artifact.write_bytes(original)
        path.write_bytes(data + b" ")
        with self.assertRaisesRegex(ValueError, "signed digest"):
            self.check("release")
        path.unlink()
        with self.assertRaisesRegex(ValueError, "missing regular"):
            self.check("release")
        for failure in ("cancelled", "skipped", "failed", "not-run"):
            bundle = json.loads(data)
            report = bundle["reports"]["private/blocked_run"]
            report["results"][next(iter(report["results"]))] = failure
            path.write_bytes(wire(bundle))
            receipt["testCompletenessSha256"] = digest(path.read_bytes())
            self.sign(receipt)
            with self.assertRaisesRegex(ValueError, "unsuccessful case"):
                self.check("release")
        receipt = self.receipt("release")
        receipt["qualification"]["privateRebinds"]["blocked_run"]["receiptSha256"] = "1" * 64
        self.sign(receipt)
        with self.assertRaisesRegex(ValueError, "execution receipt mismatch"):
            self.check("release")

    def sign(self, receipt, *, forged_role=None):
        self.packet.write_bytes(wire(receipt))
        for role, key in self.keys.items():
            if role == forged_role:
                key = self.keys["reviewer"]
            signature = subprocess.run(["/usr/bin/ssh-keygen", "-Y", "sign", "-f", str(key), "-n", NAMESPACE],
                                       input=self.packet.read_bytes(), capture_output=True, check=True, timeout=15)
            self.packet.with_name(f"packet.json.{role}.sig").write_bytes(signature.stdout)

    def check(self, stage, *, pin=None, strict=None):
        with (patch.object(acceptance_gate, "trusted_github_cli", return_value=Path("/usr/bin/gh")),
              patch.object(acceptance_gate.subprocess, "check_output", side_effect=self.offline_command)):
            return acceptance_gate.check(self.repo, stage, self.packet, self.trust,
                                         pin or digest(self.policy_bytes), self.candidate,
                                         self.evidence_bytes(stage) if strict is None else strict)

    def cli(self, stage, repo=None, *, complete=True):
        self.strict.write_bytes(self.evidence_bytes(stage))
        args = ["development.py", stage, "--repo", str(repo or self.repo), "--evidence", str(self.strict)]
        if complete:
            args.extend(["--acceptance-packet", str(self.packet), "--trust-policy", str(self.trust),
                         "--trust-policy-sha256", digest(self.policy_bytes)])
        output, errors = io.StringIO(), io.StringIO()
        with (patch.object(sys, "argv", args),
              patch.object(acceptance_gate, "trusted_github_cli", return_value=Path("/usr/bin/gh")),
              patch.object(acceptance_gate.subprocess, "check_output", side_effect=self.offline_command)):
            with redirect_stdout(output), redirect_stderr(errors):
                result = development.main()
        return result, output.getvalue(), errors.getvalue()

    def test_signed_freeze_accepts_complete_retained_scope_and_pending_live_transfer(self):
        self.public = False
        self.workflows_active = False
        self.remote_rules["bypass_actors"] = None
        self.sign(self.receipt("freeze"))
        code, output, _ = self.cli("freeze")
        self.assertEqual(code, 0)
        self.assertEqual(json.loads(output)["status"], "assurance-freeze-eligible")
        self.assertFalse(json.loads(output)["releaseAuthorized"])

    def test_signed_release_eligibility_requires_formal_operator_release_separately(self):
        self.sign(self.receipt("release"))
        code, output, _ = self.cli("release")
        self.assertEqual(code, 0)
        result = json.loads(output)
        self.assertEqual((result["candidate"], result["tree"]), self.candidate)
        self.assertEqual(result["status"], "eligible-for-v13-operator-review")
        self.assertFalse(result["releaseAuthorized"])

        self.run_sha = "0" * 40
        with self.assertRaisesRegex(ValueError, "hosted qualification"):
            self.check("release")
        self.run_sha = self.candidate[0]
        self.omit_arm = True
        with self.assertRaisesRegex(ValueError, "qualification jobs"):
            self.check("release")
        self.omit_arm = False
        for status in ("skipped", "cancelled", "failure"):
            self.job_status = status
            with self.assertRaisesRegex(ValueError, "qualification jobs"):
                self.check("release")
        receipt = self.receipt("release")
        del receipt["qualification"]["privateRebinds"]["blocked_run"]
        self.sign(receipt)
        with self.assertRaisesRegex(ValueError, "private or package"):
            self.check("release")

    def test_freeze_rejects_missing_retained_suite_transfer_or_canonical_requirement(self):
        for section in ("retainedSuites", "transferred", "canonicalRequirements"):
            with self.subTest(section=section):
                receipt = self.receipt("freeze")
                del receipt[section][sorted(receipt[section])[0]]
                self.sign(receipt)
                with self.assertRaisesRegex(ValueError, "incomplete"):
                    self.check("freeze")

    def test_freeze_rejects_retained_suite_without_pass(self):
        receipt = self.receipt("freeze")
        receipt["retainedSuites"][sorted(self.retained)[0]]["status"] = "unavailable"
        self.sign(receipt)
        with self.assertRaisesRegex(ValueError, "mandatory suite"):
            self.check("freeze")

    def test_release_rejects_unaccepted_live_status_or_missing_actual_approval(self):
        for disposition in ("pending", "unavailable", "excluded", "not-run", None):
            with self.subTest(disposition=disposition):
                receipt = self.receipt("release")
                if disposition is None:
                    del receipt["transferred"]["L121-05"]
                else:
                    receipt["transferred"]["L121-05"] = disposition
                self.sign(receipt)
                with self.assertRaisesRegex(ValueError, "actual final acceptance|inventory is incomplete"):
                    self.check("release")

    def test_receipt_rejects_wrong_commit_tree_repository_or_policy_identity(self):
        for field in ("commit", "tree", "repository", "policySha256"):
            with self.subTest(field=field):
                receipt = self.receipt("freeze")
                receipt[field] = "wrong"
                self.sign(receipt)
                with self.assertRaisesRegex(ValueError, "receipt revision, repository, phase or policy"):
                    self.check("freeze")

    def test_release_rejects_stale_or_wrong_phase_approval(self):
        receipt = self.receipt("release")
        receipt.update(issuedUtc="2010-01-01T00:00:00Z", expiresUtc="2010-01-02T00:00:00Z")
        self.sign(receipt)
        with self.assertRaisesRegex(ValueError, "validity window expired"):
            self.check("release")
        self.sign(self.receipt("freeze"))
        with self.assertRaisesRegex(ValueError, "phase"):
            self.check("release")

    def test_rejects_substitute_or_duplicate_signing_authority(self):
        self.sign(self.receipt("freeze"), forged_role="verifier")
        with self.assertRaisesRegex(ValueError, "verifier signature"):
            self.check("freeze")
        duplicate = wire({**self.policy, "verifier": self.policy["reviewer"]})
        self.trust.write_bytes(duplicate)
        self.remote_policy = duplicate
        self.sign(self.receipt("freeze"))
        with self.assertRaisesRegex(ValueError, "distinct role-specific signing keys"):
            self.check("freeze", pin=digest(duplicate))

    def test_rejects_wrong_digest_unadopted_roots_and_unsigned_receipt_substitution(self):
        self.sign(self.receipt("freeze"))
        with self.assertRaisesRegex(ValueError, "approved trust policy digest"):
            self.check("freeze", pin=digest(b"wrong trust policy"))
        with self.assertRaisesRegex(ValueError, "not bound to the authenticated packet"):
            self.check("freeze", strict=self.evidence_bytes("freeze") + b" ")
        self.trust.write_bytes(self.policy_bytes + b" ")
        self.sign(self.receipt("freeze"))
        with self.assertRaisesRegex(ValueError, "separately adopted strict main policy"):
            self.check("freeze", pin=digest(self.trust.read_bytes()))
        with self.assertRaisesRegex(ValueError, "local|approved digest"):
            self.check("freeze")

    def test_rejects_inactive_remote_workflow_or_bypass(self):
        self.sign(self.receipt("release"))
        self.workflows_active = False
        with self.assertRaisesRegex(ValueError, "workflows are inactive"):
            self.check("release")
        self.workflows_active = True
        self.remote_rules["bypass_actors"] = [{"actor_id": 42}]
        with self.assertRaisesRegex(ValueError, "unauthorized bypass"):
            self.check("release")

    def test_rejects_different_positive_publisher_for_required_status(self):
        self.sign(self.receipt("release"))
        rules = self.remote_rules["rules"]
        checks = next(rule["parameters"]["required_status_checks"] for rule in rules
                      if rule["type"] == "required_status_checks")
        checks[0]["integration_id"] += 10000
        with self.assertRaisesRegex(ValueError, "publisher"):
            self.check("release")

    def test_release_blocks_pending_remote_or_still_private_repository(self):
        receipt = self.receipt("release")
        receipt["remoteGovernance"]["V13-G01"] = "pending"
        self.sign(receipt)
        with self.assertRaisesRegex(ValueError, "verified V13 remote governance"):
            self.check("release")
        self.public = False
        self.sign(self.receipt("release"))
        with self.assertRaisesRegex(ValueError, "actual public main"):
            self.check("release")

    def test_freeze_rejects_claiming_actual_v13_remote_enforcement(self):
        receipt = self.receipt("freeze")
        receipt["remoteGovernance"] = self.receipt("release")["remoteGovernance"]
        self.sign(receipt)
        with self.assertRaisesRegex(ValueError, "cannot claim actual V13"):
            self.check("freeze")

    def test_release_rejects_update_bypass_or_untrusted_environment_ref(self):
        self.sign(self.receipt("release"))
        self.access["bypass_actors"][0]["bypass_mode"] = "always"
        with self.assertRaisesRegex(ValueError, "authorized PR-only owner"):
            self.check("release")
        self.access["bypass_actors"][0]["bypass_mode"] = "pull_request"
        self.branch_policies["branch_policies"][0]["type"] = "tag"
        with self.assertRaisesRegex(ValueError, "admit only the main branch"):
            self.check("release")

    def test_private_profile_and_missing_signed_packet_are_release_blockers(self):
        self.sign(self.receipt("release"))
        private = self.directory / "private-candidate"
        (private / "governance").mkdir(parents=True)
        original_profile = committed(POLICY_FILE, "31dfb88bc06a959c421e9e114a013ea92cf0e133")
        (private / POLICY_FILE).write_bytes(original_profile)
        code, _, message = self.cli("release", private)
        self.assertEqual(code, 2)
        self.assertIn("restore strict development governance", message)
        code, _, message = self.cli("release", complete=False)
        self.assertEqual(code, 2)
        self.assertIn("signed exact-candidate acceptance packet", message)


if __name__ == "__main__":
    unittest.main(verbosity=2)
