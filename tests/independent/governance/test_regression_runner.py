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
from textwrap import dedent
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


    def test_documented_linux_platform_skip_is_retained(self):
        linux_suite = module["Suite"]("portable-MilestoneP2", [], {})
        report = ("Milestone P.2 independent .NET tests: 14 passed, 0 failed, 1 skipped.\n"
                  + module["LINUX_P2_ACL_SKIP"])
        with patch.object(sys, "platform", "linux"):
            self.assertEqual({}, verify(linux_suite, report))
            with self.assertRaisesRegex(ValueError, "unexpected skip"):
                verify(linux_suite, report + "\nSKIP unrelated")


class PostgreSqlRegressionGateTests(unittest.TestCase):
    def run_inventory(self, status, database_command, *, bodies=None):
        entry = module["main"]
        globals_ = entry.__globals__
        suite_type = module["Suite"]
        offline = [sys.executable, "-I", "-B", "-c", "print('PASS offline')"]
        suites = [
            suite_type("database-first", database_command, {}, postgres=True, expected_test_bodies=bodies),
            suite_type("independent", offline, {"offline": "PASS offline"}),
            suite_type("database-second", database_command, {}, postgres=True, expected_test_bodies=bodies),
        ]
        receipt = dict(status=status, detail="original diagnostic text", versions={}, ipc_before=None, ipc_after=None)
        check_output = subprocess.check_output
        with tempfile.TemporaryDirectory() as temporary, contextlib.ExitStack() as stack:
            root = Path(temporary)
            stack.callback(os.umask, os.umask(0o077))
            stack.enter_context(patch.dict(os.environ))
            stack.enter_context(patch.dict(globals_, ROOT=root, inventory=lambda: iter(suites), input_digest=lambda: "stable"))
            stack.enter_context(patch.object(sys, "argv", ["verify-v02.py"]))
            def local_git(command, *args, **kwargs):
                return "" if kwargs.get("cwd") == root else check_output(command, *args, **kwargs)

            stack.enter_context(patch.object(subprocess, "check_output", side_effect=local_git))
            preflight = stack.enter_context(patch.object(globals_["postgres_fixture"], "run_preflight", return_value=receipt))
            stack.enter_context(contextlib.redirect_stdout(io.StringIO()))
            exit_code = entry()
            report_file, = root.glob("diagnostics/v02/verification-*/summary.json")
            report = json.loads(report_file.read_text())
            evidence = (report_file.parent / "postgresql-preflight.json").read_text()
            self.assertIn("original diagnostic text", evidence)
            self.assertEqual(1, preflight.call_count)
            logs = {path.stem: path.read_text() for path in report_file.parent.glob("*.log")}
            return exit_code, report, logs

    def test_shared_host_failure_blocks_all_database_suites_and_continues_independent(self):
        code, report, _ = self.run_inventory("host-capacity", ["invalid-program-must-never-launch"])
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
                code, report, _ = self.run_inventory("passed", child)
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
        code, report, _ = self.run_inventory("passed", child)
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
            "tests-independent-engineering-v06_joined_pilot_refusals_postgresql",
            "tests-independent-engineering-v06_prepaid_https_postgresql",
            "tests-independent-engineering-v06_prepaid_https_observer",
            "tests-independent-persistence-v06_guardrail_revocation_postgresql",
            "tests-independent-persistence-v06_guardrail_authority_postgresql",
            "v04-paired-runtime",
            "v04-1-scheduling-growth",
        }, dependent)

    def test_focused_runner_propagates_only_real_prerequisite_failures(self):
        for statement, category in (
            ("raise pg.PrerequisiteError('sandbox-restriction', 'private synthetic detail')", "sandbox-restriction"),
            ("self.fail('private synthetic detail')", None),
        ):
            with self.subTest(category=category), tempfile.TemporaryDirectory() as folder:
                child = focused_command(folder, f"""\
                    import unittest
                    import postgres_fixture as pg
                    class Cases(unittest.TestCase):
                        def test_case(self):
                            {statement}
                    """)
                code, report, logs = self.run_inventory("passed", child, bodies=1)
                self.assertEqual(1, code)
                first, independent, second = report["suites"]
                self.assertEqual("failed", first["status"])
                self.assertEqual("passed", independent["status"])
                self.assertEqual("unavailable" if category else "failed", second["status"])
                log = logs["database-first"]
                self.assertIn('"testBodies": 1', log)
                self.assertIn("DIAGNOSTIC ", log)
                self.assertNotIn("private synthetic detail", log)
                if category:
                    self.assertIn(f"prerequisite={category}", log)
                    self.assertIn(category, second["reason"])
                    self.assertIsNone(second["exit"])
                else:
                    self.assertNotIn("prerequisite=", log)
                    self.assertEqual(1, second["exit"])


