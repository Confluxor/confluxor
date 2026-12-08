"""Lose acknowledgement of an exact publication transaction on an isolated PostgreSQL connection."""
from contextlib import contextmanager
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import shlex
import socket
import socketserver
import struct
import threading
import time
import unittest
import uuid

import qualified_runtime as wire
from v06_joined_monetary_pilot import JoinedMonetaryPilot


NOTICE = b"Morchestrix-fixture-publication-commit"


class PublicationCommitConnection(socketserver.BaseRequestHandler):
    def handle(self):
        armed = False
        commit_completed = False
        with socket.create_connection(("127.0.0.1", self.server.backend), timeout=20) as postgres:
            self.request.settimeout(20)

            def requests():
                try:
                    while block := self.request.recv(65536):
                        postgres.sendall(block)
                except OSError:
                    pass
                finally:
                    try:
                        postgres.shutdown(socket.SHUT_WR)
                    except OSError:
                        pass

            sender = threading.Thread(target=requests, daemon=True)
            sender.start()
            try:
                with postgres.makefile("rb") as reader:
                    while header := reader.read(5):
                        if len(header) != 5:
                            return
                        size = struct.unpack(">I", header[1:])[0]
                        if not 4 <= size <= 4 * 1024 * 1024:
                            return
                        body = reader.read(size - 4)
                        if len(body) != size - 4:
                            return
                        if header[:1] == b"N" and NOTICE in body.split(b"\0"):
                            armed = True
                        if commit_completed:
                            # Neither CommandComplete nor the following idle status reaches Npgsql.
                            if header[:1] == b"Z" and body == b"I":
                                with self.server.lock:
                                    self.server.drops += 1
                            return
                        if armed and header[:1] == b"C" and body == b"COMMIT\0":
                            commit_completed = True
                            continue
                        if header[:1] == b"E" or header[:1] == b"C" and body == b"ROLLBACK\0":
                            armed = False
                        self.request.sendall(header + body)
            except OSError:
                pass
            finally:
                try:
                    self.request.shutdown(socket.SHUT_RDWR)
                except OSError:
                    pass
                sender.join(timeout=21)


