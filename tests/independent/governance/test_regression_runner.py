"""Regression reporting must reject empty, missing, duplicate, failed and skipped execution."""
from pathlib import Path
import runpy
import unittest

module = runpy.run_path(str(Path(__file__).resolve().parents[3]/"scripts/verify-v02.py"))
verify = module["corroborate"]
suite = module["Suite"]("fixture", [], {"first": "First: "+module["CASES"], "second":"PASS second"})

class RegressionGateTests(unittest.TestCase):
    def test_full_execution(self):
        self.assertEqual(verify(suite, "First: 2 passed, 0 failed, 0 skipped.\nPASS second"), {"first":2,"second":1})

    def test_incomplete_execution(self):
        for report in ("First: 2 passed, 0 failed, 0 skipped.", "First: 0 passed, 0 failed, 0 skipped.\nPASS second",
                       "First: 1 passed, 1 failed, 0 skipped.\nPASS second","First: 1 passed, 0 failed, 0 skipped.\nPASS second\nPASS second",
                       "First: 1 passed, 0 failed, 0 skipped.\nPASS second\nSKIP hidden"):
            with self.subTest(report=report), self.assertRaises(ValueError):
                verify(suite,report)
