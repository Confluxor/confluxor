"""Check the exact approved V08 inventory and preserved registrations."""
import dataclasses
import hashlib
import importlib.util
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[3]
RUNNER = ROOT / "scripts/verify-v02.py"
HISTORICAL_CHECKPOINT = "8a389296b3d590d43495633b24a71c92741564c0"
HISTORICAL_RUNNER_SHA256 = "003708bd43c9f3c9d82b66fa4748de97f01966bc5913fca8b71a6ecf178c58b6"
FIXTURES = "tests/independent/v08"
V09_ARCHIVE_FILE = "tests/independent/pilot/test_v09_archive_output.py"
V09_ARCHIVE_SUITE = "tests-independent-pilot-test_v09_archive_output"
STAGED_INSTALL = "tests-independent-pilot-test_staged_runtime_install"
TRUSTED_GATE = "tests-independent-governance-test_trusted_gate_targets"
SCOPE_MAPPING = "tests-independent-identity-test_idp_issuer_scope_mapping"

LATER_TESTS = {
    "tests/independent/governance/test_trusted_gate_targets.py",
    V09_ARCHIVE_FILE,
    "tests/independent/governance/test_engineering_custody.py",
    "tests/independent/governance/test_session_backup_ref.py",
    "tests/independent/identity/test_idp_issuer_scope_mapping.py",
    "tests/independent/pilot/test_staged_runtime_install.py",
    FIXTURES + "/test_registration.py",
}
LATER_REFERENCE = {"v1-engineering-custody", "v1-session-backup-ref"}
APPROVED = {
    "v08-local-source-delivery": ("LocalSourceDelivery", ("test_at01_local_directory_delivery", "test_at02_dirty_git_and_stale_apply")),
    "v08-remote-source-delivery": ("RemoteSourceDelivery", ("test_at03_managed_remote_draft", "test_at06_same_repository_concurrency")),
    "v08-admission": ("Admission", ("test_at04_portal_exact_intent", "test_at05_github_trigger_replay",
                                    "test_at07_cross_project_repository_isolation")),
    "v08-execution-boundary": ("ExecutionBoundary", ("test_at08_parallel_authors_and_protected_regression",
                                                    "test_at10_unauthorized_effect_denials")),
    "v08-at09-native": ("GuardedDelivery", ("test_at09_guarded_delivery",)),
    "v08-recovery": ("Recovery", ("test_at09_interruption_matrix", "test_at11_restore_and_operations")),
    "v08-registration-contract": ("RegistrationContract", ("test_exact_v08_registration_preserves_prior_inventory",)),
}


def load(name, path, pinned_source=None):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    if pinned_source is None:
        spec.loader.exec_module(module)
    else:
        exec(compile(pinned_source, str(path), "exec"), module.__dict__)
    return module


