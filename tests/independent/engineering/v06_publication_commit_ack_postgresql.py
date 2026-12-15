"""Lose acknowledgement of an exact publication transaction on an isolated PostgreSQL connection."""
from collections import Counter, deque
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


PUBLICATION_INSERT = (b"INSERT INTO orchestration.draft_publication_events(digest, "
                      b"has_receipt, payload) VALUES ($1, $2, $3)")
COMMIT = b"COMMIT\0"


def exact_arguments(data, digest, receipt):
    def unsigned(offset):
        return struct.unpack_from(">H", data, offset)[0]

    def read_value(offset):
        size, = struct.unpack_from(">i", data, offset)
        offset += 4
        if size == -1:
            return None, offset
        if size < 0 or offset + size > len(data):
            raise ValueError("Invalid Bind value length")
        return data[offset:offset + size], offset + size

    try:
        count = unsigned(0)
        if count not in (0, 1, 3):
            return False
        formats = struct.unpack_from(f">{count}H", data, 2)
        if any(code not in (0, 1) for code in formats):
            return False
        offset = 2 + count * 2
        if unsigned(offset) != 3:
            return False
        bound_digest, offset = read_value(offset + 2)
        bit, offset = read_value(offset)
        payload, offset = read_value(offset)
        results = unsigned(offset)
        result_formats = struct.unpack_from(f">{results}H", data, offset + 2)
        if len(data) != offset + 2 + results * 2 or any(code not in (0, 1) for code in result_formats):
            return False
    except (ValueError, struct.error):
        return False

    representation = formats[0 if count == 1 else 1] if count else 0
    expected = bytes([receipt]) if representation == 1 else (b"t" if receipt else b"f")
    return bound_digest == digest and bit == expected and bool(payload)


class PublicationCommitSelector:
    """Associate frontend work with ordered backend replies on one connection."""

    def __init__(self, digest, receipt, observe=lambda name: None):
        self.observe = observe
        self.digest = digest
        self.receipt = receipt
        self.pending = deque()
        self.statements = {}
        self.portals = {}
        self.in_transaction = False
        self.selected_insert = False
        self.commit_pending = False
        self.skipping = False

    def request(self, kind, data):
        # Only one thread calls request; the handler serializes it with reply.
        if kind == b"P":
            name, sql, _ = data.split(b"\0", 2)
            args = (name, b" ".join(sql.split()))
        elif kind == b"B":
            portal, statement, values = data.split(b"\0", 2)
            args = (portal, statement, exact_arguments(values, self.digest, self.receipt))
        elif kind == b"E":
            portal, limit = data.split(b"\0", 1)
            if len(limit) != 4:
                raise ValueError("Invalid Execute")
            args = (portal,)
        elif kind == b"Q":
            sql, terminator = data.split(b"\0", 1)
            if terminator:
                raise ValueError("Invalid Query")
            args = (b" ".join(sql.strip().removesuffix(b";").split()),)
        elif kind in (b"D", b"C"):
            target, terminator = data.split(b"\0", 1)
            if terminator or target[:1] not in (b"P", b"S"):
                raise ValueError("Invalid Describe or Close")
            args = (target[:1], target[1:])
        elif kind == b"S":
            args = ()
        else:
            # Authentication, Flush and Terminate need no response pairing.
            return
        self.pending.append((kind, args))

    def reply(self, kind, data):
        """Return 'hold' at selected COMMIT and 'drop' only at its idle status."""
        if self.commit_pending:
            self.commit_pending = False
            if kind == b"Z" and data == b"I":
                self.observe("idle")
                self.ready(data)
                return "drop"

        if self.skipping:
            if kind == b"Z":
                while self.pending and self.pending.popleft()[0] != b"S":
                    pass
                self.skipping = False
                self.reset_status(data)
            return None

        if kind == b"Z":
            self.ready(data)
            return None
        if not self.pending:
            return None

        request, args = self.pending[0]
        if kind == b"E":
            self.selected_insert = False
            self.portals.clear()
            if request == b"Q":
                self.statements.pop(b"", None)
            else:
                # PostgreSQL discards the rest of this extended cycle up to Sync.
                self.skipping = request != b"S"
                if request == b"P" and args[0] == b"":
                    self.statements.pop(b"", None)
            return None

        if request == b"P" and kind == b"1":
            name, sql = args
            self.statements[name] = sql
        elif request == b"B" and kind == b"2":
            portal, statement, exact = args
            sql = self.statements.get(statement)
            self.portals[portal] = (statement, sql, exact)
            if sql == PUBLICATION_INSERT and exact:
                self.observe("binds")
        elif request == b"C" and kind == b"3":
            target, name = args
            if target == b"P":
                self.portals.pop(name, None)
            else:
                self.statements.pop(name, None)
                self.portals = {portal: entry for portal, entry in self.portals.items() if entry[0] != name}
        elif request == b"D" and kind in (b"T", b"n"):
            pass
        elif request == b"E" and kind in (b"C", b"I", b"s"):
            self.pending.popleft()
            _, sql, exact = self.portals.get(args[0], (None, None, False))
            return self.completed(data, sql, exact) if kind == b"C" else None
        elif request == b"Q" and kind == b"C":
            self.statements.pop(b"", None)
            self.portals.pop(b"", None)
            # The simple-query response stays at the head until ReadyForQuery.
            return self.completed(data, args[0], False)
        else:
            return None
        self.pending.popleft()
        return None

    def completed(self, tag, sql, exact):
        if tag == b"BEGIN\0":
            if not self.in_transaction:
                self.observe("begins")
                self.in_transaction = True
                self.selected_insert = False
        elif tag == b"INSERT 0 1\0" and self.in_transaction and sql == PUBLICATION_INSERT and exact:
            self.observe("inserts")
            self.selected_insert = True
        elif tag in (COMMIT, b"ROLLBACK\0", b"PREPARE TRANSACTION\0"):
            self.commit_pending = (tag == COMMIT and sql == b"COMMIT" and
                                   self.in_transaction and self.selected_insert)
            self.in_transaction = False
            self.selected_insert = False
            self.portals.clear()
            if self.commit_pending:
                self.observe("commits")
                return "hold"
        return None

    def ready(self, status):
        while self.pending:
            request, _ = self.pending.popleft()
            if request == b"Q":
                self.statements.pop(b"", None)
                self.portals.pop(b"", None)
                break
            if request == b"S":
                break
            # A cycle ended without the expected completion. Do not carry its
            # portal identities or successful selection into the next cycle.
            self.selected_insert = False
            self.portals.clear()
        self.reset_status(status)

    def reset_status(self, status):
        self.in_transaction = status == b"T"
        if not self.in_transaction:
            self.selected_insert = False
            self.portals.clear()


