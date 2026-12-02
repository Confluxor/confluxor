#!/usr/bin/env python3
"""Synthetic regression tests. All database and Keychain boundaries are faked."""
from contextlib import nullcontext, redirect_stdout, redirect_stderr
import importlib.util
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("pg_setup", HERE / "setup.py")
setup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(setup)
report_spec = importlib.util.spec_from_file_location("milestone_report", HERE.parent / "milestone_report.py")
milestone_report = importlib.util.module_from_spec(report_spec)
report_spec.loader.exec_module(milestone_report)
LEGACY = b"""# Six stock loopback/Unix socket trust rules
local all all trust
host all all 127.0.0.1/32 trust
host all all ::1/128 trust
local replication all trust
host replication all 127.0.0.1/32 trust
host replication all ::1/128 trust
"""
ADMIN = "fixture_admin"
MARKER = b"SYNTHETIC_PRIVATE_OUTPUT"
PASSWORDS = {role: bytes([ord("a") + index]) * 64 for index, role in enumerate(setup.ACCOUNTS)}
PG_DIAGNOSTIC = b'connection to server at "127.0.0.1", port 5432 failed: '
HBA_REJECTION = (PG_DIAGNOSTIC +
    b'FATAL:  pg_hba.conf rejects connection for host "127.0.0.1", user "fixture", database "db", no encryption\n')
WRONG_PASSWORD = PG_DIAGNOSTIC + b'FATAL:  password authentication failed for user "fixture"\n'
MISSING_PASSWORD = PG_DIAGNOSTIC + b"fe_sendauth: no password supplied\n"


def result(code=0, stdout=b"", stderr=b""):
    return subprocess.CompletedProcess([], code, stdout, stderr)


def installed_rules(admin=ADMIN):
    return ("\n".join(setup.rules(admin)) + "\n").encode()


class OfflineFixture(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name).resolve()
        self.data = self.root / "cluster"
        self.data.mkdir(mode=0o700)
        self.hba = self.data / "pg_hba.conf"
        self.hba.write_bytes(LEGACY)
        self.hba.chmod(0o600)
        self.cluster = Mock(admin=ADMIN, data=self.data, hba=self.hba,
                            tools={"pg_ctl": self.root / "fake_pg_ctl"})
        self.recovery = self.root / "postgresql-recovery"
        output = redirect_stdout(io.StringIO())
        self.output = output.__enter__()
        self.addCleanup(output.__exit__, None, None, None)

    def executable(self, name, body):
        path = self.root / name
        path.write_text(f"#!{sys.executable}\n" + body)
        path.chmod(0o700)
        return path

    def fake_pg_tools(self, wrong_ctl=False):
        controller = "16.1" if wrong_ctl else "17.12"
        for name, version in (("psql", "psql (PostgreSQL) 17.12"),
                              ("pg_ctl", f"pg_ctl (PostgreSQL) {controller}"),
                              ("pg_config", "PostgreSQL 17.12")):
            self.executable(name, "import sys\nassert sys.argv[1:] == ['--version']\n" + f"print({version!r})\n")

    def configured(self):
        self.hba.write_bytes(installed_rules())
        self.cluster.active_hardening.return_value = True

    def prepared(self):
        setup.prepare_recovery(self.cluster, self.root)
        self.cluster.reset_mock()

    def credential_context(self, db_state="absent", existing=None):
        self.configured()
        self.cluster.sql.side_effect = lambda query, *args: {
            setup.ROLE_STATE: "configured", setup.PASSWORD_STATE: db_state, setup.NO_SERVER_HOOKS: "t"
        }.get(query, "")
        accounts = existing if existing is not None else {}
        def keychain(helper, operation, role, payload=None):
            if operation == "get":
                return result(0, accounts[role]) if role in accounts else result(3)
            accounts[role] = payload
            return result()
        return (
            patch.object(setup, "database_states", return_value={row[0]: "configured" for row in setup.DATABASES}),
            patch.object(setup, "keychain_helper", return_value=self.root / "fake_keychain"),
            patch.object(setup, "keychain_call", side_effect=keychain),
        )


