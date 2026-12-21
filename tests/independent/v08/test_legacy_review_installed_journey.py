"""Join installed Host admission, legacy author adoption, review, verification and draft."""
import base64
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import ssl
import subprocess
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
    personal_mode = False
    # A real reviewer answers in minutes, not instantly. Variants below delay the
    # successor review beyond the CLI request deadline to expose client aborts.
    review_delay_seconds = 0
    engineering_poll_ms = None
    review_via_pump = False
    provider = qualified.PROVIDER
    model = qualified.MODEL
    funding = "local"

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
        runtime.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=localhost",
                        "-addext", "subjectAltName=DNS:localhost,IP:127.0.0.1", "-addext",
                        "extendedKeyUsage=serverAuth", "-keyout", str(key), "-out", str(cert))
        case = self

        class Recipient(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, *_):
                pass

            def do_POST(self):
                try:
                    if self.path != ("/v1/dedicated-subscription" if case.personal_mode else "/v1/dispatch"):
                        raise AssertionError("path")
                    if self.headers["Authorization"] != "Bearer qualified-fixture-token":
                        raise AssertionError("authorization")
                    size = int(self.headers["Content-Length"])
                    if not 0 < size <= 512 * 1024:
                        raise AssertionError("size")
                    raw = self.rfile.read(size)
                    if case.personal_mode and self.headers.get_content_type() == (
                            "application/vnd.confluxor.subscription-outcome+json"):
                        self.send_response(404)
                        self.send_header("Content-Length", "0")
                        self.end_headers()
                        return
                    request = json.loads(raw)
                    scope = request["scope"]
                    if scope["workspace"] != runtime.workspace or scope["member"] != runtime.owner:
                        raise AssertionError("scope")
                    provider = request["dispatchBinding"]["provider"] if case.personal_mode else request["provider"]
                    if provider != case.provider or request["model"] != case.model:
                        raise AssertionError("route")
                    prompt = json.loads(request["prompt"] if case.personal_mode else request["input"])
                    stage = prompt["stage"]
                    dispatch = scope["dispatch"]
                    if dispatch in [row["dispatch"] for row in calls]:
                        raise AssertionError("duplicate-dispatch")
                    source = case.artifacts / (prompt["baseRevision"] + ".source")
                    if not source.is_file() or hashlib.sha256(source.read_bytes()).hexdigest() != prompt["baseRevision"]:
                        raise AssertionError("sealed-source")
                    calls.append({"stage": stage, "dispatch": dispatch})
                    if stage == "review-v3" and not review_started.is_set():
                        review_started.set()
                        if not release_review.wait(60):
                            return
                        # The original Worker has stopped. A late response must not
                        # become a fabricated settlement in the successor.
                        return
                    if stage == "review-v3" and case.review_delay_seconds:
                        time.sleep(case.review_delay_seconds)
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
                    if case.personal_mode:
                        result = json.dumps(dict(dispatch=dispatch, permitSha256=wire.digest(raw), status=0,
                            text=json.dumps(response), usage=dict(inputTokens=500, outputTokens=160,
                                cachedInputTokens=0, cacheWriteInputTokens=None,
                                reasoningOutputTokens=None))).encode()
                    else:
                        result = json.dumps(dict(dispatch=dispatch, version=request["version"], model=case.model,
                            requestSha256=wire.digest(raw), funding=case.funding, priceVersion=request["priceVersion"],
                            currency="USD", actualUsd=0, text=json.dumps(response), inputTokens=500, outputTokens=160,
                            cachedInputTokens=0, cacheWriteInputTokens=None, reasoningOutputTokens=None)).encode()
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(result)))
                    self.end_headers()
                    self.wfile.write(result)
                except (AssertionError, KeyError, ValueError) as error:
                    failures.append(str(error) if isinstance(error, AssertionError) else type(error).__name__)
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
            gateways={"evidenceFiles": [] if self.personal_mode else [str(qualification)], "runs": [], "directIntents": True})
        if self.personal_mode:
            config["gateways"]["personalCatalogueEpoch"] = self.personal_selection["epoch"]
        catalog_pin = journey._local_policy(catalog, config)
        checker = journey._BOUNDARY_CHECK.replace(
            'exec(compile(source.read(), path, "exec"), namespace)',
            'exec(compile(source.read().split(bytes([96])*3)[1][7:], path, "exec"), namespace)')
        docker_config = self.docker_config
        ownership = self.local / "ownership"
        if self.personal_mode:
            profile_engineering = Path(self.personal_selection["identityDirectory"]) / "engineering"
            docker_config = profile_engineering / "docker-config"
            ownership = profile_engineering / "ownership"
            docker_config.mkdir(mode=0o700)
            ownership.mkdir(mode=0o700)
        build = self.local / "build.json"
        build_pin = journey._local_policy(build, dict(version=3, catalog=catalog_pin, recipient=self.provider,
            model=self.model, funding="Subscription" if self.personal_mode else "Local", maximumUsd=0, reviewImportedBuild=True,
            writablePaths=[qualified.SOURCE_PATH], qualifiedEvidence=self.personal_selection["epoch"] if self.personal_mode else env.pop("qualificationDigest"),
            grantExpiresAt=expiry, verification=dict(backend="docker", dockerExecutable=self.docker_path,
                dockerSocket=self.docker_socket, dockerConfigDirectory=str(docker_config),
                image=journey._LOCAL_IMAGE, checks={"python-boundaries": [
                    "/usr/bin/python3", "-I", "-B", "-c", checker, qualified.SOURCE_PATH, "in_range"]},
                containmentApproved=True, ownershipDirectory=str(ownership), engineId=self.engine_id)))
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
        if self.personal_mode:
            self.config.pop(prefix + "WORK_SOURCE_TLS_BACKEND")
            self.config["DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK"] = "1"
            self.personal_helper("probe")
        try:
            runtime.start_worker(engineering_env=self.config)
        except AssertionError:
            # Keep startup evidence outside the disposable fixture and source tree.
            import os
            retained = Path(os.environ["CONFLUXOR_QUALIFIED_FIXTURE_CUSTODY"]) / (
                "installed-legacy-startup-" + uuid.uuid4().hex + ".log")
            with retained.open("xb") as output:
                output.write((runtime.root / "worker.log").read_bytes())
            retained.chmod(0o600)
            print("Retained startup diagnostic:", retained, flush=True)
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
        if not review_started.wait(45 if self.personal_mode else 120):
            graph_status, graph = runtime.api("GET",
                f"/api/v1/workspaces/{runtime.workspace}/backlog/{task['id']}/runs/{old_intent['run']}/graph")
            self.fail("Original reviewer did not reach the synthetic recipient: " +
                json.dumps({"stages": [row["stage"] for row in calls], "recipientFailures": failures,
                    "workerAlive": runtime.worker is not None and runtime.worker.poll() is None,
                    "graphHttp": graph_status, "graphState": graph.get("state") if isinstance(graph, dict) else None,
                    "lifecycle": graph.get("lifecycle", {}).get("state") if isinstance(graph, dict) else None}))
        self.assertEqual(["author-v3", "review-v3"], [row["stage"] for row in calls])
        runtime.stop()
        release_review.set()
        original_dispatches = tuple(row["dispatch"] for row in calls)
        if self.personal_mode:
            self.install_personal_quarantine(original_dispatches[1])

        # Register a typed policy without changing the predecessor or its holds.
        stage = dict(scheduleToStartSeconds=90, startToCloseSeconds=30,
                     scheduleToCloseSeconds=130, heartbeatSeconds=2, maximumAttempts=2)
        stages = [dict(stage) for _ in range(9)]
        stages[5] = dict(stage, startToCloseSeconds=120, scheduleToCloseSeconds=220)
        stages[7] = dict(stage, startToCloseSeconds=120, scheduleToCloseSeconds=220)
        if self.personal_mode:
            stages[2] = dict(scheduleToStartSeconds=5, startToCloseSeconds=20,
                             scheduleToCloseSeconds=30, heartbeatSeconds=2, maximumAttempts=2)
        typed_policy = dict(old_policy, id=str(uuid.uuid4()), buildPolicy=dict(
            version=1, runSeconds=1800, approvalSeconds=600,
            maximumInputBytes=65536, maximumOutputTokensPerAttempt=4096,
            maximumOutputTokensPerRun=8192, maximumFinalOutputBytes=8192,
            maximumStreamBytes=131072, maximumRunUsd=0, maximumDailyUsd=0,
            maximumRevisionRounds=0, stages=stages))
        if self.personal_mode:
            self.typed_policy_id = typed_policy["id"]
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
        if self.personal_mode:
            self.prepare_initial_personal_grant(successor, successor_source, build, build_pin)
        if self.personal_mode:
            admitted_status, admitted_body, _ = self.result("run", "execute-intent", successor_op)
            self.assertEqual(202, admitted_status, admitted_body)
        else:
            self.cli("run", "execute-intent", successor_op, expected=202)
        self.assertEqual(original_dispatches, tuple(row["dispatch"] for row in calls))
        route = f"/api/v1/workspaces/{runtime.workspace}/backlog/{task['id']}/runs/{successor['run']}"
        adopted_status = runtime.api("POST", route + "/adopt-legacy-author", subject="owner")[0]
        self.assertEqual(200, adopted_status)
        self.assertEqual(200, runtime.api("POST", route + "/adopt-legacy-author", subject="owner")[0])
        self.assertEqual(original_dispatches, tuple(row["dispatch"] for row in calls))
        self.assertEqual(409, runtime.api("POST", route + "/renew-admitted-review?operation=" + str(uuid.uuid4()),
                                          subject="owner")[0],
                         "The installed API refuses renewal without a compatible admitted grant")

        # The successor resumes at independent review, then the installed
        # verifier materializes the candidate and native publisher creates a draft.
        runtime.stop()
        if self.personal_mode:
            self.calls_at_review_deadline = calls
            self.recover_expired_personal_review(successor, route, catalog)
            runtime.stop()
        self.config[prefix + "DISPATCH"] = "enabled"
        self.config[prefix + "PUBLICATION"] = "enabled"
        if self.personal_mode:
            self.assertEqual(self.personal_rotated_epoch,
                self.personal_helper("refresh-catalogue")["EpochSha256"])
        if self.engineering_poll_ms is not None:
            self.config[prefix + "POLL_MS"] = self.engineering_poll_ms
        runtime.start_worker(engineering_env=self.config)
        if self.review_via_pump:
            # The installed engineering pump dispatches the renewed review without a client request.
            continuation_status, continuation_state = 202, "pump"
        else:
            continuation_status, continuation_body, continuation_state = self.result(
                "run", "continue", task["id"], successor["run"])
        def review_settled():
            status, graph = runtime.api("GET", route + "/graph")
            return status == 200 and graph["stages"][1]["state"] == "Completed"
        try:
            self.wait(review_settled, "independent successor review", seconds=60 + self.review_delay_seconds)
        except AssertionError:
            graph_status, graph = runtime.api("GET", route + "/graph")
            review = graph["stages"][1] if graph_status == 200 else {}
            if self.review_delay_seconds:
                import os
                retained = Path(os.environ["CONFLUXOR_QUALIFIED_FIXTURE_CUSTODY"]) / (
                    "slow-review-worker-" + uuid.uuid4().hex + ".log")
                with retained.open("xb") as output:
                    output.write((runtime.root / "worker.log").read_bytes())
                retained.chmod(0o600)
                print("Retained slow review diagnostic:", retained, flush=True)
            self.fail(f"Successor review did not complete: continue HTTP {continuation_status}, "
                      f"review state {review.get('state')}, terminal {review.get('terminalConfirmed')}")
        self.assertIn(continuation_status, (200, 202), continuation_state)
        verification_status, verification_state = (202, "pump") if self.review_via_pump else \
            self.result("run", "continue", task["id"], successor["run"])[::2]
        if verification_status not in (200, 202):
            graph_status, graph = runtime.api("GET", route + "/graph")
            self.assertEqual(200, graph_status)
            self.assertEqual("Verifying", graph["lifecycle"]["state"])
            self.assertIn(graph["state"], ("Queued", "Leased"))
            if self.personal_mode:
                self.assertEqual("Leased", graph["state"], verification_state)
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


