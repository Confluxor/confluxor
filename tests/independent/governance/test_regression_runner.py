"""Regression reporting must reject empty, missing, duplicate, failed and skipped execution."""
import contextlib
import io
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
from textwrap import dedent
import unittest
from unittest.mock import patch

module = runpy.run_path(str(Path(__file__).resolve().parents[3]/"scripts/verify-v02.py"))
from engineering_custody import verify as verify_custody, verification_checkout


@contextlib.contextmanager
def custody_fixture():
    """Exercise the real custody gate with a reproducible, isolated Git fixture."""
    custody = Path(os.environ["CONFLUXOR_ENGINEERING_CUSTODY"]).resolve()
    verify_custody(custody, [custody])
    with tempfile.TemporaryDirectory(prefix="regression-fixture-", dir=custody) as directory:
        root = Path(directory)
        subprocess.run(["git", "init", "-q", str(root)], check=True)
        subprocess.run(["git", "-C", str(root), "-c", "user.name=Fixture",
                        "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                        "commit", "--allow-empty", "-qm", "synthetic fixture"], check=True)
        verification_checkout(root)
        yield directory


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
        with custody_fixture() as temporary, contextlib.ExitStack() as stack:
            root = Path(temporary)
            stack.callback(os.umask, os.umask(0o077))
            stack.enter_context(patch.dict(os.environ))
            stack.enter_context(patch.dict(globals_, ROOT=root, inventory=lambda: iter(suites), reference_inventory=lambda: iter(suites), input_digest=lambda: "stable"))
            stack.enter_context(patch.object(sys, "argv", ["verify-v02.py"]))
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
            "tests-independent-persistence-v06_commit_authority_postgresql",
            "tests-independent-engineering-v06_publication_commit_ack_postgresql",
            "v06-final-operation-exception-native",
            "integrated-physical-login-cutover",
            "integrated-workspace-names-native",
            "integrated-global-funding-ceilings-native",
            "integrated-clarification-authority-native",
            "integrated-workspace-provider-policy-native",
            "integrated-hot-window-native",
            "integrated-installed-queue-native",
            "integrated-installed-incidents-native",
            "integrated-report-mutation-native",
            "integrated-installed-trust-native",
            "integrated-installed-provider-config-native",
            "integrated-clarification-backlog-delivery-native",
            "integrated-team-workspace-native",
            "integrated-work-source-invocation-native",
            "integrated-reporting-read-authority-native",
            "integrated-installation-incidents-native",
            "integrated-workspace-delegation-native",
            "integrated-provider-registration-native",
            "integrated-work-source-hybrid-native",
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
            with self.subTest(lines=lines, exit=child_exit), custody_fixture() as folder, contextlib.ExitStack() as stack:
                root = Path(folder)
                output = "\n".join(lines)
                cmd = [sys.executable, "-I", "-B", "-c", f"print({output!r}); raise SystemExit({child_exit})"]
                fixture = module["Suite"]("focused", cmd, {}, expected_test_bodies=2)
                stack.callback(os.umask, os.umask(0o077))
                stack.enter_context(patch.dict(os.environ))
                stack.enter_context(patch.dict(entry.__globals__, ROOT=root, inventory=lambda: [fixture], reference_inventory=lambda: [fixture],
                                               input_digest=lambda: "stable"))
                stack.enter_context(patch.object(sys, "argv", ["verify-v02.py"]))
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
        # Keep the original 112 independently enrolled suite identities and their contracts.
        original_names = set("""
            browser-PortalBrowserChecks
            browser-ReportingPortalBrowserChecks
            core-dependencies
            development-integrity
            docker-containment
            engineering-poll-discovery
            governance-tests-test_first_version_owner_signoff
            hosted-draft
            immutable-migrations
            native-apple-foundation-models
            operational-benchmark
            portable-CoreApiIdentity
            portable-CoreClarification
            portable-CoreScheduledExecution
            portable-CoreStepInput
            portable-MilestoneB
            portable-MilestoneBDatabase
            portable-MilestoneBDispatch
            portable-MilestoneC
            portable-MilestoneG
            portable-MilestoneP2
            portable-P
            portable-T01Identity
            portable-T01Membership
            portable-T05BuildReview
            portable-T05DraftPublisher
            portable-T05ExactApproval
            production-database
            sdk-Management
            sdk-MemberCredits
            sdk-Observability
            sdk-RuntimeTelemetry
            sdk-WorkSources
            sdk-Workflows
            solution-and-db-scripts
            strict-codex-live
            target-platform-matrix
            tests-independent-clients-test_cli
            tests-independent-clients-test_t06_journey
            tests-independent-clients-test_t06_server
            tests-independent-clients-test_team_portal
            tests-independent-containers-launcher_receipt_isolation
            tests-independent-crypto-test_gateway_transport
            tests-independent-crypto-test_inventory
            tests-independent-engineering-test_installed_runtime
            tests-independent-engineering-test_qualified_tls
            tests-independent-engineering-test_v06_adapter_refusals_postgresql
            tests-independent-engineering-test_v06_approval_prerequisite_attribution_postgresql
            tests-independent-engineering-test_v06_clarification_credit_attribution_postgresql
            tests-independent-engineering-test_v06_clients_postgresql
            tests-independent-engineering-test_v06_deployment_source_attribution_postgresql
            tests-independent-engineering-test_v06_dispatch_preparation_attribution_postgresql
            tests-independent-engineering-test_v06_draft_attribution_postgresql
            tests-independent-engineering-test_v06_effect_attribution_postgresql
            tests-independent-engineering-test_v06_governance_cancellation_postgresql
            tests-independent-engineering-test_v06_governance_effect_postgresql
            tests-independent-engineering-test_v06_invocation_attribution_postgresql
            tests-independent-engineering-test_v06_membership_attribution_postgresql
            tests-independent-engineering-test_v06_operator_attribution_postgresql
            tests-independent-engineering-test_v06_pilot_postgresql
            tests-independent-engineering-test_v06_policy_attribution_postgresql
            tests-independent-engineering-test_v06_refusal_receipt_postgresql
            tests-independent-engineering-v06_joined_pilot_refusals_postgresql
            tests-independent-engineering-v06_prepaid_https_observer
            tests-independent-engineering-v06_prepaid_https_postgresql
            tests-independent-governance-test_browser_tools
            tests-independent-governance-test_development_profile
            tests-independent-governance-test_integrity
            tests-independent-governance-test_milestone_branch
            tests-independent-governance-test_native_closure
            tests-independent-governance-test_postgres_fixture
            tests-independent-governance-test_regression_runner
            tests-independent-governance-test_scheduling_growth
            tests-independent-governance-test_v05_native_receipt
            tests-independent-governance-test_verification_receipts
            tests-independent-identity-test_issuer_lifecycle
            tests-independent-persistence-test_b_postgresql
            tests-independent-persistence-test_t05_postgresql
            tests-independent-persistence-test_v05_crash_postgresql
            tests-independent-persistence-test_v06_governance_archive_postgresql
            tests-independent-persistence-test_v06_governance_attribution_postgresql
            tests-independent-persistence-test_v06_governance_postgresql
            tests-independent-persistence-test_v06_guardrail_postgresql
            tests-independent-persistence-test_v06_invocation_boundaries_postgresql
            tests-independent-persistence-test_v06_transport_postgresql
            tests-independent-persistence-v06_guardrail_authority_postgresql
            tests-independent-persistence-v06_guardrail_revocation_postgresql
            tests-independent-pilot-archive_key_links
            tests-independent-pilot-test_archive_recipient_rotation
            tests-independent-pilot-test_governance_custody
            tests-independent-pilot-test_issue_revision
            tests-independent-pilot-test_operational_controls
            tests-independent-pilot-test_pilot_plan
            tests-independent-pilot-test_t07_postgresql
            tests-independent-pilot-test_v06_archive
            tests-independent-pilot-test_v06_archive_postgresql
            tests-independent-portable-test_runner_source_preservation
            tests-independent-portable-test_schema_contract
            tests-independent-publication-test_t05_boundaries
            tests-independent-release-test_release_evidence
            tests-independent-reporting-clients-test_reporting_clients
            tests-independent-reporting-core-test_outcomes
            tests-independent-reporting-postgres-test_reporting_postgresql
            tests-independent-reporting-server-test_reporting_server
            tests-independent-serialization-test_t05_serialization
            v04-1-scheduling-growth
            v04-paired-runtime
            v04-qualified-runtime-probe
            v05-financial-recovery
            v06-clarification-capacity
            v06-managed-tool-governance
            v06-owner-guardrails
            """.split())
        extra_names = set("""
            frontend-v061-static
            tests-independent-identity-test_idp_issuer_scope_mapping
            integrated-billing-receipts-billing
            integrated-bounded-handoff
            integrated-complete-history
            integrated-credential-references-credentialreferences
            integrated-current-members
            integrated-delegated-provider-sql
            integrated-engineering-generation-sql
            integrated-engineering-generations-engineeringgenerations
            integrated-engineering-handoff
            integrated-engineering-presentations
            integrated-engineering-presentations-sql
            integrated-engineering-run-views
            integrated-financial-cursor-sql
            integrated-git-https-peer
            integrated-global-funding-ceilings-globalfunding
            integrated-governance-clarification-authority-clarification
            integrated-governance-clarification-backlog-delivery-workspacereads
            integrated-governance-diagnostic-queue-epoch-diagnosticqueueepoch
            integrated-governance-diagnostic-telemetry-epoch-telemetryepoch
            integrated-governance-foundational-projection-foundational
            integrated-governance-operational-disclosure-operationaldisclosurechecks
            integrated-governance-operational-freshness-freshness
            integrated-governance-reconciliation-decisions-reconciliationdecisions
            integrated-governance-reporting-read-authority-reportingreadauthority
            integrated-governance-runtime-reader-runtimereaderchecks
            integrated-governance-source-decisions-sourcedecisions
            integrated-governance-work-source-invocation-sourceinvocation
            integrated-installation-incidents-incidents
            integrated-installation-infrastructure-infrastructure
            integrated-installation-queue-queue
            integrated-installation-read-epoch-installationreadepochchecks
            integrated-installation-reads-installationreads
            integrated-installation-stop-policy-plan-planchecks
            integrated-installation-trust-trust
            integrated-legacy-dashboard-refusal
            integrated-managed-stop-policy-managedstoppolicy
            integrated-management-tls-scoped
            integrated-management-tls-stock
            integrated-membership-history-sql
            integrated-model-discovery-discovery
            integrated-otlp-header-and-payload
            integrated-outcome-report-handoff
            integrated-owner-bootstrap
            integrated-personal-governance-governance
            integrated-personal-migrations
            integrated-personal-provider-evidence-providerevidencechecks
            integrated-personal-provider-sql
            integrated-personal-run-sql
            integrated-personal-unresolved
            integrated-personal-unresolved-sql
            integrated-posix-identity-custody
            integrated-provider-configuration-providerconfiguration
            integrated-provider-dispatch-handoff-providerdispatchhandoff
            integrated-reconciliation-handoff
            integrated-reconciliation-sql
            integrated-recovery-epoch-mounts-epochmounts
            integrated-recovery-ingress-epoch-ingressepoch
            integrated-recovery-postgres-login-cutover-reference-reference
            integrated-recovery-provider-epoch-providerepoch
            integrated-report-mutation-sql
            integrated-reporting-mutation-receipts-reportingmutationreceipts
            integrated-retention-sql
            integrated-run-history-sql
            integrated-runtime-history-history
            integrated-self-identity-disclosure-selfidentitydisclosurechecks
            integrated-session-directory-sessiondirectorychecks
            integrated-stock-oidc-cutover
            integrated-team-workspace-creation-teamworkspacecreationchecks
            integrated-team-workspace-sql
            integrated-versioned-ingress
            integrated-work-source-coordinated
            integrated-workspace-delegation-sql
            integrated-workspace-name-sql
            integrated-workspace-names-workspacenames
            integrated-workspace-provider-delegations-workspaceproviderdelegationchecks
            integrated-workspace-provider-policy-workspaceproviderpolicy
            integrated-engineering-execution
            integrated-engineering-routing
            integrated-funding-allocations
            integrated-funding-allocations-sql
            integrated-installation-evaluation
            integrated-installation-evaluation-sql
            integrated-personal-incidents
            integrated-personal-incidents-sql
            integrated-provider-model-lifecycle
            integrated-provider-qualification-read
            integrated-provider-registration
            integrated-provider-runtime-withdrawal
            integrated-purpose-bound-observations
            integrated-purpose-bound-observations-sql
            integrated-recovery-receipts
            integrated-recovery-receipts-sql
            integrated-telemetry-profiles
            integrated-telemetry-profiles-sql
            integrated-work-source-hybrid-loopback
            integrated-workspace-delegated-policies
            integrated-workspace-delegated-policies-sql
            v06-effect-authority
            v06-effect-recheck
            v06-engineering-drain
            v06-execution-recovery-branch
            v06-execution-recovery-docker
            v06-execution-recovery-provider
            v06-execution-recovery-scratch
            v06-final-archive-set
            v06-final-credential-epoch
            v06-final-strict-components
            v06-recovered-membership
            """.split())
        extra_bodies = {
            'tests-independent-pilot-test_staged_runtime_install': ('pilot/test_staged_runtime_install.py', 10),
            'integrated-clarification-authority-native': ('governance/clarification-authority/test_native.py', 2),
            'integrated-clarification-backlog-delivery-native': ('governance/clarification-backlog-delivery/test_native.py', 2),
            'integrated-envoy-preflight': ('crypto/installed-envoy/test_preflight.py', 4),
            'integrated-global-funding-ceilings-native': ('global-funding-ceilings/test_native.py', 2),
            'integrated-hot-window-native': ('personal-provider-retention/native_retention.py', 2),
            'integrated-installation-incidents-native': ('installation-incidents/test_native.py', 2),
            'integrated-installed-incidents-native': ('installation-incidents/installed.py', 1),
            'integrated-installed-provider-config-native': ('provider-configuration/installed.py', 1),
            'integrated-installed-queue-native': ('installation-queue/installed.py', 1),
            'integrated-installed-trust-native': ('installation-trust/installed.py', 1),
            'integrated-provider-registration-native': ('provider-registration/test_native.py', 2),
            'integrated-physical-login-cutover': ('recovery/postgres-login-cutover/native_lifecycle.py', 2),
            'integrated-report-mutation-native': ('reporting/mutation-receipts/native_receipts.py', 2),
            'integrated-reporting-read-authority-native': ('governance/reporting-read-authority/test_native.py', 2),
            'integrated-team-workspace-native': ('team-workspace-creation/native_team.py', 2),
            'integrated-work-source-invocation-native': ('governance/work-source-invocation/test_native.py', 2),
            'integrated-work-source-hybrid-native': ('governance/work-source-invocation/test_native_hybrid.py', 2),
            'integrated-work-source-loopback-tls': ('governance/work-source-invocation/test_loopback_tls.py', 2),
            'integrated-workspace-delegation-native': ('workspace-provider-delegations/native_delegations.py', 2),
            'integrated-workspace-names-native': ('workspace-names/test_native.py', 2),
            'integrated-workspace-provider-policy-native': ('workspace-provider-policy/native_policy.py', 2),
            'tests-independent-deployment-v06_docker_ownership': ('deployment/v06_docker_ownership.py', 13),
            'tests-independent-deployment-v06_drain_poll_failure': ('deployment/v06_drain_poll_failure.py', 2),
            'tests-independent-engineering-v06_publication_commit_ack_postgresql': ('engineering/v06_publication_commit_ack_postgresql.py', 2),
            'tests-independent-persistence-v06_commit_authority_postgresql': ('persistence/v06_commit_authority_postgresql.py', 3),
            'tests-independent-pilot-v06_cms_rotation_resume': ('pilot/v06_cms_rotation_resume.py', 3),
            'tests-independent-platform-v06_guest_effect_receipts': ('platform/v06_guest_effect_receipts.py', 3),
            'tests-independent-recovery-postgres-login-cutover-test_checkout_lease': ('recovery/postgres-login-cutover/test_checkout_lease.py', 2),
            'tests-independent-recovery-postgres-login-cutover-test_cutover': ('recovery/postgres-login-cutover/test_cutover.py', 9),
            'tests-independent-recovery-postgres-login-cutover-test_external_stage': ('recovery/postgres-login-cutover/test_external_stage.py', 6),
            'v06-final-operation-exception-native': ('crypto/StrictTransport/exception-native.py', 2),
        }
        extra_names.add("tests-independent-pilot-test_v09_archive_output")
        trusted = "tests-independent-governance-test_trusted_gate_targets"
        extra_names.add(trusted)
        self.assertEqual([sys.executable, "-I", "-B", "-m", "unittest", "discover", "-v",
                          "-s", "tests/independent/governance", "-p", "test_trusted_gate_targets.py"],
                         by_name[trusted].command)
        self.assertEqual(original_names | extra_names | set(extra_bodies), set(by_name))
        archive = by_name["tests-independent-pilot-test_v09_archive_output"]
        self.assertEqual([sys.executable, "-I", "-B", "-m", "unittest", "discover", "-v",
                          "-s", "tests/independent/pilot", "-p", "test_v09_archive_output.py"], archive.command)
        self.assertEqual((r"Ran (1) test in [0-9.]+s", "OK", "test bodies", False),
                         (archive.summaries["unittest"], archive.summaries["result"], archive.unit, archive.postgres))

        original = [s for s in suites if s.name in original_names]
        for name, (source, count) in extra_bodies.items():
            with self.subTest(suite=name):
                fixture = Path("tests/independent") / source
                s = by_name[name]
                self.assertTrue((module["ROOT"] / fixture).is_file())
                selected = {"integrated-installed-incidents-native": ["test_installed_worker_evaluates_authorized_incident_aggregate"],
                            "integrated-installed-provider-config-native": ["test_installed_provider_configuration_loads_signed_model_and_rollback"],
                            "integrated-installed-queue-native": ["test_installed_queue_observation_preserves_machine_authority"],
                            "integrated-installed-trust-native": ["test_installed_trust_uses_negotiation_and_retained_status_counters"]}.get(name, [])
                self.assertEqual([sys.executable, "-I", "-B", "scripts/platform/v06-focused-suite.py",
                                  fixture.parent.as_posix(), fixture.name, *selected], s.command)
                self.assertEqual((count,"test bodies",{}), (s.expected_test_bodies,s.unit,s.summaries))
                if name == "tests-independent-pilot-test_staged_runtime_install":
                    self.assertFalse(s.postgres)
                    self.assertFalse(module["uses_browser"](s))
                    self.assertEqual("" if posix else "Requires POSIX release custody and file locks", s.prerequisite)
                if name in ("integrated-provider-registration-native", "integrated-work-source-hybrid-native"):
                    self.assertTrue(s.postgres)
                    self.assertEqual(("dotnet", "openssl") if "hybrid" in name else ("dotnet",), s.tools)
                self.assertEqual(dict(selected=count,testsRun=count,testBodies=count), verify(s,receipt(count)))
                with self.assertRaises(ValueError):
                    verify(s, f"Ran {count} tests in 0.01s\nOK")
        self.assertEqual({entry[0] for entry in self.PYTHON} | set(extra_bodies),
                         {s.name for s in suites if s.expected_test_bodies is not None})
        self.assertIn("v06-clarification-capacity", by_name)
        self.assertEqual(112, len(original))
        self.assertEqual(112 + len(extra_names) + len(extra_bodies), len(suites))
        self.assertEqual(len(suites), len(by_name))
        self.assertEqual(36, sum(s.postgres for s in original))
        self.assertEqual(58, sum(s.postgres for s in suites))
        browser = {
            "browser-PortalBrowserChecks",
            "browser-ReportingPortalBrowserChecks",
            "tests-independent-engineering-test_v06_clients_postgresql",
            "tests-independent-engineering-test_v06_draft_attribution_postgresql",
            "tests-independent-engineering-test_v06_effect_attribution_postgresql",
            "tests-independent-engineering-test_v06_governance_effect_postgresql",
            "tests-independent-engineering-test_v06_pilot_postgresql",
            "tests-independent-engineering-v06_joined_pilot_refusals_postgresql",
        }
        self.assertEqual(browser & original_names, {s.name for s in original if module["uses_browser"](s)})
        self.assertEqual(browser, {s.name for s in suites if module["uses_browser"](s)})
        new_sources = {"tests/independent/" + path for path, _ in extra_bodies.values() if Path(path).name.startswith("test_")}
        new_sources.add("tests/independent/governance/work-source-invocation/test_hybrid_loopback.py")
        self.assertEqual(16, len(new_sources))
        self.assertTrue(new_sources.issubset(module["PY_SOURCES"]))
        trusted_source = "tests/independent/governance/test_trusted_gate_targets.py"
        self.assertEqual(1, module["PY_SOURCES"].count(trusted_source))
        self.assertEqual(65, len(set(module["PY_SOURCES"]) - new_sources - {trusted_source}))
        self.assertEqual(82, len(module["PY_SOURCES"]))
        self.assertEqual(9, sum(s.expected_test_bodies or 0 for s in original))
        self.assertEqual(104, sum(s.expected_test_bodies or 0 for s in suites))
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

    def test_v1_scope_requires_exact_receipts_and_nonduplicated_commands(self):
        suites = {s.name: s for s in module["inventory"]()}
        declarations = {
            "engineering-execution": ("engineering-execution/Execution.csproj", "Engineering execution checks", 12),
            "engineering-routing": ("engineering-routing/Routing.csproj", "Engineering routing checks", 13),
            "funding-allocations": ("funding-allocations/Allocations.csproj", "Funding allocation checks", 12),
            "installation-evaluation": ("installation-evaluation/Evaluation.csproj", "Installation evaluation checks", 15),
            "personal-incidents": ("personal-incidents/Incidents.csproj", "Personal incident checks", 8),
            "provider-model-lifecycle": ("provider-model-lifecycle/ProviderModelLifecycle.csproj", "Provider model lifecycle checks", 28),
            "provider-qualification-read": ("provider-qualification-read/ProviderQualificationRead.csproj", "Provider qualification disclosure", 9),
            "provider-registration": ("provider-registration/Registration.csproj", "Provider registration checks", 20),
            "purpose-bound-observations": ("purpose-bound-observations/Observations.csproj", "Purpose-bound observation checks", 10),
            "recovery-receipts": ("recovery-receipts/Recovery.csproj", "Recovery receipt checks", 7),
            "telemetry-profiles": ("telemetry-profiles/Profiles.csproj", "Telemetry profile checks", 16),
            "workspace-delegated-policies": ("workspace-delegated-policies/WorkspaceDelegatedPolicies.csproj", "Delegated workspace policies", 22),
        }
        for name, (project, label, count) in declarations.items():
            with self.subTest(workload=name):
                fixture = Path("tests/independent") / project
                s = suites["integrated-"+name]
                self.assertTrue((module["ROOT"] / fixture).is_file())
                command = ["dotnet", "run", "-c", "Release", "--project", fixture.as_posix()]
                if name == "engineering-execution":
                    command.extend(["--", shutil.which("git") or "git"])
                    self.assertEqual(("dotnet", "git"), s.tools)
                self.assertEqual(command, s.command)
                self.assertEqual(1, sum(other.command == s.command for other in suites.values()))
                line = f"{label}: {count} passed, 0 failed, 0 skipped."
                self.assertEqual({"checks": count}, verify(s, line))
                for invalid in (line.replace(f"{count} passed", f"{count-1} passed"), f"{line}\n{line}"):
                    with self.assertRaises(ValueError):
                        verify(s, invalid)

        for name, source, count in (
                ("funding-allocations", "migrations.mjs", 2),
                ("installation-evaluation", "projection.mjs", 2),
                ("personal-incidents", "projection.mjs", 3),
                ("purpose-bound-observations", "projection.mjs", 3),
                ("recovery-receipts", "projection.mjs", 4),
                ("telemetry-profiles", "migrations.mjs", 6),
                ("workspace-delegated-policies", "migrations.mjs", 2)):
            with self.subTest(workload=name+"-sql"):
                fixture = Path("tests/independent") / name / source
                s = suites["integrated-"+name+"-sql"]
                self.assertTrue((module["ROOT"] / fixture).is_file())
                self.assertEqual(["node", fixture.as_posix()], s.command[:2])
                self.assertEqual(1, sum(other.command == s.command for other in suites.values()))
                self.assertEqual(count, len(s.summaries))
                with self.assertRaises(ValueError):
                    verify(s, "PASS unrecognized assertion")

        for name, label, count, fixture in (
                ("work-source-hybrid-loopback", "Strict typed source TLS checks", 8,
                 "governance/work-source-invocation/test_hybrid_loopback.py"),
                ("provider-runtime-withdrawal", "Stock provider withdrawal checks", 21,
                 "recovery/provider-runtime-withdrawal/check.py")):
            with self.subTest(workload=name):
                self.assertTrue((module["ROOT"] / "tests/independent" / fixture).is_file())
                s = suites["integrated-"+name]
                self.assertEqual(("bash", "dotnet", "openssl"), s.tools)
                self.assertEqual(1, sum(other.command == s.command for other in suites.values()))
                self.assertEqual({"checks": count}, verify(s, f"{label}: {count} passed, 0 failed, 0 skipped."))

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
