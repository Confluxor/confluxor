"""Additive checks for mandatory verification prerequisite accounting."""

import importlib.util
import sys
from dataclasses import replace
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "scripts"))
SPEC = importlib.util.spec_from_file_location("verification_runner", ROOT / "scripts/verify-v02.py")
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)
import v1_additive
from verification_receipts import safe_lines


class PrerequisiteDisposition(unittest.TestCase):
    def test_original_external_placeholders_remain_nonexecuting(self):
        suites = runner.cumulative_inventory()
        excluded = {suite.name for suite in suites if suite.prerequisite and not suite.withdrawal}
        self.assertEqual(excluded, {"strict-codex-live", "hosted-draft", "production-database"})
        self.assertEqual({suite.name for suite in suites if suite.withdrawal}, set(runner.V1_WITHDRAWALS))

    def test_mandatory_and_disguised_executable_exclusion_rejected(self):
        suite = runner.Suite("mandatory", ["test"], {"passed": "PASS"}, prerequisite="missing")
        with self.assertRaisesRegex(ValueError, "Unauthorized cumulative prerequisite exclusion"):
            runner.enforce_cumulative_dispositions([suite])
        with self.assertRaisesRegex(ValueError, "Unauthorized cumulative prerequisite exclusion"):
            runner.enforce_cumulative_dispositions([replace(suite, name="hosted-draft", kind="live")])
        with self.assertRaisesRegex(ValueError, "Unexpected cumulative withdrawal"):
            runner.enforce_cumulative_dispositions([replace(suite, withdrawal="missing")])

    def test_missing_fixture_names_retained_without_values(self):
        row = {"mode": "python", "envRequired": ["CONFLUXOR_AUDIT_FIXTURE_PATH"]}
        from unittest.mock import patch
        with patch.dict(v1_additive.os.environ, {}, clear=True):
            with self.assertRaises(v1_additive.Unavailable) as failure:
                v1_additive.prepare(row)
        marker = "unavailable-fixture=" + failure.exception.code
        suite = runner.Suite("audit", [], {}, kind="mandatory additive")
        self.assertEqual(list(safe_lines(suite, [], marker)),
                         ["unavailable-fixture=missing-inputs:CONFLUXOR_AUDIT_FIXTURE_PATH"])
        self.assertEqual(list(safe_lines(suite, [], marker + "=/private/secret")), [])

    def test_missing_child_diagnostic_distinct_from_fixture_failure(self):
        from tempfile import TemporaryDirectory
        with TemporaryDirectory() as directory:
            evidence = Path(directory) / "fixture.log"
            with self.assertRaises(v1_additive.Unavailable) as failure:
                v1_additive.run([sys.executable, "-I", "-c", "raise SystemExit(77)"], ROOT, {}, evidence)
            self.assertEqual(failure.exception.code, "child-prerequisite-unreported")
            with self.assertRaisesRegex(ValueError, "Command exited 1"):
                v1_additive.run([sys.executable, "-I", "-c", "raise SystemExit(1)"], ROOT, {},
                                Path(directory) / "failed.log")


if __name__ == "__main__":
    unittest.main()
