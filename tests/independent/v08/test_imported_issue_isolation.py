"""Keep imported issues apart, and refuse a draft whose issue or code changed after the review."""
import base64
from contextlib import closing
import hashlib
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import importlib.util
import json
from pathlib import Path
import ssl
import threading
import unittest
from unittest.mock import patch
import uuid

HERE = Path(__file__).resolve().parent
_SPEC = importlib.util.spec_from_file_location("issue_isolation_base", HERE / "test_qualified_imported_runtime.py")
qualified = importlib.util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(qualified)
journey, wire = qualified.journey, qualified.wire

CREDENTIAL = "CONFLUXOR_WORK_SOURCE_TOKEN_ISOLATION"
FIXED = qualified.BEFORE.replace("lower <", "lower <=")


def several_issues(text):
    """Return the fake GitHub's own source, changed only to serve every issue listed in its state."""
    for old, new in (
            ("def setup():\n", "def issues(state):\n    return [issue(state) | row for row in state.get('issues', [{}])]\n\n\n"
                               "def setup():\n"),
            ('path == root + "/issues/7" and not query:\n                    self.json_response(200, issue(state))',
             'path in {f"{root}/issues/{row[\'number\']}" for row in issues(state)} and not query:\n'
             '                    self.json_response(200, next(row for row in issues(state)\n'
             '                        if path == f"{root}/issues/{row[\'number\']}"))'),
            ("self.json_response(200, [issue(state)])", "self.json_response(200, issues(state))")):
        assert text.count(old) == 1, old
        text = text.replace(old, new)
    return text