def focused_command(folder, source):
    Path(folder, "test_fixture.py").write_text(dedent(source))
    return [sys.executable, "-I", "-B", str(module["ROOT"] / "scripts/platform/v06-focused-suite.py"),
            folder, "test_fixture.py"]


def receipt(bodies=2, **changes):
    data = dict(errors=0, failures=0, passed=True, selected=bodies, skipped=0,
                testBodies=bodies, testsRun=bodies)
    return json.dumps({**data, **changes}, sort_keys=True)


class FocusedAccounting(unittest.TestCase):
    def run_fixture(self, source, code, expected):
        with tempfile.TemporaryDirectory() as folder:
            result = subprocess.run(focused_command(folder, source), cwd=module["ROOT"], capture_output=True, text=True)
        self.assertEqual(code, result.returncode, result.stderr)
        rows = [json.loads(line) for line in result.stdout.splitlines() if line.startswith("{")]
        self.assertEqual([json.loads(expected)], rows)
        self.assertNotIn("private synthetic detail", result.stdout + result.stderr)

    def test_complete_lifecycle(self):
        self.run_fixture("""\
            import unittest
            class Cases(unittest.TestCase):
                def test_first(self):
                    pass
                def test_second(self):
                    pass
            """, 0, receipt())

    def test_empty_and_interrupted_selection(self):
        self.run_fixture("import unittest\n", 1, receipt(0, passed=False))
        self.run_fixture("""\
            import unittest
            class Cases(unittest.TestCase):
                def test_first(self):
                    self._outcome.result.stop()
                def test_second(self):
                    self.fail("private synthetic detail")
            """, 1, receipt(passed=False, testBodies=1, testsRun=1))

    def test_skips_and_errors_and_failures_have_distinct_cardinalities(self):
        self.run_fixture("""\
            import unittest
            class Cases(unittest.TestCase):
                @unittest.skip("private synthetic detail")
                def test_first(self):
                    pass
                def test_second(self):
                    pass
            """, 1, receipt(passed=False, skipped=1, testBodies=1))
        self.run_fixture("""\
            import unittest
            class Cases(unittest.TestCase):
                def setUp(self):
                    raise RuntimeError("private synthetic detail")
                def test_fixture(self):
                    pass
            """, 1, receipt(1, passed=False, errors=1, testBodies=0))
        self.run_fixture("""\
            import unittest
            class Cases(unittest.TestCase):
                def test_fixture(self):
                    self.fail("private synthetic detail")
            """, 1, receipt(1, passed=False, failures=1))

    def test_ordinary_report_checks_receipt_and_child_exit(self):
        entry = module["main"]
        for lines, child_exit, reason in (
            ([receipt()], 0, None),
            ([], 0, "exactly one"),
            ([receipt(), receipt()], 0, "exactly one"),
            ([receipt(1)], 0, "does not corroborate"),
            ([receipt(testsRun=1)], 0, "does not corroborate"),
            ([receipt(testBodies=1)], 0, "does not corroborate"),
            ([receipt(skipped=1)], 0, "does not corroborate"),
            ([receipt(errors=1)], 0, "does not corroborate"),
            ([receipt(failures=1)], 0, "does not corroborate"),
            ([receipt().replace('"selected": 2', '"selected": 02')], 0, "exactly one"),
            ([receipt(), "SKIP unexpected"], 0, "unexpected skip"),
            ([receipt()], 4, "process exit 4"),
        ):
            with self.subTest(lines=lines, exit=child_exit), tempfile.TemporaryDirectory() as folder, contextlib.ExitStack() as stack:
                root = Path(folder)
                output = "\n".join(lines)
                cmd = [sys.executable, "-I", "-B", "-c", f"print({output!r}); raise SystemExit({child_exit})"]
                fixture = module["Suite"]("focused", cmd, {}, expected_test_bodies=2)
                stack.callback(os.umask, os.umask(0o077))
                stack.enter_context(patch.dict(os.environ))
                stack.enter_context(patch.dict(entry.__globals__, ROOT=root, inventory=lambda: [fixture],
                                               input_digest=lambda: "stable"))
                stack.enter_context(patch.object(sys, "argv", ["verify-v02.py"]))
                stack.enter_context(patch.object(subprocess, "check_output", return_value=""))
                stack.enter_context(contextlib.redirect_stdout(io.StringIO()))
                self.assertEqual(int(reason is not None), entry())
                report, = root.glob("diagnostics/v02/verification-*/summary.json")
                row, = json.loads(report.read_text())["suites"]
                self.assertEqual(child_exit, row["exit"])
                if reason:
                    self.assertEqual("failed", row["status"])
                    self.assertIn(reason, row["reason"])
                else:
                    self.assertEqual("passed", row["status"])
                    self.assertEqual(dict(selected=2, testsRun=2, testBodies=2), row["counts"])


