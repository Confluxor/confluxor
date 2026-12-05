"""Run an independent database suite until it loses its fixture prerequisite."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from postgres_fixture import PrerequisiteError


class DatabaseResult(unittest.TextTestResult):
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
