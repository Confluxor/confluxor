"""Distinguish a server-committed guardrail decision from its lost acknowledgement."""
import socketserver
import threading
import unittest
import uuid

from v06_commit_authority_postgresql import DropCommitAcknowledgement
from test_t05_postgresql import DisposablePostgreSqlFixture, ROOT


class GuardrailCommit(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/guardrail-commit"

    @classmethod
    def prepare_databases(cls):
        project = ROOT / "tests/independent/persistence/V06GuardrailCommit/V06GuardrailCommit.csproj"
        cls.command("dotnet", "build", str(project), "--disable-build-servers", "-m:1")
        cls.driver = project.parent / "bin/Debug/net10.0/V06GuardrailCommit.dll"
        for database, login, lineage in (("engineering_orchestrator_test", "orchestrator_test", "legacy"),
                                         ("orchestrix_test", "orchestrix_test", "portable")):
            cls.create_database(database, login + "_owner", login + "_migrator", login)
            migrated = cls.command("dotnet", str(cls.driver), "migrate", lineage, str(cls.port),
                                   data=cls.password + "\n", lineage=lineage)
            if migrated.stdout.strip() != "guardrail fixture migrated all catalog entries":
                raise RuntimeError("Expected one verified disposable migration lineage.")

    def test_legacy_commit_custody(self):
        self.exercise("engineering_orchestrator_test", "legacy")

    def test_portable_commit_custody(self):
        self.exercise("orchestrix_test", "portable")

    def exercise(self, database, lineage):
        for phase, kind in (("activate", 2), ("use", 3), ("restore", 5)):
            with self.subTest(phase=phase):
                workspace, actor = uuid.uuid4(), uuid.uuid4()
                with socketserver.ThreadingTCPServer(("127.0.0.1", 0), DropCommitAcknowledgement) as proxy:
                    proxy.backend = self.port
                    proxy.dropped = threading.Event()
                    thread = threading.Thread(target=proxy.serve_forever, daemon=True)
                    thread.start()
                    try:
                        result = self.command("dotnet", str(self.driver), phase, lineage, str(self.port),
                                              str(proxy.server_address[1]), str(workspace), str(actor),
                                              data=self.password + "\n", lineage=lineage)
                        self.assertEqual("guardrail commit interruption refused authority and exact replay",
                                         result.stdout.strip())
                        self.assertTrue(proxy.dropped.is_set(), "The fixture must observe and withhold a COMMIT reply.")
                    finally:
                        proxy.shutdown()
                        thread.join(timeout=5)
                    self.assertFalse(thread.is_alive(), "The fixture relay did not stop.")

                counts = self.sql(database, f"""
                    WITH scoped AS (
                        SELECT * FROM observability.guardrail_exception_events
                        WHERE workspace_id='{workspace}'
                    )
                    SELECT count(*) FILTER(WHERE kind=1), count(*) FILTER(WHERE kind=2),
                           count(*) FILTER(WHERE kind=3), count(*) FILTER(WHERE kind=4),
                           count(*) FILTER(WHERE kind=5),
                           count(*) FILTER(WHERE actor_id<>'{actor}' OR policy_version<>1 OR
                               rule_id<>'isolated-diagnostic' OR operation_id<>'read-fixture-marker')
                    FROM scoped
                    """).stdout.strip()
                self.assertEqual({"activate": "1|1|0|1|0|0", "use": "1|1|1|1|0|0",
                                  "restore": "1|1|0|2|1|0"}[phase], counts)
                exact = self.sql(database, f"""
                    WITH scoped AS (
                        SELECT * FROM observability.guardrail_exception_events
                        WHERE workspace_id='{workspace}'
                    )
                    SELECT count(*) FROM scoped committed
                    JOIN scoped replay ON replay.kind=4
                      AND replay.request_id=committed.request_id
                      AND replay.binding=committed.binding AND replay.actor_id=committed.actor_id
                    JOIN scoped active ON active.kind=2 AND active.grant_id=committed.grant_id
                    JOIN scoped preview ON preview.kind=1 AND preview.grant_id=active.request_id
                    WHERE committed.kind={kind} AND committed.recorded_at<=replay.recorded_at
                    """).stdout.strip()
                self.assertEqual("1", exact, "Expected one exact committed grant lineage and one denied replay.")


def load_tests(loader, tests, pattern):
    return unittest.TestSuite(GuardrailCommit(name) for name in
                              ("test_legacy_commit_custody", "test_portable_commit_custody"))
