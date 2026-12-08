"""Use only the fixture's SCRAM loopback database and preserve role/catalog checks."""
import socket
import socketserver
import struct
import threading
import unittest
import uuid

import test_v06_governance_postgresql as retention


class DropCommitAcknowledgement(socketserver.BaseRequestHandler):
    def handle(self):
        with socket.create_connection(("127.0.0.1", self.server.backend), timeout=15) as database:
            self.request.settimeout(15)

            def forward_client():
                try:
                    while block := self.request.recv(65536):
                        database.sendall(block)
                except OSError:
                    pass
                finally:
                    try:
                        database.shutdown(socket.SHUT_WR)
                    except OSError:
                        pass

            sender = threading.Thread(target=forward_client, daemon=True)
            sender.start()
            try:
                with database.makefile("rb") as source:
                    while header := source.read(5):
                        if len(header) != 5:
                            break
                        length = struct.unpack(">I", header[1:])[0]
                        if not 4 <= length <= 4 * 1024 * 1024:
                            raise ValueError("Unexpected fixture frame size.")
                        body = source.read(length - 4)
                        if len(body) != length - 4:
                            break
                        if header[0:1] == b"C" and body == b"COMMIT\0":
                            self.server.dropped.set()
                            return
                        self.request.sendall(header + body)
            except OSError:
                pass
            finally:
                try:
                    self.request.shutdown(socket.SHUT_RDWR)
                except OSError:
                    pass
                sender.join(timeout=16)


class CommitAuthority(retention.GovernanceRetention):
    log_directory = "v06/batch3-commit-authority"

    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        project = retention.ROOT / "tests/independent/persistence/V06CommitAuthority"
        cls.command("dotnet", "build", str(project), "--disable-build-servers", "-m:1")
        cls.driver = project / "bin/Debug/net10.0/V06CommitAuthority.dll"
        cls.sql("orchestrix_test", """
            INSERT INTO orchestration.tasks (task_key,task_id,project_id,registered_at)
            VALUES (gen_random_uuid(),'synthetic',NULL,statement_timestamp());
            INSERT INTO accounting.capacity_accounts
                (account_id,scope,scope_id,resource_kind,capacity,initial_consumed,consumed,reserved)
            VALUES (gen_random_uuid(),0,NULL,9,5,0,0,0), (gen_random_uuid(),1,'fixture',9,5,0,0,0),
                   (gen_random_uuid(),1,'fixture',5,100,0,0,0)
            """)

    def exercise(self, mode, proxy_port, request):
        result = self.command("dotnet", str(self.driver), mode, str(self.port), str(proxy_port),
                              str(uuid.uuid4()), str(uuid.uuid4()), str(request),
                              data=self.password + "\n")
        return result.stdout.strip()

    def test_journal_after_checkout(self):
        request = uuid.uuid4()
        self.sql("orchestrix_test", f"""
            ALTER TABLE observability.guardrail_exception_events
            ADD CONSTRAINT fixture_refuse_exact_request CHECK (request_id <> '{request}');
            """)
        try:
            self.assertEqual("portable checkout passed; journal statement refused; commit not attempted",
                             self.exercise("journal", self.port, request))
            self.assertEqual("0", self.sql("orchestrix_test", f"""
                SELECT count(*) FROM observability.guardrail_exception_events WHERE request_id='{request}'
                """).stdout.strip())
            self.assertEqual("0", self.sql("orchestrix_test", f"""
                SELECT count(*) FROM observability.governance_archive WHERE governance->>'request'='{request}'
                """).stdout.strip())
        finally:
            self.sql("orchestrix_test", """
                ALTER TABLE observability.guardrail_exception_events DROP CONSTRAINT fixture_refuse_exact_request
                """)

    def test_dispatch_intent_after_checkout(self):
        request = uuid.uuid4()
        self.sql("orchestrix_test", f"""
            ALTER TABLE observability.operational_events ADD CONSTRAINT fixture_refuse_exact_dispatch
            CHECK (job_id IS DISTINCT FROM '{request}' OR kind <> 'job' OR state IS DISTINCT FROM 3);
            """)
        try:
            self.assertEqual("scheduler journal statement refused; dispatch uncommitted and hold retained",
                             self.exercise("dispatch-journal", self.port, request))
            self.assertEqual("0", self.sql("orchestrix_test", f"""
                SELECT count(*) FROM observability.governance_archive
                WHERE job_id='{request}' AND kind='job' AND state=3
                """).stdout.strip())
        finally:
            self.sql("orchestrix_test", """
                ALTER TABLE observability.operational_events DROP CONSTRAINT fixture_refuse_exact_dispatch
                """)

    def test_lost_acknowledgements(self):
        for phase in ("enqueue", "dispatch", "settlement"):
            with self.subTest(phase=phase), socketserver.ThreadingTCPServer(
                    ("127.0.0.1", 0), DropCommitAcknowledgement) as proxy:
                proxy.backend = self.port
                proxy.dropped = threading.Event()
                thread = threading.Thread(target=proxy.serve_forever, daemon=True)
                thread.start()
                try:
                    self.assertEqual("commit acknowledgement interrupted; reconciled by durable identity",
                                     self.exercise(phase, proxy.server_address[1], uuid.uuid4()))
                    self.assertTrue(proxy.dropped.is_set(), "No successful server COMMIT response was interrupted.")
                finally:
                    proxy.shutdown()
                    thread.join(timeout=5)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([CommitAuthority("test_journal_after_checkout"),
                               CommitAuthority("test_dispatch_intent_after_checkout"),
                               CommitAuthority("test_lost_acknowledgements")])
