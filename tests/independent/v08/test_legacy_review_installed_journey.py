"""Join installed Host admission, legacy author adoption, review, verification and draft."""
import base64
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import hashlib
import importlib.util
import json
from pathlib import Path
import ssl
import threading
import time
import unittest
import uuid

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("qualified_base", HERE / "test_qualified_imported_runtime.py")
qualified = importlib.util.module_from_spec(spec)
spec.loader.exec_module(qualified)
journey = qualified.journey
wire = qualified.wire


class AdminOwnerDatabase(qualified.DockerDatabase):
    def jwt(self, subject):
        if subject != "owner":
            return super().jwt(subject)
        now = int(time.time())
        payload = {"iss": qualified.installed.ISSUER, "aud": qualified.installed.RESOURCE,
                   "sub": subject, "scope": qualified.installed.SCOPES + " workspace:admin",
                   "client_id": "fixture-cli", "iat": now - 2, "exp": now + 240}
        value = ".".join(qualified.installed.b64(json.dumps(item).encode())
                         for item in ({"alg": "RS256", "typ": "at+jwt", "kid": "local"}, payload))
        return value + "." + qualified.installed.b64(
            self.openssl("dgst", "-sha256", "-sign", str(self.signer), data=value.encode()))


class LegacyReviewInstalledJourney(qualified.QualifiedImportedRuntime):
    # The separate four-stage qualified fixture remains registered independently.
    test_import_revise_review_verify_and_export = None
    runtime_log_directory = "v02/v08-legacy-review-installed-journey"
    Runtime = AdminOwnerDatabase

    def qualification(self, endpoint, der):
        env, evidence, expiry = super().qualification(endpoint, der)
        envelope = json.loads(evidence.read_bytes())
        payload = json.loads(base64.b64decode(envelope["payload"]))
        # The original uncertain reviewer retains one slot; the successor must
        # have a separately qualified slot rather than releasing that hold.
        payload["maximumConcurrent"] = 2
        signed = json.dumps(payload).encode()
        signature = wire.p1363(self.runtime.openssl("dgst", "-sha256", "-sign",
            str(self.local / "qualifier.pem"), data=signed))
        evidence = self.local / "qualification-two-slots.json"
        journey._local_policy(evidence, dict(version=1, algorithm="ES256",
            payload=wire.encode(signed), signature=wire.encode(signature)))
        digest = wire.digest(signed)
        env["qualificationDigest"] = digest
        reviewed = Path(env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE"])
        review = json.loads(reviewed.read_bytes())
        review["qualifications"][0]["gatewayQualificationSha256"] = digest.lower()
        reviewed = self.local / "reviewed-model-two-slots.json"
        env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE"] = str(reviewed)
        env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_SHA256"] = journey._local_policy(reviewed, review)
        return env, evidence, expiry

    def recipient_for_adoption(self, calls, failures, review_started, release_review):
        runtime = self.runtime
        cert, key = self.local / "recipient.pem", self.local / "recipient.key"
        runtime.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=127.0.0.1",
                        "-addext", "subjectAltName=IP:127.0.0.1", "-keyout", str(key), "-out", str(cert))
        case = self

        class Recipient(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, *_):
                pass

            def do_POST(self):
                try:
                    assert self.path == "/v1/dispatch"
                    assert self.headers["Authorization"] == "Bearer qualified-fixture-token"
                    size = int(self.headers["Content-Length"])
                    assert 0 < size <= 512 * 1024
                    raw = self.rfile.read(size)
                    request = json.loads(raw)
                    scope = request["scope"]
                    assert scope["workspace"] == runtime.workspace and scope["member"] == runtime.owner
                    assert request["provider"] == qualified.PROVIDER and request["model"] == qualified.MODEL
                    prompt = json.loads(request["input"])
                    stage = prompt["stage"]
                    dispatch = scope["dispatch"]
                    assert dispatch not in [row["dispatch"] for row in calls]
                    source = case.artifacts / (prompt["baseRevision"] + ".source")
                    assert source.is_file() and hashlib.sha256(source.read_bytes()).hexdigest() == prompt["baseRevision"]
                    calls.append({"stage": stage, "dispatch": dispatch})
                    if stage == "review-v3" and not review_started.is_set():
                        review_started.set()
                        if not release_review.wait(60):
                            return
                        # The original Worker has stopped. A late response must not
                        # become a fabricated settlement in the successor.
                        return
                    response = {"version": 3, "policy": prompt["policy"]}
                    if stage == "author-v3":
                        grant, = prompt["writable"]
                        response.update(baseRevision=prompt["baseRevision"], edits=[{
                            "path": qualified.SOURCE_PATH, "beforeSha256": grant["beforeSha256"],
                            "utf8": qualified.document(qualified.BEFORE.replace("lower <", "lower <="))}])
                    elif stage == "review-v3":
                        response.update(diff=prompt["diff"], disposition="accept", findings=[])
                    else:
                        raise AssertionError("Unexpected stage")
                    result = json.dumps(dict(dispatch=dispatch, version=request["version"], model=qualified.MODEL,
                        requestSha256=wire.digest(raw), funding="local", priceVersion=request["priceVersion"],
                        currency="USD", actualUsd=0, text=json.dumps(response), inputTokens=500, outputTokens=160,
                        cachedInputTokens=0, cacheWriteInputTokens=None, reasoningOutputTokens=None)).encode()
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(result)))
                    self.end_headers()
                    self.wfile.write(result)
                except (AssertionError, KeyError, ValueError) as error:
                    failures.append(type(error).__name__)
                    self.send_error(400)
                except (BrokenPipeError, ConnectionResetError):
                    pass

        server = ThreadingHTTPServer(("127.0.0.1", 0), Recipient)
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.load_cert_chain(cert, key)
        server.socket = tls.wrap_socket(server.socket, server_side=True)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return f"https://127.0.0.1:{server.server_port}/v1/dispatch", runtime.openssl(
            "x509", "-in", str(cert), "-outform", "DER")

    def test_joined_installed_review_only_successor(self):
        runtime = self.runtime
        driver = runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"
        project_result = runtime.command("dotnet", str(driver), "project", str(runtime.port),
                                         runtime.workspace, runtime.owner, runtime.admin,
                                         data=runtime.password + "\n", expected=None)
        self.assertEqual(0, project_result.returncode)
        project = str(uuid.UUID(project_result.stdout.strip()))
        runtime.command("dotnet", str(runtime.seed), "routes", *runtime.seed_args, runtime.source_task,
                        data=runtime.password + "\n")
        self.prepare_delivery_source()
        peer = self.peer
        calls, failures = [], []
        review_started, release_review = threading.Event(), threading.Event()
        endpoint, der = self.recipient_for_adoption(calls, failures, review_started, release_review)
        env, qualification, expiry = self.qualification(endpoint, der)
        connection = str(uuid.uuid4())
        container = str(peer["repositoryId"])
        catalog = self.local / "catalog.json"
        config = {key: value for key, value in runtime.base_catalog.items()
                  if key not in {"context", "jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected",
                                 "includePriorDraftEvidence"}}
        config.update(profile="qualified-inference", version=2, repository=self.repo, checks=[],
            readPaths=[runtime.source_path], writablePaths=[],
            draftTarget={"repositoryId": str(peer["repositoryId"]), "repository": peer["repository"],
                         "targetBranch": "main", "reviewers": [runtime.owner]},
            gateways={"evidenceFiles": [str(qualification)], "runs": [], "directIntents": True})
        catalog_pin = journey._local_policy(catalog, config)
        checker = journey._BOUNDARY_CHECK.replace(
            'exec(compile(source.read(), path, "exec"), namespace)',
            'exec(compile(source.read().split(bytes([96])*3)[1][7:], path, "exec"), namespace)')
        build = self.local / "build.json"
        build_pin = journey._local_policy(build, dict(version=3, catalog=catalog_pin, recipient=qualified.PROVIDER,
            model=qualified.MODEL, funding="Local", maximumUsd=0, reviewImportedBuild=True,
            writablePaths=[qualified.SOURCE_PATH], qualifiedEvidence=env.pop("qualificationDigest"),
            grantExpiresAt=expiry, verification=dict(backend="docker", dockerExecutable=self.docker_path,
                dockerSocket=self.docker_socket, dockerConfigDirectory=str(self.docker_config),
                image=journey._LOCAL_IMAGE, checks={"python-boundaries": [
                    "/usr/bin/python3", "-I", "-B", "-c", checker, qualified.SOURCE_PATH, "in_range"]},
                containmentApproved=True, ownershipDirectory=str(self.local / "ownership"), engineId=self.engine_id)))
        old_policy = dict(id=str(uuid.uuid4()), workspace=runtime.workspace, project=project,
            repository=self.repo, sourceKind="remote-git", sourcePolicy=self.source_policy,
            executionPolicy=build_pin, principals=[runtime.owner],
            workSourceConnection=connection, workSourceContainer=container)
        profiles_file = self.local / "profiles.json"
        profiles_pin = journey._local_policy(profiles_file, dict(version=1, policies=[old_policy]))
        source_fixture = self.local / "source-fixture.json"
        source_fixture_pin = journey._local_policy(source_fixture, dict(version=1, origin=peer["uri"],
            certificatePath=peer["cert"], certificateSha256=peer["pin"]))
        owner, repo = peer["repository"].split("/")
        source = dict(workspace=runtime.workspace, connectionId=connection, container=container, kind="github",
            owner=owner, repository=repo, readers=[runtime.owner], freshnessMinutes=60,
            credential="CONFLUXOR_WORK_SOURCE_TOKEN_JOINED_FIXTURE")
        publish = self.local / "publish.json"
        publication_pin = journey._local_policy(publish, dict(version=1, workspace=runtime.workspace,
            repositoryKey=self.repo, repositoryId=str(peer["repositoryId"]), repository=peer["repository"],
            targetBranch="main", apiTransport="classical", apiCredentialFile=peer["publicationApiCredential"],
            gitTransport="https-classical", gitHttpsCredentialFile=peer["publicationGitCredential"],
            gitHttpsPublicKeyPin=peer["gitPublicKeyPin"], ssh=None, branchContinuationApproved=True,
            remoteBuildsOnly=True, fixture=dict(origin=peer["uri"], certificatePath=peer["cert"],
                certificateSha256=peer["pin"])))
        prefix = "CONFLUXOR_MANAGEMENT_"
        self.config = {prefix + key: value for key, value in dict(ENGINEERING_FILE=str(catalog),
            ENGINEERING_PROJECTS="personal-and-shared",
            LOCAL_BUILD_FILE=str(build), LOCAL_BUILD_SHA256=build_pin,
            PROFILE_POLICY_FILE=str(profiles_file), PROFILE_POLICY_SHA256=profiles_pin,
            REMOTE_SOURCE_POLICY_DIR=str(self.local / "policies"),
            LOCAL_SOURCE_ARTIFACT_DIR=str(self.artifacts),
            WORK_SOURCE_FIXTURE_FILE=str(source_fixture), WORK_SOURCE_FIXTURE_SHA256=source_fixture_pin,
            WORK_SOURCES=json.dumps([source]), WORK_SOURCE_TLS_BACKEND="platform",
            GITHUB_PUBLICATION_FILE=str(publish), GITHUB_PUBLICATION_SHA256=publication_pin,
            PUBLICATION="disabled").items()}
        self.config.update(env)
        self.config[prefix + "GOVERNANCE_DEPLOYMENT_ID"] = env["FIXTURE_DEPLOYMENT"]
        self.config[source["credential"]] = Path(peer["workSourceCredential"]).read_text().strip()
        try:
            runtime.start_worker(engineering_env=self.config)
        except AssertionError:
            # Keep startup evidence outside the disposable fixture and source tree.
            import os
            retained = Path(os.environ["CONFLUXOR_QUALIFIED_FIXTURE_CUSTODY"]) / "installed-legacy-startup.log"
            with retained.open("xb") as output:
                output.write((runtime.root / "worker.log").read_bytes())
            retained.chmod(0o600)
            raise
        checkpoint = self.cli("source", "status", connection, container, subject="admin")
        route = f"/api/v1/workspaces/{runtime.workspace}/work-sources/{connection}"
        status, _ = runtime.api("PUT", f"{route}/mapping?container={container}&account=42"
            f"&verifiedPrincipal={runtime.owner}&version={checkpoint['version']}", subject="admin")
        self.assertIn(status, (200, 201, 204))
        self.assertEqual({"more": False, "unavailable": False},
            self.cli("source", "sync", connection, container, subject="admin"))
        task, = [item for item in self.cli("task", "list")
                 if (item.get("source") or {}).get("connection") == connection]
        old_profile = self.cli("project", "save-profile", project, "new", "0", "Legacy author",
            old_policy["id"], str(uuid.uuid4()), expected=201)["id"]
        old_op = str(uuid.uuid4())
        old_intent = self.cli("run", "intent", project, old_profile, "1", "Build", old_op,
            "task", task["id"], task["revision"], expected=201)
        capture_status, old_source, _ = self.result("run", "capture-source", old_op, old_intent["run"])
        self.assertEqual(200, capture_status, str(old_source.get("reason") if isinstance(old_source, dict) else type(old_source).__name__))
        sealed_bytes = (self.artifacts / (old_source["digest"] + ".source")).read_bytes()
        self.assertEqual(old_source["digest"], hashlib.sha256(sealed_bytes).hexdigest())
        sealed = json.loads(sealed_bytes)
        self.assertEqual((peer["commit"], peer["tree"]),
                         (sealed["remote"]["commit"], sealed["remote"]["tree"]))
        self.assertEqual(qualified.document(qualified.BEFORE),
                         base64.b64decode(sealed["files"][0]["content"]).decode())
        self.start(old_op, "owner")
        self.assertTrue(review_started.wait(120), "Original reviewer never reached the synthetic recipient")
        self.assertEqual(["author-v3", "review-v3"], [row["stage"] for row in calls])
        runtime.stop()
        release_review.set()
        original_dispatches = tuple(row["dispatch"] for row in calls)

        # Register a typed policy without changing the predecessor or its holds.
        stage = dict(scheduleToStartSeconds=90, startToCloseSeconds=30,
                     scheduleToCloseSeconds=130, heartbeatSeconds=2, maximumAttempts=2)
        stages = [dict(stage) for _ in range(9)]
        stages[5] = dict(stage, startToCloseSeconds=120, scheduleToCloseSeconds=220)
        stages[7] = dict(stage, startToCloseSeconds=120, scheduleToCloseSeconds=220)
        typed_policy = dict(old_policy, id=str(uuid.uuid4()), buildPolicy=dict(
            version=1, runSeconds=1800, approvalSeconds=600,
            maximumInputBytes=65536, maximumOutputTokensPerAttempt=4096,
            maximumOutputTokensPerRun=8192, maximumFinalOutputBytes=8192,
            maximumStreamBytes=131072, maximumRunUsd=0, maximumDailyUsd=0,
            maximumRevisionRounds=0, stages=stages))
        typed_file = self.local / "typed-profiles.json"
        typed_pin = journey._local_policy(typed_file, dict(version=1, policies=[old_policy, typed_policy]))
        self.config[prefix + "PROFILE_POLICY_FILE"] = str(typed_file)
        self.config[prefix + "PROFILE_POLICY_SHA256"] = typed_pin
        self.config[prefix + "DISPATCH"] = "disabled"
        runtime.start_worker(engineering_env=self.config)
        successor_profile = self.cli("project", "save-profile", project, "new", "0", "Typed successor",
            typed_policy["id"], str(uuid.uuid4()), expected=201)["id"]
        successor_op = str(uuid.uuid4())
        successor = self.cli("run", "intent", project, successor_profile, "1", "Build", successor_op,
            "task", task["id"], task["revision"], "--supersedes", old_intent["run"], expected=201)
        successor_source = self.begin(successor_op, successor, "owner")
        successor_bytes = (self.artifacts / (successor_source["digest"] + ".source")).read_bytes()
        self.assertEqual(successor_source["digest"], hashlib.sha256(successor_bytes).hexdigest())
        self.assertEqual(sealed["remote"], json.loads(successor_bytes)["remote"])
        self.cli("run", "execute-intent", successor_op, expected=202)
        self.assertEqual(original_dispatches, tuple(row["dispatch"] for row in calls))
        route = f"/api/v1/workspaces/{runtime.workspace}/backlog/{task['id']}/runs/{successor['run']}"
        adopted_status = runtime.api("POST", route + "/adopt-legacy-author", subject="owner")[0]
        self.assertEqual(200, adopted_status)
        self.assertEqual(200, runtime.api("POST", route + "/adopt-legacy-author", subject="owner")[0])
        self.assertEqual(original_dispatches, tuple(row["dispatch"] for row in calls))

        # The successor resumes at independent review, then the installed
        # verifier materializes the candidate and native publisher creates a draft.
        runtime.stop()
        self.config[prefix + "DISPATCH"] = "enabled"
        self.config[prefix + "PUBLICATION"] = "enabled"
        runtime.start_worker(engineering_env=self.config)
        continuation_status, _, continuation_state = self.result("run", "continue", task["id"], successor["run"])
        self.assertIn(continuation_status, (200, 202), continuation_state)
        def review_settled():
            status, graph = runtime.api("GET", route + "/graph")
            return status == 200 and graph["stages"][1]["state"] == "Completed"
        self.wait(review_settled, "independent successor review", seconds=60)
        verification_status, _, verification_state = self.result("run", "continue", task["id"], successor["run"])
        if verification_status not in (200, 202):
            graph_status, graph = runtime.api("GET", route + "/graph")
            self.assertEqual(200, graph_status)
            self.assertEqual("Verifying", graph["lifecycle"]["state"])
            self.assertEqual("Leased", graph["state"])
        def reviewed():
            status, data, _ = self.result("candidate", "show", task["id"], successor["run"])
            return data if status == 200 else None
        self.wait(reviewed, "successor review and Docker verification", seconds=90)
        self.assertEqual(["author-v3", "review-v3", "review-v3"], [row["stage"] for row in calls])
        self.assertNotEqual(original_dispatches[1], calls[2]["dispatch"])
        self.assertFalse(failures)
        manifest = self.draft(successor, "owner")
        digest = manifest["digest"]
        published = self.cli("candidate", "publish", task["id"], successor["run"], digest)
        self.assertEqual("Published", published["state"])
        self.assertEqual(1, len(json.loads(Path(peer["pulls"]).read_bytes())))
        self.assertEqual(1, int(runtime.sql("orchestrix_test", "SELECT count(*) FROM orchestration.draft_publication_events "
            f"WHERE digest='{digest}' AND has_receipt").stdout.strip()))
        original_graph_status, original_graph = runtime.api("GET",
            f"/api/v1/workspaces/{runtime.workspace}/backlog/{task['id']}/runs/{old_intent['run']}/graph")
        self.assertEqual(200, original_graph_status)
        original_review = original_graph["stages"][1]
        self.assertEqual("ReconciliationRequired", original_review["state"])
        self.assertFalse(original_review["terminalConfirmed"])
        self.assertTrue(any(row["kind"] == "OutputTokens" and row["held"] > 0 and row["actual"] is None
                            for row in original_review["resources"]))


def load_tests(loader, tests, pattern):
    return loader.loadTestsFromTestCase(LegacyReviewInstalledJourney)
