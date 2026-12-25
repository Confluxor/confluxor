"""Exercise imported Build with real Git, local verification and an isolated signed recipient."""
import base64
from datetime import datetime, timedelta, timezone
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import importlib.util
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import ssl
import subprocess
import tempfile
import threading
import time
import unittest
import uuid


def load(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


HERE = Path(__file__).resolve().parent
journey = load("qualified_imported_journey", HERE / "test_execution_journeys.py")
installed = load("qualified_imported_installed", journey._INSTALLED_RUNTIME)
wire = load("qualified_imported_wire", journey._INSTALLED_RUNTIME.with_name("qualified_runtime.py"))
POSTGRES = "postgres@sha256:97fb53376be3e4fb1a8a61421daa69dcc3bf2fa39bda3259f5245f9a455af1a9"
PROVIDER = "fixture-local"
MODEL = "fixture-model-v1"
SOURCE_PATH = "README.md"
BEFORE = "def in_range(value, lower, upper):\n    return lower < value < upper\n"

DRIVER_PROJECT = r'''
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>Confluxor.Workflows.Tests</AssemblyName>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="@WORKER_PROJECT@" />
  </ItemGroup>
</Project>
'''
DRIVER_SOURCE = r'''
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;
using Confluxor.Worker.WorkSources;

if (!OperatingSystem.IsMacOS() || args is not [var action, var port, var workspace, var owner, var administrator])
    return 2;
if (!WorkSourceConfiguration.SelectMacTlsBackend(Environment.GetEnvironmentVariable))
    return 2;
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct = timeout.Token;
var deployment = PostgreSqlDeploymentIdentity.Orchestrix;
var password = Console.ReadLine() ?? throw new InvalidDataException("Fixture password required.");
await using var database = new PostgreSqlConnectionSource(new(PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback, deployment, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = int.Parse(port), Database = deployment.Test.Database, Username = deployment.Test.Runtime,
    ApplicationName = "QualifiedImportedFixture"
}, password);
var store = new PostgreSqlOrchestrationPersistence(database);
var workspaceId = Guid.Parse(workspace);
var actor = Guid.Parse(owner);
var admin = Guid.Parse(administrator);
if (action == "project")
{
    var created = await store.CreateEngineeringProjectAsync(workspaceId, actor, Guid.NewGuid(), "Qualified fixture",
        EngineeringProjectVisibility.Personal, Current, ct);
    Require(created.Status == SchedulingStatus.Applied && created.Project is not null, "create project");
    Console.WriteLine(created.Project!.Id);
    return 0;
}

string Env(string name) => Environment.GetEnvironmentVariable(name) ?? throw new InvalidDataException("Fixture setting missing.");
string Management(string name) => Env("CONFLUXOR_MANAGEMENT_" + name);
var clock = TimeProvider.System;
var catalog = StockEngineeringCatalog.Load(Management("ENGINEERING_FILE"), store, clock, Env("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"));
catalog.EnableQualifiedSourceFixture();
var independentlyReviewed = PinnedProviderEvidence.Configured("CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS")
    ?? throw new InvalidOperationException("Missing fixture model review evidence.");
catalog.RequireModelQualifications(new(independentlyReviewed, Guid.Parse(Env("FIXTURE_DEPLOYMENT"))));
await using var registry = new ProviderRegistry();
var artifacts = new FileEngineeringCandidateStore(catalog.OutputDirectory, workspaceId);
catalog.Register(registry, null, artifacts);
var policies = EngineeringProfilePolicies.Load(Management("PROFILE_POLICY_FILE"), Management("PROFILE_POLICY_SHA256"));
var capture = new LocalDirectorySourceCapture(Management("REMOTE_SOURCE_POLICY_DIR"), Management("LOCAL_SOURCE_ARTIFACT_DIR"));
var recovery = catalog.ConfigureLocalBuild(Management("LOCAL_BUILD_FILE"), Management("LOCAL_BUILD_SHA256"),
    capture, store, store, policies, registry, allowLocal: false, allowRemote: true);
Require(await recovery.ReconcileExecutionAsync(ct), "reconcile Docker verification");
IEngineeringOutputStore outputs = action == "execute" ? new StopAfterSettledOutput(artifacts) : artifacts;
var workflow = new EngineeringWorkflowService(store, store, registry, catalog, catalog, clock, controls: catalog.Controls, outputs: outputs);

var project = Guid.Parse(Env("FIXTURE_PROJECT"));
var policyId = Guid.Parse(Env("FIXTURE_POLICY"));
var operation = Guid.Parse(Env("FIXTURE_OPERATION"));
EngineeringProfilePolicy? Resolve(EngineeringProfileBinding binding) =>
    policies.ResolvePolicy(workspaceId, project, actor, binding.Policy) is { } policy && policy.Binding == binding ? policy : null;
EngineeringProfilePolicy? ResolveForProject(Guid id, EngineeringProfileBinding binding) => id == project ? Resolve(binding) : null;
var policyBinding = policies.Resolve(workspaceId, project, actor, policyId)
    ?? throw new InvalidOperationException("resolve fixture policy");
var scope = Resolve(policyBinding)?.WorkSource ?? throw new InvalidOperationException("resolve fixture WorkSource");

if (action == "execute")
{
    using var fixture = new WorkSourceLoopbackFixture(Management("WORK_SOURCE_FIXTURE_FILE"), Management("WORK_SOURCE_FIXTURE_SHA256"));
    using var http = WorkSourceConfiguration.CreateFixtureClient(fixture);
    var adapters = WorkSourceConfiguration.Load(Management("WORK_SOURCES"), http, Environment.GetEnvironmentVariable,
        clock, githubFixture: true);
    var backlog = new WorkSourceBacklog(store, adapters, clock) { RequireInvocationAuthority = true };
    await backlog.InitializeAsync(ct);
    var mapped = await store.TransactAsync(tx => tx.SetSourceMapping(scope, admin, "42", actor,
        tx.ReadWorkSource(scope, admin)?.Version ?? -1), ct);
    Require(mapped == SchedulingStatus.Applied, "map GitHub actor");
    var synced = await backlog.SyncAsync(scope, admin, Current, ct);
    Require(synced is { Status: SchedulingStatus.Applied, More: false, Unavailable: false }, $"import GitHub ({synced.Status})");
    var task = await store.TransactAsync(tx => tx.ReadBacklog(workspaceId, actor, Guid.Empty, 20)!.Value.Single(item => item.Source == scope), ct);
    var profile = await store.SaveEngineeringCodeProfileAsync(workspaceId, project, actor, null, Guid.NewGuid(), 0,
        "Qualified imported fixture", policyBinding, false, Current, ct);
    Require(profile.Status == SchedulingStatus.Applied && profile.Profile is not null, "save Build profile");
    var saved = profile.Profile!;
    var registered = await store.CreateEngineeringRunIntentAsync(workspaceId, actor,
        new(operation, project, saved.Id, saved.Revision, WorkflowMode.Build, task.Id, task.Revision, null), Resolve, Current, ct);
    Require(registered is { Status: SchedulingStatus.Applied, Intent.Imported: true }, "register imported intent");
    var intent = registered.Intent!;
    async Task<bool> Authorized(CancellationToken token) =>
        (await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, operation, ResolveForProject, Current, token))?.Intent == intent;
    var captureAuthority = await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, operation, ResolveForProject, Current, ct)
        ?? throw new InvalidOperationException("read pinned source capture authority");
    using var captureLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
    if (captureAuthority.CaptureTimeRemaining is { } captureBudget)
    {
        Require(captureBudget > TimeSpan.Zero, "source capture before its pinned deadline");
        captureLifetime.CancelAfter(captureBudget);
    }
    var captured = await capture.CaptureRemoteAsync(intent, allowLoopbackFixture: true, Authorized, captureLifetime.Token,
        captureAuthority.Instruction)
        ?? throw new InvalidOperationException("capture pinned remote Git");
    var source = await store.SealEngineeringSourceAsync(intent, captured, ResolveForProject, Current, ct)
        ?? throw new InvalidOperationException("seal pinned remote Git");
    Console.WriteLine(source.Digest);
    Console.Out.Flush();
    var admitted = await workflow.SubmitIntentAsync(intent, source, Resolve, Current, ct);
    Require(admitted.Status == SchedulingStatus.Applied, $"admit Build ({admitted.Status}/{admitted.Reason})");
    var (returned, _) = await workflow.ContinueAsync(workspaceId, task.Id, actor, intent.Run, ct, Current);
    throw new InvalidOperationException($"Fixture failed at author interruption ({returned.Status}/{returned.Reason}/{returned.RefusedResource?.Kind})");
}
var acquisition = await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, operation, ResolveForProject, Current, ct)
    ?? throw new InvalidOperationException("read source for export");
var baseline = acquisition.Baseline ?? throw new InvalidOperationException("read sealed source for export");
if (action == "resume")
{
    var intent = acquisition.Intent;
    var (completed, _) = await workflow.ContinueAsync(workspaceId, intent.Task, actor, intent.Run, ct, Current);
    if (completed is { Status: SchedulingStatus.Denied, Job.State: ScheduledState.Completed })
    {
        var state = await store.ReadAsync(ct);
        const string prefix = "v02-verification-failed:";
        var failed = state.Settlements.SingleOrDefault(row => row.Evidence.JobId == intent.Run &&
            row.Evidence.EvidenceReference.StartsWith(prefix, StringComparison.Ordinal));
        if (failed is not null && await artifacts.ReadCandidateAsync(intent.Run,
                "t04-candidate:" + failed.Evidence.EvidenceReference[prefix.Length..], ct) is { } candidate)
            foreach (var check in candidate.Checks)
                Console.WriteLine($"Fixture failed at verification ({check.Outcome}/{check.ExitCode})");
    }
    Require(completed is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Completed },
        $"complete Build ({completed.Status}/{completed.Reason}/{completed.Job?.State}/{completed.RefusedResource?.Kind})");
}
var reviewed = await catalog.ReadLocalVerifiedBuildAsync(acquisition.Intent, ct)
    ?? throw new InvalidOperationException("read independently reviewed Build");
var export = await EngineeringWorkflowApi.ReadExactRemoteExportAsync(acquisition.Intent, baseline, reviewed, capture.ReadAsync, ct)
    ?? throw new InvalidOperationException("prepare exact bytes for export");
Require(export.Evidence.RequiredChecksPassed(["python-boundaries"]) && export.Evidence.HasSeparateReview(),
    "require independent review and local check");
var graph = await workflow.ReadGraphAsync(workspaceId, acquisition.Intent.Task, actor, acquisition.Intent.Run, ct)
    ?? throw new InvalidOperationException("read settled stage graph");
var bytes = JsonSerializer.SerializeToUtf8Bytes(export, EngineeringOutputJson.Default.EngineeringExportResponse);
var projection = new WorkspaceProjection.EngineeringLocalReview(acquisition.Intent, baseline, export.Evidence.DiffDigest)
    { ImportedReview = new(reviewed.CandidateReference!, export.Evidence) };
using var delivered = new MemoryStream();
var delivery = await store.DeliverCheckedResponseAsync(actor, projection, bytes, Current, async (authorized, token) =>
{
    if (authorized()) await delivered.WriteAsync(bytes, token);
}, ct);
Require(delivery == SchedulingStatus.Applied && delivered.ToArray().AsSpan().SequenceEqual(bytes),
    "authorize and write exact export");
Console.WriteLine(JsonSerializer.Serialize(new { export.BaseCommit, export.BaseTree, export.Evidence.DiffDigest,
    export.Evidence.AuthorDispatch, export.Evidence.ReviewDispatch, ExportDigest = Convert.ToHexString(SHA256.HashData(bytes)),
    Diff = Convert.ToBase64String(export.Diff.Span), graph.Stages }));
return 0;

static bool Current() => true; // The test supplies synthetic actor identity at the authenticated API boundary.
static void Require(bool condition, string stage)
{
    if (!condition) throw new InvalidOperationException("Fixture failed at " + stage);
}

sealed class StopAfterSettledOutput(IEngineeringOutputStore inner) : IEngineeringOutputStore
{
    public Task StageAsync(Guid dispatch, string response, CancellationToken token) =>
        inner.StageAsync(dispatch, response, token);

    public async Task<string?> ReadAsync(Guid dispatch, CancellationToken token)
    {
        var output = await inner.ReadAsync(dispatch, token);
        // Generated Build reads the staged response only after confirming its exact settlement.
        if (output is not null) Environment.Exit(73);
        return output;
    }
}
'''

def document(code):
    return "# Interval boundary\n\n```python\n" + code + "```\n"


class DockerDatabase(installed.InstalledEngineeringWorker):
    @classmethod
    def prepare(cls, case):
        cls.root = case.docker_root
        cls.password = secrets.token_hex(32)
        cls.tools = {tool: shutil.which(tool) for tool in ("dotnet", "psql", "git", "openssl")}
        if not all(cls.tools.values()):
            raise RuntimeError("The fixture requires dotnet, psql, git and openssl")
        cls.startup_failures, cls.failure_details, cls.worker_launches, cls.owned_workers = [], [], [], []
        cls.lifecycle_phase = "docker-fixture-setup"
        variables = cls.root / "database.env"
        variables.touch(mode=0o600, exist_ok=False)
        variables.write_text(f"POSTGRES_USER=t05_fixture_admin\nPOSTGRES_PASSWORD={cls.password}\n")
        container = case.docker("run", "-d", "--pull", "never", "--publish", "127.0.0.1::5432",
                                "--env-file", str(variables), POSTGRES)
        case.addClassCleanup(case.docker, "rm", "-f", "-v", container)
        cls.container = container
        variables.unlink()
        host, port = case.docker("port", container, "5432/tcp").rsplit(":", 1)
        if host != "127.0.0.1":
            raise RuntimeError("Fixture PostgreSQL must listen on loopback")
        cls.port = int(port)
        cls.env = {"PATH": os.environ["PATH"], "PGHOST": host, "PGPORT": port, "PGUSER": "t05_fixture_admin",
                   "PGPASSWORD": cls.password, "PGDATABASE": "postgres", "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
                   "NUGET_HTTP_CACHE_PATH": str(cls.root / "nuget-http")}
        for _ in range(100):
            if cls.command("psql", "-XqAt", "-c", "SELECT 1", expected=None).returncode == 0:
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("Disposable PostgreSQL did not become ready")
        cls.prepare_databases()
        driver = cls.root / "driver"
        driver.mkdir(mode=0o700)
        worker = journey.ROOT / "src/Confluxor.Worker/Confluxor.Worker.csproj"
        project = driver / "QualifiedImportedRuntime.csproj"
        project.write_text(DRIVER_PROJECT.replace("@WORKER_PROJECT@", str(worker)))
        (driver / "Program.cs").write_text(DRIVER_SOURCE)
        build = cls.command("dotnet", "publish", str(project), "-c", "Release", "--no-self-contained",
                            "--disable-build-servers", "-m:1", "-o", str(cls.root / "qualified-worker"), expected=None)
        if build.returncode:
            for line in build.stdout.splitlines():
                if re.search(r"error [A-Z]{2}\d+", line):
                    print(line.split(" [", 1)[0], flush=True)
            raise RuntimeError("The qualified runtime driver did not build")


class QualifiedImportedRuntime(journey._StockRemoteJourney, unittest.TestCase):
    Runtime = DockerDatabase

    @classmethod
    def setUpClass(cls):
        cls.docker_path = str(Path(shutil.which("docker")).resolve())
        cls.docker_socket = os.environ.get("CONFLUXOR_V08_DOCKER_SOCKET", str(Path.home() / ".docker/run/docker.sock"))
        custody = Path(os.environ["CONFLUXOR_QUALIFIED_FIXTURE_CUSTODY"]).resolve(strict=True)
        if custody.stat().st_mode & 0o077 or custody.stat().st_uid != os.getuid():
            raise RuntimeError("Fixture custody must be owner-private")
        scratch = tempfile.TemporaryDirectory(prefix="qualified-runtime-", dir=custody)
        cls.addClassCleanup(scratch.cleanup)
        cls.docker_root = Path(scratch.name)
        cls.docker_config = cls.docker_root / "docker-config"
        cls.docker_config.mkdir(mode=0o700)
        cls.engine_id, engine_os = cls.docker("info", "--format", "{{.ID}} {{.OSType}}").split()
        if engine_os != "linux" or cls.docker("image", "inspect", "--format", "{{len .Config.Volumes}}",
                                             journey._LOCAL_IMAGE) != "0":
            raise RuntimeError("The pinned local verification image is required")
        cls.Runtime.prepare(cls)

    def test_import_revise_review_verify_and_export(self):
        runtime = self.runtime
        driver = runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"
        def invoke(action, env=None):
            return runtime.command("dotnet", str(driver), action, str(runtime.port), runtime.workspace,
                                   runtime.owner, runtime.admin,
                                   data=runtime.password + "\n", env=env, expected=None)
        project_result = invoke("project")
        self.assertEqual(0, project_result.returncode)
        project = str(uuid.UUID(project_result.stdout.strip()))
        runtime.command("dotnet", str(runtime.seed), "global-compute", *runtime.seed_args, data=runtime.password + "\n")
        runtime.command("dotnet", str(runtime.seed), "routes", *runtime.seed_args, runtime.source_task,
                        data=runtime.password + "\n")
        peer = self.peer
        self.prepare_delivery_source()
        connection = str(uuid.uuid4())
        container = str(peer["repositoryId"])
        calls = []
        failures = []
        endpoint, der = self.recipient(calls, failures)
        env, qualification, expiry = self.qualification(endpoint, der)
        catalog = self.local / "qualified-catalog.json"
        excluded = {"context", "jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected", "draftTarget", "includePriorDraftEvidence"}
        config = {key: value for key, value in runtime.base_catalog.items() if key not in excluded}
        config.update(profile="qualified-inference", version=2,
                      checks=[], readPaths=[runtime.source_path], writablePaths=[],
                      gateways={"evidenceFiles": [str(qualification)], "runs": [], "directIntents": True})
        catalog_pin = journey._local_policy(catalog, config)
        build = self.local / "qualified-build.json"
        checker = journey._BOUNDARY_CHECK.replace(
            'exec(compile(source.read(), path, "exec"), namespace)',
            'exec(compile(source.read().split(bytes([96])*3)[1][7:], path, "exec"), namespace)')
        verification = dict(backend="docker", dockerExecutable=self.docker_path, dockerSocket=self.docker_socket,
                            dockerConfigDirectory=str(self.docker_config), image=journey._LOCAL_IMAGE,
                            checks={"python-boundaries": ["/usr/bin/python3", "-I", "-B", "-c", checker, SOURCE_PATH, "in_range"]},
                            containmentApproved=True, ownershipDirectory=str(self.local / "ownership"), engineId=self.engine_id)
        build_pin = journey._local_policy(build, dict(version=3, catalog=catalog_pin, recipient=PROVIDER,
            model=MODEL, funding="Local", maximumUsd=0, reviewImportedBuild=True, writablePaths=[SOURCE_PATH],
            qualifiedEvidence=env.pop("qualificationDigest"), grantExpiresAt=expiry, verification=verification))
        policy = dict(id=str(uuid.uuid4()), workspace=runtime.workspace, project=project, repository=self.repo,
                      sourceKind="remote-git", sourcePolicy=self.source_policy, executionPolicy=build_pin,
                      principals=[runtime.owner], workSourceConnection=connection, workSourceContainer=container)
        profiles = dict(version=1, policies=[policy])
        profile_file = self.local / "qualified-profiles.json"
        profile_pin = journey._local_policy(profile_file, profiles)
        fixture_file = self.local / "qualified-source-fixture.json"
        fixture_pin = journey._local_policy(fixture_file, dict(version=1, origin=peer["uri"],
            certificatePath=peer["cert"], certificateSha256=peer["pin"]))
        owner, repo = peer["repository"].split("/")
        source = dict(workspace=runtime.workspace, connectionId=connection, container=container, kind="github",
                      owner=owner, repository=repo, readers=[runtime.owner], freshnessMinutes=60,
                      credential="CONFLUXOR_WORK_SOURCE_TOKEN_QUALIFIED_FIXTURE")
        prefix = "CONFLUXOR_MANAGEMENT_"
        env.update({prefix + k: v for k, v in dict(ENGINEERING_FILE=str(catalog), LOCAL_BUILD_FILE=str(build),
            LOCAL_BUILD_SHA256=build_pin, PROFILE_POLICY_FILE=str(profile_file), PROFILE_POLICY_SHA256=profile_pin,
            REMOTE_SOURCE_POLICY_DIR=str(self.local / "policies"), LOCAL_SOURCE_ARTIFACT_DIR=str(self.artifacts),
            WORK_SOURCE_FIXTURE_FILE=str(fixture_file), WORK_SOURCE_FIXTURE_SHA256=fixture_pin,
            WORK_SOURCES=json.dumps([source]), WORK_SOURCE_TLS_BACKEND="platform").items()})
        env.update(FIXTURE_PROJECT=project, FIXTURE_POLICY=policy["id"], FIXTURE_OPERATION=str(uuid.uuid4()))
        env[source["credential"]] = Path(peer["workSourceCredential"]).read_text().strip()
        for key in ("PATH", "PGHOST", "PGPORT", "PGUSER", "PGDATABASE"):
            env[key] = runtime.env[key]
        env["HOME"] = str(runtime.root)
        def run(action, expected):
            result = invoke(action, env)
            if result.returncode != expected:
                stages = [line.strip() for line in result.stdout.splitlines()
                          if "Fixture failed at " in line or line.startswith("Work source read failure")]
                stages.extend(line.group(1) for line in re.finditer(
                    r"(?m)^(?:Unhandled exception\. |\s+at )([\w.+<>]+)(?=[:(])", result.stdout))
                self.fail(f"qualified runtime exit {result.returncode} after {len(calls)} recipient calls · " + " · ".join(stages))
            return result.stdout.strip().splitlines()[-1]

        sealed = run("execute", 73)
        self.assertEqual(1, len(calls))
        packet = run("resume", 0)
        snapshot = (self.artifacts / (sealed + ".source")).read_bytes()
        self.assertEqual(sealed, hashlib.sha256(snapshot).hexdigest())
        capture = json.loads(snapshot)
        self.assertEqual((peer["commit"], peer["tree"]), (capture["remote"]["commit"], capture["remote"]["tree"]))
        entry, = capture["files"]
        self.assertEqual(SOURCE_PATH, entry["path"])
        self.assertTrue(document(BEFORE).encode() == base64.b64decode(entry["content"], validate=True))
        export = json.loads(packet)
        self.assertEqual((peer["commit"], peer["tree"]), (export["BaseCommit"], export["BaseTree"]))
        diff = base64.b64decode(export["Diff"], validate=True)
        self.assertEqual(export["DiffDigest"], hashlib.sha256(diff).hexdigest().upper())
        self.assertIn(b"return lower <= value < upper", diff)
        self.assertFalse(failures)
        stages = {stage["Role"]: stage for stage in export["Stages"]}
        roles = ["author", "review", "author-revision", "review-revision"]
        self.assertEqual(set(roles) | {"verify"}, set(stages))
        self.assertEqual([stages[role]["Dispatch"] for role in roles], calls)
        self.assertEqual(len(roles), len(set(calls)))
        self.assertEqual(calls[-2:], [export["AuthorDispatch"], export["ReviewDispatch"]])
        for stage in stages.values():
            self.assertTrue(stage["Settlement"] and stage["TerminalConfirmed"] and stage["MaximumUsd"] == 0)
            slot, = (row for row in stage["Resources"] if row["Kind"] == "LocalComputeSlots" and row["Scope"] == "Provider")
            self.assertEqual((1, 0), (slot["Reserved"], slot["Held"]))
        self.assertEqual(("engine", ["review-revision"]), (stages["verify"]["Provider"], stages["verify"]["Prerequisites"]))
        self.assertEqual(export["ExportDigest"], json.loads(run("export", 0))["ExportDigest"])
        self.assertEqual(len(roles), len(calls))
        print("Qualified imported Build verified: settled author resumed without replay, 4 distinct settled calls, "
              "1 protected check, identical export after restart.",
              flush=True)

    def prepare_delivery_source(self):
        peer = self.peer
        checkout = Path(peer["bareRepository"]).parents[2] / "checkout"
        (checkout / SOURCE_PATH).write_text(document(BEFORE))
        git = self.runtime.git
        git("-C", str(checkout), "add", SOURCE_PATH)
        git("-C", str(checkout), "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "commit", "-qm", "Add the documented fixture boundary")
        git("--git-dir", peer["bareRepository"], "fetch", "--quiet", str(checkout), "main:main")
        peer["commit"] = git("-C", str(checkout), "rev-parse", "HEAD")
        peer["tree"] = git("-C", str(checkout), "rev-parse", "HEAD^{tree}")
        self.state(sha=peer["commit"], issueTitle="Keep the documented interval lower endpoint inclusive")
        source = dict(version=1, repository=self.repo, repositoryId=peer["repositoryId"],
                      repositoryName=peer["repository"], principal=self.runtime.owner, scmActorId=42, branch="main",
                      commit=peer["commit"], files=[SOURCE_PATH], gitExecutable=str(Path(self.runtime.tools["git"]).resolve()),
                      apiCredential=peer["apiCredential"], gitCredential=peer["gitCredential"],
                      credentialExpiresAt=(datetime.now(timezone.utc) + timedelta(minutes=20)).isoformat(),
                      gitPublicKeyPin=peer["gitPublicKeyPin"], fixtureApiOrigin=peer["uri"], fixtureGitOrigin=peer["uri"],
                      fixtureCa=peer["cert"], fixtureCaSha256=peer["pin"])
        changed = self.local / "policies" / "qualified-source.json"
        digest = journey._local_policy(changed, source)
        changed.rename(changed.with_name(digest + ".json"))
        self.source_policy = digest

    def qualification(self, endpoint, der):
        runtime = self.runtime
        key, anchor = self.local / "qualifier.pem", self.local / "qualifier.der"
        runtime.openssl("genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", str(key))
        anchor.write_bytes(runtime.openssl("pkey", "-in", str(key), "-pubout", "-outform", "DER"))
        now = datetime.now(timezone.utc)
        stamp = lambda seconds: (now + timedelta(seconds=seconds)).isoformat()
        pin = wire.digest(der)
        payload = dict(version=1, contract="orchestrix-inference-v1", provider=PROVIDER, model=MODEL,
            modelRevision="synthetic-immutable-revision-v1", funding="local", endpoint=endpoint, certificateSha256=pin,
            tlsRootDer=wire.encode(der), recipient=PROVIDER, location="inside", enforcement="contained-offline-v1",
            healthy=True, modelReady=True, assessmentSha256=wire.digest(b"synthetic"), localMemoryMiB=2048,
            maximumConcurrent=1, priceVersion="fixture-v1", currency="USD", maximumUsd=0, prepaidBalanceUsd=None,
            inputBytes=65536, inputTokens=32000, outputTokens=4096, outputBytes=16000, verifiedAt=stamp(-1),
            statusExpiresAt=stamp(240), expiresAt=stamp(600),
            observations=[dict(fixture=name, reviewVersion="fixture-v1", reviewedAt=stamp(-2), latencyMs=15,
                               totalTokens=34, passed=True) for name in ("boundary", "review")])
        signed = json.dumps(payload).encode()
        signature = wire.p1363(runtime.openssl("dgst", "-sha256", "-sign", str(key), data=signed))
        evidence = self.local / "qualification.json"
        journey._local_policy(evidence, dict(version=1, algorithm="ES256", payload=wire.encode(signed),
                                              signature=wire.encode(signature)))
        credential = "CONFLUXOR_GATEWAY_TOKEN_" + wire.digest((PROVIDER + "\n" + endpoint + "\n" + pin).encode())
        deployment = str(uuid.uuid4())
        review = self.local / "reviewed-model.json"
        review_pin = journey._local_policy(review, dict(version=1, deployment=deployment, qualifications=[
            dict(provider=PROVIDER, model=MODEL, modelRevision=payload["modelRevision"],
                 gatewayQualificationSha256=wire.digest(signed).lower(), reviewSha256=wire.digest(b"fixture review").lower(),
                 qualifiedAtUtc=stamp(-1), expiresAtUtc=stamp(590))]))
        env = {"CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY": str(anchor), "qualificationDigest": wire.digest(signed),
               "CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE": str(review),
               "CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_SHA256": review_pin, "FIXTURE_DEPLOYMENT": deployment,
               credential: json.dumps(dict(provider=PROVIDER, endpoint=endpoint, certificateSha256=pin,
                                            token="qualified-fixture-token"))}
        return env, evidence, stamp(590)

    def recipient(self, calls, failures):
        case, runtime = self, self.runtime
        cert, key = self.local / "recipient.pem", self.local / "recipient.key"
        runtime.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=127.0.0.1",
                        "-addext", "subjectAltName=IP:127.0.0.1", "-keyout", str(key), "-out", str(cert))

        class Recipient(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, *_):
                pass

            def do_POST(self):
                try:
                    result = self.dispatch()
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(result)))
                    self.end_headers()
                    self.wfile.write(result)
                except (AssertionError, KeyError, ValueError) as failure:
                    failures.append(type(failure).__name__)
                    self.send_error(400)

            def dispatch(self):
                case.assertEqual("/v1/dispatch", self.path)
                case.assertTrue(self.headers["Authorization"] == "Bearer qualified-fixture-token")
                size = int(self.headers["Content-Length"])
                case.assertTrue(0 < size <= 512 * 1024)
                request_bytes = self.rfile.read(size)
                request = json.loads(request_bytes)
                scope = request["scope"]
                case.assertTrue((runtime.workspace, runtime.owner) == (scope["workspace"], scope["member"]))
                lineage = (scope["task"], scope["revision"])
                if not calls:
                    case.lineage = lineage
                case.assertTrue(case.lineage == lineage)
                case.assertTrue((PROVIDER, MODEL, "local", 0) ==
                                (request["provider"], request["model"], request["funding"], request["maximumUsd"]))
                prompt = json.loads(request["input"])
                source, = case.artifacts.glob("*.source")
                baseline = hashlib.sha256(source.read_bytes()).hexdigest()
                case.assertTrue(prompt["baseRevision"] == baseline)
                number = len(calls)
                case.assertLess(number, 4)
                case.assertEqual(("author-v3", "review-v3", "author-v3", "review-v3")[number], prompt["stage"])
                path = SOURCE_PATH
                accepted = document(BEFORE.replace("lower <", "lower <="))
                initial = accepted.replace("< upper", "<= upper")
                response = dict(version=3, policy=prompt["policy"])
                if number in (0, 2):
                    grant, = prompt["writable"]
                    case.assertEqual(path, grant["path"])
                    case.assertEqual(number == 2, "review" in prompt)
                    response.update(baseRevision=baseline, edits=[dict(path=path, beforeSha256=grant["beforeSha256"],
                                                                       utf8=accepted if number == 2 else initial)])
                else:
                    case.assertTrue(prompt["structuredReview"])
                    case.assertTrue(prompt["edits"][0]["utf8"] == (initial if number == 1 else accepted))
                    findings = [dict(severity="error", path=path, finding="The upper endpoint is included.",
                                     requestedChange="Keep the upper endpoint excluded.")] if number == 1 else []
                    response.update(diff=prompt["diff"], disposition="revise" if number == 1 else "accept", findings=findings)
                dispatch = scope["dispatch"]
                case.assertNotIn(dispatch, calls)
                for previous in calls:
                    settled = runtime.sql("orchestrix_test", "SELECT count(*) FROM accounting.settlement_events "
                        "WHERE terminal_confirmed AND evidence_reference='execution:" + uuid.UUID(previous).hex + "'")
                    case.assertEqual("1", settled.stdout.strip())
                calls.append(dispatch)
                return json.dumps(dict(dispatch=dispatch, version=request["version"], model=MODEL,
                    requestSha256=wire.digest(request_bytes), funding="local", priceVersion=request["priceVersion"],
                    currency="USD", actualUsd=0, text=json.dumps(response), inputTokens=500, outputTokens=160,
                    cachedInputTokens=0, cacheWriteInputTokens=None, reasoningOutputTokens=None)).encode()

        server = ThreadingHTTPServer(("127.0.0.1", 0), Recipient)
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.load_cert_chain(cert, key)
        server.socket = tls.wrap_socket(server.socket, server_side=True)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return f"https://127.0.0.1:{server.server_port}/v1/dispatch", runtime.openssl("x509", "-in", str(cert), "-outform", "DER")


def load_tests(loader, tests, pattern):
    return loader.loadTestsFromTestCase(QualifiedImportedRuntime)


if __name__ == "__main__":
    unittest.main()
