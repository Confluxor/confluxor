"""Join post-cutoff access history to the existing installed archive recovery."""
from datetime import datetime
import json
import unittest

from v06_joined_pilot_restore import JoinedPilotRecovery, archive


class RecoveredMembership(JoinedPilotRecovery):
    log_directory = "v06/batch3-recovery-membership"

    def stop(self):
        collecting = getattr(self, "capture_cutoff", False)
        super().stop()
        if collecting and not self.capture_cutoff:
            self.membership_cutoff = self.sql("orchestrix_test", "SELECT clock_timestamp()").stdout.strip()

    def api(self, method, path, body=None, subject="owner", *, wait_for_publication=False):
        result = super().api(method, path, body, subject, wait_for_publication=wait_for_publication)
        if method == "PUT" and "/disabled?revision=" in path and subject == "admin" and result[0] == 204:
            rows = self.sql("orchestrix_test", """
                SELECT json_build_object('Membership', json_build_object('Workspace', workspace_id,
                     'Principal',principal_id,'Revision',revision,'Role',member_role,'Status',member_status),
                     'Actor',actor_id,'RecordedAt',recorded_at)
                FROM orchestration.workspace_membership_events
                ORDER BY workspace_id, recorded_at, principal_id, revision
                """).stdout
            self.current_memberships = [json.loads(row) for row in rows.splitlines()]
            self.observed_at = self.sql("orchestrix_test", "SELECT clock_timestamp()").stdout.strip()
        return result

    def start_worker(self, *args, engineering_env=None, **kwargs):
        environment = dict(engineering_env or {})
        if "CONFLUXOR_MANAGEMENT_RECOVERY_REVOCATIONS_SHA256" in environment:
            path = self.root / "current-memberships.json"
            cutoff_digest = self.encrypted[0][1]
            def iso(value):
                return datetime.fromisoformat(value).isoformat()
            path.write_text(json.dumps(dict(Version=1, CutoffSha256=cutoff_digest,
                Cutoff=iso(self.membership_cutoff), ObservedAt=iso(self.observed_at), Events=self.current_memberships)))
            environment.update(CONFLUXOR_MANAGEMENT_RECOVERY_MEMBERSHIP_FILE=str(path),
                               CONFLUXOR_MANAGEMENT_RECOVERY_MEMBERSHIP_SHA256=archive.digest(path),
                               CONFLUXOR_MANAGEMENT_RECOVERY_CUTOFF_SHA256=cutoff_digest)
        super().start_worker(*args, engineering_env=environment, **kwargs)

    def test_authoritative_membership(self):
        super().test_joined_restore()
        status = self.sql("orchestrix_test", f"""
            SELECT member_status FROM orchestration.workspace_membership_events
            WHERE workspace_id='{self.workspace}' AND principal_id='{self.owner}'
            ORDER BY revision DESC LIMIT 1
            """)
        self.assertEqual("2", status.stdout.strip())
        self.assertEqual(self.cutoff_balances, self.balances())
        self.assertEqual(self.cutoff_events, self.publication_events())
        self.assertEqual("1", self.sql("orchestrix_test", f"""
            SELECT count(*) FROM observability.governance_archive
            WHERE governance->>'artifactDigest'='{self.encrypted[0][1]}'
                AND governance->>'rule'='12' AND governance->>'after'='1'
            """).stdout.strip())


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([RecoveredMembership("test_authoritative_membership")])
