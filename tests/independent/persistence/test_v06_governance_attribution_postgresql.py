"""Verify the installed attribution schema, typed export, and checkout gate."""
import json
import unittest

import test_v06_governance_postgresql as base
from test_t05_postgresql import DisposablePostgreSqlFixture, ROOT


class GovernanceAttribution(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/governance-attribution"
    prepare_databases = classmethod(base.GovernanceRetention.prepare_databases.__func__)
    operation = classmethod(base.GovernanceRetention.operation.__func__)

    def test_attribution_is_archived_and_exported_with_a_closed_shape(self):
        identifier = "c198ac1b-e87e-4088-b273-50371c8b5a15"
        marker = "fixture-excluded-field"
        for database, (login, _) in self.configs.items():
            self.sql(database, f"""
                INSERT INTO observability.operational_streams VALUES ('{identifier}',1);
                INSERT INTO observability.operational_events
                    (workspace_id,sequence,schema_version,kind,observed_at,governance)
                    VALUES ('{identifier}',1,1,'draft-approval',now(),jsonb_build_object(
                        'version',1,'rule',4,'outcome',2,'request','{identifier}','actor','{identifier}',
                        'artifactDigest',repeat('a',64),'other','{marker}'));
                DELETE FROM observability.operational_events WHERE workspace_id='{identifier}';
                """, login)
            exported = self.sql(database, (ROOT / "scripts/postgresql/export-governance.sql").read_text()).stdout
            self.assertNotIn(marker, exported)
            (row,) = [json.loads(line) for line in exported.splitlines() if identifier in line]
            self.assertEqual(row["governance"], dict(version=1, rule=4, outcome=2, request=identifier, actor=identifier,
                                                     artifactDigest="a" * 64))
        config = self.configs["orchestrix_test"][1]
        self.operation("check-test-runtime", config)
        self.sql("orchestrix_test", "ALTER TABLE observability.governance_archive DROP CONSTRAINT governance_archive_governance_check")
        self.operation("check-test-runtime", config, expected=1)
