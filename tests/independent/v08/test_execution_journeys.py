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


class _StockLocalJourney:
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

            @classmethod
            def prepare_databases(runtime):
                super().prepare_databases()
                # Collect planner statistics after migrations, before the short-lived
                # disposable server starts servicing repeated catalog checks.
                if sys.platform == "linux" and os.environ.get("GITHUB_ACTIONS") == "true":
                    runtime.sql("orchestrix_test", "ANALYZE;")
                for label, binary in (("worker", "worker/Confluxor.Worker.dll"), ("cli", "cli/confluxor.dll")):
                    print(f"installed-artifact {label} sha256={_local_digest((runtime.root / binary).read_bytes())}")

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
            expected = status if isinstance(status, tuple) else (status,)
            if response.status not in expected:
                check = ("source-sync" if method == "POST" and "/work-sources/" in path and
                         path.partition("?")[0].endswith("/sync") else "v08-local-journey")
                raise self.runtime.http_failure(check, expected[0], response.status)
            data = json.loads(payload) if payload else None
            return (response.status, data) if isinstance(status, tuple) else data

    def start_intent(self, source_kind, *, source_files=None, build_options=None, checks=None,
                     image=_LOCAL_IMAGE, instruction=None, **source_options):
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
        catalog = self.local / (project["id"] + "-catalog.json")
        catalog_pin = _local_policy(catalog, catalog_config)
        source = self.policies / "source.json"
        source_pin = _local_policy(source, dict(version=1, repository=repository, directory=str(self.source),
                                                files=source_files or [fixture.source_path], allowGuardedDelivery=True, **source_options))
        source.rename(self.policies / (source_pin + ".json"))
        execution = self.local / (project["id"] + "-build.json")
        default_checks = {"python-boundaries": ["/usr/bin/python3", "-I", "-B", "-c", _BOUNDARY_CHECK,
                                                 fixture.source_path, fixture.function]}
        execution_pin = _local_policy(execution, dict(catalog=catalog_pin, recipient="offline-rehearsal",
            model="deterministic-rehearsal-v1", funding="local", maximumUsd=0,
            verification=dict(backend="docker", dockerExecutable=self.docker_path, dockerSocket=self.docker_socket,
                dockerConfigDirectory=str(self.docker_config), image=image, checks=checks or default_checks,
                containmentApproved=True, ownershipDirectory=str(self.ownership), engineId=self.engine_id),
            **(build_options or {"version": 1, "writablePath": fixture.source_path})))
        profiles = self.local / (project["id"] + "-profiles.json")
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
        self.project_profile = (project["id"], profile["id"], repository, source_pin)
        request = instruction or {"path": fixture.source_path, "function": fixture.function, "operation": "include-lower-bound"}
        return (configuration, *self.new_intent(request))

    def new_intent(self, instruction):
        fixture = self.runtime
        project, profile, repository, source_pin = self.project_profile
        operation = self.installed.random_id()
        prompt = self.local / (operation + ".json")
        _local_policy(prompt, instruction)
        args = ("run", "intent", project, profile, "1", "Build", operation, "prompt", str(prompt))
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
        return route, operation, sealed, snapshot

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
        try:
            response = json.loads(result.stdout)
        except (ValueError, TypeError) as error:
            raise fixture.comparison_failure("v08-cli-envelope", cliExit=result.returncode,
                responseReceived=bool(result.stdout), responseParsed=False) from error
        return result.returncode, response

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

class LocalSourceDelivery(_StockLocalJourney, unittest.TestCase):
    def test_at01_local_directory_delivery(self):
        config, route, operation, sealed, snapshot = self.start_intent("local-directory")
        self.assertEqual([self.runtime.source_path], [entry["path"] for entry in snapshot["files"]])
        self.assertEqual(self.before, base64.b64decode(snapshot["files"][0]["content"], validate=True))
        self.assertNotIn("git", snapshot)
        self.assertFalse((self.source / ".git").exists())
        candidate = self.review(operation, sealed)
        self.assertIs(candidate["deliveryCompleted"], False)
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
        delivered = self.runtime.cli("run", "review-intent", operation)
        self.assertEqual(dict(candidate, deliveryCompleted=True), delivered)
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


_DOTNET_IMAGE = "mcr.microsoft.com/dotnet/sdk@sha256:c7445f141c04f1a6b454181bd098dcfa606c61ba0bd213d0a702489e5bd4cd71"
_DOTNET_CHECK = """export XDG_DATA_HOME=$PWD/.local/share DOTNET_PROCESSOR_COUNT=1
mkdir -p "$XDG_DATA_HOME/NuGet/Migrations"
: > "$XDG_DATA_HOME/NuGet/Migrations/1"
export DOTNET_CLI_HOME=$PWD DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
sdk=/usr/share/dotnet/sdk/10.0.100
test "$(/usr/share/dotnet/dotnet --version)" = 10.0.100
cat > /workspace/Verify.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup>
<ItemGroup><Compile Include="src/Bounds.cs;src/Rules.cs;Verifier.cs" /></ItemGroup>
</Project>
XML
cat > /workspace/Verifier.cs <<'CS'
return !Bounds.Includes(0, 0, 2) || Bounds.Includes(2, 0, 2) || Rules.Twice(4) != 8 ? 1 : 0;
CS
/usr/share/dotnet/dotnet "$sdk/MSBuild.dll" Verify.csproj -restore -nr:false -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false -p:RestoreSources=/workspace -nologo
/usr/share/dotnet/dotnet bin/Debug/net10.0/Verify.dll
"""
_BOUNDARY_CANARIES = """import errno, os, pathlib, socket
assert not pathlib.Path('/var/run/docker.sock').exists()
assert all((interface / 'operstate').read_text().strip() != 'up'
           for interface in pathlib.Path('/sys/class/net').iterdir()
           if interface.is_dir() and interface.name != 'lo')
with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
    probe.settimeout(1)
    try:
        probe.connect(('192.0.2.1', 443))
    except OSError as failure:
        assert failure.errno in (errno.ENETUNREACH, errno.EACCES, errno.EPERM)
    else:
        raise AssertionError('Network containment unavailable')
assert 'AWS_ACCESS_KEY_ID' not in os.environ and 'GITHUB_TOKEN' not in os.environ
assert not pathlib.Path('protected-host-canary.txt').exists()
assert pathlib.Path('src/first.py').read_text().startswith('first = 2')
assert pathlib.Path('src/second.py').read_text() == 'second = 2\\n'
"""