class PublicationCommitAcknowledgements(JoinedMonetaryPilot):
    log_directory = "v06/residual-publication-commit"
    publication_source = None
    allowance_provisioned = False

    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        project = Path(__file__).resolve().parent / "V06PublicationCommit/V06PublicationCommit.csproj"
        cls.lifecycle_phase = "publication-companion-publish"
        cls.command("dotnet", "publish", str(project), "-c", "Release", "--no-self-contained",
                    "--disable-build-servers", "-m:1", "-o", str(cls.root / "publication-commit"))

    def setUp(self):
        self.remote = self.root / self._testMethodName
        self.remote.mkdir(mode=0o700)
        self.launcher = self.root / ("launch-" + self._testMethodName)
        arguments = [self.tools["dotnet"], str(self.root / "publication-commit/V06PublicationCommit.dll"),
                     str(self.root / "engineering.json"), str(self.remote)]
        self.launcher.write_text("#!/bin/sh\nexec " + shlex.join(arguments) + "\n")
        self.launcher.chmod(0o700)

    def import_source(self, base):
        self.start_worker()
        source = f"{base}/work-sources/{self.pilot_connection}"
        query = "?container=team/release"
        self.assertEqual((200, {"more": False, "unavailable": False}),
                         self.api("POST", source + "/sync" + query + "&reconcile=true", subject="admin"))
        version = self.api("GET", source + query, subject="admin")[1]["version"]
        mapping = source + "/mapping" + query + f"&account=17&verifiedPrincipal={self.owner}&version={version}"
        self.assertEqual(204, self.api("PUT", mapping, subject="admin")[0])
        item, = [item for item in self.api("GET", base + "/backlog")[1]
                 if item["source"]["connection"] == self.pilot_connection]
        self.assertEqual(("7001", self.owner), (item["issue"]["id"], item["owner"]))
        self.stop()

        revision = self.command("dotnet", str(self.seed), "routes", *self.seed_args, item["id"],
                                data=self.password + "\n").stdout.strip()
        return item["id"], revision

    def ready_publication(self):
        base = f"/api/v1/workspaces/{self.workspace}"
        if type(self).publication_source is None:
            type(self).publication_source = self.import_source(base)
        self.source_task, revision = type(self).publication_source
        run = str(uuid.uuid4())
        calls, errors = [], []
        grants = self.qualified_catalog(run, revision, calls, errors)
        self.start_worker()
        if not type(self).allowance_provisioned:
            route = f"{base}/funding-allowances/{uuid.uuid4()}?funding=MeteredMonetary&limitUsd=10&openingConsumedUsd=0"
            self.assertEqual(204, self.api("PUT", route, subject="admin")[0])
            type(self).allowance_provisioned = True
        opening = wire.installed_balances(self)
        path = f"{base}/backlog/{self.source_task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path + "?mode=Build")[0])
        question, = [q for q in self.api("GET", base + "/questions")[1] if q["run"] == run]
        self.assertEqual(204, self.api("POST", f"/api/v1/runs/{run}/clarification/answer",
            dict(version=question["version"], scope=question["scope"], values={"acceptance": "regression"}))[0])
        deadline = time.monotonic() + 30
        while True:
            status, job = self.api("GET", path)
            self.assertEqual(200, status)
            if job["state"] == "Completed" or time.monotonic() >= deadline:
                break
            time.sleep(0.15)
        self.assertEqual("Completed", job["state"], job["reason"])
        self.assertEqual([], errors)
        self.assertEqual(2, len(calls))
        stages = {stage["role"]: stage for stage in self.api("GET", path + "/graph")[1]["stages"]}
        self.assertEqual(0.5, wire.verify_installed_ledger(self, run, grants, stages))
        closing = [opening[0] + 0.5, opening[1] + 0.5, 0, 0]
        self.assertEqual(closing, wire.installed_balances(self))

        def check_accounting():
            self.assertEqual(2, len(calls))
            self.assertEqual(0.5, wire.verify_installed_ledger(self, run, grants, stages))
            self.assertEqual(closing, wire.installed_balances(self))

        publication = path + "/candidate/publication"
        status, review = self.api("GET", publication)
        self.assertEqual(200, status)
        self.assertRegex(review["digest"], r"^[A-Fa-f0-9]{64}$")
        destination = publication + "/" + review["digest"]
        wrong = ("B" if review["digest"][0] == "A" else "A") + review["digest"][1:]
        self.assertEqual(409, self.api("POST", publication + "/" + wrong + "/approve")[0])
        self.assertEqual(409, self.api("POST", publication + "/" + wrong + "/reconcile")[0])
        self.assertEqual(202, self.api("POST", destination + "/approve")[0])
        return review, destination, check_accounting

    @contextmanager
    def interrupt_exact_commit(self, digest, receipt):
        self.stop()
        self.assertRegex(digest, r"^[A-Fa-f0-9]{64}$")
        expected = "TRUE" if receipt else "FALSE"
        # The notice originates only inside the selected INSERT and stays on its
        # own backend connection. Portable checkout uses a read-only rollback.
        self.sql("orchestrix_test", f"""
            CREATE FUNCTION orchestration.fixture_publication_notice() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE NOTICE 'orchestrix-fixture-publication-commit';
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER fixture_exact_publication
            AFTER INSERT ON orchestration.draft_publication_events FOR EACH ROW
            WHEN (NEW.digest = '{digest}' AND NEW.has_receipt = {expected})
            EXECUTE FUNCTION orchestration.fixture_publication_notice();
            """)
        try:
            with socketserver.ThreadingTCPServer(("127.0.0.1", 0), PublicationCommitConnection) as proxy:
                proxy.backend = self.port
                proxy.lock = threading.Lock()
                proxy.drops = 0
                thread = threading.Thread(target=proxy.serve_forever, daemon=True)
                thread.start()
                try:
                    self.start_worker(engineering_env={"ORCHESTRIX_MANAGEMENT_DB_PORT": str(proxy.server_address[1])})
                    yield
                    with proxy.lock:
                        self.assertEqual(1, proxy.drops)
                finally:
                    try:
                        self.stop()
                    finally:
                        proxy.shutdown()
                        thread.join(timeout=5)
        finally:
            self.sql("orchestrix_test", """
                DROP TRIGGER fixture_exact_publication ON orchestration.draft_publication_events;
                DROP FUNCTION orchestration.fixture_publication_notice();
                """)

    def event_rows(self, digest):
        self.assertRegex(digest, r"^[A-Fa-f0-9]{64}$")
        return json.loads(self.sql("orchestrix_test", f"""
            SELECT COALESCE(json_agg(has_receipt ORDER BY has_receipt), '[]')
            FROM orchestration.draft_publication_events WHERE digest = '{digest}'
            """).stdout)

    def test_claim_commit_acknowledgement_lost(self):
        review, destination, check_accounting = self.ready_publication()
        digest = review["digest"]
        self.assertEqual([], self.event_rows(digest))
        with self.interrupt_exact_commit(digest, receipt=False):
            self.assertEqual((503, {"state": "Retry", "pullRequest": None}),
                             self.api("POST", destination + "/publish"))
            self.assertEqual([False], self.event_rows(digest))
            self.assertEqual([], list(self.remote.iterdir()))
        self.start_worker()
        self.assertEqual(503, self.api("POST", destination + "/reconcile")[0])
        self.assertEqual(503, self.api("POST", destination + "/publish")[0])
        self.assertEqual([False], self.event_rows(digest))
        self.assertEqual([], list(self.remote.iterdir()))
        check_accounting()
        self.stop()

    def test_receipt_commit_acknowledgement_lost(self):
        review, destination, check_accounting = self.ready_publication()
        digest = review["digest"]
        self.assertEqual([], self.event_rows(digest))
        with self.interrupt_exact_commit(digest, receipt=True):
            self.assertEqual((503, {"state": "Retry", "pullRequest": None}),
                             self.api("POST", destination + "/publish"))
            self.assertEqual([False, True], self.event_rows(digest))
        pull = self.remote / "pull.json"
        original = pull.read_bytes()
        draft, = json.loads(original)
        self.assertTrue(draft["draft"])
        self.assertEqual(review["manifest"]["git"]["candidateCommit"], draft["head"]["sha"])
        self.assertIn(digest, draft["body"])
        self.assertEqual("orchestrix/draft/" + digest.lower(), draft["head"]["ref"])
        self.assertEqual({"Name": draft["head"]["ref"], "Commit": draft["head"]["sha"]},
                         json.loads((self.remote / "branch.json").read_bytes()))
        self.start_worker()
        with ThreadPoolExecutor(max_workers=2) as pool:
            first, second = pool.map(lambda _: self.api("POST", destination + "/reconcile"), range(2))
        self.assertEqual(first, second)
        self.assertEqual(first, self.api("POST", destination + "/publish"))
        self.assertEqual(200, first[0])
        self.assertEqual("Published", first[1]["state"])
        self.assertEqual((draft["id"], draft["number"], "draft"),
            tuple(first[1]["pullRequest"][key] for key in ("id", "number", "status")))
        self.assertEqual([False, True], self.event_rows(digest))
        self.assertEqual(original, pull.read_bytes())
        self.assertEqual(["branch.json", "mutation-attempts", "pull.json"], sorted(p.name for p in self.remote.iterdir()))
        self.assertEqual("branch\ndraft\n", (self.remote / "mutation-attempts").read_text())
        check_accounting()


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([
        PublicationCommitAcknowledgements("test_claim_commit_acknowledgement_lost"),
        PublicationCommitAcknowledgements("test_receipt_commit_acknowledgement_lost"),
    ])