class OfflineTests(OfflineFixture):
    def test_shell_entrypoints_parse(self):
        bash = Path("/bin/bash")
        for script in HERE.glob("*.sh"):
            with self.subTest(script=script.name):
                self.assertEqual(setup.run([bash, "-n", script]).returncode, 0)

    def test_postgresql_17_tool_discovery(self):
        self.fake_pg_tools()
        with patch.dict(os.environ, PATH=str(self.root)):
            tools = setup.discover("psql", "pg_ctl", "pg_config")
        self.assertEqual(tools, {name: self.root / name for name in ("psql", "pg_ctl", "pg_config")})

    def test_homebrew_prefix_fallback(self):
        self.fake_pg_tools()
        prefix = self.root / "formula"
        binary = prefix / "bin"
        binary.mkdir(parents=True)
        for name in ("psql", "pg_ctl", "pg_config"):
            (self.root / name).rename(binary / name)
        self.executable("brew", f"print({str(prefix)!r})\n")
        with patch.dict(os.environ, PATH=str(self.root)):
            self.assertEqual(setup.discover("psql", "pg_ctl", "pg_config")["psql"], binary / "psql")

    def test_missing_tool_rejected(self):
        with patch.dict(os.environ, PATH=str(self.root)), self.assertRaisesRegex(setup.Stop, "tool directory"):
            setup.discover("psql", "pg_ctl", "pg_config")

    def test_wrong_major_rejected(self):
        self.fake_pg_tools(wrong_ctl=True)
        with patch.dict(os.environ, PATH=str(self.root)), self.assertRaises(setup.Stop):
            setup.discover("psql", "pg_ctl", "pg_config")

    def test_admin_discovery_and_client_sanitisation(self):
        metadata = {
            "version": 170012, "admin": True, "port": "5432", "socket": "/tmp",
            "listen": "localhost", "tls": "off", "encryption": "scram-sha-256",
            "messages": "en_US.UTF-8", "hba": str(self.hba), "data": str(self.data),
        }
        observed = self.root / "observed-passfile"
        fallback = self.root / ".pgpass"
        fallback.write_bytes(b"synthetic fallback")
        self.executable("psql", f"""import os, stat, sys
from pathlib import Path
if sys.argv[1:] == ["--version"]:
    print("psql (PostgreSQL) 17.12")
else:
    assert sys.argv[1:] == ['-X', '-w', '-qAt', '-v', 'ON_ERROR_STOP=1',
                             '-h', '/tmp', '-p', '5432', '-U', {ADMIN!r}, '-d', 'postgres']
    assert "PGPASSWORD" not in os.environ and "PGSERVICE" not in os.environ
    password_file = Path(os.environ["PGPASSFILE"])
    assert password_file != Path({str(fallback)!r})
    assert "HOME" not in os.environ
    assert stat.S_ISREG(password_file.lstat().st_mode)
    assert stat.S_IMODE(password_file.stat().st_mode) == 0o600
    assert stat.S_IMODE(password_file.parent.stat().st_mode) == 0o700
    assert password_file.read_bytes() == b""
    Path({str(observed)!r}).write_text(str(password_file))
    assert "current_setting('server_version_num')" in sys.stdin.read()
    print({json.dumps(metadata)!r})
""")
        for name in ("pg_ctl", "pg_config"):
            self.executable(name, f"print({('PostgreSQL 17.12' if name == 'pg_config' else 'pg_ctl (PostgreSQL) 17.12')!r})")
        def inspect(cluster):
            self.assertEqual(cluster.admin, ADMIN)
            self.assertEqual(cluster.data, self.data)
            self.assertTrue(Path(observed.read_text()).is_file())

        with patch.dict(os.environ, PATH=str(self.root), USER="misleading", PGPASSWORD="fake",
                        PGSERVICE="fake", HOME=str(self.root), PGPASSFILE=str(fallback)), \
             patch("pwd.getpwuid", return_value=Mock(pw_name=ADMIN)), \
             patch.object(setup, "inspect", side_effect=inspect):
            self.assertEqual(setup.main(["inspect"]), 0)
        password_file = Path(observed.read_text())
        self.assertFalse(password_file.exists())
        self.assertFalse(password_file.parent.exists())
        self.assertEqual(fallback.read_bytes(), b"synthetic fallback")

    def test_admin_stderr_rejected_and_password_file_cleaned_up(self):
        paths = []

        def run(_args, _payload, env, **_kwargs):
            password_file = Path(env["PGPASSFILE"])
            paths.append(password_file)
            self.assertTrue(password_file.is_file())
            return result(stderr=b"WARNING: synthetic server warning")

        with patch.object(setup, "discover", return_value={"psql": "fake-psql"}), \
             patch("pwd.getpwuid", return_value=Mock(pw_name=ADMIN)), \
             patch.object(setup, "run", side_effect=run), \
             self.assertRaisesRegex(setup.Stop, "An administrative PostgreSQL command failed"):
            setup.main(["inspect"])
        self.assertEqual(len(paths), 1)
        self.assertFalse(paths[0].parent.exists())

    def test_unexpected_server_settings_stop(self):
        metadata = {
            "version": 170012, "admin": True, "port": "5432", "socket": "/tmp",
            "listen": "*", "tls": "off", "encryption": "scram-sha-256",
            "messages": "en_US.UTF-8", "hba": str(self.hba), "data": str(self.data),
        }
        with setup.postgres_environment() as env, patch.object(setup, "discover"), \
             patch.object(setup.Cluster, "json", return_value=metadata):
            with self.assertRaisesRegex(setup.Stop, "loopback-only"):
                setup.Cluster(env)

    def test_auth_authorisation_precedes_host_access(self):
        with patch.object(setup, "Cluster") as cluster, redirect_stderr(io.StringIO()):
            for args in (["harden-authentication"], ["harden-authentication", "--apply", "incorrect"]):
                with self.assertRaises(SystemExit) as failure:
                    setup.main(args)
                self.assertEqual(failure.exception.code, 2)
        cluster.assert_not_called()

    def test_rules_isolate_environments_and_default_deny(self):
        rules = setup.rules(ADMIN)
        self.assertEqual(rules[0], f'local all "{ADMIN}" peer')
        self.assertEqual(len(rules), 13)
        self.assertEqual(rules[-6:], [
            "local replication all reject", "host replication all 0.0.0.0/0 reject",
            "host replication all ::/0 reject", "local all all reject",
            "host all all 0.0.0.0/0 reject", "host all all ::/0 reject"])
        for index, (db, owner, migrator, runtime) in enumerate(setup.DATABASES):
            group = rules[1 + 3 * index:4 + 3 * index]
            self.assertEqual(group, [
                f"local {db} {migrator},{runtime} scram-sha-256",
                f"host {db} {migrator},{runtime} 127.0.0.1/32 scram-sha-256",
                f"host {db} {migrator},{runtime} ::1/128 scram-sha-256"])
            self.assertFalse(any(owner in line or ADMIN in line for line in group))

    def test_unknown_rules_remain_untouched(self):
        for content in (LEGACY + b"include even_empty.conf\n",
                        installed_rules().replace(b"scram-sha-256", b"trust"),
                        b"# continuation \\" + b"\n" + LEGACY):
            with self.subTest(content=content):
                self.hba.write_bytes(content)
                with self.assertRaisesRegex(setup.Stop, "Unknown"):
                    setup.harden(self.cluster, self.root)
                self.assertEqual(self.hba.read_bytes(), content)
        self.cluster.sql.assert_not_called()

    def test_reordered_default_deny_stops(self):
        lines = setup.rules(ADMIN)
        lines.insert(1, lines.pop())
        self.assertEqual(setup.hba_state("\n".join(lines).encode(), ADMIN), "unknown")

    def test_already_hardened_is_no_op(self):
        self.configured()
        before = self.hba.stat()
        setup.harden(self.cluster, self.root)
        self.assertEqual(self.hba.stat().st_ino, before.st_ino)
        self.assertEqual(self.hba.read_bytes(), installed_rules())
        self.cluster.sql.assert_not_called()

    def test_already_hardened_requires_active_rules(self):
        self.configured()
        self.cluster.active_hardening.return_value = False
        with self.assertRaisesRegex(setup.Stop, "not confirmed active"):
            setup.harden(self.cluster, self.root)
        self.cluster.sql.assert_not_called()

    def test_backup_modes_hash_and_idempotence(self):
        self.prepared()
        self.assertEqual(self.recovery.stat().st_mode & 0o777, 0o700)
        self.assertEqual((self.recovery / "rollback.py").stat().st_mode & 0o777, 0o700)
        backup = self.recovery / "pg_hba.conf.original"
        inode = backup.stat().st_ino
        self.assertEqual(backup.stat().st_mode & 0o777, 0o600)
        setup.prepare_recovery(self.cluster, self.root)
        self.assertEqual(backup.stat().st_ino, inode)
        self.assertEqual(backup.read_bytes(), LEGACY)
        backup.write_bytes(LEGACY + b"# tampered")
        with self.assertRaisesRegex(setup.Stop, "integrity"):
            setup.recovery_metadata(self.recovery)

    def test_hardening_requires_recovery_backup(self):
        with self.assertRaisesRegex(setup.Stop, "recovery backup first"):
            setup.harden(self.cluster, self.root)
        self.assertEqual(self.hba.read_bytes(), LEGACY)
        self.cluster.sql.assert_not_called()

    def test_hardening_validates_before_reload_and_checks_admin(self):
        self.prepared()
        events = []
        def parsed(count):
            events.append(f"parse {count}")
            if count == 13:
                self.assertEqual(setup.hba_state(self.hba.read_bytes(), ADMIN), "hardened")
        def sql(query):
            if "reload" in query:
                events.append("reload")
                return "t"
            events.append("timestamp")
            return str(len(events))
        self.cluster.parsed_hba.side_effect = parsed
        self.cluster.sql.side_effect = sql
        self.cluster.probe.return_value = "ok"
        self.cluster.active_hardening.side_effect = lambda: events.append("access") or True
        setup.harden(self.cluster, self.root)
        self.assertEqual(events, ["parse 6", "timestamp", "parse 13", "reload", "timestamp", "access"])

    def test_parse_failure_restores_backup_without_sql_reload(self):
        self.prepared()
        self.cluster.probe.return_value = "ok"
        self.cluster.parsed_hba.side_effect = [None, setup.Stop("fixture invalid rule")]
        with patch.object(setup, "reload_using_ctl") as reload_ctl:
            with self.assertRaisesRegex(setup.Stop, "original trust configuration"):
                setup.harden(self.cluster, self.root)
        self.assertEqual(self.hba.read_bytes(), LEGACY)
        reload_ctl.assert_not_called()
        self.assertEqual(len(self.cluster.sql.call_args_list), 1)

    def test_failed_admin_after_reload_triggers_recovery(self):
        self.prepared()
        self.cluster.probe.return_value = "ok"
        self.cluster.active_hardening.return_value = False
        self.cluster.sql.side_effect = ["old", "t", "new", "new", "new", "new"]
        with patch.object(setup, "reload_using_ctl") as reload_ctl, patch.object(setup.time, "sleep"):
            with self.assertRaisesRegex(setup.Stop, "original trust configuration"):
                setup.harden(self.cluster, self.root)
        self.assertEqual(self.hba.read_bytes(), LEGACY)
        reload_ctl.assert_called_once()
        self.assertEqual(self.cluster.active_hardening.call_count, 4)

    def test_recovery_check_and_confirmed_restore_use_fake_ctl(self):
        home = self.root / "home"
        home.mkdir()
        root = home / ".engineering-orchestrator"
        root.mkdir(mode=0o700)
        setup.prepare_recovery(self.cluster, root)
        self.configured()
        self.executable("pg_ctl", f"""import sys
from pathlib import Path
if sys.argv[1:] == ['--version']:
    print("pg_ctl (PostgreSQL) 17.12")
else:
    assert sys.argv[1:] == ["reload", "-D", {str(self.data)!r}]
    assert Path({str(self.hba)!r}).read_bytes() == {LEGACY!r}
""")
        rollback = root / "postgresql-recovery" / "rollback.py"
        env = {"PATH": str(self.root), "HOME": str(home),
               "PGPASSFILE": str(home / ".pgpass"), "TMPDIR": str(self.root / "missing")}
        for args, code in ((["--check"], 0), (["--restore", "wrong"], 1),
                           (["--restore", "CONFIRM_RESTORE"], 0)):
            run = setup.run([sys.executable, "-I", rollback, *args], env=env)
            self.assertEqual(run.returncode, code, run.stderr)
            if args[-1] != "CONFIRM_RESTORE":
                self.assertEqual(self.hba.read_bytes(), installed_rules())
        self.assertEqual(self.hba.read_bytes(), LEGACY)

    def test_database_change_refuses_unexpected_or_unapproved_existing_state(self):
        self.configured()
        self.cluster.sql.return_value = "configured"
        for state, approval in (("unexpected", True), ("pristine", False)):
            with patch.object(setup, "database_states",
                              return_value={setup.DATABASES[0][0]: state, setup.DATABASES[1][0]: "absent"}):
                with self.assertRaises(setup.Stop):
                    setup.configure_databases(self.cluster, approval)
        self.assertEqual(len(self.cluster.sql.call_args_list), 2)

    def test_database_bootstrap_uses_scoped_transaction(self):
        self.configured()
        self.cluster.sql.return_value = "configured"
        with patch.object(setup, "database_states", return_value={
            setup.DATABASES[0][0]: "absent", setup.DATABASES[1][0]: "configured"
        }):
            setup.configure_databases(self.cluster, False)
        self.cluster.sql.assert_any_call("CREATE DATABASE engineering_orchestrator WITH TEMPLATE template0 CONNECTION LIMIT 0;")
        command, db = self.cluster.sql.call_args.args
        self.assertEqual(db, setup.DATABASES[0][0])
        self.assertTrue(command.startswith("BEGIN;"))
        self.assertTrue(command.endswith("COMMIT;"))
        self.assertIn("GRANT CONNECT ON DATABASE engineering_orchestrator TO orchestrator_migrator, orchestrator_app;", command)
        self.assertIn("REVOKE ALL ON SCHEMA public FROM PUBLIC;", command)

    def test_roles_no_op_and_drift_rejection(self):
        self.configured()
        self.cluster.sql.side_effect = ["configured", "unexpected"]
        setup.configure_roles(self.cluster)
        with self.assertRaisesRegex(setup.Stop, "Unexpected role"):
            setup.configure_roles(self.cluster)
        self.assertTrue(all(call.args == (setup.ROLE_STATE,) for call in self.cluster.sql.call_args_list))

    def test_inspection_reports_password_presence_without_keychain(self):
        self.configured()
        self.cluster.sql.side_effect = ["configured", "absent"]
        with patch.object(setup, "database_states", return_value={row[0]: "configured" for row in setup.DATABASES}), \
             patch.object(setup, "keychain_helper") as access_keychain:
            setup.inspect(self.cluster)
        self.assertIn("PostgreSQL verifier state: absent.", self.output.getvalue())
        access_keychain.assert_not_called()
        self.assertEqual([call.args for call in self.cluster.sql.call_args_list],
                         [(setup.ROLE_STATE,), (setup.PASSWORD_STATE,)])

    def test_role_setup_uses_one_transaction_with_two_explicit_memberships(self):
        self.configured()
        self.cluster.sql.side_effect = ["absent", ""]
        setup.configure_roles(self.cluster)
        sql = self.cluster.sql.call_args.args[0]
        self.assertEqual(sql.count("CREATE ROLE "), 6)
        self.assertEqual(sql.count("WITH ADMIN FALSE, INHERIT FALSE, SET TRUE"), 2)
        self.assertTrue(sql.startswith("BEGIN;"))
        self.assertTrue(sql.endswith("COMMIT;"))

    def test_scram_independent_reference_vector(self):
        verifier = setup.scram_verifier(b"a" * 64, bytes(range(16)))
        self.assertEqual(verifier,
            "SCRAM-SHA-256$4096:AAECAwQFBgcICQoLDA0ODw==$"
            "HdrLQKlGCF6BYVPVDo1W42SrzG2w7U3LkMEWU/Rhlxs=:hKfY4QZft7Vi1wQiz9MvToq8CBi2+Wb1+1VTNTnG3w8=")

    def test_credentials_verified_existing_without_writes(self):
        databases, helper, keychain = self.credential_context("scram", PASSWORDS.copy())
        self.cluster.probe.return_value = "ok"
        with databases, helper, keychain as fake:
            setup.provision_credentials(self.cluster, self.root)
        self.assertEqual([call.args[1] for call in fake.call_args_list], ["get"] * 4)
        self.assertEqual(self.cluster.probe.call_count, 4)
        self.assertEqual(len(self.cluster.sql.call_args_list), 2)

    def test_partial_credentials_never_overwritten(self):
        databases, helper, keychain = self.credential_context(existing={"orchestrator_app": b"a" * 64})
        with databases, helper, keychain as fake, self.assertRaisesRegex(setup.Stop, "partial or unexpected"):
            setup.provision_credentials(self.cluster, self.root)
        self.assertEqual([call.args[1] for call in fake.call_args_list], ["get"] * 4)
        self.assertEqual(len(self.cluster.sql.call_args_list), 2)

    def test_create_only_keychain_failure_preserves_previous_writes(self):
        databases, helper, keychain = self.credential_context()
        responses = [result(3)] * 4 + [result(), result(4, stderr=MARKER)]
        with databases, helper, keychain as fake:
            fake.side_effect = responses
            with self.assertRaisesRegex(setup.Stop, "Keychain writes or the PostgreSQL commit may have succeeded"):
                setup.provision_credentials(self.cluster, self.root)
        self.assertEqual([call.args[1] for call in fake.call_args_list], ["get"] * 4 + ["add"] * 2)
        self.assertFalse(any("ALTER ROLE" in call.args[0] for call in self.cluster.sql.call_args_list))

    def test_secret_transport_uses_pipes_with_no_args_or_files(self):
        role = "orchestrator_app"
        password = PASSWORDS[role]
        helper = self.executable("fake_keychain", f"""import os, sys
assert sys.argv[1:] == ['add', 'app']
assert {password!r} not in repr(os.environ).encode()
assert sys.stdin.buffer.read() == {password!r}
""")
        self.assertEqual(setup.keychain_call(helper, "add", role, password).returncode, 0)
        databases, installed, keychain = self.credential_context()
        self.cluster.probe.return_value = "ok"
        with databases, installed, keychain as fake, patch.object(
            setup.secrets, "token_hex", side_effect=[p.decode() for p in PASSWORDS.values()]
        ):
            files_before = {p: p.read_bytes() for p in self.root.rglob("*") if p.is_file()}
            setup.provision_credentials(self.cluster, self.root)
        sql = self.cluster.sql.call_args.args[0]
        self.assertEqual(sql.count("ALTER ROLE"), 4)
        self.assertEqual(len(set(re.findall(r"SCRAM-SHA-256\$4096:([^$]+)\$", sql))), 4)
        verifier_pattern = re.search("rolpassword ~\\s+'([^']+)'", setup.PASSWORD_STATE)[1]
        verifiers = re.findall(r"ALTER ROLE \w+ PASSWORD '([^']+)';", sql)
        self.assertTrue(all(re.fullmatch(verifier_pattern, verifier) for verifier in verifiers))
        self.assertLess(sql.rindex("ALTER ROLE"), sql.rindex("count(DISTINCT split_part"))
        self.assertLess(sql.index("SET LOCAL track_activities = off"), sql.index("ALTER ROLE"))
        self.assertTrue(sql.startswith("BEGIN;"))
        self.assertTrue(sql.endswith("COMMIT;"))
        self.assertFalse(any(p.decode() in sql or p.decode() in self.output.getvalue() for p in PASSWORDS.values()))
        self.assertEqual(files_before, {p: p.read_bytes() for p in self.root.rglob("*") if p.is_file()})
        self.assertEqual([call.args[3] for call in fake.call_args_list[-4:]], list(PASSWORDS.values()))

    def test_postgres_failure_after_keychain_writes_is_reported_conservatively(self):
        databases, helper, keychain = self.credential_context()
        self.cluster.sql.side_effect = ["configured", "absent", "t", setup.Stop("fixture SQL failed")]
        with databases, helper, keychain as fake:
            with self.assertRaisesRegex(setup.Stop, "Preserve both stores"):
                setup.provision_credentials(self.cluster, self.root)
        self.assertEqual([call.args[1] for call in fake.call_args_list], ["get"] * 4 + ["add"] * 4)
        self.cluster.probe.assert_not_called()

    def test_admin_errors_discard_raw_process_output(self):
        cluster = setup.Cluster.__new__(setup.Cluster)
        cluster.admin, cluster.tools = ADMIN, {"psql": self.root / "psql"}
        with setup.postgres_environment() as env, \
             patch.object(setup, "run", return_value=result(1, MARKER, MARKER)) as fake:
            cluster.pg_env = env
            with self.assertRaises(setup.Stop) as failure:
                cluster.sql("SELECT 1;")
        self.assertNotIn(MARKER.decode(), str(failure.exception))
        self.assertIn(b"SELECT 1;", fake.call_args.args[1])
        self.assertNotIn("SELECT 1;", fake.call_args.args[0])

    def test_subprocess_timeout_is_bounded_and_sanitised(self):
        fake = self.executable("slow", f"import sys, time\nprint({MARKER!r}, file=sys.stderr, flush=True)\ntime.sleep(10)\n")
        with self.assertRaises(setup.Stop) as failure:
            setup.run([fake], timeout=0.1)
        self.assertIn("deadline", str(failure.exception))
        self.assertNotIn(MARKER.decode(), str(failure.exception))

    def test_authentication_error_classification(self):
        for error, classification in ((WRONG_PASSWORD, "password"), (MISSING_PASSWORD, "missing"),
                                      (HBA_REJECTION, "hba")):
            with self.subTest(classification=classification):
                self.assertEqual(setup.classify_connection_error(error), classification)

    def test_transport_and_ambiguous_failures_cannot_pass_as_rejections(self):
        for error in (
            PG_DIAGNOSTIC + b"timeout expired\n",
            PG_DIAGNOSTIC + b"Connection refused\n",
            PG_DIAGNOSTIC + b"FATAL:  permission denied for database \"db\"\n",
            PG_DIAGNOSTIC + b"FATAL:  database \"db\" does not exist\n",
            WRONG_PASSWORD + PG_DIAGNOSTIC + b"timeout expired\n",
            b"other text\n" + HBA_REJECTION,
        ):
            with self.subTest(error=error):
                self.assertEqual(setup.classify_connection_error(error), "other")

    def test_46_check_scope_and_rollback_probes(self):
        from collections import Counter
        def probe(host, db, role, password=None, operation="connect", auth="any"):
            if role == ADMIN:
                return "ok" if host == "/tmp" else "hba"
            expected_db = next(row[0] for row in setup.DATABASES if role in row[2:])
            if db != expected_db:
                return "hba"
            if password is None:
                return "missing"
            if password != PASSWORDS[role]:
                return "password"
            self.assertEqual(auth, "scram-sha-256")
            if operation == "connect":
                return "ok"
            self.assertTrue(operation.startswith("BEGIN;"))
            self.assertTrue(operation.endswith("ROLLBACK;"))
            self.assertNotIn("COMMIT", operation)
            if role in (row[3] for row in setup.DATABASES):
                return "denied"
            owner = next(row[1] for row in setup.DATABASES if role == row[2])
            return "ok" if f"SET LOCAL ROLE {owner};" in operation else "denied"

        self.cluster.probe.side_effect = probe
        self.cluster.sql.return_value = "t"
        checks = setup.verification_plan(self.cluster, PASSWORDS)
        self.assertEqual(Counter(category for category, _, _ in checks), {
            "Keychain retrieval": 4, "Credential independence": 1, "SCRAM login": 12,
            "Incorrect password": 4, "Missing password": 4, "Cross-environment rejection": 4,
            "Runtime restrictions": 6, "Migration privileges": 6, "Administrative access": 3,
            "Database cleanliness": 2,
        })
        for category, label, check in checks:
            with self.subTest(category=category, label=label):
                self.assertTrue(check())

    def test_probe_worker_stdin_and_sanitised_environment(self):
        cluster = setup.Cluster.__new__(setup.Cluster)
        cluster._library = self.root / "fake-libpq.dylib"
        password = PASSWORDS["orchestrator_app"]
        worker = self.executable("worker.py", f"""import os, runpy, sys
from pathlib import Path

namespace = runpy.run_path({str(setup.SOURCE)!r})
main = namespace["main"]

def probe(*args):
    assert Path(os.environ["PGPASSFILE"]).is_file()
    assert sys.stdin.buffer.read() == {password!r}
    return "ok"

main.__globals__["libpq_probe"] = probe
sys.exit(main(sys.argv[1:]))
""")
        with setup.postgres_environment() as env, patch.object(setup, "SOURCE", worker), \
             patch.object(setup, "run", wraps=setup.run) as child:
            cluster.pg_env = env
            outcome = cluster.probe("::1", "engineering_orchestrator", "orchestrator_app", password)
            password_file = Path(env["PGPASSFILE"])
            self.assertTrue(password_file.is_file())
        self.assertEqual(outcome, "ok")
        args, payload, child_env = child.call_args.args
        self.assertEqual(payload, password)
        self.assertNotIn(password.decode(), " ".join(map(str, args)))
        self.assertNotIn("PGPASSWORD", child_env)
        self.assertEqual(child_env["PGPASSFILE"], str(password_file))
        self.assertFalse(password_file.parent.exists())

    def test_probe_worker_rejects_missing_password_file_without_fallback(self):
        with patch.dict(os.environ, {"HOME": str(self.root)}, clear=True), \
             patch.object(setup, "libpq_probe") as probe, \
             self.assertRaisesRegex(setup.Stop, "requires a protected password file"):
            setup.main(["_probe", "fake-libpq", "/tmp", "postgres", ADMIN, "connect", "any"])
        probe.assert_not_called()

    def test_probe_worker_uses_sqlstate_for_transaction_denial(self):
        lib = Mock()
        lib.PQconnectdbParams.return_value = 1
        lib.PQstatus.return_value = 0
        lib.PQexec.return_value = 2
        lib.PQresultStatus.return_value = 7
        lib.PQresultErrorField.return_value = b"42501"
        password = PASSWORDS["orchestrator_app"]
        statement = "BEGIN; CREATE SCHEMA orchestrator_probe_fixture; ROLLBACK;"
        with patch.object(setup.c, "CDLL", return_value=lib), patch.object(
            setup.sys, "stdin", Mock(buffer=io.BytesIO(password))
        ):
            outcome = setup.libpq_probe("fake-libpq", "/tmp", "engineering_orchestrator",
                                        "orchestrator_app", statement, "scram-sha-256")
        self.assertEqual(outcome, "denied")
        keys, values, expand_dbname = lib.PQconnectdbParams.call_args.args
        options = dict(zip(keys, values))
        self.assertEqual(options[b"password"], password)
        self.assertEqual(options[b"require_auth"], b"scram-sha-256")
        self.assertEqual(expand_dbname, 0)
        lib.PQexec.assert_called_once_with(1, statement.encode())
        lib.PQresultErrorField.assert_called_once_with(2, ord("C"))
        lib.PQclear.assert_called_once_with(2)
        lib.PQfinish.assert_called_once_with(1)

    def test_active_hba_checks_both_databases_and_all_scram_transports(self):
        cluster = setup.Cluster.__new__(setup.Cluster)
        cluster.admin = ADMIN
        with patch.object(cluster, "probe", side_effect=["ok", "hba", "hba"] + ["missing"] * 12) as probe:
            self.assertTrue(cluster.active_hardening())
        self.assertEqual(probe.call_count, 15)
        self.assertEqual({call.args[0] for call in probe.call_args_list[3:]}, set(setup.HOSTS))
        self.assertTrue(all(call.kwargs == {"auth": "scram-sha-256"} for call in probe.call_args_list[3:]))

    def test_failed_connection_never_counts_as_a_pass_in_verification_report(self):
        self.configured()
        self.cluster.sql.return_value = "configured"
        def timeout():
            raise setup.Stop("internal deadline detail")
        checks = [("SCRAM login", "fixture pass", lambda: True),
                  ("Cross-environment rejection", "fixture timeout", timeout)]
        with patch.object(setup, "database_states", return_value={row[0]: "configured" for row in setup.DATABASES}), \
             patch.object(setup, "keychain_helper"), patch.object(setup, "keychain_call", return_value=result(3)), \
             patch.object(setup, "verification_plan", return_value=checks):
            self.assertEqual(setup.verify_security(self.cluster, self.root), 1)
        self.assertIn("Security verification: 1 passed, 1 failed, 0 skipped.", self.output.getvalue())
        self.assertNotIn("internal deadline detail", self.output.getvalue())


