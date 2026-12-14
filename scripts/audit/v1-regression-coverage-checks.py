"""An accepted mandatory gate must keep its scope, prerequisites and assertions."""
from copy import deepcopy
from pathlib import Path
import runpy
import unittest


AUDIT = Path(__file__).with_name("v1-regression-coverage.py")
COMPARE = runpy.run_path(str(AUDIT))["compare_baseline"]


class RegressionBaseline(unittest.TestCase):
    def setUp(self):
        self.requirements = [{"id": "requirement", "registered": ["local", "native"]}]
        self.suites = {
            "local": {"registeredCommand": ["python3", "verify.py"], "tools": ["python3"],
                      "postgres": False, "kind": "python", "expectedTestBodies": 3,
                      "expectedSummaries": {"cases": "[3] passed"}},
            "native": {"platformPrerequisite": "reference-mac", "expected": 2},
        }
        self.previous = {
            "summary": {"commit": "accepted"},
            "requirements": deepcopy(self.requirements),
            "suites": deepcopy(self.suites),
        }

    def test_additive_coverage_preserves_an_accepted_baseline(self):
        self.suites["extra"] = {"expected": 1}
        self.requirements[0]["registered"].append("extra")
        result = COMPARE(self.previous, {}, self.suites, self.requirements)
        self.assertEqual(result, {"baselineComparison": "preserved", "baseline": "accepted",
                                  "baselineUnpinnedSummaryCount": 0})

    def test_removed_requirement_link_is_rejected_even_if_suite_survives(self):
        self.requirements[0]["registered"].remove("native")
        with self.assertRaisesRegex(ValueError, "exact registration link removed"):
            COMPARE(self.previous, {}, self.suites, self.requirements)

    def test_removed_suite_is_rejected_even_if_its_link_remains(self):
        del self.suites["native"]
        with self.assertRaisesRegex(ValueError, "registration missing: native"):
            COMPARE(self.previous, {}, self.suites, self.requirements)

    def test_reduced_assertion_counts_and_changed_prerequisites_are_rejected(self):
        changes = [
            ("local", "registeredCommand", ["python3", "verify.py", "--list"]),
            ("local", "expectedTestBodies", 2),
            ("local", "expectedSummaries", {"cases": ".* passed"}),
            ("local", "withdrawal", "no further checks"),
            ("local", "tools", []),
            ("local", "postgres", True),
            ("local", "kind", "build"),
            ("native", "expected", 1),
            ("native", "platformPrerequisite", "foreign-platform"),
        ]
        for name, key, value in changes:
            with self.subTest(suite=name, changed_field=key):
                changed = deepcopy(self.suites)
                changed[name][key] = value
                with self.assertRaisesRegex(ValueError, "registration definition changed: " + name):
                    COMPARE(self.previous, {}, changed, self.requirements)


if __name__ == "__main__":
    unittest.main()