class PersonalLegacyReviewInstalledJourney(LegacyReviewInstalledJourney):
    personal_mode = True
    provider = "fixture-subscription"
    model = "fixture-model"
    funding = "Subscription"
    runtime_log_directory = "v02/v08-personal-legacy-review-installed-journey"

    def install_personal_quarantine(self, review_dispatch):
        runtime = self.runtime
        job = runtime.sql("orchestrix_test", "SELECT job_id FROM orchestration.scheduled_jobs "
            f"WHERE dispatch_id='{uuid.UUID(review_dispatch)}'").stdout.strip()
        self.assertRegex(job, r"^[0-9a-f-]{36}$")
        expired = runtime.sql("orchestrix_test", "UPDATE orchestration.scheduled_jobs "
            "SET lease_expires_at=clock_timestamp()-interval '1 second' "
            f"WHERE job_id='{uuid.UUID(job)}' AND state IN (3,4) AND claims=1 "
            "AND NOT terminal_confirmed AND lease_expires_at>clock_timestamp() "
            "RETURNING job_id").stdout.strip()
        self.assertEqual(job, expired, "Only the synthetic uncertain review lease may be aged for quarantine")
        seal = runtime.sql("orchestrix_test", "SELECT payload->'ProviderDispatch'->>'ReservationDigest' "
            "FROM orchestration.clarification_events "
            f"WHERE job_id='{uuid.UUID(job)}' AND event_kind=7 ORDER BY job_version DESC LIMIT 1").stdout.strip()
        self.assertRegex(seal, r"^[A-Fa-f0-9]{64}$")
        accounts = runtime.sql("orchestrix_test", "SELECT scope,account_id,capacity "
            "FROM accounting.capacity_accounts WHERE resource_kind=5 AND "
            f"(scope=0 OR scope=1 AND scope_id='{self.provider}') ORDER BY scope").stdout.strip().splitlines()
        self.assertEqual(2, len(accounts))
        global_scope, global_account, original = accounts[0].split("|")
        provider_scope, provider_account, provider_original = accounts[1].split("|")
        self.assertEqual(("0", "1", original), (global_scope, provider_scope, provider_original))
        plan = dict(version=1, owner=runtime.owner, workspace=runtime.workspace, provider=self.provider,
            operation=job, dispatch=review_dispatch, qualification=self.personal_selection["epoch"],
            evidenceSha256=seal.lower())
        quarantine = self.local / "qualification-quarantine.json"
        quarantine_pin = journey._local_policy(quarantine, plan)
        self.config["CONFLUXOR_MANAGEMENT_LOCAL_QUALIFICATION_QUARANTINE_FILE"] = str(quarantine)
        self.config["CONFLUXOR_MANAGEMENT_LOCAL_QUALIFICATION_QUARANTINE_SHA256"] = quarantine_pin
        output_policy = self.local / "personal-output.json"
        output_pin = journey._local_policy(output_policy, dict(version=2, owner=runtime.owner,
            workspace=runtime.workspace, provider=self.provider, globalAccount=global_account,
            providerAccount=provider_account, originalLimit=int(original), outputLimit=int(original) + 1024,
            maximumResponseTokens=1024, quarantines=[plan]))
        self.config["CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_OUTPUT_FILE"] = str(output_policy)
        self.config["CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_OUTPUT_SHA256"] = output_pin

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        personal_spec = importlib.util.spec_from_file_location("joined_personal_fixture",
            HERE / "test_personal_build_inflight_authority.py")
        personal = importlib.util.module_from_spec(personal_spec)
        personal_spec.loader.exec_module(personal)
        source = cls.Runtime.root / "personal-helper-source"
        source.mkdir(mode=0o700)
        (source / "PersonalHelper.csproj").write_text(qualified.DRIVER_PROJECT.replace(
            "@WORKER_PROJECT@", str(qualified.journey.ROOT / "src/Confluxor.Worker/Confluxor.Worker.csproj")))
        driver = personal.personal_catalogue_driver(typed=True, composite=True)
        profile_anchor = "capture, store, store, policies, registry, allowLocal: false, allowRemote: true);"
        assert driver.count(profile_anchor) == 1
        driver = driver.replace(profile_anchor,
            "capture, store, store, policies, registry, allowLocal: false, allowRemote: true, "
            "personalProfileDirectory: identityDirectory);")
        anchor = "var personalSelection = PersonalCatalogueSelection.ReadLaunch"
        assert driver.count(anchor) == 1
        driver = driver.replace(anchor, '''if (action == "refresh-catalogue")
{
    var refreshed = await ObserveCatalogue(personalPin);
    Console.WriteLine(JsonSerializer.Serialize(new { refreshed.EpochSha256 }));
    return 0;
}
''' + anchor)
        probe_anchor = 'Require(await recovery.ReconcileExecutionAsync(ct), "reconcile Docker verification");'
        assert driver.count(probe_anchor) == 1
        driver = driver.replace(probe_anchor, probe_anchor + '''
if (action == "probe")
{
    catalog.EnableIsolatedPersonalSourceFixture();
    var selectedRun = Environment.GetEnvironmentVariable("FIXTURE_RUN");
    var selected = selectedRun is null ? null : (await store.ReadCheckpointAsync(
        Guid.Parse(selectedRun), 0, ct)).Current?.Inputs.EngineeringIntent;
    Console.WriteLine(JsonSerializer.Serialize(new { ok = true,
        matchesAdmitted = selected is not null && catalog.MatchesAdmittedBuild(selected),
        invocationCurrent = selected is not null && catalog.IsIntentInvocationCurrent(selected) }));
    return 0;
}
''')
        (source / "Program.cs").write_text(driver)
        compiled = cls.Runtime.command("dotnet", "publish", str(source / "PersonalHelper.csproj"), "-c", "Release",
            "--no-self-contained", "--disable-build-servers", "-m:1", "-p:NuGetAudit=false",
            "-o", str(cls.Runtime.root / "personal-helper"), expected=None)
        assert compiled.returncode == 0, compiled.stdout[-4000:]

    def personal_helper(self, action):
        runtime = self.runtime
        result = runtime.command("dotnet", str(runtime.root / "personal-helper/Confluxor.Workflows.Tests.dll"),
            action, str(runtime.port), runtime.workspace, runtime.owner, runtime.admin,
            data=runtime.password + "\n", env={**runtime.env, "HOME": str(runtime.root),
                **self.personal_helper_env, **getattr(self, "config", {})}, expected=None)
        self.assertEqual(0, result.returncode, result.stdout[:1100] + " … " + result.stdout[-500:])
        return json.loads(next(line for line in reversed(result.stdout.splitlines()) if line.startswith("{")))

    def qualification(self, endpoint, der):
        runtime = self.runtime
        custody = self.local / "personal-provider-custody"
        custody.mkdir(mode=0o700)
        self.personal_helper_env = dict(FIXTURE_INSTALLATION=runtime.owner,
            FIXTURE_PROFILE="cx-joined-" + uuid.uuid4().hex[:8], FIXTURE_CUSTODY_DIR=str(custody),
            FIXTURE_PROVIDER=self.provider, FIXTURE_MODEL=self.model,
            FIXTURE_LISTENER_PEM=str(self.local / "recipient.pem"),
            FIXTURE_RECEIVER_PORT=endpoint.split(":")[2].split("/")[0],
            FIXTURE_DEPLOYMENT=runtime.owner, FIXTURE_ROTATED="0")
        self.personal_selection = self.personal_helper("observe")
        self.personal_helper_env["FIXTURE_RECEIVER_PIN"] = self.personal_selection["settingsPin"]
        receiver = Path(self.personal_selection["receiverDirectory"])
        self.previous_credential = json.loads((receiver / "personal-subscription-qualification.json").read_bytes())[
            "activatedCredentialSha256"]
        epoch_file = custody / "credential-epoch.json"
        env = dict(FIXTURE_DEPLOYMENT=runtime.owner,
            CONFLUXOR_MANAGEMENT_TEST_PERSONAL_CATALOGUE="enabled",
            CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_DIRECTORY=str(receiver),
            CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256=self.personal_selection["settingsPin"],
            CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_DIRECTORY=self.personal_selection["identityDirectory"],
            CONFLUXOR_MANAGEMENT_LOCAL_PROVIDER_EPOCH_FILE=str(epoch_file),
            CONFLUXOR_MANAGEMENT_LOCAL_PROVIDER_EPOCH_SHA256=wire.digest(epoch_file.read_bytes()),
            CONFLUXOR_MANAGEMENT_PROVIDER_CREDENTIAL_VERSIONS=str(custody / "versions.json"),
            CONFLUXOR_MANAGEMENT_PROVIDER_CREDENTIAL_DIRECTORY=str(custody))
        self.personal_expiry = datetime.now(timezone.utc) + timedelta(seconds=65)
        return env, None, self.personal_expiry.isoformat()

    def start_personal_worker(self):
        try:
            self.runtime.start_worker(engineering_env=self.config)
        except AssertionError:
            import os
            retained = Path(os.environ["CONFLUXOR_QUALIFIED_FIXTURE_CUSTODY"]) / (
                "installed-personal-restart-" + uuid.uuid4().hex + ".log")
            with retained.open("xb") as output:
                output.write((self.runtime.root / "worker.log").read_bytes())
            retained.chmod(0o600)
            print("Retained personal restart diagnostic:", retained, flush=True)
            raise

    def intent_identity(self, run):
        sql = ("SELECT concat_ws('|',operation_id,project_id,profile_id,profile_revision,"
               "task_id,task_revision,request_digest,execution_policy) "
               f"FROM orchestration.engineering_run_intents WHERE run_id='{uuid.UUID(run)}'")
        fields = self.runtime.sql("orchestrix_test", sql).stdout.strip().split("|")
        self.assertEqual(8, len(fields))
        identity = dict(zip(("operation", "project", "profile", "profileRevision", "task",
                             "taskRevision", "requestDigest", "executionPolicy"), fields))
        identity["profileRevision"] = int(identity["profileRevision"])
        return identity

    def prepare_initial_personal_grant(self, successor, source, build, pin):
        runtime = self.runtime
        # The first execution renewal reproduces the admitted pilot binding.
        wait = (self.personal_expiry - datetime.now(timezone.utc)).total_seconds() + 1
        if wait > 0:
            time.sleep(wait)
        runtime.stop()
        self.assertEqual(self.personal_selection["epoch"], self.personal_helper("refresh-catalogue")["EpochSha256"])
        identity = self.intent_identity(successor["run"])
        now = datetime.now(timezone.utc)
        renewal = dict(workspace=runtime.workspace, principal=runtime.owner, run=successor["run"],
                       sourceDigest=source["digest"], qualification=self.personal_selection["epoch"],
                       startsAt=now.isoformat(), expiresAt=(now + timedelta(minutes=8)).isoformat(),
                       **identity)
        inventory = self.local / "build-inventory.json"
        inventory_pin = journey._local_policy(inventory, dict(version=1,
            policies=[dict(file=str(build), sha256=pin, workspace=runtime.workspace)], executionRenewal=renewal))
        self.config["CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE"] = str(inventory)
        self.config["CONFLUXOR_MANAGEMENT_LOCAL_BUILD_SHA256"] = inventory_pin
        self.personal_inventory = inventory
        self.personal_renewal = renewal
        self.personal_helper_env.update(FIXTURE_PROJECT=identity["project"],
            FIXTURE_POLICY=self.typed_policy_id, FIXTURE_OPERATION=identity["operation"],
            FIXTURE_RUN=successor["run"])
        self.personal_helper("probe")
        self.start_personal_worker()

    def recover_expired_personal_review(self, successor, route, original_catalog):
        runtime = self.runtime
        sql = ("SELECT clock_timestamp()>updated_at+interval '30 seconds' "
               f"FROM orchestration.engineering_runs WHERE run_id='{uuid.UUID(successor['run'])}' "
               "AND stage=3 AND state=4")
        deadline = time.monotonic() + 45
        while time.monotonic() < deadline and runtime.sql("orchestrix_test", sql).stdout.strip() != "t":
            time.sleep(0.5)
        self.assertEqual("t", runtime.sql("orchestrix_test", sql).stdout.strip(),
                         "The admitted review deadline must expire without a child dispatch")
        self.assertEqual(2, len(self.calls_at_review_deadline))
        rotated = self.personal_helper("rotate-fixture")["EpochSha256"]
        self.assertNotEqual(self.personal_selection["epoch"], rotated)
        self.personal_rotated_epoch = rotated
        self.personal_helper_env["FIXTURE_ROTATED"] = "1"
        replacement_catalog = self.local / "catalog-rotated.json"
        previous = json.loads(original_catalog.read_bytes())
        previous["gateways"]["personalCatalogueEpoch"] = rotated
        pin = journey._local_policy(replacement_catalog, previous)
        self.config["CONFLUXOR_MANAGEMENT_ENGINEERING_FILE"] = str(replacement_catalog)
        self.config["CONFLUXOR_MANAGEMENT_LOCAL_PROVIDER_EPOCH_SHA256"] = wire.digest(Path(
            self.personal_helper_env["FIXTURE_CUSTODY_DIR"] + "/credential-epoch.json").read_bytes())
        admitted = runtime.sql("orchestrix_test", "SELECT payload->'Inputs'->'StageGraph'->>'QualifiedIntentGrant' "
            "FROM orchestration.clarification_events "
            f"WHERE job_id='{uuid.UUID(successor['run'])}' AND event_kind=5").stdout.strip()
        self.assertRegex(admitted, r"^[a-f0-9]{64}$")
        now = datetime.now(timezone.utc)
        renewal = dict(self.personal_renewal, qualification=rotated, startsAt=now.isoformat(),
            expiresAt=(now + timedelta(minutes=8)).isoformat(), admittedGrantRevision=admitted,
            continuity=dict(previousCatalogueFile=str(original_catalog),
                            previousCredentialSha256=self.previous_credential))
        next_inventory = self.local / "build-inventory-rotated.json"
        inventory_pin = journey._local_policy(next_inventory, dict(version=1,
            policies=[dict(file=str(self.local / "build.json"),
                           sha256=self.personal_renewal["executionPolicy"], workspace=runtime.workspace)],
            executionRenewal=renewal))
        self.config["CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE"] = str(next_inventory)
        self.config["CONFLUXOR_MANAGEMENT_LOCAL_BUILD_SHA256"] = inventory_pin
        self.assertEqual(rotated, self.personal_helper("refresh-catalogue")["EpochSha256"])
        self.personal_helper("probe")
        self.start_personal_worker()
        status, _ = runtime.api("POST", route + "/renew-admitted-review?operation=" + str(uuid.uuid4()),
                                subject="owner")
        self.assertEqual(200, status)
        self.assertTrue(self.personal_helper("probe")["matchesAdmitted"],
                        "The rotated catalogue must match the durable renewed admission")
        self.assertEqual(2, len(self.calls_at_review_deadline))



