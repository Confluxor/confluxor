"""Exercise the installed V08 stock engineering paths through disposable fixtures."""
import base64
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing
import hashlib
import hmac
import http.client
import importlib.util
import json
import os
from pathlib import Path
import shutil
import secrets
import subprocess
import sys
import tempfile
import time
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[3]
_INSTALLED_RUNTIME = ROOT / "tests/independent/engineering/test_installed_runtime.py"
_REMOTE_SCM_FIXTURE = Path(__file__).resolve().with_name("remote_scm_fixture.py")
_LOCAL_IMAGE = "mcr.microsoft.com/playwright@sha256:d25b33f3d4d72b7cdc149823ebe8ced8df5d9cd2ceb543cfc92e1bfac071d2e5"
_BOUNDARY_CHECK = r"""import subprocess
import sys

path, function = sys.argv[1:]
child = '''
import sys
path, function, value = sys.argv[1:]
namespace = {}
with open(path, "rb") as source:
    exec(compile(source.read(), path, "exec"), namespace)
print(namespace[function](int(value), 0, 2))
'''
for value, expected in ((-1, b"False\n"), (0, b"True\n"), (1, b"True\n"), (2, b"False\n")):
    result = subprocess.run([sys.executable, "-I", "-B", "-c", child, path, function, str(value)],
                            capture_output=True, timeout=3)
    if result.returncode or result.stdout != expected:
        sys.exit(1)
"""


def _local_digest(data):
    return hashlib.sha256(data).hexdigest()


def _local_policy(path, value):
    data = json.dumps(value, separators=(",", ":")).encode()
    with os.fdopen(os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "wb") as stream:
        stream.write(data)
    return _local_digest(data)


