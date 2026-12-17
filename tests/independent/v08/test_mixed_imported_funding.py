"""Exercise mixed qualified imported grants through the disposable PostgreSQL workflow."""
from datetime import datetime
import importlib.util
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import re
import ssl
import threading
import unittest
from unittest.mock import patch
import uuid

spec = importlib.util.spec_from_file_location("funded_fixture",
    Path(__file__).with_name("test_qualified_imported_funding.py"))
funded = importlib.util.module_from_spec(spec)
spec.loader.exec_module(funded)
local, journey, wire = funded.local, funded.journey, funded.wire


class MixedRuntime(funded.FundedRuntime):
    @classmethod
    def prepare(cls, case):
        with patch.object(funded, "DRIVER", funded.DRIVER.replace(
            "WorkspaceFundingScope(workspaceId), new(ResourceKind.MonetarySpend, \"USD\"), .1m",
            "WorkspaceFundingScope(workspaceId), new(ResourceKind.MonetarySpend, \"USD\"), .05m")):
            super().prepare(case)


class MixedImportedBuild(funded.FundedImportedBuild):
    Runtime = MixedRuntime
    test_subscription = None
    test_metered_monetary = None

    def test_mixed_revision_and_restart(self):
        self.exercise(revise=True)

    def accepting_sender(self, funding, provider, calls, failures):
        case = self
        metered = funding == "MeteredMonetary"
        route = "/v1/dedicated-metered" if metered else "/v1/dedicated-subscription"
        cert, key = self.local / "accepting.pem", self.local / "accepting.key"
        self.runtime.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=localhost",
                             "-addext", "subjectAltName=DNS:localhost", "-addext", "extendedKeyUsage=serverAuth",
                             "-keyout", str(key), "-out", str(cert))
        delayed = []

        class Sender(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_POST(self):
                try:
                    case.assertEqual(route, self.path)
                    case.assertEqual("Bearer qualified-fixture-token", self.headers["Authorization"])
                    size = int(self.headers["Content-Length"])
                    case.assertTrue(0 < size < 140000)
                    raw = self.rfile.read(size)
                    permit = json.loads(raw)
                    binding = permit["dispatchBinding"]
                    dispatch = permit["scope"]["dispatch"]
                    case.assertEqual((provider, local.MODEL, dispatch, 3 if metered else 1),
                                     (binding["provider"], binding["model"], binding["dispatch"], binding["funding"]))
                    case.assertEqual(0 if metered else 1, len(calls))
                    case.assertEqual(funded.AMOUNT if metered else 0, permit["reservedUsd"])
                    prompt = json.loads(permit["prompt"])
                    result = dict(version=3, policy=prompt["policy"])
                    if metered:
                        case.assertEqual("author-v3", prompt["stage"])
                        grant, = prompt["writable"]
                        result.update(baseRevision=prompt["baseRevision"], edits=[dict(path=local.SOURCE_PATH,
                            beforeSha256=grant["beforeSha256"], utf8=local.document(local.BEFORE.replace("lower <", "lower <=")))])
                    else:
                        case.assertEqual("review-v3", prompt["stage"])
                        result.update(diff=prompt["diff"], disposition="accept", findings=[])
                    usage = dict(inputTokens=500, outputTokens=160, cachedInputTokens=0,
                                 cacheWriteInputTokens=None, reasoningOutputTokens=None)
                    reply = dict(dispatch=dispatch, permitSha256=wire.digest(raw), status=0, text=json.dumps(result), usage=usage)
                    if metered:
                        reply["providerRequest"] = receipt = str(uuid.uuid4())
                        debit = dict(version=1, operation="finalize-dedicated-metered-debit", dispatch=binding,
                            permitSha256=reply["permitSha256"], terminalReceipt=receipt, outcome=0, inputTokens=500,
                            outputTokens=160, amount=.001, priceVersion=permit["priceVersion"], currency="USD")
                        out = Path(case.runtime.base_catalog["outputDirectory"])
                        delayed.append((out / (uuid.UUID(dispatch).hex + ".dedicated-metered-debit-inbox"),
                                        case.envelope(case.reconciler, json.dumps(debit).encode())))
                    body = json.dumps(reply).encode()
                    calls.append(dispatch)
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                except (AssertionError, KeyError, ValueError) as problem:
                    failures.append(type(problem).__name__)
                    self.send_error(400)

        server = ThreadingHTTPServer(("127.0.0.1", 0), Sender)
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.minimum_version = ssl.TLSVersion.TLSv1_3
        tls.load_cert_chain(cert, key)
        server.socket = tls.wrap_socket(server.socket, server_side=True)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return (f"https://localhost:{server.server_port}{route}",
                self.runtime.openssl("x509", "-in", str(cert), "-outform", "DER"),
                lambda: journey._local_policy(*delayed.pop()))

    def exercise(self, revise):
        runtime = self.runtime
        driver = runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"
        base = self.local
        peer = self.peer
        self.prepare_delivery_source()
        calls, failures = [], []
        author, reviewer = "fixture-metered", "fixture-subscription"
        sender = self.funded_recipient if revise else self.accepting_sender
        endpoint, root, debit = sender("MeteredMonetary", author, calls, failures)
        env, qualification, author_expiry = self.funded_qualification("MeteredMonetary", author, endpoint, root)
        author_key = base / "qualifier.pem"
        author_reconciler = self.reconciler
        reviewer_home = base / "reviewer"
        reviewer_home.mkdir(mode=0o700)
        with patch.object(self, "local", reviewer_home):
            endpoint, root, _ = sender("Subscription", reviewer, calls, failures)
            review_env, review_qualification, review_expiry = self.funded_qualification("Subscription", reviewer, endpoint, root)
        self.reconciler = author_reconciler
        review_envelope = json.loads(review_qualification.read_bytes())
        review_payload = local.base64.b64decode(review_envelope["payload"])
        review_qualification = reviewer_home / "shared-qualification.json"
        journey._local_policy(review_qualification, self.envelope(author_key, review_payload))
        model_file = Path(env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE"])
        models = json.loads(model_file.read_bytes())
        models["qualifications"] += json.loads(Path(review_env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE"])
                                                .read_bytes())["qualifications"]
        model_file = base / "mixed-models.json"
        env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_SHA256"] = journey._local_policy(model_file, models)
        env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE"] = str(model_file)
        env.update({key: value for key, value in review_env.items() if key.startswith("CONFLUXOR_GATEWAY_TOKEN_")})

        project_result = runtime.command("dotnet", str(driver), "project", str(runtime.port), runtime.workspace,
                                         runtime.owner, runtime.admin, data=runtime.password + "\n")
        project, = [line for line in project_result.stdout.splitlines() if re.fullmatch(r"[a-f0-9-]{36}", line)]
        connection, policy_id = str(uuid.uuid4()), str(uuid.uuid4())
        container = str(peer["repositoryId"])
        excluded = {"context", "jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected", "draftTarget", "includePriorDraftEvidence"}
        config = {key: value for key, value in runtime.base_catalog.items() if key not in excluded}
        config.update(profile="qualified-inference", version=2, checks=[], readPaths=[runtime.source_path],
                      writablePaths=[], gateways=dict(evidenceFiles=[str(qualification), str(review_qualification)],
                                                    runs=[], directIntents=True))
        catalog = base / "mixed-catalog.json"
        catalog_pin = journey._local_policy(catalog, config)
        checker = journey._BOUNDARY_CHECK.replace('exec(compile(source.read(), path, "exec"), namespace)',
            'exec(compile(source.read().split(bytes([96])*3)[1][7:], path, "exec"), namespace)')
        verification = dict(backend="docker", dockerExecutable=self.docker_path, dockerSocket=self.docker_socket,
                            dockerConfigDirectory=str(self.docker_config), image=journey._LOCAL_IMAGE,
                            checks={"python-boundaries": ["/usr/bin/python3", "-I", "-B", "-c", checker, local.SOURCE_PATH, "in_range"]},
                            containmentApproved=True, ownershipDirectory=str(base / "ownership"), engineId=self.engine_id)
        build = base / "mixed-build.json"
        build_pin = journey._local_policy(build, dict(version=3, catalog=catalog_pin, recipient=author,
            model=local.MODEL, funding="MeteredMonetary", maximumUsd=2 * funded.AMOUNT, reviewImportedBuild=True,
            writablePaths=[local.SOURCE_PATH], qualifiedEvidence=env.pop("qualificationDigest"),
            grantExpiresAt=min(author_expiry, review_expiry, key=datetime.fromisoformat), verification=verification,
            reviewer=dict(recipient=reviewer, model=local.MODEL, qualifiedEvidence=review_env["qualificationDigest"])))
        profiles = base / "mixed-profiles.json"
        profiles_pin = journey._local_policy(profiles, dict(version=1, policies=[dict(id=policy_id, workspace=runtime.workspace,
            project=project, repository=self.repo, sourceKind="remote-git", sourcePolicy=self.source_policy,
            executionPolicy=build_pin, principals=[runtime.owner], workSourceConnection=connection, workSourceContainer=container)]))
        fixture_file = base / "mixed-source-fixture.json"
        fixture_pin = journey._local_policy(fixture_file, dict(version=1, origin=peer["uri"],
            certificatePath=peer["cert"], certificateSha256=peer["pin"]))
        owner, repo = peer["repository"].split("/")
        source = dict(workspace=runtime.workspace, connectionId=connection, container=container, kind="github",
                      owner=owner, repository=repo, readers=[runtime.owner], freshnessMinutes=60,
                      credential="CONFLUXOR_WORK_SOURCE_TOKEN_QUALIFIED_FIXTURE")
        env.update({"CONFLUXOR_MANAGEMENT_" + key: value for key, value in dict(ENGINEERING_FILE=str(catalog),
            LOCAL_BUILD_FILE=str(build), LOCAL_BUILD_SHA256=build_pin, PROFILE_POLICY_FILE=str(profiles),
            PROFILE_POLICY_SHA256=profiles_pin, REMOTE_SOURCE_POLICY_DIR=str(base / "policies"),
            LOCAL_SOURCE_ARTIFACT_DIR=str(self.artifacts), WORK_SOURCE_FIXTURE_FILE=str(fixture_file),
            WORK_SOURCE_FIXTURE_SHA256=fixture_pin, WORK_SOURCES=json.dumps([source])).items()})
        env.update(FIXTURE_FUNDING="MeteredMonetary", FIXTURE_PROJECT=project, FIXTURE_POLICY=policy_id,
                   FIXTURE_OPERATION=str(uuid.uuid4()), HOME=str(runtime.root))
        env[source["credential"]] = Path(peer["workSourceCredential"]).read_text().strip()
        for key in ("PATH", "PGHOST", "PGPORT", "PGUSER", "PGDATABASE"):
            env[key] = runtime.env[key]

        def run(action, code):
            response = runtime.command("dotnet", str(driver), action, str(runtime.port), runtime.workspace, runtime.owner,
                                       runtime.admin, data=runtime.password + "\n", env=env, expected=None)
            diagnostics = [line for line in response.stdout.splitlines()
                           if "Fixture failed at " in line or "Unhandled exception" in line]
            if response.returncode != code:
                jobs = runtime.sql("orchestrix_test", "SELECT provider_id, split_part(work_reference, ':', 4), state, reason "
                    "FROM orchestration.scheduled_jobs ORDER BY enqueued_at, provider_id").stdout.strip()
                self.fail((action, "calls", len(calls), diagnostics, failures, jobs))
            return next((json.loads(line) for line in response.stdout.splitlines() if line.startswith("{")), None)

        run("execute", 73)
        self.assertEqual(1, len(calls))
        debit()
        exported = run("resume", 0)
        roles = ["author", "review"] + (["author-revision", "review-revision"] if revise else [])
        stages = {stage["Role"]: stage for stage in exported["Stages"]}
        self.assertIn("verify", stages)
        self.assertEqual(set(roles), {role for role, stage in stages.items() if role != "verify" and stage.get("Dispatch")})
        self.assertEqual(calls, [stages[role]["Dispatch"] for role in roles])
        for role, provider in zip(roles, [author, reviewer, author, reviewer]):
            stage = stages[role]
            self.assertEqual(provider, stage["Provider"])
            self.assertTrue(stage["TerminalConfirmed"])
            self.assertEqual(funded.AMOUNT if provider == author else 0, stage["MaximumUsd"])
            money = [row for row in stage["Resources"] if row["Kind"] == "MonetarySpend"]
            if provider == author:
                self.assertEqual(["Global", "Provider", "Workspace"], sorted(row["Scope"] for row in money))
                self.assertTrue(all((row["Reserved"], row["Held"], row["Actual"]) == (funded.AMOUNT, 0, .001) for row in money))
            else:
                self.assertFalse(money)
        self.assertEqual(exported["ExportDigest"], run("export", 0)["ExportDigest"])
        self.assertEqual(len(roles), len(calls))
        self.assertFalse(failures)


class FirstPassImportedBuild(MixedImportedBuild):
    test_mixed_revision_and_restart = None

    def test_mixed_first_pass_and_restart(self):
        self.exercise(revise=False)


if __name__ == "__main__":
    unittest.main(defaultTest=("MixedImportedBuild", "FirstPassImportedBuild"))
