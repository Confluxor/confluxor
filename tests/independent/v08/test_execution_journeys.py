"""Exercise the installed V08 stock engineering paths through disposable fixtures."""
import base64
from contextlib import closing
import hashlib
import http.client
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[3]
_INSTALLED_RUNTIME = ROOT / "tests/independent/engineering/test_installed_runtime.py"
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
            log_directory = "v02/v08-local-source-delivery"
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
