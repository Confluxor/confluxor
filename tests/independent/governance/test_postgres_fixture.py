"""Deterministic verification lifecycle checks. No host IPC mutation or database startup."""
from contextlib import redirect_stdout
import importlib.util
import io
import json
from pathlib import Path
import signal
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location("base_pg", ROOT / "tests/independent/persistence/test_t05_postgresql.py")
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
pg = fixture.pg

HEADER = "IPC status from <running system>\nT     ID     KEY        MODE       OWNER    GROUP\nShared Memory:\n"
VERSIONS = {name: f"{name} (PostgreSQL) 17.12" for name in pg.COMMON_TOOLS}


class VerificationPrerequisites(unittest.TestCase):
    def mac(self, allocated):
        listing = HEADER + "".join(f"m  {i} 0x0 --rw------- fixture test\n" for i in range(allocated))
        commands = []
        def inspect(args, _category):
            commands.append(args)
            self.assertIn(args, (["sysctl", "-n", "kern.sysv.shmmni"], ["ipcs", "-m"]))
            return "32\n" if args[0] == "sysctl" else listing
        with mock.patch.object(sys, "platform", "darwin"), mock.patch.object(pg, "checked", side_effect=inspect):
            snapshot = pg.ipc_snapshot()
        self.assertEqual(len(commands), 2)
        return snapshot

    def test_exhausted_and_low_headroom_stop_without_init_or_host_mutation(self):
        for allocated in (32, 31):
            snapshot = self.mac(allocated)
            with mock.patch.object(sys, "platform", "darwin"), mock.patch.object(pg, "ipc_snapshot", return_value=snapshot), \
                    mock.patch.object(pg, "check_tools", return_value=VERSIONS), mock.patch.object(pg, "initialize") as init:
                receipt = pg.run_preflight()
            self.assertEqual("host-capacity", receipt["status"])
            self.assertEqual(32 - allocated, receipt["ipc_before"]["free"])
            init.assert_not_called()

    def test_sufficient_capacity_allows_one_bounded_initialization_and_records_after(self):
        snapshot = self.mac(30)
        with mock.patch.object(sys, "platform", "darwin"), mock.patch.object(pg, "ipc_snapshot", return_value=snapshot), \
                mock.patch.object(pg, "check_tools", return_value=VERSIONS), mock.patch.object(pg, "initialize", return_value="ok") as init:
            receipt = pg.run_preflight()
        self.assertEqual("passed", receipt["status"])
        self.assertEqual(receipt["ipc_before"], receipt["ipc_after"])
        init.assert_called_once()
        self.assertFalse(Path(init.call_args.args[0][2]).parent.exists())

    def test_non_darwin_has_no_ipc_inspection(self):
        with mock.patch.object(sys, "platform", "linux"), mock.patch.object(pg, "checked") as inspect:
            self.assertEqual({"supported": False}, pg.ipc_snapshot())
        inspect.assert_not_called()

    def test_denied_ipcs_header_does_not_imply_zero_allocation(self):
        with mock.patch.object(sys, "platform", "darwin"), mock.patch.object(pg, "checked", side_effect=[
                "32", HEADER + "ipcs: sysctlbyname: Operation not permitted\n"]), self.assertRaises(pg.PrerequisiteError) as error:
            pg.ipc_snapshot()
        self.assertEqual("sandbox-restriction", error.exception.status)
        self.assertIn("sysctlbyname", error.exception.detail)

    def test_missing_and_wrong_major_utility_do_not_initialize(self):
        for path, output in ((None, ""), ("/fixture/initdb", "initdb (PostgreSQL) 16.4")):
            with mock.patch.object(sys, "platform", "linux"), mock.patch.object(pg.shutil, "which", return_value=path), \
                    mock.patch.object(pg, "checked", return_value=output), mock.patch.object(pg, "initialize") as init:
                receipt = pg.run_preflight()
            self.assertEqual("missing-dependency", receipt["status"])
            init.assert_not_called()

    def test_bootstrap_failure_classified_with_original_output(self):
        for status, original in (("sandbox-restriction", "FATAL: shmget: Operation not permitted\n"),
                                 ("host-capacity", "No space left on device\nDETAIL: Failed system call was shmget(1, 56, 03600).\n"),
                                 ("initialization-failure", "initdb: invalid locale\n"),
                                 ("initialization-failure", "could not create directory: Permission denied\n")):
            process = mock.Mock(returncode=1)
            process.communicate.return_value = (original, None)
            with mock.patch.object(sys, "platform", "linux"), mock.patch.object(pg, "check_tools", return_value=VERSIONS), \
                    mock.patch.object(subprocess, "Popen", return_value=process) as launch:
                receipt = pg.run_preflight()
            self.assertEqual(status, receipt["status"])
            self.assertEqual(original, receipt["detail"])
            self.assertTrue(launch.call_args.kwargs["start_new_session"])
            process.communicate.assert_called_once_with(timeout=60)


    def test_allocation_increase_stops_without_attribution_or_ipc_deletion(self):
        before, after = self.mac(2), self.mac(3)
        with mock.patch.object(sys, "platform", "darwin"), mock.patch.object(pg, "check_tools", return_value=VERSIONS), \
                mock.patch.object(pg, "ipc_snapshot", side_effect=[before, after]), mock.patch.object(pg, "initialize", return_value="ok"), \
                mock.patch.object(subprocess, "Popen", side_effect=AssertionError("unexpected external cleanup")):
            receipt = pg.run_preflight()
        self.assertEqual("cleanup-failure", receipt["status"])
        self.assertIn("Ownership is unknown", receipt["detail"])
        self.assertEqual(3, receipt["ipc_after"]["allocated"])

    def test_denied_bootstrap_cleanup_retains_private_directory_and_original_output(self):
        timeout = subprocess.TimeoutExpired("initdb", 60, output=b"bootstrap stage B")
        process = mock.Mock(returncode=None, pid=123)
        process.communicate.side_effect = timeout
        with tempfile.TemporaryDirectory() as scratch:
            folder = Path(scratch) / "preflight"
            folder.mkdir()
            with mock.patch.object(sys, "platform", "linux"), mock.patch.object(pg, "check_tools", return_value=VERSIONS), \
                    mock.patch.object(pg.tempfile, "mkdtemp", return_value=str(folder)), \
                    mock.patch.object(subprocess, "Popen", return_value=process), \
                    mock.patch.object(pg.os, "killpg", create=True, side_effect=PermissionError("sandbox denied")) as stop:
                receipt = pg.run_preflight()
            stop.assert_called_once_with(process.pid, signal.SIGTERM)
            self.assertEqual("cleanup-failure", receipt["status"])
            self.assertIn("bootstrap stage B", receipt["detail"])
            self.assertTrue(folder.exists())

    def test_failed_postcheck_keeps_initialization_diagnostic(self):
        with mock.patch.object(sys, "platform", "darwin"), mock.patch.object(pg, "check_tools", return_value=VERSIONS), \
                mock.patch.object(pg, "ipc_snapshot", side_effect=[self.mac(2), pg.PrerequisiteError("inspection-failure", "lost inspection")]), \
                mock.patch.object(pg, "initialize", side_effect=pg.PrerequisiteError("initialization-failure", "original bootstrap error")):
            receipt = pg.run_preflight()
        self.assertEqual("initialization-failure", receipt["status"])
        self.assertIn("original bootstrap error", receipt["detail"])
        self.assertIn("lost inspection", receipt["detail"])