class PersonalSlowReviewInstalledJourney(PersonalLegacyReviewInstalledJourney):
    """The successor review answers after the CLI request deadline.

    The engineering pump is slowed so the CLI continuation dispatches the review.
    A client deadline must not cancel a committed provider dispatch or leave it
    uncertain; the review completes exactly once and the journey continues.
    """
    # Longer than the CLI's private-loopback header deadline, within the fixture's 20 s review stage.
    review_delay_seconds = 14
    engineering_poll_ms = "10000"
    runtime_log_directory = "v02/v08-personal-slow-review-installed-journey"


class PersonalSlowPumpReviewInstalledJourney(PersonalLegacyReviewInstalledJourney):
    """The installed pump, not a client request, dispatches a slow renewed review exactly once."""
    review_delay_seconds = 14
    review_via_pump = True
    runtime_log_directory = "v02/v08-personal-slow-pump-review-installed-journey"

def load_tests(loader, tests, pattern):
    suite = unittest.TestSuite()
    suite.addTests(loader.loadTestsFromTestCase(LegacyReviewInstalledJourney))
    suite.addTests(loader.loadTestsFromTestCase(PersonalLegacyReviewInstalledJourney))
    suite.addTests(loader.loadTestsFromTestCase(PersonalSlowReviewInstalledJourney))
    suite.addTests(loader.loadTestsFromTestCase(PersonalSlowPumpReviewInstalledJourney))
    return suite