class LocalSourceDelivery(unittest.TestCase):
    runtime_log_directory = "v02/v08-local-source-delivery"

    @classmethod
    def setUpClass(cls):
        spec = importlib.util.spec_from_file_location("v08_local_installed_runtime", _INSTALLED_RUNTIME)
        installed = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(installed)
        cls.installed = installed

        docker_path = shutil.which("docker")
        proposed_socket = os.environ.get("CONFLUXOR_V08_DOCKER_SOCKET")
        if proposed_socket is None and sys.platform == "darwin":
            proposed_socket = str(Path.home() / ".docker/run/docker.sock")
        socket_path = Path(proposed_socket) if proposed_socket else None
        if not docker_path or socket_path is None or not socket_path.is_absolute() or not socket_path.is_socket():
            raise unittest.SkipTest("AT01/AT02 require an existing local Docker socket and CLI")
        cls.docker_path = str(Path(docker_path).resolve())
        cls.docker_socket = str(socket_path)
        temporary = tempfile.TemporaryDirectory(prefix="v08-local-docker-",
                                                dir="/private/tmp" if sys.platform == "darwin" else None)
        cls.addClassCleanup(temporary.cleanup)
        cls.docker_root = Path(temporary.name).resolve()
        cls.docker_config = cls.docker_root / "docker-config"
        cls.docker_config.mkdir(mode=0o700)
        try:
            engine_id, engine_os = cls.docker("info", "--format", "{{.ID}} {{.OSType}}").split()
            if engine_os != "linux":
                raise unittest.SkipTest("AT01/AT02 require a Linux container engine")
            if sys.platform == "linux":
                security = cls.docker("info", "--format", "{{range .SecurityOptions}}{{println .}}{{end}}")
                if "name=rootless" not in security.splitlines():
                    raise unittest.SkipTest("AT01/AT02 require rootless Docker for a Linux Worker")
            image_volumes = cls.docker("image", "inspect", "--format", "{{len .Config.Volumes}}", _LOCAL_IMAGE)
        except (OSError, subprocess.CalledProcessError, subprocess.TimeoutExpired, ValueError) as error:
            raise unittest.SkipTest("AT01/AT02 require the pinned Docker check image already cached") from error
        if image_volumes != "0":
            raise unittest.SkipTest("AT01/AT02 require the pinned Docker check image with no declared volumes")
        if cls.docker("ps", "-aq", "--filter", "label=org.orchestrix.build.owner"):
            raise unittest.SkipTest("AT01/AT02 require no existing Confluxor Build containers on the selected engine")
        cls.engine_id = engine_id

        # Nest the original fixture so discovery sees only the approved two test bodies.
        class Runtime(installed.InstalledEngineeringWorker):
            log_directory = cls.runtime_log_directory
            extra_tools = ("git", "openssl")

        cls.Runtime = Runtime
        Runtime.addClassCleanup = cls.addClassCleanup
        Runtime.setUpClass()

    @classmethod
    def docker(cls, *args):
        result = subprocess.run([cls.docker_path, "--config", str(cls.docker_config), "--host",
                                 "unix://" + cls.docker_socket, *args], check=True, text=True,
                                env={"HOME": str(cls.docker_root), "PATH": os.defpath},
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=12)
        return result.stdout.strip()

    def setUp(self):
        self.runtime = self.Runtime("runTest")
        self.runtime.addCleanup = self.addCleanup
        self.local = Path(tempfile.mkdtemp(prefix="v08-local-", dir=self.runtime.root))
        self.source = self.local / "source"
        self.policies = self.local / "policies"
        self.artifacts = self.local / "artifacts"
        self.ownership = self.local / "docker-ownership"
        for directory in (self.source, self.policies, self.artifacts, self.ownership):
            directory.mkdir(mode=0o700)
        self.editable = self.source / self.runtime.source_path
        self.editable.parent.mkdir(mode=0o700)
        self.control = self.source / "unrelated.txt"
        self.control.write_bytes(b"unrelated source bytes\n")
        self.editable.write_bytes(self.runtime.before.encode())
        self.editable.chmod(0o600)
        self.before = self.runtime.before.encode()
        self.after = self.runtime.after.encode()
        self.control_bytes = self.control.read_bytes()
        self.addCleanup(self.assert_no_build_containers)

    def assert_no_build_containers(self):
        self.assertEqual("", self.docker("ps", "-aq", "--filter", "label=org.orchestrix.build.owner"))

    def route(self, method, path, status, subject="owner"):
        # The stock CLI deliberately has a short loopback timeout. A real container check
        # may take longer, so use the same authenticated stock endpoint with a bounded timeout.
        with closing(http.client.HTTPSConnection("127.0.0.1", self.runtime.web_port,
                                                 context=self.runtime.tls, timeout=145)) as connection:
            connection.request(method, path, headers={"Authorization": "Bearer " + self.runtime.jwt(subject)})
            response = connection.getresponse()
            payload = response.read(131073)
            self.assertLess(len(payload), 131073)
            if response.status != status:
                raise self.runtime.http_failure("v08-local-journey", status, response.status)
            return json.loads(payload) if payload else None

    def start_intent(self, source_kind, **source_options):
        fixture = self.runtime
        prefix = "CONFLUXOR_MANAGEMENT_"
        common = {prefix + "ENGINEERING_PROJECTS": "personal-and-shared"}
        fixture.start_worker(engineering_env=common)
        project = fixture.cli("project", "create", "personal", "V08 " + source_kind, self.installed.random_id())
        self.assertEqual("personal", project["visibility"])
        fixture.stop()

        repository, policy_id = [self.installed.random_id() for _ in range(2)]
        catalog_config = json.loads((ROOT / "deploy/engineering/catalog.example.json").read_text())
        catalog_config.update(workspace=fixture.workspace, connection=fixture.source, bareRepository=str(fixture.bare),
                              gitExecutable=str(Path(fixture.tools["git"]).resolve()), baseRevision=fixture.base,
                              outputDirectory=str(fixture.output))
        catalog = self.local / "catalog.json"
        catalog_pin = _local_policy(catalog, catalog_config)
        source = self.policies / "source.json"
        source_pin = _local_policy(source, dict(version=1, repository=repository, directory=str(self.source),
                                                files=[fixture.source_path], allowGuardedDelivery=True, **source_options))
        source.rename(self.policies / (source_pin + ".json"))
        execution = self.local / "build.json"
        execution_pin = _local_policy(execution, dict(version=1, catalog=catalog_pin, recipient="offline-rehearsal",
            model="deterministic-rehearsal-v1", funding="local", maximumUsd=0, writablePath=fixture.source_path,
            verification=dict(backend="docker", dockerExecutable=self.docker_path, dockerSocket=self.docker_socket,
                dockerConfigDirectory=str(self.docker_config), image=_LOCAL_IMAGE,
                checks={"python-boundaries": ["/usr/bin/python3", "-I", "-B", "-c", _BOUNDARY_CHECK,
                                               fixture.source_path, fixture.function]},
                containmentApproved=True, ownershipDirectory=str(self.ownership), engineId=self.engine_id)))
        profiles = self.local / "profiles.json"
        profile_pin = _local_policy(profiles, {"version": 1, "policies": [{"id": policy_id, "workspace": fixture.workspace,
            "project": project["id"], "repository": repository, "sourceKind": source_kind, "sourcePolicy": source_pin,
            "executionPolicy": execution_pin, "principals": [fixture.owner]}]})
        configuration = dict(common, **{prefix + key: value for key, value in {
            "ADMISSION": "enabled", "DISPATCH": "enabled", "PUBLICATION": "enabled",
            "ENGINEERING_FILE": str(catalog), "PROFILE_POLICY_FILE": str(profiles), "PROFILE_POLICY_SHA256": profile_pin,
            "LOCAL_SOURCE_POLICY_DIR": str(self.policies), "LOCAL_SOURCE_ARTIFACT_DIR": str(self.artifacts),
            "LOCAL_BUILD_FILE": str(execution), "LOCAL_BUILD_SHA256": execution_pin}.items()})
        fixture.start_worker(engineering_env=configuration)
        profile = fixture.cli("project", "save-profile", project["id"], "new", "0", "Boundary regression", policy_id,
                              self.installed.random_id())
        self.assertEqual(1, profile["revision"])
        operation = self.installed.random_id()
        prompt = self.local / "prompt.json"
        _local_policy(prompt, {"path": fixture.source_path, "function": fixture.function, "operation": "include-lower-bound"})
        args = ("run", "intent", project["id"], profile["id"], "1", "Build", operation, "prompt", str(prompt))
        intent = fixture.cli(*args)
        route = f"/api/v1/workspaces/{fixture.workspace}/engineering/intents/{operation}"
        self.assertEqual("AwaitingSourceAndAuthority", intent["state"])
        self.route("POST", route + "/execute", 404)
        self.route("GET", route + "/candidate", 404)
        capture = ("run", "capture-source", operation, intent["run"])
        sealed = fixture.cli(*capture)
        self.assertEqual(intent, fixture.cli(*args))
        self.assertEqual(sealed, fixture.cli(*capture))
        self.assertEqual((intent["run"], repository, "AwaitingExecutionAuthority"),
                         (sealed["run"], sealed["repository"], sealed["state"]))
        artifact = (self.artifacts / (sealed["digest"] + ".source")).read_bytes()
        self.assertEqual(sealed["digest"], _local_digest(artifact))
        snapshot = json.loads(artifact)
        self.assertEqual((fixture.workspace, intent["run"], repository, source_pin),
                         tuple(snapshot[key] for key in ("workspace", "run", "repository", "policy")))
        return configuration, route, operation, sealed, snapshot

    def review(self, operation, sealed):
        self.assertEqual("Applied", self.execute_intent(operation)["status"])
        candidate = self.runtime.cli("run", "review-intent", operation)
        self.assertEqual([{"path": self.runtime.source_path,
                           "before": {"encoding": "utf-8", "content": self.before.decode()},
                           "after": {"encoding": "utf-8", "content": self.after.decode()}}], candidate["changes"])
        evidence = candidate["evidence"]
        self.assertEqual((sealed["run"], {sealed["repository"]: sealed["digest"]}),
                         (evidence["run"], evidence["baseRevisions"]))
        self.assertEqual([{"name": "python-boundaries", "exitCode": 0, "outcome": 0}], evidence["checks"])
        return candidate

    def machine_command(self, *command, timeout=15):
        fixture = self.runtime
        result = subprocess.run([fixture.tools["dotnet"], str(fixture.root / "cli/confluxor.dll"),
            "--loopback-ca", str(fixture.tls_cert), "--origin", f"https://127.0.0.1:{fixture.web_port}",
            "--workspace", fixture.workspace, "--token-stdin", "--json", *command],
            input=fixture.jwt("owner") + "\n", text=True, capture_output=True, timeout=timeout, cwd=fixture.root,
            env={"HOME": str(fixture.root), "PATH": os.defpath})
        return result.returncode, json.loads(result.stdout)

    def execute_intent(self, operation):
        code, response = self.machine_command("run", "execute-intent", operation, timeout=160)
        self.assertEqual((0, 202, "ok"), (code, response["httpStatus"], response["status"]))
        return response["data"]

    def assert_machine_apply_denied(self, operation, digest):
        code, response = self.machine_command("run", "apply-intent", operation, digest)
        self.assertEqual((5, 403, "interactive-approval-required", None),
                         (code, response["httpStatus"], response["status"], response["data"]))

    def assert_ledger(self, sealed, candidate):
        # Query one exact run. The shared disposable fixture also seeds unrelated backlog work.
        run = sealed["run"]
        dispatch = candidate["evidence"]["authorDispatch"]
        run, dispatch = str(uuid.UUID(run)), str(uuid.UUID(dispatch))
        data = self.runtime.sql("orchestrix_test", f"""
            SELECT json_build_array(
                (SELECT count(*) FROM orchestration.engineering_source_baselines
                 WHERE run_id='{run}' AND artifact_digest='{sealed["digest"]}'),
                (SELECT count(*) FROM orchestration.scheduled_jobs WHERE job_id='{run}' AND terminal_confirmed
                 AND dispatch_id='{dispatch}' AND provider_id='offline-rehearsal'),
                (SELECT count(*) FROM orchestration.execution_attempts WHERE execution_id='{dispatch}'),
                (SELECT count(*) FROM accounting.execution_consumption WHERE execution_id='{dispatch}' AND
                    attempts=1 AND COALESCE(additional_usage_credits,0)=0 AND COALESCE(prepaid_amount,0)=0
                    AND COALESCE(metered_amount,0)=0 AND output_tokens>0),
                (SELECT count(*) FROM accounting.settlement_events WHERE job_id='{run}' AND terminal_confirmed
                    AND evidence_reference='execution:'||replace('{dispatch}','-','')),
                (SELECT count(*) FROM accounting.resource_reservations WHERE job_id='{run}' AND held_amount<>0));
        """).stdout
        self.assertEqual([1, 1, 1, 1, 1, 0], json.loads(data))

    def test_at01_local_directory_delivery(self):
        config, route, operation, sealed, snapshot = self.start_intent("local-directory")
        self.assertEqual([self.runtime.source_path], [entry["path"] for entry in snapshot["files"]])
        self.assertEqual(self.before, base64.b64decode(snapshot["files"][0]["content"], validate=True))
        self.assertNotIn("git", snapshot)
        self.assertFalse((self.source / ".git").exists())
        candidate = self.review(operation, sealed)
        self.assertEqual(self.before, self.editable.read_bytes())
        self.route("GET", route + "/candidate", 404, subject="outsider")
        digest = candidate["evidence"]["diffDigest"]
        wrong = ("0" if digest[0] != "0" else "1") + digest[1:]
        self.assert_machine_apply_denied(operation, digest)
        self.route("POST", route + "/candidate/" + wrong + "/apply", 409)
        target = route + "/candidate/" + digest + "/apply"
        self.route("POST", target, 404, subject="outsider")
        self.assertEqual(self.before, self.editable.read_bytes())
        self.route("POST", target, 204)
        marker, = self.artifacts.glob("delivery-*.complete")
        receipt = marker.read_bytes()
        self.runtime.stop()
        self.runtime.start_worker(engineering_env=config)
        self.assertEqual("AlreadyApplied", self.execute_intent(operation)["status"])
        self.assertEqual(candidate, self.runtime.cli("run", "review-intent", operation))
        self.route("POST", target, 204)
        self.assertEqual([marker], list(self.artifacts.glob("delivery-*.complete")))
        self.assertEqual(receipt, marker.read_bytes())
        self.assertEqual(self.after, self.editable.read_bytes())
        self.assertEqual(self.control_bytes, self.control.read_bytes())
        self.assert_ledger(sealed, candidate)

    def test_at02_dirty_git_and_stale_apply(self):
        fixture = self.runtime

        def git(*args):
            return fixture.git("-C", str(self.source), *args)

        git("init", "-q", "--template=", "-b", "main")
        self.editable.write_bytes(self.before + b"# committed version\n")
        git("add", fixture.source_path)
        git("-c", "user.name=fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", "fixture HEAD")
        head = git("rev-parse", "HEAD")
        head_blob = git("rev-parse", f"HEAD:{fixture.source_path}")
        self.editable.write_bytes(self.before + b"# staged version\n")
        git("add", fixture.source_path)
        index_blob = git("rev-parse", f":{fixture.source_path}")
        index = self.source / ".git/index"
        self.editable.write_bytes(self.before)
        selected_path = "src/selected.py"
        selected = self.source / selected_path
        selected_bytes = b"selected = 1  # untracked input\n"
        selected.write_bytes(selected_bytes)
        index_before = index.read_bytes()
        _, route, operation, sealed, snapshot = self.start_intent("local-git",
            gitExecutable=str(Path(fixture.tools["git"]).resolve()), untracked=[selected_path])
        entries = {entry["path"]: entry for entry in snapshot["files"]}
        self.assertEqual({fixture.source_path, selected_path}, set(entries))
        self.assertEqual(self.before, base64.b64decode(entries[fixture.source_path]["content"], validate=True))
        self.assertEqual(selected_bytes, base64.b64decode(entries[selected_path]["content"], validate=True))
        self.assert_git_provenance(snapshot["git"], head, index_before, fixture.source_path,
                                   head_blob, index_blob, selected_path, selected_bytes)

        # After the source is sealed and before execution, move the exact writable path
        # off its captured preimage. The candidate must still be authored from frozen bytes.
        intervening = self.before + b"# owner edit after seal\n"
        self.editable.write_bytes(intervening)
        candidate = self.review(operation, sealed)
        self.assertEqual(intervening, self.editable.read_bytes())
        target = route + "/candidate/" + candidate["evidence"]["diffDigest"] + "/apply"
        self.route("POST", target, 409)
        self.assertEqual(intervening, self.editable.read_bytes())
        self.assertEqual(self.control_bytes, self.control.read_bytes())
        self.assertEqual(selected_bytes, selected.read_bytes())
        self.assertEqual(head, git("rev-parse", "HEAD"))
        self.assertEqual(index_before, index.read_bytes())
        self.assertFalse(any(self.artifacts.glob("delivery-*.prepared")))
        self.assertFalse(any(self.artifacts.glob("delivery-*.complete")))
        self.assert_ledger(sealed, candidate)

    def assert_git_provenance(self, evidence, head, index, tracked, head_blob, index_blob, untracked, untracked_bytes):
        self.assertEqual(head, evidence["head"])
        self.assertEqual(_local_digest(index), evidence["indexDigest"])
        paths = {item["path"]: item for item in evidence["paths"]}
        self.assertEqual({tracked, untracked}, set(paths))
        keys = ("untracked", "headObject", "headMode", "indexObject", "indexMode", "workingDigest", "workingExecutable")
        self.assertEqual((False, head_blob, "100644", index_blob, "100644", _local_digest(self.before), False),
                         tuple(paths[tracked][key] for key in keys))
        self.assertEqual((True, None, None, None, None, _local_digest(untracked_bytes), False),
                         tuple(paths[untracked][key] for key in keys))


