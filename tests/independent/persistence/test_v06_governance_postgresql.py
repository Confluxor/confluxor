"""V06 append-only security decisions on the installed PostgreSQL authority boundary."""
import json
from pathlib import Path
import unittest

from test_t05_postgresql import DisposablePostgreSqlFixture, ROOT


class GovernanceRetention(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/security-decision-retention"

    @classmethod
    def prepare_databases(cls):
        cls.configs = {}
        example = ROOT / "docs/deployment/examples/portable-postgresql-test.json"
        for database, login, identity, lineage in [
            ("engineering_orchestrator_test", "orchestrator_test", "legacy", "legacy"),
            ("orchestrix_test", "orchestrix_test", "orchestrix", "portableV1")
        ]:
            cls.create_database(database, login + "_owner", login + "_migrator", login)
            config = json.loads(example.read_text())
            config["database"].update(identity=identity, lineage=lineage)
            for connection in config["database"]["connections"]:
                connection["port"] = cls.port
            path = cls.root / (identity + ".json")
            path.write_text(json.dumps(config))
            cls.configs[database] = (login, path)
            result = cls.operation("migrate", path, "apply", "--environment", "test", "--allow-migration")
            ids = [r["Id"] for r in json.loads(result.stdout[result.stdout.index("{"):])["committed"]]
            first = 1 if identity == "legacy" else 1001
            if ids != list(range(first, first + 18)):
                raise RuntimeError("Expected the complete V06 lineage")

    @classmethod
    def operation(cls, *args, expected=0):
        env = {**cls.env, "ORCHESTRIX_SECRET_TEST_MIGRATION": cls.password,
               "ORCHESTRIX_SECRET_TEST_RUNTIME": cls.password}
        return cls.command("dotnet", "run", "--file", str(ROOT / "tools/OrchestrixHost/DatabaseOperations.cs"),
                           "--", *map(str, args), expected=expected, env=env)

    def test_decision_survives_runtime_delete_and_restart(self):
        stream = "00000000-0000-0000-0000-000000000000"
        for database, (role, _) in self.configs.items():
            self.sql(database, f"""
                INSERT INTO observability.operational_streams VALUES ('{stream}',2);
                INSERT INTO observability.operational_events
                    (workspace_id,sequence,schema_version,kind,state,observed_at)
                    VALUES ('{stream}',1,1,'security-decision',2,now()), ('{stream}',2,1,'job',1,now());
                DELETE FROM observability.operational_events;
            """, role)
            for statement in [
                "ALTER TABLE observability.operational_events DISABLE ROW LEVEL SECURITY",
                "DROP POLICY operational_expire ON observability.operational_events",
                "UPDATE observability.operational_events SET state=1",
                "TRUNCATE observability.operational_events"
            ]:
                with self.subTest(database=database, statement=statement):
                    result = self.sql(database, statement, role, expected=None)
                    self.assertNotEqual(result.returncode, 0)
                    self.assertIn("42501", result.stdout)
        type(self).stop_database()
        type(self).start()
        for database, (role, _) in self.configs.items():
            self.assertEqual(self.sql(database, "SELECT kind,state FROM observability.operational_events", role)
                             .stdout.strip(), "security-decision|2")

    def test_portable_checkout_rejects_weakened_expiry_policy(self):
        database = "orchestrix_test"
        role, path = self.configs[database]
        self.operation("check-test-runtime", path)
        self.sql(database, f"SET ROLE {role}_owner; ALTER POLICY operational_expire "
                 "ON observability.operational_events USING (true)")
        try:
            self.operation("check-test-runtime", path, expected=1)
        finally:
            self.sql(database, f"SET ROLE {role}_owner; ALTER POLICY operational_expire "
                     "ON observability.operational_events USING (kind <> 'security-decision')")
        self.operation("check-test-runtime", path)
