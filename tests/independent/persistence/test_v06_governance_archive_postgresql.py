"""Native checks for transactional, owner-only governance retention."""
import json
import unittest

import test_v06_governance_postgresql as base
from test_t05_postgresql import DisposablePostgreSqlFixture, ROOT


class GovernanceArchive(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/governance-archive"
    prepare_databases = classmethod(base.GovernanceRetention.prepare_databases.__func__)
    operation = classmethod(base.GovernanceRetention.operation.__func__)

    def test_archive_survives_expiry_and_restart_in_both_lineages(self):
        stream = "7a9b7700-a303-4b61-a581-e6d000000001"
        for database, (login, _) in self.configs.items():
            self.sql(database, f"""
                INSERT INTO observability.operational_streams VALUES ('{stream}', 2);
                INSERT INTO observability.operational_events
                    (workspace_id,sequence,schema_version,kind,state,observed_at)
                    VALUES ('{stream}',1,1,'job',2,now()), ('{stream}',2,1,'draft-approval',2,now());
                DELETE FROM observability.operational_events WHERE workspace_id='{stream}';
            """, login)
            self.assertEqual(self.sql(database, f"SELECT count(*) FROM observability.operational_events WHERE workspace_id='{stream}'",
                                      login).stdout.strip(), "0")
            for operation in ("DELETE FROM", "TRUNCATE", "SELECT sequence FROM"):
                attempt = self.sql(database, operation + " observability.governance_archive", login, expected=None)
                self.assertNotEqual(attempt.returncode, 0)
                self.assertIn("42501", attempt.stdout)
        type(self).stop_database()
        type(self).start()
        for database, _ in self.configs.items():
            export = self.sql(database, (ROOT / "scripts/postgresql/export-governance.sql").read_text())
            rows = [json.loads(line) for line in export.stdout.splitlines() if line.startswith("{")]
            self.assertEqual([(r["sequence"], r["kind"]) for r in rows if r.get("workspace") == stream],
                             [(1, "job"), (2, "draft-approval")])

    def test_missing_or_unwritable_archive_fences_application_transaction(self):
        database = "orchestrix_test"
        login, config = self.configs[database]
        self.operation("check-test-runtime", config)
        self.sql(database, "ALTER TABLE observability.operational_events DISABLE TRIGGER retain_governance_event")
        try:
            self.operation("check-test-runtime", config, expected=1)
        finally:
            self.sql(database, "ALTER TABLE observability.operational_events ENABLE ALWAYS TRIGGER retain_governance_event")
        stream = "7a9b7700-a303-4b61-a581-e6d000000002"
        self.sql(database, f"ALTER TABLE observability.governance_archive ADD CHECK (workspace_id <> '{stream}')")
        try:
            attempt = self.sql(database, f"""
                BEGIN;
                INSERT INTO observability.operational_streams VALUES ('{stream}', 1);
                INSERT INTO observability.operational_events
                    (workspace_id,sequence,schema_version,kind,state,observed_at)
                    VALUES ('{stream}',1,1,'draft-publication',1,now());
                COMMIT;
            """, login, expected=None)
            self.assertNotEqual(attempt.returncode, 0)
            self.assertIn("23514", attempt.stdout)
            self.assertEqual(self.sql(database, f"SELECT count(*) FROM observability.operational_streams WHERE workspace_id='{stream}'",
                                      login).stdout.strip(), "0")
        finally:
            self.sql(database, "ALTER TABLE observability.governance_archive DROP CONSTRAINT governance_archive_workspace_id_check")