class PublicationCommitConnection(socketserver.BaseRequestHandler):
    def handle(self):
        def observe(name):
            with self.server.lock:
                self.server.observations[name] = min(self.server.observations[name] + 1, 9999)

        selector = PublicationCommitSelector(self.server.digest, self.server.receipt, observe)
        lock = threading.Lock()
        held = b""
        with socket.create_connection(("127.0.0.1", self.server.backend), timeout=20) as postgres:
            self.request.settimeout(20)

            def requests():
                try:
                    with self.request.makefile("rb") as reader:
                        length_bytes = reader.read(4)
                        size, = struct.unpack(">I", length_bytes)
                        if not 8 <= size <= 4096:
                            return
                        startup = reader.read(size - 4)
                        # The rehearsal profile selects plaintext IPv4 loopback.
                        if len(startup) != size - 4 or startup[:4] != b"\0\3\0\0":
                            return
                        postgres.sendall(length_bytes + startup)
                        while kind := reader.read(1):
                            length_bytes = reader.read(4)
                            size, = struct.unpack(">I", length_bytes)
                            if not 4 <= size <= 4 * 1024 * 1024:
                                return
                            data = reader.read(size - 4)
                            if len(data) != size - 4:
                                return
                            with lock:
                                selector.request(kind, data)
                            postgres.sendall(kind + length_bytes + data)
                except (OSError, ValueError, struct.error):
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
                        with lock:
                            decision = selector.reply(header[:1], body)
                        packet = header + body
                        if decision == "drop":
                            with self.server.lock:
                                if self.server.drops == 0:
                                    self.server.drops += 1
                                    return
                        if held:
                            self.request.sendall(held)
                            held = b""
                        if decision == "hold":
                            held = packet
                        else:
                            self.request.sendall(packet)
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
        status, body = self.api("POST", source + "/sync" + query + "&reconcile=true", subject="admin")
        if (status, body) != (200, {"more": False, "unavailable": False}):
            flags = body if status == 200 and isinstance(body, dict) else {}
            raise self.http_failure("source-reconcile", 200, status,
                more=flags.get("more"), unavailable=flags.get("unavailable"))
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
        job = None
        while time.monotonic() < deadline:
            status, observed = self.api("GET", path)
            if status == 409:
                self.assertIsNone(observed)
            else:
                self.assertEqual(200, status)
                job = observed
                if job["state"] == "Completed":
                    break
            time.sleep(0.15)
        self.assertIsNotNone(job, "Run did not provide a stable, authorized observation")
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
        # Match the bound publication event and its backend-confirmed transaction.
        # No server-side fixture objects are needed for portable checkout.
        with socketserver.ThreadingTCPServer(("127.0.0.1", 0), PublicationCommitConnection) as proxy:
            proxy.backend = self.port
            proxy.digest = digest.encode("ascii")
            proxy.receipt = receipt
            proxy.lock = threading.Lock()
            proxy.drops = 0
            proxy.observations = Counter()
            proxy.http_status = None
            phase = "startup"
            thread = threading.Thread(target=proxy.serve_forever, daemon=True)
            thread.start()
            try:
                self.start_worker(engineering_env={"CONFLUXOR_MANAGEMENT_DB_PORT": str(proxy.server_address[1])})
                phase = "awaiting-response"
                yield proxy
                with proxy.lock:
                    self.assertEqual(1, proxy.drops)
                phase = "assertions-passed"
            finally:
                case = "receipt" if receipt else "claim"
                status = proxy.http_status if proxy.http_status is not None else "none"
                if phase == "awaiting-response" and proxy.http_status is not None:
                    phase = "response-received"
                with proxy.lock:
                    counts = " ".join(f"{key}={proxy.observations[key]}" for key in
                                      ("begins", "binds", "inserts", "commits", "idle"))
                    drops = min(proxy.drops, 9999)
                    print(f"publication-fault case={case} phase={phase} status={status} {counts} drops={drops}")
                try:
                    self.stop()
                finally:
                    proxy.shutdown()
                    thread.join(timeout=5)

    def event_rows(self, digest):
        self.assertRegex(digest, r"^[A-Fa-f0-9]{64}$")
        return json.loads(self.sql("orchestrix_test", f"""
            SELECT COALESCE(json_agg(has_receipt ORDER BY has_receipt), '[]')
            FROM orchestration.draft_publication_events WHERE digest = '{digest}'
            """).stdout)

    def continuation_rows(self, digest):
        self.assertRegex(digest, r"^[A-Fa-f0-9]{64}$")
        return json.loads(self.sql("orchestrix_test", f"""
            SELECT COALESCE(json_agg(stage ORDER BY stage), '[]')
            FROM orchestration.draft_publication_continuations WHERE digest = '{digest}'
            """).stdout)

    def test_claim_commit_acknowledgement_lost(self):
        review, destination, check_accounting = self.ready_publication()
        digest = review["digest"]
        self.assertEqual([], self.event_rows(digest))
        self.assertEqual([], self.continuation_rows(digest))
        with self.interrupt_exact_commit(digest, receipt=False) as proxy:
            status, body = self.api("POST", destination + "/publish")
            proxy.http_status = status
            self.assertEqual((503, {"state": "Retry", "pullRequest": None}), (status, body))
            self.assertEqual([False], self.event_rows(digest))
            self.assertEqual([0], self.continuation_rows(digest))
            self.assertEqual([], list(self.remote.iterdir()))
        self.start_worker()
        self.assertEqual(503, self.api("POST", destination + "/reconcile")[0])
        self.assertEqual(503, self.api("POST", destination + "/publish")[0])
        self.assertEqual([False], self.event_rows(digest))
        self.assertEqual([0], self.continuation_rows(digest))
        self.assertEqual([], list(self.remote.iterdir()))
        check_accounting()
        self.stop()

    def test_receipt_commit_acknowledgement_lost(self):
        review, destination, check_accounting = self.ready_publication()
        digest = review["digest"]
        self.assertEqual([], self.event_rows(digest))
        self.assertEqual([], self.continuation_rows(digest))
        with self.interrupt_exact_commit(digest, receipt=True) as proxy:
            status, body = self.api("POST", destination + "/publish", wait_for_publication=True)
            proxy.http_status = status
            self.assertEqual((503, {"state": "Retry", "pullRequest": None}), (status, body))
            self.assertEqual([False, True], self.event_rows(digest))
            self.assertEqual([0, 1, 2, 3], self.continuation_rows(digest))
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
        self.assertEqual([0, 1, 2, 3], self.continuation_rows(digest))
        self.assertEqual(original, pull.read_bytes())
        self.assertEqual(["branch.json", "mutation-attempts", "pull.json"], sorted(p.name for p in self.remote.iterdir()))
        self.assertEqual("branch\ndraft\n", (self.remote / "mutation-attempts").read_text())
        check_accounting()


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([
        PublicationCommitAcknowledgements("test_claim_commit_acknowledgement_lost"),
        PublicationCommitAcknowledgements("test_receipt_commit_acknowledgement_lost"),
    ])