class _StockRemoteJourney:
    runtime_log_directory = "v02/v08-remote-source-delivery"
    docker = classmethod(LocalSourceDelivery.docker.__func__)
    route = LocalSourceDelivery.route
    assert_ledger = LocalSourceDelivery.assert_ledger

    @classmethod
    def setUpClass(cls):
        LocalSourceDelivery.setUpClass.__func__(cls)

    def setUp(self):
        self.runtime = self.Runtime("runTest")
        self.runtime.addCleanup = self.addCleanup
        self.local = Path(tempfile.mkdtemp(prefix="v08-remote-", dir=self.runtime.root))
        self.artifacts = self.local / "artifacts"
        for directory in (self.artifacts, self.local / "policies", self.local / "ownership"):
            directory.mkdir(mode=0o700)
        self.scm = self.start_scm(self.local)
        self.subject_workspaces = {}
        self.subject_repositories = {}
        desc = self.local / "endpoint-at03.json"
        self.wait(desc.is_file, "disposable SCM ready")
        self.peer = json.loads(desc.read_bytes())
        self.git_state = Path(self.peer["state"])
        self.repo = str(uuid.uuid4())
        self.addCleanup(lambda: self.assertEqual("", self.docker("ps", "-aq", "--filter", "label=org.orchestrix.build.owner")))

    def start_scm(self, directory, *configuration):
        output = (directory / "scm-private.log").open("wb")
        self.addCleanup(output.close)
        process = subprocess.Popen([sys.executable, "-I", "-B", str(_REMOTE_SCM_FIXTURE), "--cleanup",
            "--git", str(Path(self.runtime.tools["git"]).resolve()),
            "--openssl", str(Path(self.runtime.tools["openssl"]).resolve()), *configuration], cwd=directory,
            env={"HOME": str(directory), "PATH": os.defpath}, stdout=output, stderr=subprocess.STDOUT)
        self.addCleanup(self.stop_scm, process)
        return process

    def stop_scm(self, process):
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=12)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=8)
                self.fail("Disposable SCM graceful cleanup failed")
        self.assertEqual(0, process.returncode)

    def wait(self, predicate, label, seconds=75):
        until = time.monotonic() + seconds
        while time.monotonic() < until:
            found = predicate()
            if found:
                return found
            if self.scm.poll() is not None:
                self.fail("Fixture stopped before " + label)
            time.sleep(0.15)
        self.fail("Timed out waiting for " + label)

    def state(self, **changes):
        data = json.loads(self.git_state.read_bytes())
        data.update(changes)
        staging = self.git_state.with_name("native-state-stage.json")
        staging.write_text(json.dumps(data))
        staging.replace(self.git_state)

    def command(self, *argv, subject="owner"):
        f = self.runtime
        return [f.tools["dotnet"], str(f.root / "cli/confluxor.dll"), "--loopback-ca", str(f.tls_cert),
                "--origin", f"https://127.0.0.1:{f.web_port}", "--workspace", self.subject_workspaces.get(subject, f.workspace), "--token-stdin", "--json", *argv]

    def result(self, *argv, subject="owner"):
        f = self.runtime
        proc = subprocess.run(self.command(*argv, subject=subject), input=f.jwt(subject) + "\n", text=True, capture_output=True,
            timeout=160, cwd=f.root, env={"HOME": str(f.root), "PATH": os.defpath})
        self.assertTrue(proc.stdout, "CLI produced no result for " + " ".join(argv[:2]))
        response = json.loads(proc.stdout)
        if response["httpStatus"] == 202:
            self.assertIn(proc.returncode, (0, 3))
            self.assertIn(response["status"], ("ok", "waiting"))
        else:
            self.assertEqual(200 <= response["httpStatus"] < 300, proc.returncode == 0)
        return response["httpStatus"], response["data"], response["status"]

    def cli(self, *argv, subject="owner", expected=200):
        status, data, _ = self.result(*argv, subject=subject)
        self.assertIn(status, (expected,) if isinstance(expected, int) else expected, "CLI " + " ".join(argv[:2]))
        return data

    def select(self, concurrent=False):
        f = self.runtime
        users = {"owner": f.owner}
        if concurrent:
            users["outsider"] = f.outsider
            f.command("dotnet", str(f.seed), "v08-developer", *f.seed_args, f.outsider, data=f.password + "\n")
        common = {"CONFLUXOR_MANAGEMENT_" + "ENGINEERING_PROJECTS": "personal-and-shared"}
        f.start_worker(engineering_env=common)
        project_args = ("shared", "admin") if concurrent else ("personal", "owner")
        project = self.cli("project", "create", project_args[0], "Stock remote drafts", str(uuid.uuid4()),
            subject=project_args[1], expected=201)["id"]
        if concurrent:
            for principal in users.values():
                self.cli("project", "set-member", project, principal, "grant", "0", str(uuid.uuid4()),
                    subject="admin", expected=(200, 201))
        f.stop()

        cfg = json.loads((ROOT / "deploy/engineering/catalog.example.json").read_bytes())
        cfg.update(workspace=f.workspace, connection=f.source, bareRepository=str(f.bare),
            gitExecutable=str(Path(f.tools["git"]).resolve()), baseRevision=f.base, outputDirectory=str(f.output),
            draftTarget={"repositoryId": str(self.peer["repositoryId"]), "repository": "team/source",
                         "targetBranch": "main", "reviewers": list(users.values())})
        catalog = self.local / "catalog.json"
        catalog_pin = _local_policy(catalog, cfg)
        build = self.local / "build.json"
        build_pin = _local_policy(build, {"version": 1, "catalog": catalog_pin, "recipient": "offline-rehearsal",
            "model": "deterministic-rehearsal-v1", "funding": "local", "maximumUsd": 0, "writablePath": "src/range.py",
            "verification": {"backend": "docker", "dockerExecutable": self.docker_path, "dockerSocket": self.docker_socket,
            "dockerConfigDirectory": str(self.docker_config), "image": _LOCAL_IMAGE,
            "checks": {"python-boundaries": ["/usr/bin/python3", "-I", "-B", "-c", _BOUNDARY_CHECK, "src/range.py", "in_range"]},
            "containmentApproved": True, "ownershipDirectory": str(self.local / "ownership"), "engineId": self.engine_id}})
        policy_rows = []
        for index, (subject, principal) in enumerate(users.items()):
            policy = self.local / ("policies/source-" + subject + ".json")
            new_id = str(uuid.uuid4())
            pin = _local_policy(policy, {"version": 1, "repository": self.repo,
                "repositoryId": self.peer["repositoryId"], "repositoryName": "team/source", "principal": principal,
                "scmActorId": 42 + index, "branch": "main", "commit": self.peer["commit"], "files": ["src/range.py"],
                "gitExecutable": str(Path(f.tools["git"]).resolve()), "apiCredential": self.peer["secondApiCredential"] if index else self.peer["apiCredential"],
                "gitCredential": self.peer["secondGitCredential"] if index else self.peer["gitCredential"],
                "credentialExpiresAt": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(time.time() + 1200)),
                "gitPublicKeyPin": self.peer["gitPublicKeyPin"], "fixtureApiOrigin": self.peer["uri"],
                "fixtureGitOrigin": self.peer["uri"], "fixtureCa": self.peer["cert"], "fixtureCaSha256": self.peer["pin"]})
            policy.rename(policy.with_name(pin + ".json"))
            policy_rows.append({"id": new_id, "workspace": f.workspace, "project": project,
                "repository": self.repo, "sourceKind": "remote-git", "sourcePolicy": pin, "executionPolicy": build_pin,
                "principals": [principal, f.admin] if concurrent else [principal]})
        profiles = self.local / "profiles.json"
        profile_pin = _local_policy(profiles, {"version": 1, "policies": policy_rows})
        publish = self.local / "publish.json"
        publication_pin = _local_policy(publish, {"version": 1, "workspace": f.workspace, "repositoryKey": cfg["repository"],
            "repositoryId": str(self.peer["repositoryId"]), "repository": "team/source", "targetBranch": "main",
            "apiTransport": "classical", "apiCredentialFile": self.peer["publicationApiCredential"],
            "gitTransport": "https-classical", "gitHttpsCredentialFile": self.peer["publicationGitCredential"],
            "gitHttpsPublicKeyPin": self.peer["gitPublicKeyPin"], "ssh": None, "branchContinuationApproved": True, "remoteBuildsOnly": True,
            "fixture": {"origin": self.peer["uri"], "certificatePath": self.peer["cert"], "certificateSha256": self.peer["pin"]}})
        self.config = common | {"CONFLUXOR_MANAGEMENT_" + key: value for key, value in {
            "ENGINEERING_FILE": str(catalog), "ENGINEERING_WORKERS": "2", "PUBLICATION": "enabled",
            "PROFILE_POLICY_FILE": str(profiles), "PROFILE_POLICY_SHA256": profile_pin,
            "REMOTE_SOURCE_POLICY_DIR": str(self.local / "policies"), "LOCAL_SOURCE_ARTIFACT_DIR": str(self.artifacts),
            "LOCAL_BUILD_FILE": str(build), "LOCAL_BUILD_SHA256": build_pin,
            "GITHUB_PUBLICATION_FILE": str(publish), "GITHUB_PUBLICATION_SHA256": publication_pin}.items()}
        f.start_worker(engineering_env=self.config)
        profiles = {subject: self.cli("project", "save-profile", project, "new", "0", "Remote " + subject, row["id"],
            str(uuid.uuid4()), subject=project_args[1], expected=201)["id"] for subject, row in zip(users, policy_rows)}
        return profiles, project

    def submit(self, profile, project, subject="owner"):
        op = str(uuid.uuid4())
        prompt = self.local / ("prompt-" + subject + ".json")
        _local_policy(prompt, {"operation": "include-lower-bound", "path": "src/range.py", "function": "in_range"})
        action = ("run", "intent", project, profile, "1", "Build", op, "prompt", str(prompt))
        intent = self.cli(*action, subject=subject, expected=201)
        self.assertEqual(intent, self.cli(*action, subject=subject))
        self.assertEqual("AwaitingSourceAndAuthority", intent["state"])
        return op, intent

    def begin(self, op, intent, subject):
        status, data, _ = self.result("run", "capture-source", op, intent["run"], subject=subject)
        self.assertEqual(200, status, "shipped CLI source capture")
        return data

    def sealed_source(self, sealed, peer=None, repository=None):
        peer = peer or self.peer
        repository = repository or self.repo
        data = (self.artifacts / (sealed["digest"] + ".source")).read_bytes()
        self.assertEqual(hashlib.sha256(data).hexdigest(), sealed["digest"])
        source = json.loads(data)
        remote = source["remote"]
        self.assertEqual((repository, peer["repositoryId"], peer["commit"], peer["tree"]),
            (source["repository"], remote["repositoryId"], remote["commit"], remote["tree"]))
        self.assertEqual(b"def in_range(value, lower, upper):\n    return lower < value < upper\n",
                         base64.b64decode(source["files"][0]["content"], validate=True))

    def start(self, op, subject):
        self.cli("run", "execute-intent", op, subject=subject, expected=202)

    def review(self, op, sealed, subject, check="python-boundaries"):
        def candidate():
            status, result, _ = self.result("run", "review-intent", op, subject=subject)
            self.assertIn(status, (200, 404))
            return result if status == 200 else None

        checked = self.wait(candidate, "protected review after enqueue and client exit", seconds=125)
        self.assertEqual({self.subject_repositories.get(subject, self.repo): sealed["digest"]}, checked["evidence"]["baseRevisions"])
        self.assertEqual([{"name": check, "exitCode": 0, "outcome": 0}], checked["evidence"]["checks"])
        self.assertEqual("    return lower <= value < upper\n", checked["changes"][0]["after"]["content"].splitlines(keepends=True)[1])
        self.assert_ledger(sealed, checked)
        return checked

    def draft(self, intent, subject):
        task, run = intent["task"], intent["run"]
        review = self.cli("candidate", "show", task, run, subject=subject)
        manifest = self.cli("candidate", "manifest", task, run, subject=subject)
        self.assertEqual(review["reportDigest"], manifest["manifest"]["reportDigest"])
        source = review["remoteSource"]
        self.assertEqual((self.peer["commit"], self.repo, manifest["manifest"]["acceptedEvidence"]),
            (source["commit"], source["repository"], source["candidateReference"]))
        self.assertEqual(self.peer["commit"], manifest["manifest"]["git"]["baseCommit"])
        self.cli("candidate", "approve", task, run, subject=subject, expected=403)
        route = f"/api/v1/workspaces/{self.runtime.workspace}/backlog/{task}/runs/{run}/candidate/publication"
        self.route("POST", route + "/" + "A" * 64 + "/approve", 409, subject=subject)
        self.route("POST", route + "/" + manifest["digest"] + "/approve", 202, subject=subject)
        return manifest