class V06RegistrationOracle(unittest.TestCase):
    CLARIFICATION = "tests/independent/engineering-clarification/V06ClarificationCapacity.csproj"
    # Independent names, paths, body counts, tools, PostgreSQL, browser, POSIX and fixture lifecycle count.
    PYTHON = (
        ("tests-independent-containers-launcher_receipt_isolation",
         "containers/launcher_receipt_isolation.py", 1, (), False, False, True, 1),
        ("tests-independent-engineering-v06_joined_pilot_refusals_postgresql",
         "engineering/v06_joined_pilot_refusals_postgresql.py", 1, ("dotnet", "git", "openssl", "node"), True, True, False, 1),
        ("tests-independent-engineering-v06_prepaid_https_postgresql",
         "engineering/v06_prepaid_https_postgresql.py", 1, ("dotnet", "git", "openssl"), True, False, False, 1),
        ("tests-independent-engineering-v06_prepaid_https_observer",
         "engineering/v06_prepaid_https_observer.py", 2, ("dotnet", "git", "openssl"), True, False, False, 2),
        ("tests-independent-persistence-v06_guardrail_revocation_postgresql",
         "persistence/v06_guardrail_revocation_postgresql.py", 1, ("dotnet",), True, False, False, 1),
        ("tests-independent-persistence-v06_guardrail_authority_postgresql",
         "persistence/v06_guardrail_authority_postgresql.py", 2, ("dotnet",), True, False, False, 1),
        ("tests-independent-pilot-archive_key_links",
         "pilot/archive_key_links.py", 1, ("openssl",), False, False, True, 1),
    )
    HTTP = {
        "wrong-revision": "clarification-http invariant=wrong-revision expected=404 observed=404",
        "wrong-version": "clarification-http invariant=wrong-version expected=409 observed=409",
        "missing-local-verifier-capacity": "clarification-http invariant=missing-local-verifier-capacity expected=202 observed=202",
        "local-verifier-capacity-present": "clarification-http invariant=local-verifier-capacity-present expected=204 observed=204",
    }

    def assert_expansion(self, suites, *, posix):
        by_name = {s.name: s for s in suites}
        self.assertEqual({entry[0] for entry in self.PYTHON},
                         {s.name for s in suites if s.expected_test_bodies is not None})
        self.assertIn("v06-clarification-capacity", by_name)
        self.assertEqual(112, len(suites))
        self.assertEqual(len(suites), len(by_name))
        self.assertEqual(36, sum(s.postgres for s in suites))
        self.assertEqual(5, sum(module["uses_browser"](s) for s in suites))
        self.assertEqual(63, len(module["PY_SOURCES"]))
        self.assertEqual(9, sum(s.expected_test_bodies or 0 for s in suites))
        self.assertEqual(7, len({str(Path(path)) for _, path, *_ in self.PYTHON}))
        for name, path, count, tools, pg, browser, posix_only, lifecycle_count in self.PYTHON:
            with self.subTest(suite=name):
                s = by_name[name]
                fixture = Path("tests/independent") / path
                self.assertTrue((module["ROOT"] / fixture).is_file())
                self.assertEqual([sys.executable, "-I", "-B", "scripts/platform/v06-focused-suite.py",
                                  fixture.parent.as_posix(), fixture.name], s.command)
                self.assertEqual((tools, pg, browser, lifecycle_count),
                                 (s.tools, s.postgres, module["uses_browser"](s), s.postgres_fixture_count))
                self.assertEqual("local integration" if pg else "offline", s.kind)
                self.assertEqual("Requires POSIX filesystem custody semantics" if posix_only and not posix else "",
                                 s.prerequisite)
                self.assertEqual((count, "test bodies", {}), (s.expected_test_bodies, s.unit, s.summaries))
                self.assertEqual(dict(selected=count, testsRun=count, testBodies=count), verify(s, receipt(count)))
                with self.assertRaises(ValueError):
                    verify(s, f"Ran {count} tests in 0.01s\nOK")
        clarification = by_name["v06-clarification-capacity"]
        self.assertTrue((module["ROOT"] / self.CLARIFICATION).is_file())
        self.assertEqual(["dotnet", "run", "--project", self.CLARIFICATION, "-p:NuGetAudit=true", "-p:NuGetAuditMode=all"],
                         clarification.command)
        self.assertEqual((("dotnet",), False, False, "offline", "", "HTTP status assertions", None),
                         (clarification.tools, clarification.postgres, module["uses_browser"](clarification),
                          clarification.kind, clarification.prerequisite, clarification.unit, clarification.expected_test_bodies))
        self.assertEqual(self.HTTP, clarification.summaries)
        self.assertEqual(dict.fromkeys(self.HTTP, 1), verify(clarification, "\n".join(self.HTTP.values())))
        for missing in self.HTTP:
            with self.assertRaises(ValueError):
                verify(clarification, "\n".join(line for label, line in self.HTTP.items() if label != missing))

    def test_exact_v06_inventory_and_platform_exclusions(self):
        self.assert_expansion(list(module["inventory"]()), posix=os.name == "posix")
        # Patch only the inventory's OS view, preserving the host's actual pathlib semantics.
        from types import SimpleNamespace
        with patch.dict(module["inventory"].__globals__, os=SimpleNamespace(name="nt")):
            inventory = list(module["inventory"]())
        self.assert_expansion(inventory, posix=False)

    def test_missing_or_duplicate_registry_entries_and_missing_fixture(self):
        suites = list(module["inventory"]())
        missing = [s for s in suites if s.name != self.PYTHON[0][0]]
        for invalid in (missing, missing + [missing[0]]):
            with self.assertRaises(AssertionError):
                self.assert_expansion(invalid, posix=os.name == "posix")
        is_file = Path.is_file
        for path in ("tests/independent/" + self.PYTHON[0][1], self.CLARIFICATION):
            target = module["ROOT"] / path
            with self.subTest(path=path), patch.object(Path, "is_file", lambda p: p != target and is_file(p)):
                with self.assertRaisesRegex(ValueError, "Missing registered V06 fixture"):
                    list(module["inventory"]())