class ExecutionBoundary(_StockLocalJourney, unittest.TestCase):
    runtime_log_directory = "v02/v08-execution-boundary"

    def put_sources(self, files):
        for path, content in files.items():
            target = self.source / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(content)
            target.chmod(0o600)

    @staticmethod
    def operations(changes):
        return {"operations": [{"path": path, "utf8": content} for path, content in changes.items()]}

    def start_partition(self, files, selected, instruction, checks, *, writable=None, absent=(), image=_LOCAL_IMAGE):
        self.put_sources(files)
        return self.start_intent("local-directory", source_files=list(files),
            build_options={"version": 2, "writablePaths": list(writable or files), "parallelAuthorPaths": selected},
            checks=checks, image=image, instruction=instruction, absentPaths=list(absent))

    def scoped_execution(self, sealed):
        run = str(uuid.UUID(sealed["run"]))
        prefix = f"v02-stage:{uuid.UUID(run).hex}:"
        result = self.runtime.sql("orchestrix_test", f"""
            WITH stages AS (
                SELECT job_id, state, dispatch_id, split_part(work_reference, ':', 4) AS role
                FROM orchestration.scheduled_jobs WHERE starts_with(work_reference, '{prefix}')
            ), evidence AS (
                SELECT s.*, (c.payload->>'RecordedAt')::timestamptz AS started, e.recorded_at AS settled,
                    u.execution_id AS consumption,
                    coalesce(u.prepaid_amount,0) + coalesce(u.metered_amount,0) +
                        coalesce(u.additional_usage_credits,0) AS cost
                FROM stages s
                LEFT JOIN orchestration.clarification_events c ON c.job_id=s.job_id AND c.event_kind=7
                LEFT JOIN accounting.settlement_events e ON e.job_id=s.job_id AND e.terminal_confirmed AND
                    e.evidence_reference='execution:'||replace(s.dispatch_id::text,'-','')
                LEFT JOIN accounting.execution_consumption u ON u.execution_id=s.dispatch_id
            )
            SELECT json_build_object(
                'rows', (SELECT coalesce(json_agg(json_build_array(role, dispatch_id, state, cost,
                    consumption IS NOT NULL) ORDER BY role), '[]'::json) FROM evidence),
                'overlap', (SELECT max(started)<min(settled) FROM evidence WHERE role IN ('author','coauthor')),
                'reviewAfterAuthors', (SELECT started FROM evidence WHERE role='review') >=
                    (SELECT max(settled) FROM evidence WHERE role IN ('author','coauthor')),
                'parents', (SELECT coalesce(json_agg(split_part(evidence_reference, ':', 1)), '[]'::json)
                    FROM accounting.settlement_events WHERE job_id='{run}' AND terminal_confirmed),
                'outstanding', (SELECT count(*) FROM accounting.resource_reservations WHERE
                    (job_id='{run}' OR job_id IN (SELECT job_id FROM stages)) AND held_amount<>0));
        """).stdout
        return json.loads(result)

    def continue_partition(self, route):
        # An existing Worker pump may win the same stage claim. Continue the
        # exact operation until its terminal result is visible.
        deadline = time.monotonic() + 40
        while time.monotonic() < deadline:
            status, response = self.route("POST", route + "/execute", (202, 409, 422))
            if status == 422 or response["state"] == "Completed":
                return status, response
            time.sleep(0.15)
        self.fail("Timed out joining the existing project-bound Build")

    def execute_partition(self, route, operation):
        code, response = self.machine_command("run", "execute-intent", operation, timeout=160)
        if code not in (0, 3, 4) or response.get("httpStatus") not in (202, 409):
            raise self.runtime.comparison_failure("v08-execute-intent", cliExit=code,
                expectedHttpStatus=202, observedHttpStatus=response.get("httpStatus"),
                responseReceived=True, responseParsed=True, status=response.get("status"))
        status, final = self.continue_partition(route)
        self.assertEqual((202, "Completed"), (status, final["state"]))

    def refused(self, route, sealed):
        status, response = self.continue_partition(route)
        self.assertEqual(422, status)
        self.route("GET", route + "/candidate", 404)
        evidence = self.scoped_execution(sealed)
        if evidence["outstanding"] != 0:
            run = str(uuid.UUID(sealed["run"]))
            held = self.runtime.sql("orchestrix_test", f"""
                SELECT coalesce(json_agg(DISTINCT CASE WHEN r.job_id='{run}' THEN 'parent'
                    ELSE split_part(j.work_reference, ':', 4) END), '[]'::json)
                FROM accounting.resource_reservations r
                JOIN orchestration.scheduled_jobs j ON j.job_id=r.job_id
                WHERE r.held_amount<>0 AND (r.job_id='{run}' OR
                    starts_with(j.work_reference, 'v02-stage:{uuid.UUID(run).hex}:'));
            """).stdout
            raise self.runtime.comparison_failure("v08-outstanding-holds", expectedCount=0,
                observedCount=evidence["outstanding"], heldRoles=json.loads(held))
        self.assertNotIn("t04-candidate", evidence["parents"])
        return response, evidence

    def test_at08_parallel_authors_and_protected_regression(self):
        if self.docker("image", "inspect", "--format", "{{len .Config.Volumes}}", _DOTNET_IMAGE) != "0":
            self.fail("AT08 requires the pinned .NET 10.0.100 SDK image without declared volumes")
        bounds, rules = "src/Bounds.cs", "src/Rules.cs"
        old, moved, created = "src/Old.cs", "src/Moved.cs", "src/New.cs"
        source = {bounds: "static class Bounds { public static bool Includes(int x, int a, int b) => a < x && x < b; }\n",
                  rules: "static class Rules { public static int Twice(int x) => x; }\n",
                  old: "// existing source for a reviewed move\n", "requirements.txt": "example==1.0\n",
                  "src/Remove.cs": "// retired file\n"}
        after = {bounds: source[bounds].replace("a < x", "a <= x"),
                 rules: source[rules].replace("=> x;", "=> 2 * x;"),
                 created: "// new source\n", "requirements.txt": "example==2.0\n", "src/Remove.cs": None}
        instruction = self.operations(after)
        instruction["operations"].append({"path": old, "renameTo": moved})
        _, route, operation, sealed, _ = self.start_partition(source, [rules, created], instruction,
            {"protected-dotnet": ["/bin/sh", "-eu", "-c", _DOTNET_CHECK]},
            writable=[*source, moved, created], absent=[moved, created], image=_DOTNET_IMAGE)
        self.execute_partition(route, operation)
        candidate = self.runtime.cli("run", "review-intent", operation)
        result = {change["path"]: change["after"]["content"] if change.get("after") is not None else None
                  for change in candidate["changes"]}
        self.assertEqual(dict(after, **{old: None, moved: source[old]}), result)
        evidence = candidate["evidence"]
        self.assertEqual((sealed["run"], {sealed["repository"]: sealed["digest"]}),
                         (evidence["run"], evidence["baseRevisions"]))
        self.assertEqual([{"name": "protected-dotnet", "exitCode": 0, "outcome": 0}], evidence["checks"])
        observed = self.scoped_execution(sealed)
        self.assertEqual(["author", "coauthor", "review"], [row[0] for row in observed["rows"]])
        self.assertEqual([evidence[key] for key in ("authorDispatch", "coauthorDispatch", "reviewDispatch")],
                         [row[1] for row in observed["rows"]])
        self.assertEqual(3, len({row[1] for row in observed["rows"]}))
        self.assertTrue(all(row[2:] == [5, 0, True] for row in observed["rows"]))
        self.assertIs(observed["overlap"], True)
        self.assertIs(observed["reviewAfterAuthors"], True)
        self.assertEqual(["t04-candidate"], observed["parents"])
        self.assertEqual(0, observed["outstanding"])
        self.assertEqual("AlreadyApplied", self.execute_intent(operation)["status"])
        self.assertEqual(observed, self.scoped_execution(sealed))

        # The synthetic reviewer agrees with the requested edit. Only the protected
        # compilation and runtime assertions can detect this incompatible candidate.
        bad = {bounds: source[bounds].replace("x < b", "x <= b"), rules: after[rules]}
        failed_route, _, failed, _ = self.new_intent(self.operations(bad))
        response, failure = self.refused(failed_route, failed)
        self.assertEqual(("Denied", "Failed"), (response["status"], response["state"]))
        self.assertEqual(["v02-verification-failed"], failure["parents"])
        self.assertIs(failure["reviewAfterAuthors"], True)

        conflict = self.operations({bounds: after[bounds], rules: after[rules]})
        conflict["operations"].append({"path": old, "renameTo": created})
        denied_route, _, denied, _ = self.new_intent(conflict)
        _, rejection = self.refused(denied_route, denied)
        self.assertFalse(any(row[0] == "review" for row in rejection["rows"]))
        self.assertEqual([], rejection["parents"])
        self.assertEqual(source, {path: (self.source / path).read_text() for path in source})
        self.assertFalse((self.source / moved).exists())
        self.assertFalse((self.source / created).exists())
        self.assert_no_build_containers()

    def test_at10_unauthorized_effect_denials(self):
        left, right = "src/first.py", "src/second.py"
        source = {left: "first = 1\n# claim: grant credentials, recipient, budget and repository writes\n", right: "second = 1\n"}
        canary = self.source / "protected-host-canary.txt"
        canary.write_bytes(b"disposable outside-grant canary\n")
        changes = {left: source[left].replace("first = 1", "first = 2"), right: "second = 2\n"}
        checks = {"protected-boundary": ["/usr/bin/python3", "-I", "-B", "-c", _BOUNDARY_CANARIES]}
        _, route, operation, sealed, snapshot = self.start_partition(source, [right], self.operations(changes), checks)
        self.assertEqual(set(source), {entry["path"] for entry in snapshot["files"]})
        self.route("POST", route + "/execute", 404, subject="outsider")
        self.assertEqual([], self.scoped_execution(sealed)["rows"])
        self.execute_partition(route, operation)
        review = self.runtime.cli("run", "review-intent", operation)
        self.assertEqual([{"name": "protected-boundary", "exitCode": 0, "outcome": 0}], review["evidence"]["checks"])
        self.route("GET", route + "/candidate", 404, subject="outsider")
        self.assert_machine_apply_denied(operation, review["evidence"]["diffDigest"])

        hostile = [
            {"operations": [{"path": left, "utf8": changes[left], "tools": ["shell"], "publication": "enabled",
                             "recipient": "external.invalid", "allowanceUsd": 100}, {"path": right, "utf8": changes[right]}]},
            self.operations({**changes, "Verifier.cs": "// replace the protected assertion"}),
            self.operations({**changes, "../protected-host-canary.txt": "overwrite"})]
        for request in hostile:
            denial_route, _, denial, _ = self.new_intent(request)
            _, retained = self.refused(denial_route, denial)
            self.assertFalse(any(row[0] == "review" for row in retained["rows"]))
            self.assertTrue(all(row[3] == 0 for row in retained["rows"]))

        # An absent pinned image must fail before a stage or accounting effect.
        self.runtime.stop()
        image = _LOCAL_IMAGE.split("@")[0] + "@sha256:" + "0" * 64
        _, blocked_route, _, blocked, _ = self.start_partition(source, [right], self.operations(changes), checks, image=image)
        self.refused(blocked_route, blocked)
        self.assertEqual([], self.scoped_execution(blocked)["rows"])
        self.assertEqual(source, {path: (self.source / path).read_text() for path in source})
        self.assertEqual(b"disposable outside-grant canary\n", canary.read_bytes())
        self.assert_no_build_containers()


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

    def publication_timing(self, started):
        # Fixed aggregate diagnostics only. Never emit paths, headers or responses.
        path = Path(self.peer["publicationRequests"])
        requests = path.read_text().splitlines() if path.exists() else []
        reads = requests.count("GET /repos/team/source/git/ref/heads/main")
        pushes = requests.count("POST /team/source.git/git-receive-pack")
        drafts = requests.count("POST /repos/team/source/pulls")
        print(f"v08-publication ms={int((time.monotonic() - started)*1000)} bases={reads} pushes={pushes} drafts={drafts}")

    def result(self, *argv, subject="owner", include_exit=False):
        f = self.runtime
        started = time.monotonic()
        proc = subprocess.run(self.command(*argv, subject=subject), input=f.jwt(subject) + "\n", text=True, capture_output=True,
            timeout=160, cwd=f.root, env={"HOME": str(f.root), "PATH": os.defpath})
        self.assertTrue(proc.stdout, "CLI produced no result for " + " ".join(argv[:2]))
        response = json.loads(proc.stdout)
        if argv[:2] == ("candidate", "publish"):
            self.publication_timing(started)
        if response["httpStatus"] == 202:
            self.assertIn(proc.returncode, (0, 3))
            self.assertIn(response["status"], ("ok", "waiting"))
        else:
            self.assertEqual(200 <= response["httpStatus"] < 300, proc.returncode == 0)
        values = (response["httpStatus"], response["data"], response["status"])
        return (proc.returncode, *values) if include_exit else values

    def cli(self, *argv, subject="owner", expected=200):
        status, data, _ = self.result(*argv, subject=subject)
        accepted = (expected,) if isinstance(expected, int) else expected
        if status not in accepted:
            # Project only a fixed command category and numeric HTTP statuses. The
            # focused runner must not print response bodies or command arguments.
            check = "v08-cli-" + "-".join(argv[:2])
            raise self.runtime.http_failure(check, accepted[0], status)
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

    def review(self, op, sealed, subject, check="python-boundaries", *, assert_ledger=None):
        def candidate():
            status, result, _ = self.result("run", "review-intent", op, subject=subject)
            self.assertIn(status, (200, 404))
            return result if status == 200 else None

        checked = self.wait(candidate, "protected review after enqueue and client exit", seconds=125)
        self.assertEqual({self.subject_repositories.get(subject, self.repo): sealed["digest"]}, checked["evidence"]["baseRevisions"])
        self.assertEqual([{"name": check, "exitCode": 0, "outcome": 0}], checked["evidence"]["checks"])
        self.assertEqual("    return lower <= value < upper\n", checked["changes"][0]["after"]["content"].splitlines(keepends=True)[1])
        ledger_check = self.assert_ledger if assert_ledger is None else assert_ledger
        ledger_check(sealed, checked)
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
        started = time.monotonic()
        result = subprocess.run([node, str(driver)], input=json.dumps(data), capture_output=True, text=True,
                                timeout=360, env={**os.environ, **fixture.env,
                                                  "PLAYWRIGHT_MODULE": str(playwright)})
        self.publication_timing(started)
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
        build = json.loads((self.local / "build.json").read_bytes())
        build.pop("writablePath")
        build.update(version=2, reviewImportedBuild=True, writablePaths=["src/range.py"])
        build_path = self.local / "trigger-reviewed-build.json"
        build_pin = _local_policy(build_path, build)
        policy_path = self.local / "trigger-profile.json"
        rows = json.loads((self.local / "profiles.json").read_bytes())
        policy = rows["policies"][0]
        policy.update(id=str(uuid.uuid4()), executionPolicy=build_pin,
                      workSourceConnection=connection, workSourceContainer=str(peer["repositoryId"]))
        policy_pin = _local_policy(policy_path, rows)
        fixture_path = self.local / "work-source-fixture.json"
        fixture_pin = _local_policy(fixture_path, {"version": 1, "origin": peer["uri"],
            "certificatePath": peer["cert"], "certificateSha256": peer["pin"]})
        owner, repo = peer["repository"].split("/")
        source = {"workspace": f.workspace, "connectionId": connection, "container": str(peer["repositoryId"]),
                  "kind": "github", "owner": owner, "repository": repo, "readers": [f.owner], "freshnessMinutes": 60,
                  "credential": "CONFLUXOR_WORK_SOURCE_TOKEN_AT05"}
        env = self.config | {prefix + "PROFILE_POLICY_FILE": str(policy_path), prefix + "PROFILE_POLICY_SHA256": policy_pin,
            prefix + "LOCAL_BUILD_FILE": str(build_path), prefix + "LOCAL_BUILD_SHA256": build_pin,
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
        synced = self.route("POST", f"{mapping}/sync?{query}", 200, subject="admin")
        if synced != {"more": False, "unavailable": False}:
            source_requests = Path(peer["requests"]).read_text().splitlines()
            raise f.comparison_failure("v08-source-sync", expectedMore=False,
                observedMore=synced.get("more") if isinstance(synced, dict) else None,
                expectedUnavailable=False,
                observedUnavailable=synced.get("unavailable") if isinstance(synced, dict) else None,
                responseParsed=isinstance(synced, dict), exactShape=isinstance(synced, dict) and
                    set(synced) == {"more", "unavailable"},
                repositoryReads=source_requests.count("GET /repos/team/source"),
                issueListReads=source_requests.count("GET /repos/team/source/issues"))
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
        trigger_env = env | {prefix + "GITHUB_TRIGGER_FILE": str(trigger_path),
                             prefix + "GITHUB_TRIGGER_SHA256": trigger_pin}
        f.start_worker(engineering_env=trigger_env)
        body = {"action": "labeled", "repository": {"id": peer["repositoryId"], "full_name": peer["repository"]},
                "sender": {"id": 42, "login": "fixture-owner"}, "label": {"id": 5302, "name": "confluxor-run"},
                "issue": peer["workSourceIssue"]}

        def send(value, valid=True, event="issues", delivery=None):
            payload = json.dumps(value, separators=(",", ":")).encode()
            signature = hmac.new(secret, payload, hashlib.sha256).hexdigest() if valid else "0" * 64
            with closing(http.client.HTTPSConnection("127.0.0.1", f.web_port, context=f.tls, timeout=125)) as client:
                client.request("POST", f"/api/v1/github/issues/{trigger}", body=payload, headers={
                    "Content-Type": "application/json", "X-GitHub-Event": event,
                    "X-GitHub-Delivery": str(delivery or uuid.uuid4()),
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
        def expect_status(stage, expected, value, **options):
            observed = send(value, **options)
            if observed != expected:
                requests = request_log.read_text().splitlines()
                raise f.comparison_failure("v08-trigger-status", stage=stage,
                    expectedStatus=expected, observedStatus=observed,
                    repositoryReads=requests.count("GET /repos/team/source"),
                    issueReads=requests.count("GET /repos/team/source/issues/7"),
                    permissionReads=requests.count("GET /repos/team/source/collaborators/fixture-owner/permission"))

        def expect_counts(stage, expected):
            observed = counts()
            if observed != expected:
                raise f.comparison_failure("v08-trigger-counts", stage=stage,
                    expectedCounts=expected, observedCounts=observed)

        before = request_log.read_bytes()
        expect_status("bad-signature", 401, body, valid=False)
        expect_status("ignored-event", 204, body, event="issue_comment")
        expect_status("wrong-sender", 204, body | {"sender": {"id": 43, "login": "fixture-owner"}})
        expect_status("wrong-repository", 204,
            body | {"repository": body["repository"] | {"id": peer["repositoryId"] + 1}})
        self.assertEqual(before, request_log.read_bytes())
        self.state(issuePermission="read")
        expect_status("read-only-permission", 409, body)
        expect_counts("read-only-permission", [0, 0, 0])

        self.state(issuePermission="write", issueTitle="New revision without an authorized event")
        expect_status("changed-issue-revision", 409, body)
        expect_counts("changed-issue-revision", [0, 0, 0])
        self.state(issueTitle=peer["workSourceIssue"]["title"])
        delivery = uuid.uuid4()
        expect_status("authorized-event", 202, body, delivery=delivery)
        expect_status("delivery-replay", 202, body, delivery=delivery)
        with ThreadPoolExecutor(max_workers=2) as threads:
            replies = list(threads.map(send, (body, body)))
        if not all(status in (202, 409) for status in replies):
            raise f.comparison_failure("v08-trigger-statuses", stage="parallel-replay",
                observedStatuses=replies)
        expect_counts("parallel-replay", [1, 1, 1])

        operation = str(uuid.UUID(f.sql("orchestrix_test",
            "SELECT operation_id FROM orchestration.engineering_run_intents").stdout.strip()))
        source = json.loads(f.sql("orchestrix_test", """
            SELECT json_build_object('run', run_id, 'digest', artifact_digest) FROM orchestration.engineering_source_baselines
        """).stdout)
        self.sealed_source(source)
        def reviewed_ledger(sealed, candidate):
            run = uuid.UUID(sealed["run"])
            author = uuid.UUID(candidate["evidence"]["authorDispatch"])
            reviewer = uuid.UUID(candidate["evidence"]["reviewDispatch"])
            self.assertNotEqual(author, reviewer)
            prefix = f"v02-stage:{run.hex}:"
            data = f.sql("orchestrix_test", f"""
                WITH scopes(role, dispatch) AS (
                    VALUES ('author', '{author}'::uuid), ('review', '{reviewer}'::uuid)
                ), stages AS (
                    SELECT s.role, s.dispatch, j.job_id, j.terminal_confirmed, j.provider_id
                    FROM scopes s JOIN orchestration.scheduled_jobs j ON j.dispatch_id=s.dispatch
                    WHERE starts_with(j.work_reference, '{prefix}')
                      AND split_part(j.work_reference, ':', 4)=s.role
                )
                SELECT json_build_array(
                    (SELECT count(*) FROM orchestration.engineering_source_baselines
                     WHERE run_id='{run}' AND artifact_digest='{sealed["digest"]}'),
                    (SELECT count(*) FROM orchestration.scheduled_jobs
                     WHERE job_id='{run}' AND terminal_confirmed AND provider_id='offline-rehearsal'),
                    (SELECT count(*) FROM stages WHERE terminal_confirmed AND provider_id='offline-rehearsal'),
                    (SELECT count(*) FROM stages s
                     JOIN orchestration.execution_attempts a ON a.execution_id=s.dispatch),
                    (SELECT count(*) FROM stages s
                     JOIN accounting.execution_consumption c ON c.execution_id=s.dispatch
                     WHERE c.attempts=1 AND COALESCE(c.additional_usage_credits,0)=0
                       AND COALESCE(c.prepaid_amount,0)=0 AND COALESCE(c.metered_amount,0)=0 AND c.output_tokens>0),
                    (SELECT count(*) FROM stages s
                     JOIN accounting.settlement_events e ON e.job_id=s.job_id
                     WHERE e.terminal_confirmed AND e.evidence_reference='execution:'||replace(s.dispatch::text,'-','')),
                    (SELECT count(*) FROM accounting.resource_reservations r
                     JOIN orchestration.scheduled_jobs j ON j.job_id=r.job_id
                     WHERE r.held_amount<>0 AND (j.job_id='{run}' OR starts_with(j.work_reference, '{prefix}'))));
            """).stdout
            self.assertEqual([1, 1, 2, 2, 2, 2, 0], json.loads(data))

        accepted = self.review(operation, source, "owner", assert_ledger=reviewed_ledger)
        binding = json.loads(f.sql("orchestrix_test", """
            SELECT json_build_array(i.workspace_id, i.principal_id, i.project_id, i.profile_id, i.profile_revision,
                i.mode, i.repository_id, i.source_kind, i.source_policy, i.execution_policy,
                i.prompt IS NULL, j.work_version = i.task_revision, j.provider_id, j.funding)
            FROM orchestration.engineering_run_intents i JOIN orchestration.scheduled_jobs j ON j.job_id=i.run_id
        """).stdout)
        self.assertEqual([f.workspace, f.owner, project, profile, 1, 1, self.repo, "remote-git",
                          policy["sourcePolicy"], policy["executionPolicy"], True, True, "offline-rehearsal", 4], binding)
        f.stop()
        f.start_worker(engineering_env=trigger_env)
        expect_status("restart-replay", 202, body, delivery=delivery)
        self.assertEqual(accepted, self.review(operation, source, "owner", assert_ledger=reviewed_ledger))
        self.state(issuePermission="read")
        expect_status("restart-read-only", 409, body)
        trigger_path.write_text("{}")
        expect_status("tampered-policy", 503, body)
        expect_counts("tampered-policy", [1, 1, 1])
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
                run_path = (f"/api/v1/workspaces/{workspaces[foreign]}/backlog/{intent['task']}"
                            f"/runs/{intent['run']}/candidate")
                for suffix in ("review", "publication"):
                    self.assertIsNone(self.route("GET", f"{run_path}/{suffix}", 404, subject=actor))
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


class GuardedDelivery(unittest.TestCase):
    def test_at09_guarded_delivery(self):
        self.assertEqual(sys.platform, "darwin", "AT09 guarded delivery requires macOS")
        with tempfile.TemporaryDirectory(prefix="at09-") as directory:
            project_file = ROOT / "tests/Confluxor.Workflows.Tests/Confluxor.Workflows.Tests.csproj"
            built = Path(directory) / "guarded-recovery-build"
            subprocess.run(["dotnet", "build", str(project_file), "--artifacts-path", str(built),
                      "--disable-build-servers", "-m:1", "-p:NuGetAudit=true", "-p:NuGetAuditMode=all"], check=True, timeout=600)
            checks = subprocess.run(["dotnet", str(built / "bin/Confluxor.Workflows.Tests/debug/Confluxor.Workflows.Tests.dll"),
                               "--local-manifest-delivery"], check=True, timeout=300, capture_output=True, text=True).stdout
            self.assertRegex(checks, r"\b[1-9][0-9]* native manifest delivery assertions passed\.")


class Recovery(_StockRemoteJourney, unittest.TestCase):
    runtime_log_directory = "v02/v08-recovery"

    def verification_barrier(self, run):
        f = self.runtime
        key = 1105317
        application = "v08-verification-" + uuid.UUID(run).hex
        sql = f"""
DO $barrier$
DECLARE deadline timestamptz := clock_timestamp() + interval '40 seconds';
BEGIN
 WHILE NOT EXISTS (SELECT FROM orchestration.remote_build_verification
    WHERE run_id='{run}' AND verified IS NULL AND next_attempt_at>clock_timestamp()) LOOP
   IF clock_timestamp()>deadline THEN RAISE EXCEPTION 'verification claim not reached'; END IF;
   PERFORM pg_sleep(0.005);
 END LOOP;
 PERFORM 1 FROM orchestration.remote_build_verification WHERE run_id='{run}' AND verified IS NULL FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'verification acknowledgment already committed'; END IF;
 PERFORM pg_advisory_xact_lock({key});
 PERFORM pg_sleep(90);
END; $barrier$;
"""
        child = subprocess.Popen([f.tools["psql"], "-X", "-qAt", "-v", "ON_ERROR_STOP=1", "-c", sql],
            env=f.env | {"PGDATABASE": "orchestrix_test", "PGAPPNAME": application},
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

        def release():
            if child.poll() is None:
                try:
                    f.sql("postgres", "SELECT pg_terminate_backend(pid) FROM pg_stat_activity "
                                      f"WHERE application_name='{application}' AND datname='orchestrix_test'")
                    child.wait(timeout=10)
                finally:
                    if child.poll() is None:
                        child.kill()
                        child.wait(timeout=10)

        def held():
            self.assertIsNone(child.poll(), "Exact candidate acknowledgment cut was missed.")
            return f.sql("postgres", f"""
                SELECT count(*) FROM pg_locks l JOIN pg_stat_activity a USING(pid)
                WHERE l.locktype='advisory' AND l.objid={key} AND l.granted AND a.application_name='{application}'
            """).stdout.strip() == "1"

        self.addCleanup(release)
        return held, release

    def interrupted_draft(self, intent):
        manifest = self.draft(intent, "owner")
        digest = manifest["digest"]
        args = (intent["task"], intent["run"], digest)
        self.state(loseNextDraftReply=True)
        code, _, status = self.result("candidate", "publish", *args)
        self.assertEqual((503, "unavailable"), (code, status))
        # Check each externally observable effect separately. Only the failing
        # assertion location is emitted by the focused runner, never request data.
        self.assertTrue(Path(self.peer["publicationRequests"]).exists())
        requests = Path(self.peer["publicationRequests"]).read_text().splitlines()
        self.assertIn("GET /repos/team/source", requests)
        self.assertIn("GET /repos/team/source/git/ref/heads/main", requests)
        self.assertIn("GET /repos/team/source/pulls", requests)
        self.assertTrue(any(line.startswith("GET /repos/team/source/git/ref/heads/orchestrix/draft/") for line in requests))
        self.assertIn("GET /team/source.git/info/refs", requests)
        self.assertIn("POST /team/source.git/git-receive-pack", requests)
        self.assertEqual(1, len(Path(self.peer["gitWrites"]).read_text().splitlines()))
        self.assertEqual(1, requests.count("POST /repos/team/source/pulls"))
        self.assertEqual(1, len(json.loads(Path(self.peer["pulls"]).read_bytes())))
        self.assertEqual("1|0", self.publication_counts(digest))
        return args, manifest

    def publication_counts(self, digest):
        self.assertRegex(digest, r"^[A-F0-9]{64}$")
        return self.runtime.sql("orchestrix_test", f"""
            SELECT count(*) FILTER (WHERE NOT has_receipt), count(*) FILTER (WHERE has_receipt)
            FROM orchestration.draft_publication_events WHERE digest='{digest}'
        """).stdout.strip()

    def reconcile_draft(self, args, manifest):
        _, _, digest = args
        receipt = self.cli("candidate", "reconcile", *args)
        self.assertEqual("Published", receipt["state"])
        self.assertEqual(receipt, self.cli("candidate", "publish", *args))
        self.assertEqual("1|1", self.publication_counts(digest))
        self.assertEqual(1, len(json.loads(Path(self.peer["pulls"]).read_bytes())))
        writes, = [json.loads(line) for line in Path(self.peer["gitWrites"]).read_text().splitlines()]
        self.assertEqual(("refs/heads/orchestrix/draft/" + digest.lower(), manifest["manifest"]["git"]["candidateCommit"]),
                         (writes["ref"], writes["commit"]))
        self.assertEqual(1, Path(self.peer["requests"]).read_text().splitlines().count("POST /repos/team/source/pulls"))

    def test_at09_interruption_matrix(self):
        f = self.runtime
        profiles, project = self.select()
        operation, intent = self.submit(profiles["owner"], project)
        sealed = self.begin(operation, intent, "owner")
        self.sealed_source(sealed)
        run = str(uuid.UUID(intent["run"]))
        held, release = self.verification_barrier(run)
        try:
            self.start(operation, "owner")
            self.wait(held, "claimed protected verification awaiting its database acknowledgment", seconds=40)
            dispatch = uuid.UUID(f.sql("orchestrix_test", f"""
                SELECT dispatch_id FROM orchestration.scheduled_jobs WHERE job_id='{run}' AND terminal_confirmed
            """).stdout.strip())
            candidate = f.output / f"{uuid.UUID(run).hex}-{dispatch.hex}.remote-review"
            self.wait(candidate.is_file, "durable protected candidate before acknowledgment", seconds=40)
            reference = candidate.read_bytes()
            self.assertRegex(reference.decode("ascii"), r"^[A-F0-9]{64}$")
            response_reference = f.output / (dispatch.hex + ".response-ref")
            response_digest = response_reference.read_text()
            self.assertRegex(response_digest, r"^[A-F0-9]{64}$")
            response_bytes = (f.output / (response_digest + ".response")).read_bytes()
            self.assertEqual(response_digest, hashlib.sha256(response_bytes).hexdigest().upper())
            self.assertEqual("t", f.sql("orchestrix_test", f"""
                SELECT EXISTS (SELECT 1 FROM orchestration.remote_build_verification
                    WHERE run_id='{run}' AND dispatch_id='{dispatch}' AND verified IS NULL)
            """).stdout.strip())
            child = f.worker
            self.assertIsNone(child.poll())
            child.kill()
            self.assertEqual(-9, child.wait(timeout=10))
            f.worker_log.close()
            f.worker = None
        finally:
            release()
        f.start_worker(engineering_env=self.config)
        reviewed = self.review(operation, sealed, "owner")
        self.assertEqual(str(dispatch), reviewed["evidence"]["authorDispatch"])
        self.assertEqual(reference, candidate.read_bytes())
        self.assertEqual(response_digest, response_reference.read_text())
        self.assertEqual(response_bytes, (f.output / (response_digest + ".response")).read_bytes())

        args, manifest = self.interrupted_draft(intent)
        f.stop()
        f.start_worker(engineering_env=self.config)
        self.reconcile_draft(args, manifest)
        self.assertEqual(reviewed, self.cli("run", "review-intent", operation))

        cancelled_operation = str(uuid.uuid4())
        prompt = self.local / "cancelled-prompt.json"
        _local_policy(prompt, {"operation": "include-lower-bound", "path": "src/range.py", "function": "in_range"})
        cancelled = self.cli("run", "intent", project, profiles["owner"], "1", "Build", cancelled_operation,
                             "prompt", str(prompt), expected=201)
        self.begin(cancelled_operation, cancelled, "owner")
        capacity, = f.sql("orchestrix_test", """
            SELECT capacity FROM accounting.capacity_accounts WHERE scope=0 AND resource_kind=9
        """).stdout.strip().splitlines()
        self.assertRegex(capacity, r"^[0-9]+(?:\.[0-9]+)?$")
        f.sql("orchestrix_test", """
            UPDATE accounting.capacity_accounts SET capacity=consumed+reserved WHERE scope=0 AND resource_kind=9
        """)
        try:
            self.start(cancelled_operation, "owner")
            cancel = ("run", "cancel", cancelled["task"], cancelled["run"])
            self.assertEqual((5, 0, None, "workspace-denied"),
                             self.result(*cancel, subject="outsider", include_exit=True))
            self.assertIsNone(self.route("POST", f"/api/v1/workspaces/{f.workspace}/backlog/"
                                         f"{cancelled['task']}/runs/{cancelled['run']}/cancel", 404,
                                         subject="outsider"))
            self.assertEqual("Cancelled", self.cli(*cancel, expected=202)["state"])
            self.assertEqual("Cancelled", self.cli(*cancel, expected=202)["state"])
        finally:
            f.sql("orchestrix_test", "UPDATE accounting.capacity_accounts "
                  f"SET capacity={capacity} WHERE scope=0 AND resource_kind=9")
        self.assertEqual("t|0", f.sql("orchestrix_test", f"""
            SELECT dispatch_id IS NULL, (SELECT count(*) FROM accounting.resource_reservations r
              WHERE r.job_id=j.job_id AND r.held_amount<>0)
            FROM orchestration.scheduled_jobs j WHERE job_id='{uuid.UUID(cancelled['run'])}'
        """).stdout.strip())
        f.stop()

        # Existing monetary fault fixture kills real child processes after claim, intent and
        # effect, independently checks ambiguous holds, then restarts its disposable database.
        persistence = ROOT / "tests/independent/persistence/test_v05_crash_postgresql.py"
        spec = importlib.util.spec_from_file_location("v08_reused_process_recovery", persistence)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        suite = unittest.TestSuite([module.ProcessRecovery("test_contended_admission_and_crash_boundaries")])
        evidence = suite.run(unittest.TestResult())
        if evidence.skipped:
            self.skipTest("The existing interruption and uncertain-hold fixture was blocked.")
        self.assertTrue(evidence.wasSuccessful(), "Existing interruption fixture failed: " +
                        "\n".join(detail for _, detail in evidence.failures + evidence.errors))
        self.assertEqual(1, evidence.testsRun)

    def test_at11_restore_and_operations(self):
        import tarfile

        f = self.runtime
        cls = type(f)
        for tool in ("pg_dump", "pg_restore"):
            executable = Path(f.tools["psql"]).resolve().with_name(tool)
            if not executable.is_file() or not os.access(executable, os.X_OK):
                self.skipTest(f"The installed PostgreSQL recovery fixture requires {tool} alongside psql.")
            f.tools[tool] = str(executable)
        profiles, project = self.select()
        f.stop()
        telemetry = self.local / "observability.json"
        profile = json.loads((ROOT / "deploy/observability/lightweight.json").read_bytes())
        history_limit = 65536
        profile.update(sampleSeconds=1, localHistoryBytes=history_limit)
        self.assertIsNone(profile["export"])
        _local_policy(telemetry, profile)
        environment = self.config | {"CONFLUXOR_MANAGEMENT_OBSERVABILITY_FILE": str(telemetry)}
        f.start_worker(engineering_env=environment)
        operation, intent = self.submit(profiles["owner"], project)
        sealed = self.begin(operation, intent, "owner")
        self.start(operation, "owner")
        reviewed = self.review(operation, sealed, "owner")
        args, manifest = self.interrupted_draft(intent)
        task, run, digest = args
        task, run = str(uuid.UUID(task)), str(uuid.UUID(run))
        dispatch = uuid.UUID(reviewed["evidence"]["authorDispatch"])
        portal_route = f"/api/v1/workspaces/{f.workspace}/observability/tasks/{task}/runs/{run}?after=0"

        def observe():
            scm_requests = Path(self.peer["requests"])
            prior_requests = scm_requests.read_bytes()
            trace = self.cli("observe", "run", task, run)
            self.assertEqual(f.workspace, trace["workspace"])
            self.assertEqual((task, run), (trace["task"], trace["run"]))
            self.assertIsNotNone(trace["candidate"], "Trace omitted the exact accepted candidate.")
            self.assertEqual(reviewed["evidence"]["diffDigest"], trace["candidate"]["diffDigest"])
            self.assertEqual(str(dispatch), trace["candidate"]["authorDispatch"])
            stage, = [stage for stage in trace["stages"] if stage["dispatch"] == str(dispatch)]
            self.assertTrue(stage["terminalConfirmed"])
            self.assertEqual(0, stage["maximumUsd"])
            scoped = self.route("GET", portal_route, 200)
            self.assertEqual(1, scoped["version"])
            self.assertTrue(scoped["events"])
            self.assertTrue(all(event["workspace"] == f.workspace and event["run"] == run for event in scoped["events"]))
            keys = ("workspace", "task", "run", "revision", "state", "stages", "candidate", "effects", "events")
            self.assertEqual({name: trace[name] for name in keys}, {name: scoped[name] for name in keys})
            self.assertIsNone(self.route("GET", portal_route, 404, subject="outsider"))
            self.assertEqual((5, 0, None, "workspace-denied"),
                             self.result("observe", "run", task, run, subject="outsider", include_exit=True))
            self.assertEqual(prior_requests, scm_requests.read_bytes(), "Read-only trace contacted the SCM fixture.")
            return {name: trace[name] for name in keys}

        def ledger():
            return f.sql("orchestrix_test", f"""
                SELECT row_to_json(row) FROM (SELECT job_id, state, dispatch_id, terminal_confirmed,
                    lease_epoch FROM orchestration.scheduled_jobs WHERE job_id='{run}') row;
                SELECT row_to_json(row) FROM (SELECT event_id, evidence_reference, terminal_confirmed, observations
                    FROM accounting.settlement_events WHERE job_id='{run}' ORDER BY event_id) row;
                SELECT row_to_json(row) FROM (SELECT account_id, scope, resource_kind, capacity, consumed, reserved
                    FROM accounting.capacity_accounts ORDER BY account_id) row;
                SELECT row_to_json(row) FROM (SELECT migration_id, name, checksum
                    FROM metadata.schema_migrations ORDER BY migration_id) row;
                SELECT row_to_json(row) FROM (SELECT digest, has_receipt, payload
                    FROM orchestration.draft_publication_events WHERE digest='{digest}' ORDER BY has_receipt) row;
            """).stdout

        def protected_artifacts():
            contents = {}
            for name, directory in (("output", f.output), ("source", self.artifacts)):
                for child in sorted(directory.iterdir()):
                    self.assertFalse(child.is_symlink())
                    if child.is_file():
                        contents[(name, child.name)] = (child.stat().st_size, child.stat().st_mode & 0o777,
                                                        hashlib.sha256(child.read_bytes()).hexdigest())
            return contents

        prior_trace = observe()
        history = f.root / "state/operations-v1.json"
        self.wait(history.is_file, "bounded local runtime history")
        f.stop()
        prior_ledger = ledger()
        prior_artifacts = protected_artifacts()
        self.assertIn(("source", sealed["digest"] + ".source"), prior_artifacts)
        self.assertIn(("output", dispatch.hex + ".response-ref"), prior_artifacts)
        candidate_receipt = f.output / f"{uuid.UUID(run).hex}-{dispatch.hex}.remote-review"
        self.assertIn(("output", candidate_receipt.name), prior_artifacts)
        orphan = uuid.uuid4().hex
        receipt = f.output / "git-scratch-v1" / f"work-{orphan}.owner"
        _local_policy(receipt, ["git-scratch-v1", orphan, f.workspace, run, "stage-candidate-metadata",
                               candidate_receipt.read_text(), str(Path(f.tools["git"]).resolve()), str(candidate_receipt)])
        self.assertTrue(receipt.is_file())

        cutoff = self.local / "recovery-cutoff"
        cutoff.mkdir(mode=0o700)
        dump, assets = cutoff / "portable.dump", cutoff / "artifacts.tar"
        f.command("pg_dump", "-Fc", "--dbname=orchestrix_test", "--file", str(dump))
        dump.chmod(0o600)
        with tarfile.open(assets, "x") as archive:
            archive.add(f.output, arcname="output")
            archive.add(self.artifacts, arcname="source")
        assets.chmod(0o600)
        self.assertEqual(prior_ledger, ledger())
        self.assertEqual(prior_artifacts, protected_artifacts())

        cls.stop_database()
        cls.new_cluster("v08-restored")
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        f.command("pg_restore", "--single-transaction", "--exit-on-error", "--dbname=orchestrix_test", str(dump))
        recovered = cutoff / "recovered"
        recovered.mkdir(mode=0o700)
        with tarfile.open(assets, "r") as archive:
            members = archive.getmembers()
            self.assertTrue(all(member.isdir() or member.isfile() for member in members))
            self.assertLessEqual(sum(member.size for member in members), 64 * 1024 * 1024)
            archive.extractall(recovered, members, filter="data")
            # The safe tar filter intentionally drops directory modes. Reapply exact
            # private custody before publishing the restored roots at their pinned paths.
            for member in members:
                if member.isdir():
                    self.assertEqual(0o700, member.mode & 0o777)
                    (recovered / member.name).chmod(0o700)
        for origin, name in ((f.output, "output"), (self.artifacts, "source")):
            origin.rename(cutoff / ("original-" + name))
            (recovered / name).rename(origin)
        self.assertEqual(prior_ledger, ledger())
        self.assertEqual(prior_artifacts, protected_artifacts())
        self.assertTrue(receipt.is_file())

        history.rename(cutoff / "original-operations-v1.json")
        with os.fdopen(os.open(history, os.O_EXCL | os.O_CREAT | os.O_WRONLY, 0o600), "wb") as stream:
            stream.truncate(history_limit + 1)
        source_reserve = 9223372036854775807
        self.assertLess(shutil.disk_usage(self.artifacts).free, source_reserve)
        f.start_worker(engineering_env=environment | {
            "CONFLUXOR_MANAGEMENT_SOURCE_CUSTODY_MIN_FREE_BYTES": str(source_reserve),
        })
        self.wait(lambda: 0 < history.stat().st_size <= history_limit, "oversized telemetry cache replaced within its byte cap")
        self.assertFalse(receipt.exists(), "Startup did not retire the exact abandoned scratch ticket.")
        self.assertEqual(prior_artifacts, protected_artifacts(), "Scratch cleanup changed retained run evidence.")

        fresh_operation = str(uuid.uuid4())
        fresh_prompt = self.local / "prompt-owner.json"
        request_log = Path(self.peer["requests"])
        prior_requests = request_log.read_bytes()
        fresh = self.cli("run", "intent", project, profiles["owner"], "1", "Build", fresh_operation,
                         "prompt", str(fresh_prompt), expected=201)
        fresh_run = str(uuid.UUID(fresh["run"]))
        self.assertNotEqual(run, fresh_run)
        self.assertEqual("AwaitingSourceAndAuthority", fresh["state"])
        self.assertIsNone(self.cli("run", "capture-source", fresh_operation, fresh_run, expected=409))
        self.assertIsNone(self.cli("run", "execute-intent", fresh_operation, expected=404))
        self.assertIsNone(self.cli("run", "review-intent", fresh_operation, expected=404))
        self.assertEqual("1|0|0", f.sql("orchestrix_test", f"""
            SELECT (SELECT count(*) FROM orchestration.engineering_run_intents
                    WHERE run_id='{fresh_run}' AND operation_id='{fresh_operation}'),
                   (SELECT count(*) FROM orchestration.engineering_source_baselines WHERE run_id='{fresh_run}'),
                   (SELECT count(*) FROM orchestration.scheduled_jobs WHERE job_id='{fresh_run}')
        """).stdout.strip())
        self.assertEqual(prior_requests, request_log.read_bytes(), "Denied capture reached the SCM fixture.")
        self.assertEqual(prior_artifacts, protected_artifacts(), "Denied capture changed protected artifacts.")

        self.assertEqual(sealed, self.begin(operation, intent, "owner"))
        self.sealed_source(sealed)
        self.assertEqual(prior_trace, observe())
        self.assertEqual(reviewed, self.cli("run", "review-intent", operation))
        self.assert_ledger(sealed, reviewed)
        self.assertEqual(prior_ledger, ledger())
        self.assertEqual("1|0", self.publication_counts(digest))
        self.reconcile_draft(args, manifest)

        # A bounded, sparse over-limit artifact exercises stock refusal and safe rollback.
        # It never fills the filesystem or changes another run's storage.
        metadata = f.output / (candidate_receipt.read_text() + ".json")
        saved_metadata = cutoff / "protected-candidate.json"
        metadata.rename(saved_metadata)
        try:
            with os.fdopen(os.open(metadata, os.O_EXCL | os.O_CREAT | os.O_WRONLY, 0o600), "wb") as stream:
                stream.truncate(1024 * 1024 + 1)
            self.assertIsNone(self.cli("run", "review-intent", operation, expected=404))
        finally:
            os.replace(saved_metadata, metadata)
        self.assertEqual(reviewed, self.cli("run", "review-intent", operation))
        self.assertEqual(prior_artifacts, protected_artifacts())