class RemoteSourceDelivery(_StockRemoteJourney, unittest.TestCase):
    def test_at03_managed_remote_draft(self):
        profiles, project = self.select()
        f = self.runtime
        op, intent = self.submit(profiles["owner"], project)
        self.assertEqual([], list(self.artifacts.glob("*.source")))
        run = str(uuid.UUID(intent["run"]))
        baseline_count = ("SELECT count(*) FROM orchestration.engineering_source_baselines "
                          f"WHERE run_id='{run}'")
        self.state(holdUpload=True)
        with subprocess.Popen(self.command("run", "capture-source", op, intent["run"]), cwd=f.root,
            env={"HOME": str(f.root), "PATH": os.defpath}, stdin=subprocess.PIPE,
            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True) as client:
            try:
                client.stdin.write(f.jwt("owner") + "\n")
                client.stdin.close()
                def upload_held():
                    if Path(self.peer["uploadHeld"]).is_file():
                        return True
                    if client.poll() is not None:
                        response = client.stdout.read(65536)
                        status = json.loads(response).get("httpStatus") if response else None
                        self.fail(f"shipped CLI exited {client.returncode} before authenticated Git upload, HTTP {status}")
                    return False

                self.wait(upload_held, "shipped CLI reached authenticated uncached object upload before disconnect", seconds=25)
                self.assertEqual("42", Path(self.peer["uploadHeld"]).read_text())
                self.assertEqual("0", f.sql("orchestrix_test", baseline_count).stdout.strip())
                self.assertIsNone(client.poll())
                client.terminate()
                self.assertEqual(-15, client.wait(timeout=8))
            finally:
                self.state(holdUpload=False)
                if client.poll() is None:
                    client.kill()
                    client.wait(timeout=8)
        self.wait(lambda: f.sql("orchestrix_test", baseline_count).stdout.strip() == "1",
                  "source sealed after shipped CLI disconnect")
        sealed = self.begin(op, intent, "owner")
        self.sealed_source(sealed)
        self.start(op, "owner")
        checked = self.review(op, sealed, "owner")
        manifest = self.draft(intent, "owner")
        digest = manifest["digest"]
        task = intent["task"]
        self.state(loseNextDraftReply=True)
        code, _, status = self.result("candidate", "publish", task, run, digest)
        self.assertEqual((503, "unavailable"), (code, status),
                         "publication must return the Worker response after a lost acknowledgement")
        self.assertEqual(1, len(json.loads(Path(self.peer["pulls"]).read_bytes())))
        f.stop()
        f.start_worker(engineering_env=self.config)
        receipt = self.cli("candidate", "reconcile", task, run, digest)
        replay = self.cli("candidate", "publish", task, run, digest)
        self.assertEqual(receipt, replay)
        self.assertEqual("Published", receipt["state"])
        self.assertEqual(1, int(f.sql("orchestrix_test", "SELECT count(*) FROM orchestration.draft_publication_events "
                                    f"WHERE digest='{digest}' AND has_receipt").stdout))
        head = manifest["manifest"]["git"]["candidateCommit"]
        self.assertEqual(head, f.git("--git-dir", self.peer["bareRepository"], "rev-parse", "refs/heads/orchestrix/draft/" + digest.lower()))
        self.assertEqual("def in_range(value, lower, upper):\n    return lower <= value < upper",
                         f.git("--git-dir", self.peer["bareRepository"], "show", head + ":src/range.py"))
        self.assertEqual(1, len(Path(self.peer["gitWrites"]).read_text().splitlines()))
        self.assertEqual(1, Path(self.peer["requests"]).read_text().splitlines().count("POST /repos/team/source/pulls"))
        self.assertEqual(1, len(json.loads(Path(self.peer["pulls"]).read_bytes())))

    def test_at06_same_repository_concurrency(self):
        profiles, project = self.select(concurrent=True)
        actors = ("owner", "outsider")
        work = {actor: self.submit(profiles[actor], project, actor) for actor in actors}
        self.state(overlapUploads=True)
        with ThreadPoolExecutor(max_workers=2) as threads:
            captures = {actor: threads.submit(self.begin, *work[actor], actor) for actor in actors}
            sealed = {actor: captures[actor].result(timeout=85) for actor in actors}
        self.state(overlapUploads=False)
        self.assertIn({"actors": [42, 43], "bothInFlight": True},
            [json.loads(line) for line in Path(self.peer["uploadOverlap"]).read_text().splitlines()])
        self.assertEqual(2, len({item["digest"] for item in sealed.values()}))
        for actor in actors:
            self.sealed_source(sealed[actor])
        run_ids = [str(uuid.UUID(work[actor][1]["run"])) for actor in actors]
        ids = ",".join(f"'{run}'" for run in run_ids)
        concurrent_sql = (f"SELECT a.account_id FROM orchestration.scheduled_jobs j JOIN accounting.resource_reservations r "
                          "ON r.job_id=j.job_id AND r.lease_epoch=j.lease_epoch JOIN accounting.capacity_accounts a "
                          f"ON a.account_id=r.account_id WHERE j.job_id IN ({ids}) AND j.state IN (2,3) "
                          "AND a.scope=0 AND a.resource_kind=9 AND r.held_amount=1 GROUP BY a.account_id "
                          "HAVING count(DISTINCT j.job_id)=2")
        self.state(delayAuthority=True)
        with ThreadPoolExecutor(max_workers=2) as threads:
            starts = [threads.submit(self.start, work[actor][0], actor) for actor in actors]
            try:
                self.wait(lambda: self.runtime.sql("orchestrix_test", concurrent_sql).stdout.strip(),
                          "two exact jobs held the same global concurrency account", seconds=45)
            finally:
                self.state(delayAuthority=False)
            for pending in starts:
                pending.result(timeout=30)
        good = {actor: self.review(work[actor][0], sealed[actor], actor) for actor in actors}
        self.assertNotEqual(good["owner"]["evidence"]["authorDispatch"], good["outsider"]["evidence"]["authorDispatch"])
        self.cli("run", "review-intent", work["owner"][0], subject="outsider", expected=404)
        approvals = {actor: self.draft(work[actor][1], actor) for actor in actors}
        # Pin both completed reviews before moving the target. A stale candidate cannot use approval.
        self.runtime.git("--git-dir", self.peer["bareRepository"], "update-ref", "refs/heads/main",
                         self.peer["older"], self.peer["commit"])
        self.state(sha=self.peer["older"])
        self.assertEqual(self.peer["older"], self.runtime.git("--git-dir", self.peer["bareRepository"], "rev-parse", "refs/heads/main"))
        for actor in actors:
            task, run = (work[actor][1][item] for item in ("task", "run"))
            self.cli("candidate", "publish", task, run, approvals[actor]["digest"], subject=actor, expected=409)
        self.assertEqual([], json.loads(Path(self.peer["pulls"]).read_bytes()))
        self.assertEqual("", Path(self.peer["gitWrites"]).read_text())
        for actor in actors:
            expected = good[actor]["evidence"]["authorDispatch"]
            self.assertEqual(1, int(self.runtime.sql("orchestrix_test",
                f"SELECT count(*) FROM orchestration.remote_build_verification WHERE dispatch_id='{uuid.UUID(expected)}' "
                "AND verified IS TRUE").stdout))
            principal = uuid.UUID(getattr(self.runtime, actor))
            actor_run = uuid.UUID(work[actor][1]["run"])
            member_accounts = self.runtime.sql("orchestrix_test", f"""
                SELECT count(*) FROM accounting.resource_reservations r
                JOIN accounting.capacity_accounts a USING (account_id)
                JOIN accounting.member_credit_events e ON e.payload->'Command'->>'Operation'=a.account_id::text
                WHERE r.job_id='{actor_run}' AND a.resource_kind=11 AND r.held_amount=0
                    AND e.payload->>'Member'='{principal}'
            """).stdout
            self.assertEqual(1, int(member_accounts), "the terminal attempt used the enrolled member account")

        # Restore only the disposable branch. Each independently approved run now
        # has its original valid base and may create its own exact draft.
        self.runtime.git("--git-dir", self.peer["bareRepository"], "update-ref", "refs/heads/main",
                         self.peer["commit"], self.peer["older"])
        self.state(sha=self.peer["commit"])
        def publish(actor):
            intent = work[actor][1]
            digest = approvals[actor]["digest"]
            args = (intent["task"], intent["run"], digest)
            result = self.cli("candidate", "publish", *args, subject=actor)
            self.assertEqual("Published", result["state"])
            self.assertEqual(result, self.cli("candidate", "publish", *args, subject=actor))
            return result
        with ThreadPoolExecutor(max_workers=2) as threads:
            first, second = threads.map(publish, actors)
        self.assertNotEqual(first, second)
        self.assertEqual(2, len(Path(self.peer["gitWrites"]).read_text().splitlines()))
        self.assertEqual(2, len(json.loads(Path(self.peer["pulls"]).read_bytes())))
        self.assertEqual(2, Path(self.peer["requests"]).read_text().splitlines().count("POST /repos/team/source/pulls"))


