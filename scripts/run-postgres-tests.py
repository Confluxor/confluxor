"""Run an independent database suite until it loses its fixture prerequisite."""
import json
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import fixture_diagnostics as diag
from postgres_fixture import PrerequisiteError


class DatabaseResult(unittest.TextTestResult):
    def getDescription(self, test):
        # Subtest descriptions may include SQL parameters, input payloads or credentials.
        parent = getattr(test, "test_case", None)
        return super().getDescription(parent if isinstance(parent, unittest.TestCase) else test)

    def _exc_info_to_string(self, err, test):
        exc = err[1]
        evidence = diag.exception_failure(exc)
        # Preserve the runner's shared prerequisite signal without rendering exception text.
        prefix = ""
        if isinstance(exc, PrerequisiteError) and exc.status in diag.HOST_CATEGORIES:
            prefix = f"postgres_fixture.PrerequisiteError: PostgreSQL fixture prerequisite [{exc.status}]\n"
        return prefix + "OX_DIAGNOSTIC " + json.dumps(evidence, sort_keys=True) + "\n"

    def addError(self, test, err):
        super().addError(test, err)
        if isinstance(err[1], PrerequisiteError):
            self.stop()

    def addSubTest(self, test, subtest, err):
        super().addSubTest(test, subtest, err)
        if err and isinstance(err[1], PrerequisiteError):
            self.stop()
            # unittest consults failfast when leaving the subtest context.
            self.failfast = True


if __name__ == "__main__":
    unittest.main(module=None, testRunner=unittest.TextTestRunner(resultclass=DatabaseResult, verbosity=2))
