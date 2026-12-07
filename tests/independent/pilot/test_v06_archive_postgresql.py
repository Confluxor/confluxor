"""Rehearse the encrypted variant of the protected T07 database journey."""
import importlib.util
import json
from pathlib import Path
import secrets
import subprocess
import tarfile
import time
import unittest
from xml.sax.saxutils import escape


def adjacent(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(name + ".py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


pilot = adjacent("test_t07_postgresql")
archive = adjacent("test_v06_archive")


class EncryptedPilotRecovery(pilot.PilotPostgreSqlRehearsal):
    """Reuse T07's product scenario and local cluster owner for the encrypted path."""

    log_directory = "v06/encrypted-recovery"
    extra_tools = ("git", "openssl")

    prior_revision = "c4088d84b8ce9f28846b138abba3ae5d2a51d727"

    @classmethod
    def build_artifact(cls, label, *arguments):
        # The previous version is built from a clean tree on native two-vCPU hosts.
        # Only artifact preparation gets this limit; product and SQL timeouts are unchanged.
        started = time.monotonic()
        print("Preparing " + label, flush=True)
        result = subprocess.run([cls.tools["dotnet"], *arguments], env=cls.env, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, text=True, timeout=360)
        print(f"{label} preparation exit {result.returncode} after {time.monotonic()-started:.1f}s", flush=True)
        if result.returncode:
            raise pilot.HELPERS.diag.FixtureCommandFailure("dotnet", 0, result.returncode, result.stdout)

    fixture_source = "tests/Orchestrix.Workflows.Tests/WorkflowFixtures.cs"
    journey_source = "tests/independent/pilot/T07PostgreSqlJourney.cs"

    @classmethod
    def build_journey(cls, source_root, driver, label):
        driver.mkdir(mode=0o700)
        project = driver / "Journey.csproj"
        worker = source_root / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"
        project.write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType>
<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
<JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
</PropertyGroup><ItemGroup><ProjectReference Include="{escape(str(worker))}" />
<Compile Include="{escape(str(source_root / cls.fixture_source))}" /><Compile Include="{escape(str(source_root / cls.journey_source))}" />
</ItemGroup></Project>''')
        cls.build_artifact(label, "build", str(project), "--disable-build-servers", "-m:1")
        return driver / "bin/Debug/net10.0/Journey.dll"

    @classmethod
    def prepare_databases(cls):
        cls.create_database("t07_pilot_test", "t07_pilot_owner", "t07_pilot_migrator", "t07_pilot_runtime")
        cls.artifacts = cls.root / "artifacts"
        cls.artifacts.mkdir(mode=0o700)
        cls.dll = cls.build_journey(pilot.ROOT, cls.root / "current-driver", "current V06 journey")
        # Build the previous artifact from Git objects independently of the current
        # product. Its protected migration-count assertion is valid for that catalog.
        previous = cls.root / "previous"
        previous.mkdir(mode=0o700)
        source = previous / "source.tar"
        cls.command("git", "-C", str(pilot.ROOT), "archive", "--output", str(source), cls.prior_revision,
                    "src", "global.json", "Directory.Build.targets", cls.fixture_source, cls.journey_source)
        with tarfile.open(source, "r") as tar:
            tar.extractall(previous, filter="data")
        cls.prior_dll = cls.build_journey(previous, cls.root / "prior-driver", "pinned V05 journey")
        operations = cls.root / "database-operations"
        cls.build_artifact("current database CLI", "publish", str(pilot.ROOT / "tools/OrchestrixHost/DatabaseOperations.cs"),
                    "-c", "Release", "--no-self-contained", "--disable-build-servers",
                    "-o", str(operations))
        cls.database_operations = operations / "DatabaseOperations.dll"

    def prior_phase(self, name):
        result = self.command("dotnet", str(self.prior_dll), name, str(self.port), str(self.root),
                              str(self.artifacts), data=self.password + "\n")
        print(f"V05 {self.prior_revision} {result.stdout.strip()}")
        self.assertIn("PASS " + name, result.stdout)

    def upgrade(self, migrator_password):
        cfg = json.loads((pilot.ROOT / "docs/deployment/examples/portable-postgresql-test.json").read_text())
        db = cfg["database"]
        db["identity"] = "custom"
        db["customIdentity"] = {}
        for environment, database, prefix in [
                ("production", "t07_unused", "t07_unused"), ("test", "t07_pilot_test", "t07_pilot")]:
            db["customIdentity"][environment] = dict(database=database, owner=prefix + "_owner",
                                                    migrator=prefix + "_migrator", runtime=prefix + "_runtime")
        for connection in db["connections"]:
            connection["port"] = self.port
        config = self.root / "upgrade.json"
        config.write_text(json.dumps(cfg))
        migration_env = {**self.env, "ORCHESTRIX_SECRET_TEST_MIGRATION": migrator_password}
        runtime_env = {**self.env, "ORCHESTRIX_SECRET_TEST_RUNTIME": self.password}
        applied = self.command("dotnet", str(self.database_operations), "migrate", str(config), "apply",
                               "--environment", "test", "--allow-migration", env=migration_env)
        self.assertEqual([1015, 1016, 1017, 1018], [row["Id"] for row in json.loads(applied.stdout)["committed"]])
        verified = self.command("dotnet", str(self.database_operations), "check-test-runtime", str(config),
                                env=runtime_env)
        self.assertIn("Portable test runtime identity", verified.stdout)

    def test_restart_and_isolated_restore(self):
        cls = type(self)
        self.prior_phase("initial")
        cls.stop_database()
        cls.start()
        self.prior_phase("resumed")
        cert, key = archive.key_pair(self.root / "custody")
        pin = archive.digest(cert)
        dump, assets = self.root / "source.dump", self.root / "source.tar"
        self.command("pg_dump", "--format=custom", "--file", str(dump), "--dbname", "t07_pilot_test")
        with tarfile.open(assets, "x") as tar:
            tar.add(self.artifacts, arcname="artifacts")
        hashes = {p.relative_to(self.artifacts): archive.digest(p)
                  for p in self.artifacts.rglob("*") if p.is_file()}

        backups = []
        for original in (dump, assets):
            original.chmod(0o600)
            protected = original.with_suffix(original.suffix + ".cms")
            outcome = archive.run("protect", original, protected, cert, pin)
            self.assertEqual(0, outcome.returncode, outcome.stderr)
            backups.append((protected, outcome.stdout.strip(), archive.digest(original)))
            original.unlink()

        # A separate PostgreSQL installation owns the recovery identities.
        # No cluster-level role secrets are included in a database dump.
        cls.stop_database()
        started = time.monotonic()
        original_password = cls.password
        cls.password = secrets.token_hex(32)
        cls.new_cluster("isolated")
        cls.create_database("t07_pilot_test", "t07_pilot_owner", "t07_pilot_migrator", "t07_pilot_runtime")
        restore = self.root / "recover"
        restore.mkdir(mode=0o700)
        recovered = []
        for protected, trusted_digest, expected_plaintext in backups:
            target = restore / protected.stem
            outcome = archive.run("recover", protected, target, key, trusted_digest)
            self.assertEqual(0, outcome.returncode, outcome.stderr)
            self.assertEqual(expected_plaintext, archive.digest(target))
            recovered.append(target)
        self.command("pg_restore", "--single-transaction", "--exit-on-error", "--dbname", "t07_pilot_test",
                     str(recovered[0]))
        with tarfile.open(recovered[1], "r") as tar:
            tar.extractall(restore, filter="data")
        cls.artifacts = restore / "artifacts"
        self.assertEqual(hashes, {p.relative_to(self.artifacts): archive.digest(p)
                                  for p in self.artifacts.rglob("*") if p.is_file()})
        for role in ("t07_pilot_runtime", "t07_pilot_migrator"):
            obsolete = {**self.env, "PGDATABASE": "t07_pilot_test", "PGUSER": role,
                        "PGHOST": "127.0.0.1", "PGPASSWORD": original_password}
            result = self.command("psql", "-Xw", "-c", "SELECT 1", env=obsolete, expected=2)
            self.assertIn("password authentication failed", result.stdout)
        new_migrator = secrets.token_hex(32)
        self.sql("postgres", f"ALTER ROLE t07_pilot_migrator PASSWORD '{new_migrator}'")
        wrong_purpose = self.sql("t07_pilot_test", "SELECT 1", runtime="t07_pilot_migrator", expected=2)
        self.assertIn("password authentication failed", wrong_purpose.stdout)
        self.upgrade(new_migrator)
        self.assertIn("PASS restored", self.phase("restored"))
        self.assertEqual(self.hashes, {p: archive.digest(p) for p in self.hashes})
        print(f"Isolated cluster creation, upgrade, restore and verification took {time.monotonic()-started:.3f}s")

        # Rehearse rollback on a second isolated cluster at the original cutoff.
        # Preserve the upgraded database and its post-cutoff changes.
        cls.stop_database()
        cls.password = secrets.token_hex(32)
        cls.new_cluster("rollback")
        cls.create_database("t07_pilot_test", "t07_pilot_owner", "t07_pilot_migrator", "t07_pilot_runtime")
        self.command("pg_restore", "--single-transaction", "--exit-on-error", "--dbname", "t07_pilot_test",
                     str(recovered[0]))
        rollback = self.root / "rollback-artifacts"
        rollback.mkdir(mode=0o700)
        with tarfile.open(recovered[1], "r") as tar:
            tar.extractall(rollback, filter="data")
        cls.artifacts = rollback / "artifacts"
        self.prior_phase("restored")


if __name__ == "__main__":
    unittest.main(verbosity=2)