class ImportedIssueIsolation(qualified.QualifiedImportedRuntime):
    # Reuse only the disposable database, Worker, CLI and Git source of the qualified fixture.
    test_import_revise_review_verify_and_export = None
    runtime_log_directory = "v02/v08-imported-issue-isolation"

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        f = cls.Runtime
        f.command("dotnet", str(f.seed), "global-compute", *f.seed_args, data=f.password + "\n")
        f.command("dotnet", str(f.seed), "routes", *f.seed_args, f.source_task, data=f.password + "\n")

    def start_scm(self, directory, *configuration):
        copy = directory / "remote_scm_fixture.py"
        copy.write_text(several_issues(journey._REMOTE_SCM_FIXTURE.read_text()))
        with patch.object(journey, "_REMOTE_SCM_FIXTURE", copy):
            return super().start_scm(directory, *configuration)

    @staticmethod
    def note(name):
        return f"Interval note for issue {name}."

    def issue_row(self, name, text=None, minute=0):
        index = ord(name) - ord("A")
        return {"id": 4100 + index, "number": 41 + index, "title": f"Correct the interval, issue {name}",
                "body": text or f"Include the lower endpoint. Add this line: {self.note(name)}",
                "updated_at": f"2026-01-01T12:{minute:02d}:00Z"}

    def recipient(self, calls, failures):
        """Serve a synthetic author and reviewer that write each issue's own note."""
        case, f = self, self.runtime
        cert, key = self.local / "recipient.pem", self.local / "recipient.key"
        f.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=127.0.0.1",
                  "-addext", "subjectAltName=IP:127.0.0.1", "-keyout", str(key), "-out", str(cert))

        class Recipient(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, *_):
                pass

            def do_POST(self):
                try:
                    raw = self.rfile.read(int(self.headers["Content-Length"]))
                    request = json.loads(raw)
                    prompt, scope = json.loads(request["input"]), request["scope"]
                    name = next(name for name in case.names if case.note(name) in request["input"])
                    calls.append({"issue": name, "task": scope["task"], "stage": prompt["stage"], "input": request["input"]})
                    answer = dict(version=3, policy=prompt["policy"])
                    if prompt["stage"] == "author-v3":
                        grant, = prompt["writable"]
                        answer.update(baseRevision=prompt["baseRevision"], edits=[dict(path=qualified.SOURCE_PATH,
                            beforeSha256=grant["beforeSha256"],
                            utf8=qualified.document(FIXED) + "\n" + case.note(name) + "\n")])
                    else:
                        answer.update(diff=prompt["diff"], disposition="accept", findings=[])
                    result = json.dumps(dict(dispatch=scope["dispatch"], version=request["version"], model=qualified.MODEL,
                        requestSha256=wire.digest(raw), funding="local", priceVersion=request["priceVersion"],
                        currency="USD", actualUsd=0, text=json.dumps(answer), inputTokens=500, outputTokens=160,
                        cachedInputTokens=0, cacheWriteInputTokens=None, reasoningOutputTokens=None)).encode()
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(result)))
                    self.end_headers()
                    self.wfile.write(result)
                except (KeyError, ValueError, StopIteration) as failure:
                    failures.append(type(failure).__name__)
                    self.send_error(400)

        server = ThreadingHTTPServer(("127.0.0.1", 0), Recipient)
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.load_cert_chain(cert, key)
        server.socket = tls.wrap_socket(server.socket, server_side=True)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return f"https://127.0.0.1:{server.server_port}/v1/dispatch", f.openssl(
            "x509", "-in", str(cert), "-outform", "DER")

    def import_issues(self, *names):
        """Start one Worker that builds, reviews and publishes, then import the named issues from one source."""
        f, peer, prefix = self.runtime, self.peer, "CONFLUXOR_MANAGEMENT_"
        self.names, self.calls, self.failures = names, [], []
        self.addCleanup(lambda: self.assertEqual([], self.failures))
        f.start_worker(engineering_env={prefix + "ENGINEERING_PROJECTS": "personal-and-shared"})
        self.project = self.cli("project", "create", "personal", "Issue isolation", str(uuid.uuid4()), expected=201)["id"]
        f.stop()
        self.prepare_delivery_source()
        self.state(issues=[self.issue_row(name) for name in names])
        endpoint, der = self.recipient(self.calls, self.failures)
        env, qualification, expiry = self.qualification(endpoint, der)
        self.connection, self.container = str(uuid.uuid4()), str(peer["repositoryId"])
        excluded = {"context", "jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected", "includePriorDraftEvidence"}
        catalog = self.local / "catalog.json"
        catalog_pin = journey._local_policy(catalog, {key: value for key, value in f.base_catalog.items()
            if key not in excluded} | dict(profile="qualified-inference", version=2, repository=self.repo, checks=[],
                readPaths=[f.source_path], writablePaths=[],
                draftTarget={"repositoryId": self.container, "repository": peer["repository"],
                             "targetBranch": "main", "reviewers": [f.owner]},
                gateways={"evidenceFiles": [str(qualification)], "runs": [], "directIntents": True}))
        checker = journey._BOUNDARY_CHECK.replace('exec(compile(source.read(), path, "exec"), namespace)',
            'exec(compile(source.read().split(bytes([96])*3)[1][7:], path, "exec"), namespace)')
        build = self.local / "build.json"
        build_pin = journey._local_policy(build, dict(version=3, catalog=catalog_pin, recipient=qualified.PROVIDER,
            model=qualified.MODEL, funding="Local", maximumUsd=0, reviewImportedBuild=True,
            writablePaths=[qualified.SOURCE_PATH], qualifiedEvidence=env.pop("qualificationDigest"), grantExpiresAt=expiry,
            verification=dict(backend="docker", dockerExecutable=self.docker_path, dockerSocket=self.docker_socket,
                dockerConfigDirectory=str(self.docker_config), image=journey._LOCAL_IMAGE,
                checks={"python-boundaries": ["/usr/bin/python3", "-I", "-B", "-c", checker, qualified.SOURCE_PATH, "in_range"]},
                containmentApproved=True, ownershipDirectory=str(self.local / "ownership"), engineId=self.engine_id)))
        stage = dict(scheduleToStartSeconds=90, startToCloseSeconds=30, scheduleToCloseSeconds=130,
                     heartbeatSeconds=2, maximumAttempts=2)
        stages = [stage] * 9
        for slow in (5, 7):
            stages[slow] = dict(stage, startToCloseSeconds=120, scheduleToCloseSeconds=220)
        policy = dict(id=str(uuid.uuid4()), workspace=f.workspace, project=self.project, repository=self.repo,
            sourceKind="remote-git", sourcePolicy=self.source_policy, executionPolicy=build_pin, principals=[f.owner],
            workSourceConnection=self.connection, workSourceContainer=self.container,
            buildPolicy=dict(version=1, runSeconds=1800, approvalSeconds=600, maximumInputBytes=65536,
                maximumOutputTokensPerAttempt=4096, maximumOutputTokensPerRun=8192, maximumFinalOutputBytes=8192,
                maximumStreamBytes=131072, maximumRunUsd=0, maximumDailyUsd=0, maximumRevisionRounds=0, stages=stages))
        profiles = self.local / "profiles.json"
        profiles_pin = journey._local_policy(profiles, dict(version=1, policies=[policy]))
        fixture = self.local / "source-fixture.json"
        tls = dict(origin=peer["uri"], certificatePath=peer["cert"], certificateSha256=peer["pin"])
        fixture_pin = journey._local_policy(fixture, dict(version=1, **tls))
        publish = self.local / "publish.json"
        publish_pin = journey._local_policy(publish, dict(version=1, workspace=f.workspace, repositoryKey=self.repo,
            repositoryId=self.container, repository=peer["repository"], targetBranch="main", apiTransport="classical",
            apiCredentialFile=peer["publicationApiCredential"], gitTransport="https-classical",
            gitHttpsCredentialFile=peer["publicationGitCredential"], gitHttpsPublicKeyPin=peer["gitPublicKeyPin"],
            ssh=None, branchContinuationApproved=True, remoteBuildsOnly=True, fixture=tls))
        owner, repository = peer["repository"].split("/")
        source = dict(workspace=f.workspace, connectionId=self.connection, container=self.container, kind="github",
                      owner=owner, repository=repository, readers=[f.owner], freshnessMinutes=60, credential=CREDENTIAL)
        self.config = env | {prefix + key: value for key, value in dict(ENGINEERING_FILE=str(catalog),
            ENGINEERING_PROJECTS="personal-and-shared", LOCAL_BUILD_FILE=str(build), LOCAL_BUILD_SHA256=build_pin,
            PROFILE_POLICY_FILE=str(profiles), PROFILE_POLICY_SHA256=profiles_pin,
            REMOTE_SOURCE_POLICY_DIR=str(self.local / "policies"), LOCAL_SOURCE_ARTIFACT_DIR=str(self.artifacts),
            WORK_SOURCE_FIXTURE_FILE=str(fixture), WORK_SOURCE_FIXTURE_SHA256=fixture_pin,
            WORK_SOURCES=json.dumps([source]), WORK_SOURCE_TLS_BACKEND="platform", DISPATCH="enabled",
            GITHUB_PUBLICATION_FILE=str(publish), GITHUB_PUBLICATION_SHA256=publish_pin, PUBLICATION="enabled",
            GOVERNANCE_DEPLOYMENT_ID=env["FIXTURE_DEPLOYMENT"]).items()} | {
            CREDENTIAL: Path(peer["workSourceCredential"]).read_text().strip()}
        f.start_worker(engineering_env=self.config)
        checkpoint = self.cli("source", "status", self.connection, self.container, subject="admin")
        status, _ = f.api("PUT", f"/api/v1/workspaces/{f.workspace}/work-sources/{self.connection}/mapping"
            f"?container={self.container}&account=42&verifiedPrincipal={f.owner}&version={checkpoint['version']}",
            subject="admin")
        self.assertIn(status, (200, 201, 204))
        self.sync()
        tasks = {name: self.task(name) for name in names}
        self.assertEqual(len(names), len({task["id"] for task in tasks.values()}))
        # Each issue has its own profile, so no refusal below can come from sharing one.
        self.profiles = {name: self.cli("project", "save-profile", self.project, "new", "0", "Issue " + name,
            policy["id"], str(uuid.uuid4()), expected=201)["id"] for name in names}
        return tasks

    def sync(self):
        self.assertEqual({"more": False, "unavailable": False},
                         self.cli("source", "sync", self.connection, self.container, subject="admin"))

    def task(self, name):
        title = self.issue_row(name)["title"]
        found, = [item for item in self.cli("task", "list") if (item.get("source") or {}).get("connection") == self.connection
                  and item["issue"]["title"] == title]
        return found

    def request(self, name, task, *extra):
        operation = str(uuid.uuid4())
        return operation, *self.result("run", "intent", self.project, self.profiles[name], "1", "Build", operation,
                                       "task", task["id"], task["revision"], *extra)

    def build(self, name, task):
        """Take one issue through its own capture, author, review and contained check."""
        operation, status, intent, _ = self.request(name, task)
        self.assertEqual(201, status)
        self.assertEqual(task["id"], intent["task"])
        sealed = json.loads((self.artifacts / (self.begin(operation, intent, "owner")["digest"] + ".source")).read_bytes())
        self.assertEqual(self.peer["commit"], sealed["remote"]["commit"])
        self.assertEqual(qualified.document(qualified.BEFORE), base64.b64decode(sealed["files"][0]["content"]).decode())
        self.start(operation, "owner")

        def ready():
            status, candidate, _ = self.result("candidate", "show", task["id"], intent["run"])
            if status == 200:
                return candidate
            self.result("run", "continue", task["id"], intent["run"])
            return None

        candidate = self.wait(ready, f"reviewed and checked candidate for issue {name}", seconds=150)
        after = candidate["changes"][0]["after"]["content"]
        self.assertEqual(qualified.document(FIXED) + "\n" + self.note(name) + "\n", after)
        self.assertEqual(["author-v3", "review-v3"], [call["stage"] for call in self.calls if call["issue"] == name])
        return intent

    def publication(self, task, run, digest, action):
        """Return the status of one approve or publish request, which may first rebuild the reviewed commit."""
        f = self.runtime
        connection = http.client.HTTPSConnection("127.0.0.1", f.web_port, context=f.tls, timeout=60)
        with closing(connection):
            connection.request("POST", f"/api/v1/workspaces/{f.workspace}/backlog/{task}/runs/{run}"
                               f"/candidate/publication/{digest}/{action}", headers={"Authorization": "Bearer " + f.jwt("owner")})
            return connection.getresponse().status

    def approvals(self):
        return int(self.runtime.sql("orchestrix_test", "SELECT count(*) FROM orchestration.draft_publication_intents d "
            f"JOIN orchestration.engineering_run_intents i ON i.run_id=d.job_id WHERE i.project_id='{self.project}'").stdout)

    def assert_nothing_published(self):
        self.assertEqual("", Path(self.peer["gitWrites"]).read_text(), "no branch may be pushed")
        self.assertEqual([], json.loads(Path(self.peer["pulls"]).read_bytes()), "no pull request may be opened")

    def records(self, run):
        """Return everything saved for one run: its rows, its stages, its approval and its files."""
        run = uuid.UUID(run)
        rows = self.runtime.sql("orchestrix_test", f"""
            SELECT json_build_array(
              (SELECT json_agg(to_jsonb(i)) FROM orchestration.engineering_run_intents i WHERE run_id='{run}'),
              (SELECT json_agg(to_jsonb(r)) FROM orchestration.engineering_runs r WHERE run_id='{run}'),
              (SELECT json_agg(to_jsonb(b)) FROM orchestration.engineering_source_baselines b WHERE run_id='{run}'),
              (SELECT json_agg(to_jsonb(j) ORDER BY j.job_id) FROM orchestration.scheduled_jobs j
                 WHERE job_id='{run}' OR work_reference LIKE 'v02-stage:{run.hex}:%'),
              (SELECT json_agg(to_jsonb(d)) FROM orchestration.draft_publication_intents d WHERE job_id='{run}'),
              (SELECT json_agg(to_jsonb(s)) FROM orchestration.engineering_run_supersessions s
                 WHERE predecessor_run='{run}' OR successor_run='{run}'))
            """).stdout
        files = {path.name: hashlib.sha256(path.read_bytes()).hexdigest()
                 for path in self.output().iterdir() if path.is_file() and path.name.startswith(run.hex)}
        self.assertTrue(files)
        return json.loads(rows), files

    def output(self):
        return Path(self.runtime.base_catalog["outputDirectory"])

    def test_second_issue_cannot_use_first_issues_changes_or_approval(self):
        tasks = self.import_issues("A", "B")
        a, b = tasks["A"]["id"], tasks["B"]["id"]
        first = self.build("A", tasks["A"])
        digest = self.cli("candidate", "manifest", a, first["run"])["digest"]
        self.assertEqual(202, self.publication(a, first["run"], digest, "approve"))
        self.assertEqual(1, self.approvals())
        before = self.records(first["run"])

        # Issue B names A's run, A's candidate and A's approval, before it has a run of its own.
        _, status, _, _ = self.request("B", tasks["B"], "--supersedes", first["run"])
        self.assertEqual(409, status, "B cannot continue from A's run")
        self.assertEqual("0", self.runtime.sql("orchestrix_test", "SELECT count(*) FROM orchestration.engineering_run_intents "
            f"WHERE task_id='{uuid.UUID(b)}'").stdout.strip())
        self.assertEqual(404, self.result("run", "continue", b, first["run"])[0])
        for command in ("show", "manifest"):
            self.assertEqual(404, self.result("candidate", command, b, first["run"])[0], command)
        self.assertEqual(409, self.publication(b, first["run"], digest, "approve"))
        self.assertEqual(409, self.publication(b, first["run"], digest, "publish"))
        self.assertEqual(before, self.records(first["run"]), "A stays exactly as it was")
        self.assert_nothing_published()

        # B's own run starts from the original code and never sees A's text or change.
        second = self.build("B", tasks["B"])
        self.assertNotEqual(first["run"], second["run"])
        for call in self.calls:
            if call["issue"] == "B":
                self.assertNotIn(self.note("A"), call["input"])
        self.assertNotEqual(digest, self.cli("candidate", "manifest", b, second["run"])["digest"])
        self.assertEqual(409, self.publication(b, second["run"], digest, "publish"), "A's approval is not B's")
        self.assertEqual(409, self.publication(b, second["run"], digest, "approve"))
        self.assertEqual(1, self.approvals())
        self.assertEqual(before, self.records(first["run"]), "A stays exactly as it was")
        self.assert_nothing_published()

        # A's approval still works for A, and publishes only A's change.
        self.assertEqual(200, self.publication(a, first["run"], digest, "publish"))
        self.assertEqual("Published", self.cli("candidate", "publish", a, first["run"], digest)["state"], "a repeat")
        write, = [json.loads(line) for line in Path(self.peer["gitWrites"]).read_text().splitlines()]
        published = self.runtime.git("--git-dir", self.peer["bareRepository"], "show",
                                     write["commit"] + ":" + qualified.SOURCE_PATH)
        self.assertIn(self.note("A"), published)
        self.assertNotIn(self.note("B"), published)
        self.assertEqual(1, len(json.loads(Path(self.peer["pulls"]).read_bytes())))

    def test_issue_edited_after_review_cannot_be_approved_or_published(self):
        tasks = self.import_issues("A", "B")
        waiting, approved = self.build("A", tasks["A"]), self.build("B", tasks["B"])
        waiting_digest = self.cli("candidate", "manifest", waiting["task"], waiting["run"])["digest"]
        approved_digest = self.draft(approved, "owner")["digest"]
        self.assertEqual(1, self.approvals())
        self.state(issues=[self.issue_row(name, "Do something else instead.", minute=5) for name in ("A", "B")])
        self.sync()
        self.assertNotEqual(tasks["A"]["revision"], self.task("A")["revision"], "the edit was imported")

        self.assertEqual(409, self.publication(waiting["task"], waiting["run"], waiting_digest, "approve"))
        self.assertEqual(1, self.approvals(), "an edited issue gains no approval")
        self.assertEqual(409, self.publication(approved["task"], approved["run"], approved_digest, "publish"))
        self.assert_nothing_published()

    def test_code_altered_after_review_cannot_be_approved_or_published(self):
        tasks = self.import_issues("A", "B")
        waiting, approved = self.build("A", tasks["A"]), self.build("B", tasks["B"])
        waiting_digest = self.cli("candidate", "manifest", waiting["task"], waiting["run"])["digest"]
        approved_digest = self.draft(approved, "owner")["digest"]
        for intent, name in ((waiting, "A"), (approved, "B")):
            diff, = self.output().glob(uuid.UUID(intent["run"]).hex + "-*.diff")
            reviewed = diff.read_bytes()
            changed = reviewed.replace(self.note(name).encode(), self.note("X").encode())
            self.assertNotEqual(reviewed, changed)
            self.assertEqual(len(reviewed), len(changed), "only the content differs")
            mode = diff.stat().st_mode & 0o777
            diff.chmod(0o600)
            diff.write_bytes(changed)
            diff.chmod(mode)

        self.assertEqual(409, self.publication(waiting["task"], waiting["run"], waiting_digest, "approve"))
        self.assertEqual(1, self.approvals(), "altered code gains no approval")
        self.assertEqual(409, self.publication(approved["task"], approved["run"], approved_digest, "publish"))
        self.assert_nothing_published()


def load_tests(loader, tests, pattern):
    return loader.loadTestsFromTestCase(ImportedIssueIsolation)


if __name__ == "__main__":
    unittest.main()