class OperationalVerificationTests(OfflineFixture):
    def setUp(self):
        super().setUp()
        self.configured()
        self.catalog = {row[0]: "a" * 64 for row in setup.DATABASES}
        self.probes = {row[0]: set() for row in setup.DATABASES}
        self.events = []
        self.names = list(self.catalog)
        self.cluster.json.return_value = self.names
        self.populated = True
        self.role_state = "configured"
        self.owners = {db: owner for db, owner, *_ in setup.DATABASES}
        self.db_acl_counts = dict.fromkeys(self.names, 5)
        self.public_acl_counts = dict.fromkeys(self.names, 2)
        self.persistent_objects = {db: set() for db in self.names}
        self.after_schema_probe = lambda db, name: None
        self.cross_environment = "hba"
        self.cluster.sql.side_effect = self.admin_sql
        self.cluster.probe.side_effect = self.probe
        credentials = {account: PASSWORDS[role] for role, account in setup.ACCOUNTS.items()}
        helper = self.executable("fake_keychain", f"""import sys
assert len(sys.argv) == 3 and sys.argv[1] == 'get'
assert sys.stdin.buffer.read() == b''
sys.stdout.buffer.write({credentials!r}[sys.argv[2]])
""")
        install = patch.object(setup, "keychain_helper",
                               side_effect=lambda *_args, **_kwargs: self.events.append(("helper",)) or helper)
        self.install = install.start()
        self.addCleanup(install.stop)

    def admin_sql(self, sql, db="postgres"):
        if sql == setup.ROLE_STATE:
            self.events.append(("roles",))
            return self.role_state
        if "db_acl AS" in sql:
            self.events.append(("security", db))
            _, owner, migrator, runtime = next(row for row in setup.DATABASES if row[0] == db)
            for predicate in (
                f"datname = '{db}' AND datname = current_database()",
                f"owner = '{owner}' AND capacity = -1 AND db_count = 5 AND scoped = 5",
                f"'{migrator}', '{runtime}'", "AND owner_schema = 2 AND schema_count = 2",
                "a.grantor = d.datdba AND NOT a.is_grantable",
                "a.grantor = n.nspowner AND NOT a.is_grantable", "'pg_database_owner'::regrole",
            ):
                self.assertIn(predicate, sql)
            if (self.owners[db] != owner or self.db_acl_counts[db] != 5
                    or self.public_acl_counts[db] != 2 or (self.populated and setup.CLEAN_DATABASE in sql)):
                return "unexpected"
            return "configured"
        if sql == setup.OPERATIONAL_CATALOG:
            self.events.append(("catalog", db))
            return self.catalog[db]
        if "SELECT NOT EXISTS (SELECT FROM pg_namespace WHERE nspname = " in sql:
            self.events.append(("residue", db))
            names = re.findall(r"'(orchestrator_probe_[a-f0-9]{24})'", sql)
            self.assertEqual(len(names), 2)
            self.assertEqual(set(names), self.probes[db])
            self.assertIn("FROM pg_class WHERE relname =", sql)
            return "f" if self.persistent_objects[db].intersection(names) else "t"
        if sql == f"SELECT ({setup.CLEAN_DATABASE});":
            self.events.append(("clean", db))
            return "f" if self.populated else "t"
        self.fail("Unexpected administrative SQL. Verification must not provision or repair state.")

    def probe(self, host, db, role, password=None, operation="connect", auth="any"):
        self.events.append(("probe", db, role))
        if role == ADMIN:
            return "ok" if host == "/tmp" and auth == "none" else "hba"
        own_db, owner, migrator, _ = next(row for row in setup.DATABASES if role in row[2:])
        if db != own_db:
            return self.cross_environment
        if password is None:
            return "missing"
        if password != PASSWORDS[role]:
            return "password"
        self.assertEqual(auth, "scram-sha-256")
        if operation == "connect":
            return "ok"
        self.assertTrue(operation.startswith("BEGIN; "))
        self.assertTrue(operation.endswith(" ROLLBACK;"))
        self.assertNotIn("COMMIT", operation)
        names = re.findall(r"orchestrator_probe_[a-f0-9]{24}", operation)
        self.probes[db].update(names)
        if role == migrator and f"SET LOCAL ROLE {owner};" in operation:
            if names:
                self.after_schema_probe(db, names[0])
            return "ok"
        return "denied"

    def cli(self, *options):
        with patch.object(setup, "Cluster", return_value=self.cluster), \
             patch.object(setup, "operator_lock", return_value=nullcontext(self.root)):
            return setup.main(["verify-security", *options])

    def reject_preflight(self, message, mode="operational"):
        with self.assertRaisesRegex(setup.Stop, message):
            self.cli("--mode", mode)
        self.install.assert_not_called()
        self.cluster.probe.assert_not_called()

    def test_default_provisioning_retains_46_checks(self):
        self.populated = False
        self.assertEqual(self.cli(), 0)
        self.assertIn("46 passed, 0 failed, 0 skipped", self.output.getvalue())
        self.assertEqual(self.events[-2:], [("clean", db) for db in self.names])

    def test_explicit_provisioning_retains_46_checks(self):
        self.populated = False
        self.assertEqual(self.cli("--mode", "provisioning"), 0)
        self.assertIn("46 passed, 0 failed, 0 skipped", self.output.getvalue())
        self.assertEqual(self.events[-2:], [("clean", db) for db in self.names])

    def test_explicit_operational_accepts_populated_database(self):
        self.assertEqual(self.cli("--mode", "operational"), 0)
        output = self.output.getvalue()
        self.assertIn("48 passed, 0 failed, 0 skipped", output)
        self.assertEqual(output.count("PASS Probe objects absent"), 2)
        self.assertEqual(output.count("PASS Selected catalog unchanged"), 2)
        self.assertNotIn("Database cleanliness", output)

    def test_invalid_mode_never_opens_cluster_or_operator_lock(self):
        with patch.object(setup, "Cluster") as cluster, patch.object(setup, "operator_lock") as lock, \
             redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as error:
            setup.main(["verify-security", "--mode", "invalid"])
        self.assertEqual(error.exception.code, 2)
        cluster.assert_not_called()
        lock.assert_not_called()
        self.install.assert_not_called()

    def test_provisioning_rejects_populated_databases(self):
        self.reject_preflight("expected empty databases", "provisioning")

    def test_operational_rejects_missing_managed_database(self):
        self.names.pop()
        self.reject_preflight("both managed databases")

    def test_operational_rejects_incorrect_ownership(self):
        self.owners[self.names[0]] = ADMIN
        self.reject_preflight("expected role/ACL state")

    def test_operational_rejects_incorrect_database_acl(self):
        self.db_acl_counts[self.names[0]] = 6
        self.reject_preflight("expected role/ACL state")

    def test_operational_rejects_incorrect_public_schema_acl(self):
        self.public_acl_counts[self.names[1]] = 3
        self.reject_preflight("expected role/ACL state")

    def test_operational_preserves_role_and_membership_validation(self):
        self.role_state = "unexpected"
        self.reject_preflight("expected role/ACL state")
        self.assertEqual(self.events, [("roles",)])

    def test_operational_preserves_hardened_authentication_preflight(self):
        self.hba.write_bytes(LEGACY)
        self.reject_preflight("Expected hardened authentication")
        self.cluster.parsed_hba.assert_called_once_with(6)
        self.cluster.sql.assert_not_called()

    def test_operational_preserves_cross_environment_rejection(self):
        self.cross_environment = "ok"
        self.assertEqual(self.cli("--mode", "operational"), 1)
        output = self.output.getvalue()
        self.assertEqual(output.count("FAIL Cross-environment rejection"), 4)
        self.assertEqual(output.count("PASS Migration privileges"), 6)
        self.assertEqual(output.count("PASS Administrative access"), 3)

    def test_operational_detects_persistent_generated_probe_objects(self):
        self.after_schema_probe = lambda db, name: self.persistent_objects[db].add(name)
        self.assertEqual(self.cli("--mode", "operational"), 1)
        self.assertEqual(self.output.getvalue().count("FAIL Probe objects absent"), 2)

    def test_operational_detects_changed_catalog_metadata(self):
        self.after_schema_probe = lambda db, _name: self.catalog.update({db: "b" * 64})
        self.assertEqual(self.cli("--mode", "operational"), 1)
        self.assertEqual(self.output.getvalue().count("FAIL Selected catalog unchanged"), 2)

    def test_operational_retrieves_credentials_only_after_full_preflight(self):
        self.assertEqual(self.cli("--mode", "operational"), 0)
        self.assertEqual(self.events[:6], [
            ("roles",), *(("security", db) for db in self.names),
            *(("catalog", db) for db in self.names), ("helper",),
        ])
        self.cluster.parsed_hba.assert_called_once_with(13)

    def test_operational_rejects_invalid_baseline_without_leaking_output(self):
        self.catalog[self.names[1]] = MARKER.decode()
        self.reject_preflight("Could not establish the selected operational catalog fingerprint")
        self.assertNotIn(MARKER.decode(), self.output.getvalue())

    def test_operational_rejects_ddl_event_triggers_before_probes(self):
        self.catalog[self.names[1]] = "ddl-trigger"
        self.reject_preflight("An enabled DDL event trigger can intercept a security probe")

    def test_operational_only_uses_verification_boundaries(self):
        before = {p: p.read_bytes() for p in self.root.rglob("*") if p.is_file()}
        with patch.object(setup, "configure_databases") as configure, \
             patch.object(setup, "provision_credentials") as provision, \
             patch.object(setup, "harden") as harden:
            self.assertEqual(self.cli("--mode", "operational"), 0)
        configure.assert_not_called()
        provision.assert_not_called()
        harden.assert_not_called()
        self.install.assert_called_once_with(self.root, install=True)
        self.assertEqual(before, {p: p.read_bytes() for p in self.root.rglob("*") if p.is_file()})
        self.assertFalse(any(password.decode() in self.output.getvalue() for password in PASSWORDS.values()))