class DisposableLifecycle(unittest.TestCase):
    def test_partial_setup_removes_exact_directory_and_retains_failure(self):
        observed = []
        class Partial(fixture.DisposablePostgreSqlFixture, unittest.TestCase):
            pass
        def fail(command, _env):
            cluster = Path(command[2])
            cluster.mkdir()
            observed.append(cluster.parent)
            raise pg.PrerequisiteError("initialization-failure", "FATAL: could not create shared memory segment at /sensitive/fixture")

        with tempfile.TemporaryDirectory() as destination, mock.patch.object(sys, "platform", "linux"), \
                mock.patch.object(fixture, "ROOT", Path(destination)), \
                mock.patch.object(pg, "check_tools", return_value=VERSIONS), mock.patch.object(pg.shutil, "which", side_effect=lambda n: n), \
                mock.patch.object(pg, "initialize", side_effect=fail), mock.patch.object(fixture.socket, "socket"), \
                mock.patch.object(pg, "ipc_snapshot", return_value={"supported":False}):
            with self.assertRaisesRegex(pg.PrerequisiteError, "could not create shared memory"):
                Partial.setUpClass()
            Partial.doClassCleanups()
            self.assertEqual(len(observed), 1)
            self.assertFalse(observed[0].exists())
            logs = list(Path(destination).rglob("verification.log"))
            self.assertEqual(len(logs), 1)
            self.assertIn("could not create shared memory segment", logs[0].read_text())
            self.assertNotIn("/sensitive/fixture", logs[0].read_text())
            self.assertIn("IPC after fixture", logs[0].read_text())

    def test_partial_startup_archives_safe_evidence_from_each_stream(self):
        class Partial(fixture.DisposablePostgreSqlFixture, unittest.TestCase):
            @classmethod
            def new_cluster(cls, name):
                (cls.root / "postgres.log").write_text(
                    "LOG: database system is ready to accept connections\nSTATEMENT: SELECT 'secret-query'\n")
                (cls.root / "worker.log").write_text(
                    "Management service startup or shutdown failed [persistence].\n"
                    "Authorization: Bearer secret-token\n-----BEGIN PRIVATE KEY-----\nsecret-key\n")
                cls.record("PostgreSQL startup failure", "password=secret-password secret-prompt")
                raise pg.PrerequisiteError("initialization-failure", "failed startup secret-detail")

        with tempfile.TemporaryDirectory() as folder, mock.patch.object(fixture, "ROOT", Path(folder)), \
                mock.patch.object(pg, "check_tools", return_value=VERSIONS), \
                mock.patch.object(pg.shutil, "which", side_effect=lambda name: name), \
                mock.patch.object(pg, "ipc_snapshot", return_value={"supported": False}), \
                mock.patch.object(fixture.socket, "socket"):
            with self.assertRaises(pg.PrerequisiteError):
                Partial.setUpClass()
            Partial.doClassCleanups()
            receipt, = Path(folder).rglob("fixture-*")
            self.assertIn("persistence", (receipt / "worker.log").read_text())
            self.assertIn("ready to accept connections", (receipt / "postgres.log").read_text())
            self.assertIn("PostgreSQL startup failure", (receipt / "verification.log").read_text())
            metadata = json.loads((receipt / "summary.json").read_text())
            self.assertEqual(["initialization-failure"], metadata["startupFailures"])
            self.assertEqual("setup", metadata["failures"][0]["phase"])
            self.assertEqual("fixture-prerequisite", metadata["failures"][0]["category"])
            self.assertIn("fixtureLocation", metadata["failures"][0])
            lifecycle = json.loads((receipt / "lifecycle.json").read_text())
            self.assertEqual({"status": "completed", "phase": "complete", "database": "stopped",
                              "directory": "removed", "ipc": "unsupported", "workersStarted": 0, "workersStopped": 0}, lifecycle)
            self.assertRegex(metadata["source"]["revision"], r"^[a-f0-9]{40}$")
            self.assertEqual("17.12", metadata["postgresMajorMinor"])
            self.assertFalse(any("secret-" in path.read_text() for path in receipt.iterdir()))

    def test_failed_command_retains_specific_assertion_and_excludes_command_data(self):
        class Probe(fixture.DisposablePostgreSqlFixture):
            tools = {"dotnet": "fixture-tool"}
            env = {}
            failure_details = []
            lifecycle_phase = "verification"

        output = ("BDB DIAG assertion 311 rollback-accounts -\n"
                  "ERROR:  23503: private row value secret-record\n"
                  "BDB DIAG assertion 313 secret-input -\n"
                  "Authorization: Bearer secret-token\n")
        with tempfile.TemporaryDirectory() as folder:
            Probe.root = Path(folder)
            result = subprocess.CompletedProcess([], 17, stdout=output)
            with mock.patch.object(fixture.subprocess, "run", return_value=result), \
                    self.assertRaises(fixture.diag.FixtureCommandFailure) as error:
                Probe.command("dotnet", "secret-argument", data="secret-password")
            info = Probe.failure_details[0]
            self.assertEqual(("verification", "23503", 0, 17), (
                info["phase"], info["sqlState"], info["expectedExit"], info["observedExit"]))
            self.assertEqual([{"category": "assertion", "invariant": "rollback-accounts",
                               "source": fixture.diag.B_SOURCE, "line": 311,
                               "expected": True, "observed": False}], info["invariants"])
            self.assertEqual("dotnet: exit 17", (Probe.root / "verification.log").read_text().strip())
            self.assertNotIn("secret-", json.dumps(info) + str(error.exception))
            # Successful query output may contain credentials or identities, even with exit zero.
            with mock.patch.object(fixture.subprocess, "run", return_value=subprocess.CompletedProcess([], 0, stdout=output)):
                self.assertEqual(output, Probe.command("dotnet").stdout)
            self.assertNotIn("secret-", (Probe.root / "verification.log").read_text())

    def test_db_runner_suppresses_exception_messages_source_text_and_subtest_inputs(self):
        with tempfile.TemporaryDirectory() as folder:
            Path(folder, "test_failure.py").write_text("""import unittest
from postgres_fixture import PrerequisiteError
class Case(unittest.TestCase):
    def test_failure(self):
        with self.subTest(token='secret-token'):
            raise PrerequisiteError('cleanup-failure', 'secret-detail')
""")
            run = subprocess.run([sys.executable, "-I", "-B", str(ROOT / "scripts/run-postgres-tests.py"),
                                  "discover", "-s", folder], capture_output=True, text=True)
            self.assertEqual(1, run.returncode)
            self.assertIn("PostgreSQL fixture prerequisite [cleanup-failure]", run.stderr)
            self.assertIn('"category": "fixture-prerequisite"', run.stderr)
            self.assertNotIn("secret-", run.stderr + run.stdout)

    def test_unknown_sqlstate_and_malicious_child_envelopes_are_suppressed(self):
        trace = ("Unhandled exception. Npgsql.PostgresException (0x80004005): 40001: secret-row\n"
                 " at Probe.Run() in /private/secret-host/benchmarks/SchedulingGrowth/Program.cs:line 99\n"
                 "ERROR:  TOKEN: secret-another\n")
        self.assertEqual({"category": "postgres", "sqlState": "40001",
                          "source": "benchmarks/SchedulingGrowth/Program.cs", "line": 99},
                         fixture.diag.child_failure(trace))
        forged = {"category": "assertion", "fixtureLocation": {"source": "/secret-path", "line": 3},
                  "invariants": [{"category": "secret-class", "invariant": "secret-label"}],
                  "sqlState": "TOKEN", "detail": "secret-parameter"}
        self.assertEqual([{"category": "assertion"}],
                         fixture.diag.child_failure("OX_DIAGNOSTIC " + json.dumps(forged))["failures"])
        invalid = '{"category":"secret-class"}'
        self.assertEqual({"category": "child-exit"}, fixture.diag.child_failure("OX_DIAGNOSTIC " + invalid))

    def test_shutdown_owns_only_its_popen_even_if_directory_names_a_different_pid(self):
        class Owned(fixture.DisposablePostgreSqlFixture):
            pass
        if sys.platform == "win32":
            # The native fixture is Unix-only. Exercise its handle contract with
            # process doubles here because Windows Popen cannot deliver SIGINT.
            child, unrelated = mock.Mock(pid=123), mock.Mock(pid=456)
            child.poll.return_value = None
            with tempfile.TemporaryDirectory() as destination:
                Owned.data = Path(destination)
                (Owned.data / "postmaster.pid").write_text(str(unrelated.pid) + "\n")
                Owned.server = child
                Owned.stop_database()
            child.send_signal.assert_called_once_with(signal.SIGINT)
            child.wait.assert_called_once_with(timeout=30)
            unrelated.send_signal.assert_not_called()
            self.assertIsNone(Owned.server)
            return
        with tempfile.TemporaryDirectory() as destination, \
                subprocess.Popen([sys.executable, "-c", "import time;time.sleep(30)"], stderr=subprocess.DEVNULL) as unrelated:
            try:
                with subprocess.Popen([sys.executable, "-c", "import time;time.sleep(30)"], stderr=subprocess.DEVNULL) as child:
                    Owned.server = child
                    Owned.data = Path(destination)
                    (Owned.data / "postmaster.pid").write_text(str(unrelated.pid) + "\n")
                    Owned.stop_database()
                    self.assertIsNotNone(child.poll())
                    self.assertIsNone(unrelated.poll())
                    self.assertIsNone(Owned.server)
            finally:
                unrelated.terminate()

    def test_inconclusive_shutdown_preserves_owned_directory_and_process_handle(self):
        class Uncertain(fixture.DisposablePostgreSqlFixture):
            pass
        with tempfile.TemporaryDirectory() as folder:
            Uncertain.root = Path(folder)
            Uncertain.server = mock.Mock()
            Uncertain.server.poll.return_value = None
            Uncertain.server.send_signal.side_effect = PermissionError("denied")
            with self.assertRaises(pg.PrerequisiteError) as error:
                Uncertain.tearDownClass()
            self.assertEqual("cleanup-failure", error.exception.status)
            self.assertTrue(Uncertain.root.exists())
            self.assertIsNotNone(Uncertain.server)
            Uncertain.server.send_signal.assert_called_once_with(signal.SIGINT)

    def test_unconfirmed_worker_retains_directory_and_records_failed_cleanup(self):
        class Owned(fixture.DisposablePostgreSqlFixture):
            server = None
            source_state = {"revision": "a" * 40, "uncommittedInputs": False}
            owned_workers = [mock.Mock()]
        Owned.owned_workers[0].poll.return_value = None
        with tempfile.TemporaryDirectory() as folder, mock.patch.object(fixture, "ROOT", Path(folder)):
            Owned.root = Path(folder) / "owned"
            Owned.root.mkdir()
            Owned.root_identity = Owned.root.stat()
            with self.assertRaisesRegex(pg.PrerequisiteError, "shutdown is unconfirmed"):
                Owned.tearDownClass()
            self.assertTrue(Owned.root.exists())
            receipt, = Path(folder).rglob("lifecycle.json")
            evidence = json.loads(receipt.read_text())
            self.assertEqual(("failed", "retained", "stopped", 1, 0), (evidence["status"],
                evidence["directory"], evidence["database"], evidence["workersStarted"], evidence["workersStopped"]))

    def test_archive_failure_retains_private_log(self):
        class Unarchived(fixture.DisposablePostgreSqlFixture):
            source_state = {"revision": "a" * 40, "uncommittedInputs": False}
            pg_version = "17.12"
            startup_failures = []
            worker_launches = []
            server = None
            ipc_before = None
        with tempfile.TemporaryDirectory() as folder, mock.patch.object(fixture, "ROOT", Path(folder)), \
                mock.patch.object(pg, "ipc_snapshot", return_value={"supported":False}):
            Unarchived.root = Path(folder) / "fixture"
            Unarchived.root.mkdir()
            Unarchived.root_identity = Unarchived.root.stat()
            Unarchived.record("initdb", "original output")
            with mock.patch.object(fixture.diag, "archive", side_effect=PermissionError("test diagnostic denied")), \
                    self.assertRaisesRegex(pg.PrerequisiteError, "cleanup-failure"):
                Unarchived.tearDownClass()
            self.assertIn("original output", (Unarchived.root / "verification.log").read_text())

    def test_log_projection_rejects_aliases_and_bounds_flooded_worker_output(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            source = root / "worker.log"
            receipt = root / "sanitized.log"
            source.write_bytes(b"Management service startup or shutdown failed [tls].\n" +
                               b"secret" * (fixture.diag.WINDOW // 2) +
                               b"\nManagement service startup or shutdown failed [timeout].\n")
            metadata = fixture.diag.project_log(source, receipt)
            self.assertTrue(metadata["windowTruncated"])
            projected = receipt.read_text()
            self.assertIn("tls", projected)
            self.assertIn("timeout", projected)
            self.assertNotIn("secret", projected)
            self.assertLess(len(projected), 150)
            alias = root / "alias.log"
            if sys.platform != "win32":
                alias.symlink_to(source)
                with self.assertRaises(OSError):
                    fixture.diag.project_log(alias, root / "second.log")
                self.assertFalse((root / "second.log").exists())

    def test_asset_replacement_refused_before_directory_removal(self):
        class Replaced(fixture.DisposablePostgreSqlFixture):
            server = None
        with tempfile.TemporaryDirectory() as folder:
            original = Path(folder) / "original"
            original.mkdir()
            Replaced.root_identity = original.stat()
            Replaced.root = Path(folder) / "other"
            Replaced.root.mkdir()
            with self.assertRaisesRegex(pg.PrerequisiteError, "identity changed"):
                Replaced.tearDownClass()
            self.assertTrue(Replaced.root.is_dir())


class InstalledBenchmarkLifecycle(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        spec = importlib.util.spec_from_file_location("paired", ROOT / "benchmarks/observability_runtime.py")
        cls.benchmark = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.benchmark)

    def test_worker_process_early_exit_is_classified_before_fixture_cleanup(self):
        class EarlyExit(self.benchmark.fixture.InstalledEngineeringWorker):
            pass

        with tempfile.TemporaryDirectory() as destination:
            EarlyExit.root = Path(destination) / "fixture"
            EarlyExit.root.mkdir()
            EarlyExit.root_identity = EarlyExit.root.stat()
            EarlyExit.server = EarlyExit.ipc_before = None
            EarlyExit.port = EarlyExit.web_port = 1
            EarlyExit.tls_cert = EarlyExit.tls_key = EarlyExit.root / "unused"
            EarlyExit.workspace = EarlyExit.source = EarlyExit.owner = "synthetic"
            EarlyExit.password = "secret-worker-password"
            EarlyExit.tools = {"dotnet": sys.executable}
            EarlyExit.source_state = fixture.diag.source_state()
            EarlyExit.pg_version = "17.12"
            EarlyExit.worker_launches, EarlyExit.startup_failures, EarlyExit.owned_workers = [], [], []
            exe = EarlyExit.root / "worker" / "Orchestrix.Worker.dll"
            exe.parent.mkdir()
            exe.write_text("print('Management service startup or shutdown failed [configuration].')\n"
                           "print('secret-worker-payload')\nraise SystemExit(17)\n")
            case = EarlyExit("test_installed_modes_recovery_and_authority")
            with mock.patch.object(case, "api", return_value=(503, None)), \
                    self.assertRaisesRegex(AssertionError, "exited before readiness: 17"):
                case.start_worker()
            case.doCleanups()
            with mock.patch.object(self.benchmark.fixture.helpers, "ROOT", Path(destination)), \
                    mock.patch.object(self.benchmark.fixture.helpers.pg, "ipc_snapshot", return_value={"supported": False}):
                EarlyExit.tearDownClass()
            receipt, = Path(destination).rglob("summary.json")
            data = json.loads(receipt.read_text())
            self.assertEqual(["worker-exited-before-readiness"], data["startupFailures"])
            self.assertEqual([{"outcome": "early-exit", "exitCode": 17, "optionalTelemetry": False}],
                             data["workerLaunches"])
            self.assertIn("configuration", (receipt.parent / "worker.log").read_text())
            self.assertFalse(data["logs"]["postgres.log"]["present"])
            lifecycle = json.loads((receipt.parent / "lifecycle.json").read_text())
            self.assertEqual((1, 1), (lifecycle["workersStarted"], lifecycle["workersStopped"]))
            self.assertFalse(any("secret-worker-" in p.read_text() for p in receipt.parent.iterdir()))

    def test_partial_manual_setup_runs_class_cleanup(self):
        cleaned = []
        class Partial(unittest.TestCase):
            def test_installed_modes_recovery_and_authority(self):
                pass

            @classmethod
            def setUpClass(cls):
                cls.addClassCleanup(cleaned.append, "class")
                raise pg.PrerequisiteError("initialization-failure", "benchmark fixture failed")

        with mock.patch.object(self.benchmark.fixture, "InstalledEngineeringWorker", Partial), \
                self.assertRaisesRegex(pg.PrerequisiteError, "benchmark fixture failed"):
            self.benchmark.measure_arm(False, 20, 10)
        self.assertEqual(cleaned, ["class"])

    def test_uncertain_worker_cleanup_aborts_both_orders_and_cleans_class(self):
        cleaned = []
        with tempfile.TemporaryDirectory() as scratch:
            class PartialWorker(unittest.TestCase):
                root = Path(scratch)

                def test_installed_modes_recovery_and_authority(self):
                    pass

                @classmethod
                def setUpClass(cls):
                    cls.addClassCleanup(cleaned.append, "class")

                def start_worker(self, **_):
                    def failed_cleanup():
                        raise pg.PrerequisiteError("cleanup-failure", "worker stop uncertain")
                    self.addCleanup(failed_cleanup)
                    raise RuntimeError("readiness failed")

            # Exercise the real manual cleanup stack. The second order must not launch.
            def pair(*_):
                return self.benchmark.measure_arm(False, 20, 10)
            with mock.patch.object(self.benchmark.fixture, "InstalledEngineeringWorker", PartialWorker), \
                    mock.patch.object(self.benchmark, "measure_pair", side_effect=pair) as pairs, \
                    mock.patch.object(self.benchmark.shutil, "which", return_value="fixture-tool"), \
                    mock.patch.object(sys, "argv", ["benchmark", "--both-orders"]), \
                    self.assertRaisesRegex(pg.PrerequisiteError, "worker stop uncertain") as error:
                self.benchmark.main()
            self.assertIsInstance(error.exception.__context__, RuntimeError)
            pairs.assert_called_once_with(False, 20, 10)
            self.assertEqual(cleaned, ["class"])

    def test_budget_failure_collects_reverse_pair_and_preserves_failing_exit(self):
        with redirect_stdout(io.StringIO()) as output, mock.patch.object(sys, "argv", ["benchmark", "--both-orders"]), \
                mock.patch.object(self.benchmark.shutil, "which", return_value="fixture-tool"), \
                mock.patch.object(self.benchmark, "measure_pair", side_effect=[False, True]) as measure:
            self.assertEqual(1, self.benchmark.main())
        self.assertEqual(output.getvalue().strip(), "Paired observability targets failed.")
        self.assertEqual(measure.call_args_list, [mock.call(False, 20, 10), mock.call(True, 20, 10)])


if __name__ == "__main__":
    unittest.main()
