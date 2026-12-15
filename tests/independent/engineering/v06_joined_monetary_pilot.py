"""Exercise monetary holds, settlement and an uncertain draft on the imported work."""
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
import hashlib
import json
import time
import unittest
import uuid

import qualified_runtime as wire
from test_v06_pilot_postgresql import IntegratedPilot


class JoinedMonetaryPilot(IntegratedPilot):
    log_directory = "v06/batch3-joined-monetary"
    qualified_env = None

    def start_worker(self, *args, engineering_env=None, **kwargs):
        super().start_worker(*args, engineering_env={**(self.qualified_env or {}), **(engineering_env or {})}, **kwargs)

    def qualified_catalog(self, run, revision, calls, errors):
        endpoint, cert = wire.start_recipient(self, "metered", revision, calls, errors)
        key, anchor = self.root / "monetary-authority.pem", self.root / "monetary-authority.der"
        self.openssl("genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", str(key))
        anchor.write_bytes(self.openssl("pkey", "-in", str(key), "-pubout", "-outform", "DER"))
        now = datetime.now(timezone.utc)
        def stamp(seconds):
            return (now + timedelta(seconds=seconds)).isoformat()

        provider, model, pin = "fixture-metered", "fixture-model-v1", wire.digest(cert)
        evidence = dict(version=1, contract="orchestrix-inference-v1", provider=provider, model=model,
                        modelRevision="synthetic-monetary-pilot-v1", funding="metered", endpoint=endpoint,
                        certificateSha256=pin, tlsRootDer=wire.encode(cert), recipient=provider, location="outside",
                        enforcement="bounded-charge-v1", healthy=True, modelReady=True,
                        assessmentSha256=wire.digest(b"synthetic joined monetary pilot"), localMemoryMiB=None,
                        maximumConcurrent=1, priceVersion="fixture-v1", currency="USD", maximumUsd=1,
                        prepaidBalanceUsd=None, inputBytes=65536, inputTokens=32000, outputTokens=4096,
                        outputBytes=16000, verifiedAt=stamp(-1), statusExpiresAt=stamp(240), expiresAt=stamp(600),
                        observations=[dict(fixture=name, reviewVersion="fixture-v1", reviewedAt=stamp(-2),
                                           latencyMs=15, totalTokens=34, passed=True) for name in ("boundary", "review")])
        payload = json.dumps(evidence).encode()
        signed = self.root / "monetary-evidence.json"
        signed.write_text(json.dumps(dict(version=1, algorithm="ES256", payload=wire.encode(payload),
            signature=wire.encode(wire.p1363(self.openssl("dgst", "-sha256", "-sign", str(key), data=payload))))))
        catalog = json.loads((self.root / "engineering.json").read_text())
        catalog.update(profile="qualified-inference", version=2, readPaths=[self.source_path],
                       writablePaths=[self.source_path], checks=["source-sha256"],
                       expectedSourceSha256={self.source_path: wire.digest(self.after.encode())})
        for name in ("jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected", "context"):
            catalog.pop(name)
        catalog["gateways"] = dict(evidenceFiles=[str(signed)], runs=[
            dict(run=run, member=self.owner, task=self.source_task, revision=revision, mode="Build",
                 provider=provider, model=model, recipient=provider, qualificationSha256=wire.digest(payload),
                 funding="MeteredMonetary", role=role, maximumRunUsd=4, expiresAt=stamp(590))
            for role in (None, "author", "review", "author-revision", "review-revision")])
        path = self.root / "monetary-catalog.json"
        path.write_text(json.dumps(catalog))
        credential = wire.digest((provider + "\n" + endpoint + "\n" + pin).encode())
        self.qualified_env = {
            "CONFLUXOR_MANAGEMENT_ENGINEERING_FILE": str(path),
            "CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY": str(anchor),
            "CONFLUXOR_GATEWAY_TOKEN_" + credential: json.dumps(
                dict(provider=provider, endpoint=endpoint, certificateSha256=pin, token="token-" + provider)),
        }
        return {grant["role"]: grant for grant in catalog["gateways"]["runs"]}

    def test_joined_monetary(self):
        self.start_worker()
        root = f"/api/v1/workspaces/{self.workspace}"
        source = f"{root}/work-sources/{self.pilot_connection}"
        container = "?container=team/release"
        sync = source + "/sync" + container + "&reconcile=true"
        self.assertEqual(401, self.api("POST", sync)[0])
        self.assertEqual((200, {"more": False, "unavailable": False}), self.api("POST", sync, subject="admin"))
        version = self.api("GET", source + container, subject="admin")[1]["version"]
        mapping = source + "/mapping" + container + f"&account=17&verifiedPrincipal={self.owner}&version={version}"
        self.assertEqual(204, self.api("PUT", mapping, subject="admin")[0])
        item, = [item for item in self.api("GET", root + "/backlog")[1]
                 if item["source"]["connection"] == self.pilot_connection]
        self.assertEqual(("7001", self.owner), (item["issue"]["id"], item["owner"]))
        self.source_task = item["id"]
        self.stop()

        revision = self.command("dotnet", str(self.seed), "routes", *self.seed_args, self.source_task,
                                data=self.password + "\n").stdout.strip()
        run = str(uuid.uuid4())
        case = self

        class ReceivedDispatches(list):
            def append(self, call):
                dispatch = uuid.UUID(call[2])
                rows = case.sql("orchestrix_test", f"""
                    SELECT coalesce(json_agg(json_build_array(a.scope,a.resource_kind,r.held_amount)
                        ORDER BY a.scope,a.resource_kind),'[]')
                    FROM orchestration.scheduled_jobs j JOIN accounting.resource_reservations r USING(job_id)
                    JOIN accounting.capacity_accounts a USING(account_id)
                    WHERE j.dispatch_id='{dispatch}' AND j.state=3 AND r.actual_amount IS NULL
                       AND a.resource_kind IN (0,11)
                    """)
                case.assertEqual([[0, 0, 1], [1, 0, 1], [2, 0, 1], [2, 11, 1]], json.loads(rows.stdout))
                super().append(call)

        calls, errors = ReceivedDispatches(), []
        grants = self.qualified_catalog(run, revision, calls, errors)
        operation = str(uuid.uuid4())
        provision = f"{root}/funding-allowances/{operation}?funding=MeteredMonetary&limitUsd=10&openingConsumedUsd=0"
        self.start_worker()
        self.assertEqual(204, self.api("PUT", provision, subject="admin")[0])
        opening = wire.installed_balances(self)
        path = f"{root}/backlog/{self.source_task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path + "?mode=Build")[0])
        question, = [q for q in self.api("GET", root + "/questions")[1] if q["run"] == run]
        self.assertEqual([], calls)
        self.stop()
        self.start_worker()
        restored, = [q for q in self.api("GET", root + "/questions")[1] if q["run"] == run]
        self.assertEqual(question["version"], restored["version"])
        self.assertEqual(204, self.api("POST", f"/api/v1/runs/{run}/clarification/answer",
            dict(version=restored["version"], scope=restored["scope"], values={"acceptance": "regression"}))[0])
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline:
            status, job = self.api("GET", path)
            self.assertEqual(200, status)
            if job["state"] in ("Completed", "Failed", "Interrupted", "Cancelled"):
                break
            time.sleep(0.15)
        self.assertEqual("Completed", job["state"], job["reason"])
        self.assertEqual([], errors)
        stages = {row["role"]: row for row in self.api("GET", path + "/graph")[1]["stages"]}
        self.assertEqual([("fixture-metered", f"{role}-v2", stages[role]["dispatch"]) for role in ("author", "review")], calls)
        self.assertEqual(0.5, wire.verify_installed_ledger(self, run, grants, stages))
        closing = [opening[0] + 0.5, opening[1] + 0.5, 0, 0]
        self.assertEqual(closing, wire.installed_balances(self))
        workspace = uuid.UUID(self.workspace).hex
        member = uuid.UUID(self.owner).hex
        remainder = self.sql("orchestrix_test", f"""
            SELECT json_agg(capacity - consumed - reserved ORDER BY resource_kind)
            FROM accounting.capacity_accounts WHERE (scope_id='@workspace:{workspace}' AND resource_kind=0)
                OR (scope_id='{workspace}:{member}' AND resource_kind=11)
            """)
        self.assertEqual([9.5, 19.5], json.loads(remainder.stdout))

        publication = path + "/candidate/publication"
        status, review = self.api("GET", publication)
        self.assertEqual(200, status)
        destination = publication + "/" + review["digest"]
        self.assertEqual(409, self.api("POST", destination + "/publish")[0])
        self.assertFalse((self.remote / "pull.json").exists())
        self.assertEqual(202, self.api("POST", destination + "/approve")[0])
        self.assertEqual(503, self.api("POST", destination + "/publish", wait_for_publication=True)[0])
        pull = self.remote / "pull.json"
        draft, = json.loads(pull.read_bytes())
        self.assertTrue(draft["draft"])
        self.assertEqual(review["manifest"]["git"]["candidateCommit"], draft["head"]["sha"])
        self.assertIn(review["digest"], draft["body"])
        digest = hashlib.sha256(pull.read_bytes()).digest()

        self.stop()
        self.start_worker()
        with ThreadPoolExecutor(max_workers=2) as pool:
            outcomes = list(pool.map(lambda _: self.api("POST", destination + "/reconcile"), range(2)))
        self.assertTrue(all(status == 200 and row["state"] == "Published" for status, row in outcomes))
        self.assertEqual(200, self.api("POST", destination + "/publish")[0])
        self.assertEqual(digest, hashlib.sha256(pull.read_bytes()).digest())
        self.assertEqual(["branch.json", "pull.json"], sorted(p.name for p in self.remote.iterdir()))
        self.assertEqual(2, len(calls))
        log = (self.root / "worker.log").read_bytes()
        for secret in (self.password, "token-fixture-metered", "Synthetic GitHub issue"):
            self.assertNotIn(secret.encode(), log)
        self.assertEqual(0.5, wire.verify_installed_ledger(self, run, grants, stages))
        self.assertEqual(closing, wire.installed_balances(self))


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([JoinedMonetaryPilot("test_joined_monetary")])