class Admission(_StockRemoteJourney, unittest.TestCase):
    setUpClass = unittest.TestCase.setUpClass

    def setUp(self):
        # Each case has its own membership, database and effect inventory.
        class RuntimeScope(_StockRemoteJourney):
            runtime_log_directory = "v02/v08-admission/" + self._testMethodName
            addClassCleanup = staticmethod(self.addCleanup)

        RuntimeScope.setUpClass()
        self.Runtime = RuntimeScope.Runtime
        self.installed = RuntimeScope.installed
        self.docker = RuntimeScope.docker
        self.docker_path = RuntimeScope.docker_path
        self.docker_socket = RuntimeScope.docker_socket
        self.docker_config = RuntimeScope.docker_config
        self.engine_id = RuntimeScope.engine_id
        super().setUp()

    def test_at04_portal_exact_intent(self):
        node, npm = shutil.which("node"), shutil.which("npm")
        portal = ROOT / "frontend/portal"
        playwright = Path(os.environ.get("PLAYWRIGHT_MODULE", portal / "node_modules/playwright"))
        if node is None or npm is None or not (playwright / "package.json").is_file():
            self.skipTest("AT04 requires cached locked portal dependencies and Node")
        assets = self.local / "console-dist"
        built = subprocess.run([npm, "run", "build", "--", "--outDir", str(assets)],
                               cwd=portal, text=True, capture_output=True, timeout=120)
        self.assertEqual(0, built.returncode, "building the pinned portal bundle failed")
        self.assertTrue((assets / "index.html").is_file())
        fixture = self.runtime
        origin = "https://127.0.0.1:" + str(fixture.web_port)
        issuer = self.installed.ISSUER
        resource = self.installed.RESOURCE
        scope = self.installed.SCOPES + " identity:read"
        registration = self.local / "console-registration.json"
        _local_policy(registration, {
            "issuer": issuer, "discovery": issuer + "discovery", "authorizationEndpoint": issuer + "authorize",
            "tokenEndpoint": issuer + "token", "clientId": "fixture-cli", "redirectUri": origin + "/console/callback",
            "resourceParameter": "resource", "resource": resource, "scope": scope,
        })

        def signed(subject):
            now = int(time.time())
            claims = {"iss": issuer, "aud": resource, "sub": subject, "scope": scope,
                      "client_id": "fixture-cli", "iat": now - 2, "exp": now + 360}
            if subject == "admin":
                claims["scope"] += " workspace:admin"
            parts = [self.installed.b64(json.dumps(item).encode()) for item in
                     [{"alg": "RS256", "typ": "at+jwt", "kid": "local"}, claims]]
            body = ".".join(parts)
            signature = fixture.openssl("dgst", "-sha256", "-sign", str(fixture.signer), data=body.encode())
            return body + "." + self.installed.b64(signature)

        start_worker = fixture.start_worker

        def start_portal_worker(*args, engineering_env=None, **kwargs):
            config = {**(engineering_env or {})}
            prefix = "CONFLUXOR_MANAGEMENT_"
            profile_config = config.get(prefix + "PROFILE_POLICY_FILE")
            if profile_config is not None:
                path = Path(profile_config)
                profile_data = json.loads(path.read_bytes())
                for row in profile_data["policies"]:
                    row.update(workSourceConnection=fixture.source, workSourceContainer="team/release")
                data = json.dumps(profile_data, separators=(",", ":")).encode()
                path.write_bytes(data)
                config[prefix + "PROFILE_POLICY_SHA256"] = hashlib.sha256(data).hexdigest()
            config.update(CONFLUXOR_MANAGEMENT_PORTAL="operations",
                          CONFLUXOR_MANAGEMENT_CONSOLE_REGISTRATION=str(registration),
                          CONFLUXOR_MANAGEMENT_CONSOLE_ASSETS=str(assets))
            return start_worker(*args, engineering_env=config, **kwargs)

        fixture.start_worker = start_portal_worker
        profiles, project = self.select(concurrent=True)
        public = fixture.openssl("x509", "-in", str(fixture.tls_cert), "-pubkey", "-noout")
        der = fixture.openssl("pkey", "-pubin", "-outform", "DER", data=public)
        data = dict(origin=origin, issuer=issuer, resource=resource, workspace=fixture.workspace, principal=fixture.owner,
                    profile=profiles["owner"], project=project, task=fixture.task, ownerToken=signed("owner"),
                    adminToken=signed("admin"), outsiderToken=signed("outsider"),
                    spki=base64.b64encode(hashlib.sha256(der).digest()).decode(), psql=fixture.tools["psql"],
                    scmState=self.peer["state"], scmRequests=self.peer["requests"], scmWrites=self.peer["gitWrites"],
                    scmPulls=self.peer["pulls"])
        driver = Path(__file__).with_name("portal_intent_fixture.mjs")
        result = subprocess.run([node, str(driver)], input=json.dumps(data), capture_output=True, text=True,
                                timeout=360, env={**os.environ, **fixture.env,
                                                  "PLAYWRIGHT_MODULE": str(playwright)})
        if result.returncode == 75:
            self.fail("Owner-native Chromium startup was blocked before a case entered.")
        self.assertEqual(0, result.returncode, result.stderr.strip())
        proofs = json.loads(result.stdout)
        self.assertEqual({"staleAndForeignZeroEffects": True, "approvedAndRecoveredDrafts": 1, "gitWrites": 1}, proofs)

    def test_at05_github_trigger_replay(self):
        f = self.runtime
        _, project = self.select()
        f.stop()
        peer = self.peer
        prefix = "CONFLUXOR_MANAGEMENT_"
        connection = str(uuid.uuid4())
        policy_path = self.local / "trigger-profile.json"
        rows = json.loads((self.local / "profiles.json").read_bytes())
        policy = rows["policies"][0]
        policy.update(id=str(uuid.uuid4()), workSourceConnection=connection, workSourceContainer=str(peer["repositoryId"]))
        policy_pin = _local_policy(policy_path, rows)
        fixture_path = self.local / "work-source-fixture.json"
        fixture_pin = _local_policy(fixture_path, {"version": 1, "origin": peer["uri"],
            "certificatePath": peer["cert"], "certificateSha256": peer["pin"]})
        owner, repo = peer["repository"].split("/")
        source = {"workspace": f.workspace, "connectionId": connection, "container": str(peer["repositoryId"]),
                  "kind": "github", "owner": owner, "repository": repo, "readers": [f.owner], "freshnessMinutes": 60,
                  "credential": "CONFLUXOR_WORK_SOURCE_TOKEN_AT05"}
        env = self.config | {prefix + "PROFILE_POLICY_FILE": str(policy_path), prefix + "PROFILE_POLICY_SHA256": policy_pin,
            prefix + "WORK_SOURCE_FIXTURE_FILE": str(fixture_path), prefix + "WORK_SOURCE_FIXTURE_SHA256": fixture_pin,
            prefix + "WORK_SOURCES": json.dumps([source]),
            "CONFLUXOR_WORK_SOURCE_TOKEN_AT05": Path(peer["workSourceCredential"]).read_text().strip()}
        f.start_worker(engineering_env=env)
        mapping = f"/api/v1/workspaces/{f.workspace}/work-sources/{connection}"
        query = f"container={peer['repositoryId']}"
        status, checkpoint = f.api("GET", f"{mapping}?{query}", subject="admin")
        self.assertEqual(200, status)
        status, _ = f.api("PUT", f"{mapping}/mapping?{query}&account=42&verifiedPrincipal={f.owner}&version={checkpoint['version']}",
                          subject="admin")
        self.assertIn(status, (200, 201, 204))
        profile = self.cli("project", "save-profile", project, "new", "0", "Authorized ticket Build",
                           policy["id"], str(uuid.uuid4()), expected=201)["id"]
        self.route("POST", f"{mapping}/sync?{query}", 200, subject="admin")
        f.stop()

        secret = secrets.token_bytes(32)
        secret_path = self.local / "webhook-secret"
        with os.fdopen(os.open(secret_path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "wb") as stream:
            stream.write(secret)
        trigger = str(uuid.uuid4())
        trigger_path = self.local / "trigger.json"
        trigger_pin = _local_policy(trigger_path, {"version": 1, "trigger": trigger, "workspace": f.workspace,
            "connection": connection, "repositoryId": peer["repositoryId"], "repository": peer["repository"],
            "principal": f.owner, "syncPrincipal": f.admin, "actorId": 42, "actor": "fixture-owner",
            "labelId": 5302, "label": "confluxor-run", "project": project, "profile": profile,
            "profileRevision": 1, "webhookSecret": str(secret_path)})
        f.start_worker(engineering_env=env | {prefix + "GITHUB_TRIGGER_FILE": str(trigger_path),
                                              prefix + "GITHUB_TRIGGER_SHA256": trigger_pin})
        body = {"action": "labeled", "repository": {"id": peer["repositoryId"], "full_name": peer["repository"]},
                "sender": {"id": 42, "login": "fixture-owner"}, "label": {"id": 5302, "name": "confluxor-run"},
                "issue": peer["workSourceIssue"]}

        def send(value, valid=True, event="issues"):
            payload = json.dumps(value, separators=(",", ":")).encode()
            signature = hmac.new(secret, payload, hashlib.sha256).hexdigest() if valid else "0" * 64
            with closing(http.client.HTTPSConnection("127.0.0.1", f.web_port, context=f.tls, timeout=125)) as client:
                client.request("POST", f"/api/v1/github/issues/{trigger}", body=payload, headers={
                    "Content-Type": "application/json", "X-GitHub-Event": event, "X-GitHub-Delivery": str(uuid.uuid4()),
                    "X-Hub-Signature-256": "sha256=" + signature})
                response = client.getresponse()
                response.read(131073)
                return response.status

        def counts():
            return json.loads(f.sql("orchestrix_test", """
                SELECT json_build_array(
                    (SELECT count(*) FROM orchestration.engineering_run_intents),
                    (SELECT count(*) FROM orchestration.engineering_source_baselines),
                    (SELECT count(*) FROM orchestration.scheduled_jobs j
                     JOIN orchestration.engineering_run_intents i ON j.job_id=i.run_id))
            """).stdout)

        request_log = Path(peer["requests"])
        before = request_log.read_bytes()
        self.assertEqual(401, send(body, valid=False))
        self.assertEqual(204, send(body, event="issue_comment"))
        self.assertEqual(204, send(body | {"sender": {"id": 43, "login": "fixture-owner"}}))
        self.assertEqual(before, request_log.read_bytes())
        self.state(issuePermission="read")
        self.assertEqual(409, send(body))
        self.assertEqual([0, 0, 0], counts())

        self.state(issuePermission="write", issueTitle="New revision without an authorized event")
        self.assertEqual(409, send(body))
        self.assertEqual([0, 0, 0], counts())
        self.state(issueTitle=peer["workSourceIssue"]["title"])
        self.assertEqual(202, send(body))
        self.assertEqual(202, send(body))
        with ThreadPoolExecutor(max_workers=2) as threads:
            replies = list(threads.map(send, (body, body)))
        self.assertTrue(all(status in (202, 409) for status in replies), replies)
        self.assertEqual([1, 1, 1], counts())

        operation = str(uuid.UUID(f.sql("orchestrix_test",
            "SELECT operation_id FROM orchestration.engineering_run_intents").stdout.strip()))
        source = json.loads(f.sql("orchestrix_test", """
            SELECT json_build_object('run', run_id, 'digest', artifact_digest) FROM orchestration.engineering_source_baselines
        """).stdout)
        self.review(operation, source, "owner")
        trigger_path.write_text("{}")
        self.assertEqual(503, send(body))
        self.assertEqual([1, 1, 1], counts())
        self.assertEqual([], json.loads(Path(peer["pulls"]).read_bytes()))
        self.assertEqual(b"", Path(peer["gitWrites"]).read_bytes())

    def test_at07_cross_project_repository_isolation(self):
        f = self.runtime
        profiles, project = self.select()
        workspace = str(uuid.uuid4())
        repository = str(uuid.uuid4())
        self.subject_workspaces["outsider"] = workspace
        self.subject_repositories["outsider"] = repository
        f.command("dotnet", str(f.seed), "v08-workspace", str(f.port), workspace, f.outsider, f.admin,
                  str(uuid.uuid4()), data=f.password + "\n")
        second_project = self.cli("project", "create", "personal", "Independent repository Build", str(uuid.uuid4()),
                                  subject="outsider", expected=201)["id"]
        f.stop()

        second_root = self.local / "independent-scm"
        second_root.mkdir(mode=0o700)
        second_scm = self.start_scm(second_root, "--repository", "other/independent", "--repository-id", "9282")
        second_endpoint = second_root / "endpoint-at03.json"

        def second_ready():
            self.assertIsNone(second_scm.poll(), "Independent SCM stopped before readiness.")
            return second_endpoint.is_file()

        self.wait(second_ready, "independent disposable SCM ready")
        independent = json.loads(second_endpoint.read_bytes())
        self.assertEqual(("other/independent", 9282), (independent["repository"], independent["repositoryId"]))
        self.assertNotEqual(self.peer["uri"], independent["uri"])
        self.assertNotEqual(self.peer["pin"], independent["pin"])
        peers = {"owner": self.peer, "outsider": independent}
        workspaces = {"owner": f.workspace, "outsider": workspace}
        repositories = {"owner": self.repo, "outsider": repository}
        actors = tuple(peers)
        prefix = "CONFLUXOR_MANAGEMENT_"
        inventory = json.loads((self.local / "profiles.json").read_bytes())
        first = inventory["policies"][0]
        first_build = self.local / "build.json"
        second_build = self.local / "independent-build.json"
        verification = json.loads(first_build.read_bytes())
        second_check = "independent-python-boundaries"
        checks = verification["verification"]["checks"]
        checks[second_check] = checks.pop("python-boundaries")
        second_build_pin = _local_policy(second_build, verification)
        build_inventory = self.local / "workspace-build-inventory.json"
        build_pin = _local_policy(build_inventory, {"version": 1, "policies": [
            {"workspace": f.workspace, "file": str(first_build), "sha256": first["executionPolicy"]},
            {"workspace": workspace, "file": str(second_build), "sha256": second_build_pin},
        ]})
        policy_directory = self.local / "policies"
        independent_source = json.loads((policy_directory / (first["sourcePolicy"] + ".json")).read_bytes())
        independent_source.update(repository=repository, repositoryId=independent["repositoryId"],
            repositoryName=independent["repository"], principal=f.outsider, scmActorId=43, branch=independent["branch"],
            commit=independent["commit"], files=independent["files"], apiCredential=independent["secondApiCredential"],
            gitCredential=independent["secondGitCredential"], gitPublicKeyPin=independent["gitPublicKeyPin"],
            fixtureApiOrigin=independent["uri"], fixtureGitOrigin=independent["uri"], fixtureCa=independent["cert"],
            fixtureCaSha256=independent["pin"])
        source_path = policy_directory / "independent-source.json"
        source_pin = _local_policy(source_path, independent_source)
        source_path.rename(source_path.with_name(source_pin + ".json"))
        second = first | {"id": str(uuid.uuid4()), "workspace": workspace, "project": second_project,
                          "repository": repository, "sourcePolicy": source_pin, "executionPolicy": second_build_pin,
                          "principals": [f.outsider]}
        inventory["policies"].append(second)
        profile_inventory = self.local / "workspace-profiles.json"
        profile_pin = _local_policy(profile_inventory, inventory)
        f.start_worker(engineering_env=self.config | {prefix + "LOCAL_BUILD_FILE": str(build_inventory),
            prefix + "LOCAL_BUILD_SHA256": build_pin, prefix + "PROFILE_POLICY_FILE": str(profile_inventory),
            prefix + "PROFILE_POLICY_SHA256": profile_pin})
        profiles["outsider"] = self.cli("project", "save-profile", second_project, "new", "0", "Independent scoped Build",
                                        second["id"], str(uuid.uuid4()), subject="outsider", expected=201)["id"]
        work = {"owner": self.submit(profiles["owner"], project),
                "outsider": self.submit(profiles["outsider"], second_project, "outsider")}

        def set_peers(**flags):
            for peer in peers.values():
                state = Path(peer["state"])
                configuration = json.loads(state.read_bytes())
                temporary = state.with_name("at07-state-stage.json")
                temporary.write_text(json.dumps(configuration | flags))
                temporary.replace(state)

        def assert_foreign_operations():
            before = {actor: Path(peer["requests"]).read_bytes() for actor, peer in peers.items()}
            for actor, foreign in (("owner", "outsider"), ("outsider", "owner")):
                operation, intent = work[foreign]
                self.assertIsNone(self.cli("run", "capture-source", operation, intent["run"], subject=actor, expected=404))
                self.assertIsNone(self.cli("run", "execute-intent", operation, subject=actor, expected=404))
                self.assertIsNone(self.cli("run", "review-intent", operation, subject=actor, expected=404))
                route = f"/api/v1/workspaces/{workspaces[foreign]}/engineering/intents/{operation}"
                for method, suffix in (("POST", "source"), ("POST", "execute"), ("GET", "candidate")):
                    self.assertIsNone(self.route(method, f"{route}/{suffix}", 404, subject=actor))
            self.assertEqual(before, {actor: Path(peer["requests"]).read_bytes() for actor, peer in peers.items()})

        assert_foreign_operations()
        self.assertEqual("0|0", f.sql("orchestrix_test", """
            SELECT (SELECT count(*) FROM orchestration.engineering_source_baselines),
                (SELECT count(*) FROM orchestration.scheduled_jobs j
                 JOIN orchestration.engineering_run_intents i ON j.job_id=i.run_id)
        """).stdout.strip())
        set_peers(holdUpload=True)
        with ThreadPoolExecutor(max_workers=2) as threads:
            capture = {actor: threads.submit(self.begin, *work[actor], actor) for actor in actors}
            try:
                self.wait(lambda: all(Path(peer["uploadHeld"]).is_file() for peer in peers.values()),
                          "both repository-scoped captures in flight", seconds=35)
            finally:
                set_peers(holdUpload=False)
            sealed = {actor: capture[actor].result(timeout=85) for actor in actors}
        self.assertEqual(["42", "43"], [Path(peers[actor]["uploadHeld"]).read_text() for actor in actors])
        self.assertNotEqual(sealed["owner"]["digest"], sealed["outsider"]["digest"])
        for actor in actors:
            self.sealed_source(sealed[actor], peers[actor], repositories[actor])

        ids = ",".join(f"'{uuid.UUID(work[actor][1]['run'])}'" for actor in actors)
        concurrent_sql = f"""
            SELECT count(*) FROM (
                SELECT a.account_id FROM orchestration.scheduled_jobs j
                JOIN accounting.resource_reservations r ON r.job_id=j.job_id AND r.lease_epoch=j.lease_epoch
                JOIN accounting.capacity_accounts a ON a.account_id=r.account_id
                WHERE j.job_id IN ({ids}) AND j.state IN (2,3) AND a.scope=0
                    AND a.resource_kind=9 AND r.held_amount=1
                GROUP BY a.account_id HAVING count(DISTINCT j.job_id)=2
            ) shared_hold
        """
        set_peers(delayAuthority=True)
        with ThreadPoolExecutor(max_workers=2) as threads:
            starts = [threads.submit(self.start, work[actor][0], actor) for actor in actors]
            try:
                self.wait(lambda: f.sql("orchestrix_test", concurrent_sql).stdout.strip() == "1",
                          "both workspace jobs held the shared global concurrency account", seconds=45)
            finally:
                set_peers(delayAuthority=False)
            for pending in starts:
                pending.result(timeout=30)
        primary = self.review(work["owner"][0], sealed["owner"], "owner")
        secondary = self.review(work["outsider"][0], sealed["outsider"], "outsider", check=second_check)
        self.assertNotEqual(primary["evidence"]["authorDispatch"], secondary["evidence"]["authorDispatch"])
        assert_foreign_operations()

        first_intent = work["owner"][1]
        manifest = self.cli("candidate", "manifest", first_intent["task"], first_intent["run"])
        self.assertEqual(primary["reportDigest"], manifest["manifest"]["reportDigest"])
        before = {actor: Path(peer["requests"]).read_bytes() for actor, peer in peers.items()}
        for candidate_workspace in (f.workspace, workspace):
            route = (f"/api/v1/workspaces/{candidate_workspace}/backlog/{first_intent['task']}/runs/{first_intent['run']}"
                     f"/candidate/publication/{manifest['digest']}/approve")
            denial = self.route("POST", route, 409, subject="outsider")
            if denial is not None:
                self.assertIsNone(denial.get("output"))
        self.assertEqual(before, {actor: Path(peer["requests"]).read_bytes() for actor, peer in peers.items()})
        self.assertEqual("0", f.sql("orchestrix_test", f"SELECT count(*) FROM orchestration.draft_publication_intents "
                                      f"WHERE job_id IN ({ids})").stdout.strip())
        for peer in peers.values():
            self.assertEqual([], json.loads(Path(peer["pulls"]).read_bytes()))
            self.assertEqual(b"", Path(peer["gitWrites"]).read_bytes())
