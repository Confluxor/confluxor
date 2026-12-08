"""Run an explicit V06 suite and project test-body counts and fixed diagnostics."""
from contextlib import contextmanager, redirect_stdout, redirect_stderr
from functools import wraps
import importlib.util
import io
import json
import os
from pathlib import Path
import re
import sys
import unittest


ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "scripts"
sys.path.insert(0, str(SCRIPTS))
import fixture_diagnostics as diag

spec = importlib.util.spec_from_file_location("postgres_test_runner", SCRIPTS / "run-postgres-tests.py")
runner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runner)

OBSERVATION = re.compile(
    r"installed-artifact (?:worker|cli) sha256=[0-9a-f]{64}"
    r"|clarification-http invariant=installed-answer expected=204 observed=[1-5][0-9]{2}"
    r"|guardrail-native (?:phase=(?:restore|restart|journal-refusal|expiry) "
    r"(?:outcome=passed|category=invalid-state|category=persistence "
    r"sqlstate=(?:23514|42501|40001|40P01|unreported) commit=(?:uncertain|rollback))"
    r"|invariant=(?:cancel-before-transaction category=cancelled commit=not-attempted"
    r"|mandatory-journal-denied category=(?:persistence sqlstate=42501 commit=rollback"
    r"|checkout sqlstate=unreported commit=not-attempted)))"
)


class Observations(io.TextIOBase):
    def __init__(self):
        self.rows = []

    def write(self, value):
        for line in value.splitlines():
            if len(self.rows) < 64 and OBSERVATION.fullmatch(line):
                self.rows.append(line)
        return len(value)


class CountedResult(runner.DatabaseResult):
    bodies = 0

    def startTest(self, test):
        name = test._testMethodName
        original = getattr(test, name)

        @wraps(original)
        def counted():
            if not isinstance(test, unittest.loader._FailedTest):
                self.bodies += 1
            return original()

        setattr(test, name, counted)
        super().startTest(test)


@contextmanager
def suppress_child_stdio():
    # Some untouched fixtures launch their build without capturing child output.
    # Never let a child inherit the evidence receipt as stdout or stderr.
    sys.stdout.flush()
    sys.stderr.flush()
    saved = (os.dup(1), os.dup(2))
    try:
        with open(os.devnull, "wb") as sink:
            os.dup2(sink.fileno(), 1)
            os.dup2(sink.fileno(), 2)
        yield
    finally:
        for descriptor, original in enumerate(saved, start=1):
            os.dup2(original, descriptor)
            os.close(original)


def flatten(suite):
    for item in suite:
        if isinstance(item, unittest.TestSuite):
            yield from flatten(item)
        else:
            yield item


def main():
    if len(sys.argv) not in (3, 4):
        return 2
    directory, pattern = sys.argv[1:3]
    out = Observations()
    with suppress_child_stdio(), redirect_stdout(out), redirect_stderr(out):
        loaded = unittest.defaultTestLoader.discover(directory, pattern=pattern)
        if len(sys.argv) == 4:
            loaded = unittest.TestSuite(case for case in flatten(loaded)
                                        if type(case).__name__ == sys.argv[3] or case.id().endswith("." + sys.argv[3]))
        selected = loaded.countTestCases()
        result = unittest.TextTestRunner(stream=io.StringIO(), resultclass=CountedResult).run(loaded)
    for line in out.rows:
        print(line)
    for _, detail in (*result.errors, *result.failures):
        for line in detail.splitlines():
            projected = diag.safe_envelope(line)
            if projected is not None:
                print("OX_DIAGNOSTIC " + json.dumps(projected, sort_keys=True))
    result_ok = selected > 0 and result.bodies > 0 and result.wasSuccessful() and not result.skipped
    print(json.dumps(dict(selected=selected, testBodies=result.bodies, failures=len(result.failures),
                          errors=len(result.errors), skipped=len(result.skipped), passed=result_ok),
                     sort_keys=True))
    return 0 if result_ok else 1


if __name__ == "__main__":
    sys.exit(main())
