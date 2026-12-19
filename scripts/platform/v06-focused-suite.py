"""Run an explicit V06 suite and project test-body counts and fixed diagnostics."""
from contextlib import contextmanager, redirect_stdout, redirect_stderr
from functools import wraps
import importlib.util
import io
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "scripts"
sys.path.insert(0, str(SCRIPTS))
import fixture_diagnostics as diag
from verification_receipts import FIXTURE, FOCUSED_OBSERVATION, POSTGRES_PREREQUISITE

spec = importlib.util.spec_from_file_location("postgres_test_runner", SCRIPTS / "run-postgres-tests.py")
runner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runner)


class Observations(io.TextIOBase):
    def __init__(self):
        self.rows = []
        self.fixtures = []
        self.pending = ""

    def write(self, value):
        # A single print call can write a marker in several pieces.
        parts = value.split("\n")
        for index, part in enumerate(parts):
            if self.pending is not None:
                self.pending = self.pending + part if len(self.pending) + len(part) <= 512 else None
            if index == len(parts) - 1:
                break
            line, self.pending = self.pending, ""
            if line is None:
                continue
            if len(self.fixtures) < 64 and FIXTURE.fullmatch(line):
                self.fixtures.append(line)
            elif len(self.rows) < 64 and FOCUSED_OBSERVATION.fullmatch(line):
                self.rows.append(line)
        return len(value)


class CountedResult(runner.DatabaseResult):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.bodies = 0
        self.original_method = None

    def startTest(self, test):
        name = test._testMethodName
        original = getattr(test, name)
        self.original_method = vars(test).get(name)

        @wraps(original)
        def counted():
            if not isinstance(test, unittest.loader._FailedTest):
                self.bodies += 1
            return original()

        setattr(test, name, counted)
        super().startTest(test)

    def addSuccess(self, test):
        super().addSuccess(test)
        if type(test).__module__ == "test_execution_journeys":
            label = {"Admission": "admission", "ExecutionBoundary": "execution-boundary", "Recovery": "recovery"}
            if suite := label.get(type(test).__name__):
                print(f"v08-{suite}-case-passed {test._testMethodName}")

    def stopTest(self, test):
        name = test._testMethodName
        if self.original_method is None:
            delattr(test, name)
        else:
            setattr(test, name, self.original_method)
        super().stopTest(test)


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
    if len(sys.argv) < 3:
        return 2
    directory, pattern = sys.argv[1:3]
    out = Observations()
    # Installer tests call the real installer CLI. Put their disposable outputs
    # inside the private root so the same custody validation remains in force.
    if (Path(directory) / pattern).resolve() == ROOT / "tests/independent/distribution/test_installers.py":
        from engineering_custody import CustodyError, verification_checkout, verify
        try:
            verification_checkout(ROOT)
            custody = os.environ["CONFLUXOR_ENGINEERING_CUSTODY"]
            temp_root = verify(custody, [ROOT / "diagnostics/installer-tests"])[0]
            temp_root.mkdir(mode=0o700, parents=True, exist_ok=True)
            tempfile.tempdir = str(temp_root)
        except (OSError, CustodyError) as error:
            print(f"Installer fixture custody rejected: {error}", file=sys.stderr)
            return 1
    with suppress_child_stdio(), redirect_stdout(out), redirect_stderr(out):
        # Discovery ignores filenames containing a hyphen, even for an exact filename.
        source = Path(directory) / pattern
        if source.name == pattern and source.is_file() and source.suffix == ".py" and "-" in source.stem:
            sys.path.insert(0, str(source.parent.resolve()))
            loaded = unittest.defaultTestLoader.loadTestsFromName(source.stem)
        else:
            loaded = unittest.defaultTestLoader.discover(directory, pattern=pattern)
        if selectors := sys.argv[3:]:
            cases = list(flatten(loaded))
            groups = [[case for case in cases
                       if type(case).__name__ == selector or case.id().endswith("." + selector)]
                      for selector in selectors]
            if not all(groups):
                return 2
            chosen = [case for group in groups for case in group]
            if len({case.id() for case in chosen}) != len(chosen):
                return 2
            loaded = unittest.TestSuite(chosen)
        selected = loaded.countTestCases()
        result = unittest.TextTestRunner(stream=io.StringIO(), resultclass=CountedResult).run(loaded)
    for line in (*out.rows, *out.fixtures):
        print(line)
    for _, detail in (*result.errors, *result.failures):
        for line in detail.splitlines():
            marker = POSTGRES_PREREQUISITE.fullmatch(line)
            if marker and marker[1] in diag.HOST_CATEGORIES:
                print(line)
            projected = diag.safe_envelope(line)
            if projected is not None:
                print("OX_DIAGNOSTIC " + json.dumps(projected, sort_keys=True))
    result_ok = (selected > 0 and selected == result.testsRun == result.bodies
                 and result.wasSuccessful() and not result.skipped)
    print(json.dumps(dict(selected=selected, testBodies=result.bodies, testsRun=result.testsRun,
                          failures=len(result.failures),
                          errors=len(result.errors), skipped=len(result.skipped), passed=result_ok),
                     sort_keys=True))
    return 0 if result_ok else 1


if __name__ == "__main__":
    sys.exit(main())