class MilestoneVerificationTests(OfflineFixture):
    def test_native_reader_uses_exact_operator_service_and_account_pairs(self):
        with patch.object(setup.platform, "system", return_value="Darwin"), \
             patch.object(setup, "keychain_helper") as swift, patch.object(setup, "run") as run:
            retrieve = setup.credential_reader(self.root, "native")
            for role, suffix in setup.ACCOUNTS.items():
                password = PASSWORDS[role][:32] + PASSWORDS[role][32:].upper()
                for ending in (b"\n", b""):
                    run.return_value = result(stdout=password + ending)
                    self.assertEqual(retrieve(role), password)
                    run.assert_called_with(["/usr/bin/security", "find-generic-password", "-a", role,
                        "-s", "engineering-orchestrator.postgresql." + suffix, "-w"], timeout=20)
            with self.assertRaises(setup.Stop):
                retrieve("outside-fixture")
            self.assertEqual(run.call_count, 8)
        swift.assert_not_called()
        self.assertEqual("", self.output.getvalue())

    def test_native_reader_rejects_malformed_output_and_never_falls_back(self):
        password = next(iter(PASSWORDS.values()))
        with patch.object(setup.platform, "system", return_value="Darwin"), \
             patch.object(setup, "keychain_helper") as swift, patch.object(setup, "run") as run:
            retrieve = setup.credential_reader(self.root, "native")
            for malformed in (password[:-1], password + b"a", password + b"\n\n",
                              password + b"\r\n", password + b"\n" + MARKER,
                              b" " + password, b"\t" + password[1:], password + b" ",
                              password[:32] + b"\n" + password[33:],
                              password[:-1] + b"\xff", password + b"\x00", MARKER):
                run.return_value = result(stdout=malformed)
                with self.assertRaisesRegex(setup.Stop, "^Unexpected output format$"):
                    retrieve(next(iter(PASSWORDS)))
        swift.assert_not_called()
        self.assertEqual("", self.output.getvalue())

    def test_native_failures_report_only_fixed_classifications_and_continue(self):
        password = next(iter(PASSWORDS.values()))
        cases = (
            (subprocess.TimeoutExpired([], 20, password, MARKER), "Subprocess timeout"),
            (OSError(MARKER.decode()), "Subprocess execution failure"),
            (result(-9, password, MARKER), "Subprocess execution failure"),
            (result(36, password, MARKER), "Keychain access restriction"),
            (result(44, password, MARKER), "Item unavailable"),
            (result(stdout=MARKER), "Unexpected output format"),
            (result(3, password), "Other retrieval failure"),
            (result(0, password, MARKER), "Other retrieval failure"),
        )
        role = next(iter(PASSWORDS))
        self.cluster.sql.return_value = "configured"
        diagnostics = io.StringIO()
        with patch.object(setup.platform, "system", return_value="Darwin"), \
             patch.object(setup, "keychain_helper") as swift, \
             patch.object(setup, "auth_snapshot", return_value=("hardened", None)), \
             patch.object(setup, "database_states", return_value={"test": "configured"}), \
             patch.object(setup, "catalog_fingerprint", return_value="synthetic"), \
             patch.object(setup, "verification_plan", return_value=[
                 ("Keychain retrieval", role, lambda: False)]), \
             patch.object(setup.subprocess, "run") as run, redirect_stderr(diagnostics):
            for failure, classification in cases:
                with self.subTest(classification=classification):
                    run.reset_mock()
                    run.side_effect = [failure, *(result(stdout=value + b"\n")
                                                  for value in list(PASSWORDS.values())[1:])]
                    status, passwords = setup.security_verification(
                        self.cluster, self.root, "operational", "native")
                    self.assertEqual(status, 1)
                    self.assertEqual(passwords, {**PASSWORDS, role: None})
                    self.assertEqual(run.call_count, 4)
        swift.assert_not_called()
        self.assertEqual(self.output.getvalue().splitlines()[::2],
                         [f"FAIL Keychain retrieval · {role} · {label}" for _, label in cases])
        self.assertNotIn(MARKER.decode(), self.output.getvalue())
        self.assertNotIn(password.decode(), self.output.getvalue())
        self.assertEqual("", diagnostics.getvalue())

    def test_native_reader_requires_macos_before_any_subprocess(self):
        with patch.object(setup.platform, "system", return_value="Linux"), patch.object(setup, "run") as run:
            with self.assertRaisesRegex(setup.Stop, "requires macOS"):
                setup.credential_reader(self.root, "native")
            run.assert_not_called()

    def test_milestone_rejects_production_or_missing_authorisation_before_host_access(self):
        invalid = (
            ["--environment", "production", "--authorize", setup.MILESTONE_AUTHORISATION, "--credential-backend", "native"],
            ["--environment", "test", "--credential-backend", "native"],
            ["--environment", "test", "--authorize", setup.MILESTONE_AUTHORISATION, "--credential-backend", "swift"],
        )
        with patch.object(setup, "milestone_artifact") as artifact, patch.object(setup, "Cluster") as cluster, \
             patch.object(setup, "credential_reader") as retrieve, redirect_stderr(io.StringIO()):
            for args in invalid:
                with self.assertRaises(SystemExit) as error:
                    setup.main(["verify-milestone", *args])
                self.assertEqual(error.exception.code, 2)
        artifact.assert_not_called()
        cluster.assert_not_called()
        retrieve.assert_not_called()

    def test_milestone_operational_probe_plan_has_no_production_ddl(self):
        production, test = (row[0] for row in setup.DATABASES)
        self.cluster.sql.return_value = "t"
        self.cluster.probe.return_value = "ok"
        checks = setup.verification_plan(self.cluster, PASSWORDS, {production: "a", test: "b"},
                                         test_mutations_only=True)
        privileges = [check for category, _, check in checks
                      if category in ("Runtime restrictions", "Migration privileges")]
        self.assertEqual(48, len(checks))
        for check in privileges:
            check()
        self.assertEqual(6, self.cluster.sql.call_count)
        self.assertTrue(all(args[0].startswith("BEGIN READ ONLY; SELECT") and args[1] == production
                            for args, _ in self.cluster.sql.call_args_list))
        self.assertTrue(all(args[1] == test for args, _ in self.cluster.probe.call_args_list))

    def test_milestone_production_probes_only_authenticate(self):
        production, test = (row[0] for row in setup.DATABASES)
        baseline = "e" * 64
        self.cluster.sql.side_effect = lambda sql, _db: baseline if "WITH namespaces AS" in sql else "t"
        checks = setup.verification_plan(self.cluster, PASSWORDS, {production: baseline, test: baseline},
                                         test_mutations_only=True)
        for _, _, check in checks:
            check()
        production_probes = [(args, kwargs) for args, kwargs in self.cluster.probe.call_args_list
                             if args[1] == production]
        self.assertEqual(len(production_probes), 12)
        self.assertTrue(all(len(args) in (3, 4) and kwargs.keys() <= {"auth"}
                            for args, kwargs in production_probes))
        production_sql = [args[0].lstrip() for args, _ in self.cluster.sql.call_args_list if args[1] == production]
        self.assertEqual(len(production_sql), 8)
        self.assertTrue(all(sql.startswith(("BEGIN READ ONLY; SELECT ", "SELECT NOT EXISTS ", "WITH namespaces AS"))
                            for sql in production_sql))

    def test_milestone_sends_only_test_credentials_and_filters_subprocess_output(self):
        self.cluster.sql.return_value = "t"
        command, env = ["synthetic-dotnet", *setup.MILESTONE_TEST], {}
        payload = b"\n".join([*(b"LIVE PASS " + check for check in setup.MILESTONE_CHECKS),
                             setup.MILESTONE_SUCCESS, MARKER])
        passwords = {**PASSWORDS, "orchestrator_test_migrator": PASSWORDS["orchestrator_test_migrator"].upper()}
        with patch.object(setup, "production_snapshot", return_value=("before", None)) as snapshots, \
             patch.object(setup, "security_verification", return_value=(0, passwords)) as verify, \
             patch.object(setup, "run", return_value=result(stdout=payload, stderr=MARKER)) as run:
            self.assertEqual(setup.verify_milestone(self.cluster, self.root, (command, env), "native"), 0)
        verify.assert_called_once_with(self.cluster, self.root, "operational", "native", test_mutations_only=True)
        self.assertEqual(snapshots.call_count, 2)
        run.assert_called_once_with(command, passwords["orchestrator_test_migrator"] + passwords["orchestrator_test"],
                                    env, timeout=240, keep_timeout_output=True)
        self.assertIn("Milestone A live acceptance: PASS", self.output.getvalue())
        self.assertNotIn(MARKER.decode(), self.output.getvalue())

    def test_milestone_reports_only_allowlisted_diagnostics_and_rejects_incomplete_results(self):
        self.cluster.sql.return_value = "t"
        safe = b"LIVE diagnostic repository_roundtrip CreateExecutionAsync postgresql 23514 no_uncertain_commit_reported"
        rejected = [
            safe.replace(b"23514", b"P0001"),
            safe.replace(b"CreateExecutionAsync", b"UnexpectedOperation"),
            safe + b" " + MARKER,
        ]
        payload = b"\n".join([b"LIVE PASS fixture_cleanup", safe, *rejected])
        with patch.object(setup, "production_snapshot", return_value=("before", None)), \
             patch.object(setup, "security_verification", return_value=(0, PASSWORDS)), \
             patch.object(setup, "run", return_value=result(stdout=payload)):
            with self.assertRaisesRegex(setup.Stop, "Test persistence acceptance did not finish"):
                setup.verify_milestone(self.cluster, self.root, ([], {}), "native")
        output = self.output.getvalue()
        self.assertIn(safe.decode(), output)
        self.assertTrue(all(line.decode() not in output for line in rejected))
        self.assertIn("Milestone A live acceptance: FAIL.", output)

    def test_milestone_refuses_success_without_all_required_persistence_checks(self):
        self.cluster.sql.return_value = "t"
        payload = b"LIVE PASS fixture_cleanup\n" + setup.MILESTONE_SUCCESS
        with patch.object(setup, "production_snapshot", return_value=("before", None)), \
             patch.object(setup, "security_verification", return_value=(0, PASSWORDS)), \
             patch.object(setup, "run", return_value=result(stdout=payload)):
            with self.assertRaisesRegex(setup.Stop, "Test persistence acceptance did not finish"):
                setup.verify_milestone(self.cluster, self.root, ([], {}), "native")
        self.assertIn("Milestone A live acceptance: FAIL.", self.output.getvalue())

    def test_operator_lock_permission_denial_is_fixed_and_stops_before_cluster_access(self):
        with patch.object(setup, "work_dir", side_effect=PermissionError(MARKER.decode())):
            with self.assertRaisesRegex(setup.Stop, "Permission denied opening the protected PostgreSQL operator lock"):
                with setup.operator_lock():
                    self.fail("A denied lock must not yield.")

    def test_failed_security_acceptance_skips_migration_and_compares_production(self):
        self.cluster.sql.return_value = "t"
        with patch.object(setup, "production_snapshot", return_value=("before", None)) as snapshots, \
             patch.object(setup, "security_verification", return_value=(1, {})), patch.object(setup, "run") as run:
            with self.assertRaisesRegex(setup.Stop, "Operational security acceptance failed"):
                setup.verify_milestone(self.cluster, self.root, ([], {}), "native")
        run.assert_not_called()
        self.assertEqual(snapshots.call_count, 2)
        self.assertIn("Milestone A live acceptance: FAIL", self.output.getvalue())

    def test_production_metadata_change_fails_milestone_acceptance(self):
        self.cluster.sql.return_value = "t"
        payload = b"\n".join([*(b"LIVE PASS " + check for check in setup.MILESTONE_CHECKS), setup.MILESTONE_SUCCESS])
        with patch.object(setup, "production_snapshot", side_effect=[("before", None), ("after", None)]), \
             patch.object(setup, "security_verification", return_value=(0, PASSWORDS)), \
             patch.object(setup, "run", return_value=result(stdout=payload)):
            with self.assertRaisesRegex(setup.Stop, "Production metadata equality"):
                setup.verify_milestone(self.cluster, self.root, ([], {}), "native")
        self.assertIn("Milestone A live acceptance: FAIL", self.output.getvalue())

    def test_consolidated_report_sanitises_console_captures(self):
        dotnet = """  Orchestrator.Core -> /synthetic/Orchestrator.Core.dll
    0 Warning(s)
    0 Error(s)
Build exit status: 0
  4/4 tests passed.
  2/2 persistence tests passed.
Offline test command exit status: 0
Offline test execution confirmed.
"""
        unittest_log = "Ran 3 tests in 0.010s\n\nOK\n"
        live = ("Security verification: 48 passed, 0 failed, 0 skipped.\n"
                "LIVE PASS fixture_cleanup\n"
                "LIVE persistence: 11 passed, 0 failed, 0 skipped.\n"
                "PASS Production catalog and migration metadata comparison.\n"
                "Milestone A live acceptance: PASS.\n")
        self.assertTrue(milestone_report.dotnet_summary(dotnet + MARKER.decode()))
        self.assertTrue(milestone_report.script_summary(unittest_log))
        self.assertTrue(milestone_report.live_summary(live))
        self.assertNotIn(MARKER.decode(), self.output.getvalue())
        self.assertIn("Application offline tests: 4 passed", self.output.getvalue())
        self.assertIn("Live persistence: 11 passed", self.output.getvalue())

    def test_consolidated_report_requires_complete_live_evidence(self):
        incomplete = ("LIVE persistence: 2 passed, 0 failed, 9 skipped.\n"
                      "PASS Production catalog and migration metadata comparison.\n"
                      "Milestone A live acceptance: PASS.\n")
        self.assertFalse(milestone_report.live_summary(incomplete))
        self.assertIn("Operational security: counts unavailable.", self.output.getvalue())

        complete = ("Security verification: 48 passed, 0 failed, 0 skipped.\n"
                    "LIVE PASS fixture_cleanup\n"
                    "LIVE persistence: 11 passed, 0 failed, 0 skipped.\n"
                    "PASS Production catalog and migration metadata comparison.\n"
                    "Milestone A live acceptance: PASS.\n")
        self.assertFalse(milestone_report.live_summary(complete.replace("48 passed", "47 passed")))
        self.assertFalse(milestone_report.live_summary(complete.replace("11 passed", "10 passed")))
        self.assertFalse(milestone_report.live_summary(complete.replace("PASS fixture_cleanup", "SKIP fixture_cleanup")))


if __name__ == "__main__":
    unittest.main(verbosity=2)
