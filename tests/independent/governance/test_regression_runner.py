"""Regression reporting must reject empty, missing, duplicate, failed and skipped execution."""
import contextlib
import io
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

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


class PostgreSqlRegressionGateTests(unittest.TestCase):
    def run_inventory(self, status, database_command):
        entry = module["main"]
        globals_ = entry.__globals__
        suite_type = module["Suite"]
        offline = [sys.executable, "-I", "-B", "-c", "print('PASS offline')"]
        suites = [
            suite_type("database-first", database_command, {}, postgres=True),
            suite_type("independent", offline, {"offline": "PASS offline"}),
            suite_type("database-second", database_command, {}, postgres=True),
        ]
        receipt = dict(status=status, detail="original diagnostic text", versions={}, ipc_before=None, ipc_after=None)
        with tempfile.TemporaryDirectory() as temporary, contextlib.ExitStack() as stack:
            root = Path(temporary)
            stack.callback(os.umask, os.umask(0o077))
            stack.enter_context(patch.dict(os.environ))
            stack.enter_context(patch.dict(globals_, ROOT=root, inventory=lambda: iter(suites), input_digest=lambda: "stable"))
            stack.enter_context(patch.object(sys, "argv", ["verify-v02.py"]))
            stack.enter_context(patch.object(globals_["subprocess"], "check_output", return_value=""))
            preflight = stack.enter_context(patch.object(globals_["postgres_fixture"], "run_preflight", return_value=receipt))
            stack.enter_context(contextlib.redirect_stdout(io.StringIO()))
            exit_code = entry()
            report_file, = root.glob("diagnostics/v02/verification-*/summary.json")
            report = json.loads(report_file.read_text())
            evidence = (report_file.parent / "postgresql-preflight.json").read_text()
            self.assertIn("original diagnostic text", evidence)
            self.assertEqual(1, preflight.call_count)
            return exit_code, report

    def test_shared_host_failure_blocks_all_database_suites_and_continues_independent(self):
        code, report = self.run_inventory("host-capacity", ["invalid-program-must-never-launch"])
        self.assertEqual(1, code)
        self.assertFalse(report["complete"])
        first, independent, second = report["suites"]
        self.assertEqual(["unavailable", "passed", "unavailable"], [r["status"] for r in report["suites"]])
        self.assertIsNone(first["exit"])
        self.assertIsNone(second["exit"])
        self.assertIn("host-capacity", first["reason"])
        self.assertEqual(1, independent["counts"]["offline"])

    def test_later_fixture_denial_blocks_only_subsequent_database_suites(self):
        script_dir = Path(module["postgres_fixture"].__file__).parent
        for error, category in [
            ("PrerequisiteError('sandbox-restriction', 'host denied IPC')", "sandbox-restriction"),
            ("UnconfirmedBootstrapStop('timed out stopping the child')", "cleanup-failure"),
        ]:
            with self.subTest(exception=error):
                child = [sys.executable, "-I", "-B", "-c",
                         f"import sys; sys.path.insert(0, {str(script_dir)!r}); import postgres_fixture as pg; raise pg.{error}"]
                code, report = self.run_inventory("passed", child)
                self.assertEqual(1, code)
                first, independent, second = report["suites"]
                self.assertEqual(1, first["exit"])
                self.assertIn(category, first["reason"])
                self.assertEqual("passed", independent["status"])
                self.assertEqual("unavailable", second["status"])
                self.assertIsNone(second["exit"])

    def test_loss_of_shared_prerequisite_stops_remaining_methods_but_preserves_cleanup(self):
        command = next(s.command for s in module["inventory"]() if s.name.endswith("test_t05_postgresql")).copy()
        with tempfile.TemporaryDirectory() as folder:
            command[command.index("-s") + 1] = folder
            command[command.index("-p") + 1] = "test_fixture.py"
            for error, expected_methods in [
                ("pg.UnconfirmedBootstrapStop('timed out')", 1),
                ("pg.PrerequisiteError('sandbox-restriction', 'access denied')", 1),
                ("AssertionError('product mismatch')", 2),
            ]:
                with self.subTest(error=error):
                    Path(folder, "test_fixture.py").write_text(f"""import unittest
import postgres_fixture as pg

class Fixture(unittest.TestCase):
    def test_first(self):
        self.addCleanup(print, "cleanup executed")
        with self.subTest():
            raise {error}
        print("continued after subtest")

    def test_next(self):
        print("later method executed")
""")
                    result = subprocess.run(command, cwd=module["ROOT"], capture_output=True, text=True)
                    self.assertEqual(1, result.returncode)
                    self.assertIn(f"Ran {expected_methods} test", result.stderr)
                    self.assertIn("cleanup executed", result.stdout)
                    self.assertEqual(expected_methods == 2, "later method executed" in result.stdout)
                    self.assertEqual(expected_methods == 2, "continued after subtest" in result.stdout)

    def test_product_failure_preserves_failing_exit_and_runs_next_database_suite(self):
        child = [sys.executable, "-I", "-B", "-c", "raise AssertionError('wrong product behavior')"]
        code, report = self.run_inventory("passed", child)
        self.assertEqual(1, code)
        self.assertEqual(["failed", "passed", "failed"], [r["status"] for r in report["suites"]])
        self.assertEqual([1, 0, 1], [r["exit"] for r in report["suites"]])

    def test_only_real_database_suites_need_shared_preflight(self):
        inventory = module["inventory"]()
        dependent = {s.name for s in inventory if s.postgres}
        self.assertEqual({
            "tests-independent-persistence-test_t05_postgresql",
            "tests-independent-persistence-test_v05_crash_postgresql",
            "tests-independent-persistence-test_b_postgresql",
            "tests-independent-engineering-test_installed_runtime",
            "tests-independent-pilot-test_t07_postgresql",
            "tests-independent-reporting-postgres-test_reporting_postgresql",
            "tests-independent-engineering-test_v06_clients_postgresql",
            "tests-independent-engineering-test_v06_pilot_postgresql",
            "tests-independent-persistence-test_v06_governance_postgresql",
            "tests-independent-persistence-test_v06_guardrail_postgresql",
            "tests-independent-persistence-test_v06_transport_postgresql",
            "tests-independent-pilot-test_v06_archive_postgresql",
            "tests-independent-engineering-test_v06_adapter_refusals_postgresql",
            "tests-independent-engineering-test_v06_approval_prerequisite_attribution_postgresql",
            "tests-independent-engineering-test_v06_clarification_credit_attribution_postgresql",
            "tests-independent-engineering-test_v06_deployment_source_attribution_postgresql",
            "tests-independent-engineering-test_v06_dispatch_preparation_attribution_postgresql",
            "tests-independent-engineering-test_v06_draft_attribution_postgresql",
            "tests-independent-engineering-test_v06_effect_attribution_postgresql",
            "tests-independent-engineering-test_v06_governance_cancellation_postgresql",
            "tests-independent-engineering-test_v06_governance_effect_postgresql",
            "tests-independent-engineering-test_v06_invocation_attribution_postgresql",
            "tests-independent-engineering-test_v06_membership_attribution_postgresql",
            "tests-independent-engineering-test_v06_operator_attribution_postgresql",
            "tests-independent-engineering-test_v06_policy_attribution_postgresql",
            "tests-independent-engineering-test_v06_refusal_receipt_postgresql",
            "tests-independent-persistence-test_v06_governance_archive_postgresql",
            "tests-independent-persistence-test_v06_governance_attribution_postgresql",
            "tests-independent-persistence-test_v06_invocation_boundaries_postgresql",
            "v04-paired-runtime",
            "v04-1-scheduling-growth",
        }, dependent)
