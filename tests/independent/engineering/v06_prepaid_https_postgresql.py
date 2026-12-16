"""Exercise the published Worker with one prepaid-only signed HTTPS inference route."""
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import ssl
import threading
import time
import unittest
import uuid

import qualified_runtime as wire
import test_installed_runtime as installed


class PrepaidHttps(installed.InstalledEngineeringWorker):
    log_directory = "v06/prepaid-https"

    def test_prepaid_only(self):
        provider = "fixture-prepaid"
        model = "prepaid-model-v1"
        funding = "PrepaidMonetaryCredit"
        token = "synthetic-prepaid-token"
        run = str(uuid.uuid4())
        revision = self.command("dotnet", str(self.seed), "routes", *self.seed_args, self.source_task,
                                data=self.password + "\n").stdout.strip()
        # Fixture setup only. Workspace funding must still be configured through the authorized API.
        self.sql("orchestrix_test", """
            INSERT INTO accounting.capacity_accounts
              (account_id,scope,scope_id,resource_kind,currency,capacity,initial_consumed,consumed,reserved)
            VALUES (gen_random_uuid(),0,NULL,1,'USD',10,0,0,0),
                   (gen_random_uuid(),1,'fixture-prepaid',1,'USD',10,0,0,0),
                   (gen_random_uuid(),1,'fixture-prepaid',5,NULL,1000000,0,0,0),
                   (gen_random_uuid(),1,'fixture-prepaid',9,NULL,4,0,0,0),
                   (gen_random_uuid(),1,'fixture-prepaid',10,NULL,1,0,0,0)
            """)
        calls = []
        failures = []
        case = self

        class Peer(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_POST(self):
                try:
                    case.assertEqual("/v1/dispatch", self.path)
                    case.assertEqual("Bearer " + token, self.headers.get("Authorization"))
                    length = int(self.headers["Content-Length"])
                    case.assertTrue(0 < length <= 512 * 1024)
                    request = self.rfile.read(length)
                    call = json.loads(request)
                    case.assertEqual((provider, model, "prepaid", 1, 1),
                                     (call["provider"], call["model"], call["funding"], call["version"], call["maximumUsd"]))
                    scope = call["scope"]
                    case.assertEqual((case.workspace, case.source_task, case.owner, revision),
                                     (scope["workspace"], scope["task"], scope["member"], scope["revision"]))
                    prompt = json.loads(call["input"])
                    stage = prompt["stage"]
                    if stage == "author-v2":
                        entry, = prompt["writable"]
                        case.assertEqual(case.source_path, entry["path"])
                        response = dict(version=2, baseRevision=case.base, policy=prompt["policy"],
                                        edits=[dict(entry, utf8=case.after)])
                    else:
                        case.assertEqual("review-v2", stage)
                        case.assertEqual(case.after, prompt["edits"][0]["utf8"])
                        case.assertTrue(all(check["outcome"] == "Passed" for check in prompt["checks"]))
                        response = {key: prompt[key] for key in ("policy", "report", "diff")}
                        response.update(version=2, disposition="accept", findings=[])
                    calls.append((stage, scope["dispatch"]))
                    receipt = dict(dispatch=scope["dispatch"], version=1, model=model, requestSha256=wire.digest(request),
                                   funding="prepaid", priceVersion="fixture-v1", currency="USD", actualUsd=0.25,
                                   text=json.dumps(response), inputTokens=23, outputTokens=11, cachedInputTokens=0,
                                   cacheWriteInputTokens=None, reasoningOutputTokens=None)
                    body = json.dumps(receipt).encode()
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                except (AssertionError, KeyError, ValueError) as error:
                    failures.append(type(error).__name__)
                    self.send_error(400)

        server = ThreadingHTTPServer(("127.0.0.1", 0), Peer)
        self.addCleanup(server.server_close)
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.load_cert_chain(self.tls_cert, self.tls_key)
        server.socket = tls.wrap_socket(server.socket, server_side=True)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.shutdown)
        endpoint = f"https://127.0.0.1:{server.server_port}/v1/dispatch"
        der = self.openssl("x509", "-in", str(self.tls_cert), "-outform", "DER")
        pin = wire.digest(der)
        signer, anchor = self.root / "prepaid-qualifier.key", self.root / "prepaid-qualifier.der"
        self.openssl("genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", str(signer))
        anchor.write_bytes(self.openssl("pkey", "-in", str(signer), "-pubout", "-outform", "DER"))
        now = datetime.now(timezone.utc)

        def timestamp(seconds):
            return (now + timedelta(seconds=seconds)).isoformat()

        evidence = dict(version=1, contract="orchestrix-inference-v1", provider=provider, model=model,
                        modelRevision="synthetic-prepaid-v1", funding="prepaid", endpoint=endpoint, certificateSha256=pin,
                        tlsRootDer=wire.encode(der), recipient=provider, location="outside", enforcement="bounded-charge-v1",
                        healthy=True, modelReady=True, assessmentSha256=wire.digest(b"synthetic prepaid"), localMemoryMiB=None,
                        maximumConcurrent=1, priceVersion="fixture-v1", currency="USD", maximumUsd=1, prepaidBalanceUsd=10,
                        inputBytes=65536, inputTokens=32000, outputTokens=4096, outputBytes=16000, verifiedAt=timestamp(-1),
                        statusExpiresAt=timestamp(240), expiresAt=timestamp(600), observations=[
                            dict(fixture=name, reviewVersion="fixture-v1", reviewedAt=timestamp(-2), latencyMs=15,
                                 totalTokens=34, passed=True) for name in ("boundary", "review")])
        payload = json.dumps(evidence).encode()
        signature = wire.p1363(self.openssl("dgst", "-sha256", "-sign", str(signer), data=payload))
        signed = self.root / "prepaid-evidence.json"
        signed.write_text(json.dumps(dict(version=1, algorithm="ES256", payload=wire.encode(payload),
                                          signature=wire.encode(signature))))
        config = dict(self.base_catalog, profile="qualified-inference", version=2, readPaths=[self.source_path],
                      writablePaths=[self.source_path], checks=["python-range-cases"],
                      pythonRangeCheck=dict(path=self.source_path, function=self.function,
                          cases=[dict(value=n, lower=-2, upper=4, expected=-2 <= n < 4) for n in (-3, -2, 0, 3, 4, 5)]))
        for key in ("jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected"):
            config.pop(key)
        config["gateways"] = dict(evidenceFiles=[str(signed)], runs=[
            dict(run=run, member=self.owner, task=self.source_task, revision=revision, mode="Build",
                 provider=provider, model=model, recipient=provider, qualificationSha256=wire.digest(payload),
                 funding=funding, role=role, maximumRunUsd=4, expiresAt=timestamp(590))
            for role in (None, "author", "author-revision", "review", "review-revision")])
        (self.root / "engineering.json").write_text(json.dumps(config))
        credential = wire.digest((provider + "\n" + endpoint + "\n" + pin).encode())
        env = {"CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY": str(anchor),
               "CONFLUXOR_GATEWAY_TOKEN_" + credential: json.dumps(
                   dict(provider=provider, endpoint=endpoint, certificateSha256=pin, token=token))}
        self.start_worker(engineering_env=env)
        self.addCleanup(self.stop)
        root = f"/api/v1/workspaces/{self.workspace}"
        path = f"{root}/backlog/{self.source_task}/runs/{run}"
        allowance = f"{root}/funding-allowances/{uuid.uuid4()}?funding={funding}&limitUsd=10&openingConsumedUsd=0"
        self.assertIn(self.api("PUT", allowance)[0], (401, 404))
        self.assertFalse(calls)
        self.assertEqual(204, self.api("PUT", allowance, subject="admin")[0])
        self.assertEqual(202, self.api("POST", path + "?mode=Build")[0])
        question = next(entry for entry in self.api("GET", root + "/questions")[1] if entry["run"] == run)
        self.assertEqual(204, self.api("POST", f"/api/v1/runs/{run}/clarification/answer",
                        dict(version=question["version"], scope=question["scope"], values=dict(acceptance="regression")))[0])
        for _ in range(150):
            status, job = self.api("GET", path)
            if status == 409:
                self.assertIsNone(job, "A changed run projection must withhold its response body.")
                time.sleep(0.1)
                continue
            if status != 200:
                raise self.http_failure("prepaid-run-poll", 200, status)
            if job["state"] in ("Completed", "Failed", "Interrupted", "Cancelled"):
                break
            time.sleep(0.1)
        else:
            self.fail("Prepaid run did not reach a terminal state within the polling budget.")
        self.assertEqual("Completed", job["state"], job["reason"])
        self.assertFalse(failures)
        graph = self.cli("run", "graph", self.source_task, run)
        self.assertEqual(graph, self.api("GET", path + "/graph")[1])
        stages = {stage["role"]: stage for stage in graph["stages"]}
        self.assertEqual([("author-v2", stages["author"]["dispatch"]), ("review-v2", stages["review"]["dispatch"])], calls)
        for role in ("author", "review"):
            stage = stages[role]
            self.assertEqual(funding, stage["funding"])
            debit, = (entry for entry in stage["resources"] if entry["scope"] == "Workspace" and entry["kind"] == "PrepaidDebit")
            self.assertEqual((1, 0, 0.25), (debit["reserved"], debit["held"], debit["actual"]))
        workspace = uuid.UUID(self.workspace).hex
        member = uuid.UUID(self.owner).hex
        closing = self.sql("orchestrix_test", f"""
            SELECT resource_kind, consumed, reserved FROM accounting.capacity_accounts
            WHERE scope=2 AND scope_id IN ('@workspace:{workspace}','{workspace}:{member}')
            ORDER BY resource_kind
            """).stdout.splitlines()
        self.assertCountEqual([(1, 0.5, 0), (11, 0.5, 0)], [
            (int(kind), float(consumed), float(reserved))
            for kind, consumed, reserved in (row.split("|") for row in closing)])


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([PrepaidHttps("test_prepaid_only")])