class RegistrationContract(unittest.TestCase):
    def test_exact_v08_registration_preserves_prior_inventory(self):
        current = load("v08_current_registration", RUNNER)
        pinned = subprocess.check_output(
            ["git", "-C", str(ROOT), "show", HISTORICAL_CHECKPOINT + ":scripts/verify-v02.py"], timeout=10)
        self.assertEqual(HISTORICAL_RUNNER_SHA256, hashlib.sha256(pinned).hexdigest())
        baseline = load("v08_historical_registration", RUNNER, pinned)
        historical_check = baseline.check_registration

        def historical_paths(glob, expected):
            if glob == "tests/independent/**/test_*.py":
                actual = {path.relative_to(ROOT).as_posix() for path in ROOT.glob(glob)}
                later = LATER_TESTS | set(current.v1_reference_extensions.PYTHON_PATHS)
                self.assertEqual(later, actual - set(expected))
                self.assertEqual(set(expected), actual - later)
            elif glob == "tools/ConfluxorHost/tests/*Checks.cs":
                actual = {path.relative_to(ROOT).as_posix() for path in ROOT.glob(glob)}
                later = {f"tools/ConfluxorHost/tests/{name}Checks.cs"
                         for name in current.v1_reference_extensions.HOST}
                self.assertEqual(later, actual - set(expected))
                self.assertEqual(set(expected), actual - later)
            else:
                historical_check(glob, expected)

        with patch.object(baseline, "check_registration", historical_paths):
            old_inventory = list(baseline.inventory())
            old_default = list(baseline.reference_inventory())
        historical = list(current.inventory())
        default = list(current.reference_inventory())
        retained = list(current.retained_v07_inventory())
        self.assertEqual((256, 267, 269), (len(historical), len(default), len(default) + len(retained)))
        self.assertEqual({V09_ARCHIVE_SUITE, STAGED_INSTALL, TRUSTED_GATE, SCOPE_MAPPING},
                         {s.name for s in historical} - {s.name for s in old_inventory})
        self.assertEqual({V09_ARCHIVE_SUITE, STAGED_INSTALL, TRUSTED_GATE, SCOPE_MAPPING, *LATER_REFERENCE},
                         {s.name for s in default if s.name not in APPROVED} - {s.name for s in old_default})
        self.assertEqual(10, next(s for s in historical if s.name == STAGED_INSTALL).expected_test_bodies)
        for name, count in (("v1-engineering-custody", 10), ("v1-session-backup-ref", 3)):
            self.assertEqual(count, next(s for s in default if s.name == name).expected_test_bodies)
        self.assertEqual(1, sum(s.name == V09_ARCHIVE_SUITE for s in historical))
        self.assertEqual(1, sum(s.name == V09_ARCHIVE_SUITE for s in default))
        self.assertEqual(len(default) + len(retained), len({suite.name for suite in (*default, *retained)}))
        def approved_history(suite):
            row = dataclasses.asdict(suite)
            if suite.name == "integrated-workspace-provider-policy-workspaceproviderpolicy":
                self.assertEqual({"checks": r"Workspace provider checks: (22) passed, 0 failed, 0 skipped\."},
                                 row["summaries"])
                row["summaries"] = {"checks": r"Workspace provider checks: (25) passed, 0 failed, 0 skipped\."}
            return row

        self.assertEqual(list(map(approved_history, old_inventory)), [dataclasses.asdict(s) for s in historical
                         if s.name not in {V09_ARCHIVE_SUITE, STAGED_INSTALL, TRUSTED_GATE, SCOPE_MAPPING}])
        self.assertEqual([approved_history(suite) for suite in old_default if suite.name not in APPROVED],
                         [dataclasses.asdict(suite) for suite in default
                          if suite.name not in {*APPROVED, V09_ARCHIVE_SUITE, STAGED_INSTALL, TRUSTED_GATE, SCOPE_MAPPING, *LATER_REFERENCE}])
        self.assertEqual(list(map(dataclasses.asdict, baseline.retained_v07_inventory())), list(map(dataclasses.asdict, retained)))
        self.assertTrue(set(suite.name for suite in retained).isdisjoint(suite.name for suite in default))
        self.assertEqual(2, len(retained))
        cumulative = current.cumulative_inventory()
        extensions = current.v1_reference_extensions
        added = [suite for suite in cumulative if suite.name.startswith("native-host-")
                 or suite.name in {"v1-cli-export-tls", "v1-cli-help", "v1-native-ingress-window",
                                   "v1-draft-issue-reference", "v1-owner-approval", "v1-emergency-stop", "v1-owner-commands",
                                   "v1-sender-settings", "v1-sender-setup"}
                 or suite.name.startswith("v1-credential-guard-")
                 or suite.name.removeprefix("v08-").replace("-", "_") in extensions.JOURNEYS]
        self.assertEqual((22, 47), (len(extensions.HOST), len(extensions.PYTHON_PATHS)))
        self.assertEqual(11, len(extensions.MANUAL))
        registered = " ".join(word for suite in cumulative for word in suite.command)
        self.assertTrue(all(reason and Path(path).name not in registered for path, reason in extensions.MANUAL.items()))
        self.assertEqual(58, len(added))
        self.assertTrue(all(suite.command and not suite.withdrawal and not suite.prerequisite for suite in added))
        self.assertEqual(98, sum(suite.expected_test_bodies or 0 for suite in added))
        for name, (classes, count) in extensions.JOURNEYS.items():
            filename = f"test_{name}.py"
            module = load(f"reference_{name}", ROOT / FIXTURES / filename)
            bodies = [(selector, test) for selector in classes
                      for test in unittest.defaultTestLoader.getTestCaseNames(getattr(module, selector))]
            self.assertEqual(count, len(bodies), filename)
            suite = next(suite for suite in added if suite.name == "v08-" + name.replace("_", "-"))
            self.assertEqual([FIXTURES, filename, *classes], suite.command[-(len(classes) + 2):])


        selected = {suite.name: suite for suite in default if suite.name in APPROVED}
        self.assertEqual(set(APPROVED), set(selected))
        journeys = load("v08_registered_journeys", ROOT / FIXTURES / "test_execution_journeys.py")
        for suite_id, (selector, bodies) in APPROVED.items():
            with self.subTest(suite=suite_id):
                suite = selected[suite_id]
                contract = selector == "RegistrationContract"
                filename = "test_registration.py" if contract else "test_execution_journeys.py"
                target = RegistrationContract if contract else getattr(journeys, selector)
                self.assertEqual(sorted(bodies), unittest.defaultTestLoader.getTestCaseNames(target))
                self.assertEqual([sys.executable, "-I", "-B", "scripts/platform/v06-focused-suite.py", FIXTURES,
                                  filename, selector], suite.command)
                self.assertEqual(len(bodies), suite.expected_test_bodies)
                if suite_id == "v08-at09-native":
                    self.assertEqual(("local integration", False, "", "", "test bodies", ("dotnet",)),
                                     (suite.kind, suite.postgres, suite.prerequisite, suite.withdrawal, suite.unit, suite.tools))
                    self.assertFalse(current.uses_browser(suite))
                    continue
                self.assertEqual(("offline" if contract else "local integration", not contract, "", "", "test bodies"),
                                 (suite.kind, suite.postgres, suite.prerequisite, suite.withdrawal, suite.unit))
                tools = ("git",) if contract else ("dotnet", "git", "openssl", "docker")
                if suite_id == "v08-admission":
                    tools += ("node", "npm")
                self.assertEqual(tools, suite.tools)
                self.assertEqual(suite_id == "v08-admission", current.uses_browser(suite))
        self.assertEqual(11, sum(suite.expected_test_bodies for suite in selected.values() if suite.postgres))
        with tempfile.TemporaryDirectory() as temporary:
            unexpected = Path(temporary) / "tests/independent/test_unregistered.py"
            unexpected.parent.mkdir(parents=True)
            unexpected.touch()
            with patch.object(current, "ROOT", Path(temporary)):
                with self.assertRaisesRegex(ValueError, "test_unregistered.py"):
                    current.check_registration("tests/independent/**/test_*.py", [])
