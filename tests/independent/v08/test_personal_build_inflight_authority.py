"""Reproduce the run 160 in-flight cancellation on the scheduled imported Build path.

A controlled personal subscription receiver replaces the dedicated sender. The
Worker observes its installation catalogue at t=0, hands the author request to
the receiver at t=22 s and receives a valid author result at t=40 s. Permit,
grant, source and provider deadlines stay valid throughout. No provider,
network service or installed profile is contacted.

INFLIGHT_EXPECT=baseline asserts the historical cancellation near t=30 s.
The default asserts durable completion of the same request, refusal of a new
launch at t=31 s, and cancellation on real route withdrawal or catalogue expiry.
INFLIGHT_TRACE_DIR, when set, receives one JSON trace per scenario.
"""
import importlib.util
import json
import os
from pathlib import Path
import select
import shutil
import socket
import ssl
import subprocess
import threading
import time
import unittest
from unittest.mock import patch
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import uuid

HERE = Path(__file__).resolve().parent
_spec = importlib.util.spec_from_file_location("inflight_funded", HERE / "test_qualified_imported_funding.py")
funded = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(funded)
local, journey, wire = funded.local, funded.journey, funded.wire
installed = local.installed

PROVIDER = "fixture-subscription"
MODEL = "fixture-model"
EXPECT = os.environ.get("INFLIGHT_EXPECT", "fixed")
# ContinueAsync reaches the receiver about 2.7 s after it starts on the reference Mac.
LAUNCH_LEAD_MS = int(os.environ.get("INFLIGHT_LAUNCH_LEAD_MS", "2600"))
STATES = ["Queued", "Deferred", "Leased", "Dispatching", "ReconciliationRequired", "Completed", "Cancelled",
          "Rejected", "AwaitingClarification"]
POLICY_DENIED = 12  # Governance "after" = SchedulingReason.PolicyDenied marks a revocation during invocation.
DENIED = 2  # GovernanceOutcome.Denied
CONTINUATION = 2  # GovernanceRule.EngineeringContinuation
SEED_PROJECT = installed.ROOT / "tests/independent/engineering/Seed.csproj"
SEED_DLL = installed.ROOT / "tests/independent/engineering/bin/Debug/net10.0/Seed.dll"
MIGRATIONS = installed.ROOT / "src/Orchestrix.Persistence.PostgreSql/Migrations/Sql"

USINGS = """using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Confluxor.Worker.Inference;
"""

PERSONAL_COMPOSITION = r'''
TimeProvider clock = Environment.GetEnvironmentVariable("FIXTURE_CLOCK_SIGNAL") is { } clockSignal
    ? new SignalClock(clockSignal) : TimeProvider.System;
var installation = new PersonalSenderInstallation(Guid.Parse(Env("FIXTURE_INSTALLATION")), Env("FIXTURE_PROFILE"));
var personalRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    ".confluxor-local-profiles", Env("FIXTURE_PROFILE"));
var identityDirectory = Path.Combine(personalRoot, "profile");
var grantDirectory = Path.Combine(identityDirectory, "chatgpt-registration");
var receiverDirectory = Path.Combine(identityDirectory, "engineering", "senders", "subscription");
var providerCustody = Env("FIXTURE_CUSTODY_DIR");
var personalRoute = new NativeInferenceRoute(Env("FIXTURE_PROVIDER"), NativeInferenceRoute.ChatGpt, Env("FIXTURE_MODEL"),
    "registered-oauth", 32768, 1024, 30) { SubscriptionInputLimits = new SubscriptionInputLimits(2000, 32768) };
const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
void WritePrivate(string directory, string name, byte[] contents)
{
    using var output = new FileStream(Path.Combine(directory, name), new FileStreamOptions
    {
        Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
    });
    output.Write(contents);
}
async Task<PersonalSubscriptionQualification.Verified> ObserveCatalogue(string settingsPin)
{
    await PersonalSubscriptionQualification.ObserveAsync(receiverDirectory, settingsPin, clock, _ => new FixtureCatalogue(), ct);
    return PersonalSubscriptionQualification.Read(receiverDirectory, settingsPin, installation, clock, clock.GetUtcNow());
}
void Trace(object value)
{
    Console.WriteLine("TRACE " + JsonSerializer.Serialize(value));
    Console.Out.Flush();
}
if (action == "observe")
{
    foreach (var directory in new[] { personalRoot, identityDirectory, grantDirectory, Path.Combine(identityDirectory, "engineering"),
                 Path.Combine(identityDirectory, "engineering", "senders"), receiverDirectory,
                 Path.Combine(personalRoot, "s"), Path.Combine(personalRoot, "l") })
        Directory.CreateDirectory(directory, PrivateDirectory);
    WritePrivate(personalRoot, "installation", Encoding.ASCII.GetBytes($"named-v1:{installation.Profile}:{installation.Deployment:D}\n"));
    var session = new ChatGptRegistration.Session(personalRoute.Id, personalRoute.Model, "fixture-host", "fixture-client",
        "fixture-subject", "fixture-access", "fixture-refresh", DateTimeOffset.UtcNow.AddMinutes(30),
        ["resource.invoke", "chatgpt.tokens.use.direct"]);
    WritePrivate(grantDirectory, "host.json", JsonSerializer.SerializeToUtf8Bytes(session.HostId));
    new ChatGptCredentialStore(grantDirectory, personalRoute).Replace(session);
    var listenerPem = File.ReadAllBytes(Env("FIXTURE_LISTENER_PEM"));
    using var listenerCertificate = X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(listenerPem));
    WritePrivate(receiverDirectory, "listener.pem", listenerPem);
    using var permitAuthority = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var authorityKey = permitAuthority.ExportSubjectPublicKeyInfo();
    var authorityDigest = DedicatedProviderSender.Digest(authorityKey);
    WritePrivate(receiverDirectory, "authorization.der", authorityKey);
    var activated = Encoding.UTF8.GetBytes(ChatGptCredentialStore.ProjectCredential(personalRoute, session));
    WritePrivate(receiverDirectory, "subscription.json", activated);
    var permitLedger = Path.Combine(personalRoot, "l");
    using var permitLedgerRoot = PosixPrivateStorage.OpenDirectory(permitLedger);
    var senderConfiguration = new DedicatedProviderSender.Configuration(1, PosixPrivateStorage.User, PosixPrivateStorage.User,
        personalRoute, authorityDigest, 4096, null, "fixture-price", null, null,
        SubscriptionCredentialSha256: DedicatedProviderSender.Digest(activated), PermitLedgerDirectory: permitLedger,
        PermitLedgerIdentity: PosixPrivateStorage.Identity(permitLedgerRoot),
        SubscriptionGrantBindingSha256: SenderSubscriptionActivation.Binding(session), RequireCommittedHandoff: true)
        { PersonalInstallation = installation };
    WritePrivate(receiverDirectory, "configuration.json", JsonSerializer.SerializeToUtf8Bytes(senderConfiguration, QualifiedGateway.Json));
    var receiverSettings = new DedicatedSubscriptionNativeHost.Settings(1, int.Parse(Env("FIXTURE_RECEIVER_PORT"), CultureInfo.InvariantCulture),
        installation.Deployment, null, null, DedicatedProviderSender.Digest(listenerCertificate.RawData),
        DateTimeOffset.UtcNow.AddSeconds(-1), "127.0.0.1", 41235, "fixture", "fixture", authorityDigest, Guid.NewGuid(),
        MacTlsIngressPath: "/usr/bin/true", MacTlsIngressSha256: authorityDigest, MacSocketDirectory: Path.Combine(personalRoot, "s"))
        { PersonalInstallation = installation, QualificationMode = PersonalSubscriptionQualification.EvidenceKind };
    var receiverSettingsBytes = JsonSerializer.SerializeToUtf8Bytes(receiverSettings, QualifiedGateway.Json);
    WritePrivate(receiverDirectory, "native-receiver.json", receiverSettingsBytes);
    var receiverPin = DedicatedProviderSender.Digest(receiverSettingsBytes);
    var verified = await ObserveCatalogue(receiverPin);
    // The Worker reads only the controlled receiver token, under the binding it derives for this route.
    var recipient = verified.Evidence.Recipient;
    var listenerSha256 = verified.Evidence.ListenerCertificateSha256;
    using (PosixPrivateStorage.OpenLockFile(providerCustody, "rotation.lock")) { }
    var receiverCredential = JsonSerializer.Serialize(new { provider = personalRoute.Id, endpoint = recipient,
        certificateSha256 = listenerSha256, token = "qualified-fixture-token" });
    var credentialVersion = Guid.NewGuid();
    using var credentialStream = new MemoryStream(Encoding.UTF8.GetBytes(receiverCredential));
    var commitment = ProviderCredentialVersion.Stage(providerCustody, credentialVersion, credentialStream);
    var versionBytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, routes = new[] { new {
        provider = personalRoute.Id, model = personalRoute.Model,
        binding = QualifiedGateway.CredentialBinding(personalRoute.Id, recipient, listenerSha256), credentialVersion, commitment } } });
    WritePrivate(providerCustody, "versions.json", versionBytes);
    WritePrivate(providerCustody, "credential-epoch.json", JsonSerializer.SerializeToUtf8Bytes(new { version = 1, generation = 1,
        phase = "active", artifacts = new { provider = Digest(versionBytes) } }));
    Console.WriteLine(JsonSerializer.Serialize(new { epoch = verified.EpochSha256, settingsPin = receiverPin, receiverDirectory,
        identityDirectory, recipient, observedUtc = verified.Evidence.ObservedUtc, expiresUtc = verified.Evidence.ExpiresUtc,
        grantExpiresUtc = verified.GrantExpiresAt }));
    return 0;
}
var personalPin = Env("FIXTURE_RECEIVER_PIN");
await ObserveCatalogue(personalPin);
var personalSelection = PersonalCatalogueSelection.ReadLaunch(Environment.GetEnvironmentVariable, installation.Deployment)
    ?? throw new InvalidOperationException("Fixture failed at personal launch selection");
var credentialMarker = Path.Combine(providerCustody, "credential-epoch.json");
var credentialFence = CredentialEpochFence.LoadProviderOnly(credentialMarker, Digest(File.ReadAllBytes(credentialMarker)));
var providerCredentials = new ProviderEpochCredentials(credentialFence, Path.Combine(providerCustody, "versions.json"), providerCustody);
var catalog = StockEngineeringCatalog.LoadForInstallation(Management("ENGINEERING_FILE"), store, clock, null, null,
    credentialFence.Current, null, null, personalInstallation: true, personalCatalogue: personalSelection);
'''

OBSERVE_AT_ADMISSION = r'''
    // t=0: the observation the admitted request and its in-flight watcher both rely on.
    var observation = await ObserveCatalogue(personalPin);
    var t0 = observation.Evidence.ObservedUtc;
    File.WriteAllText(Env("FIXTURE_T0_FILE"), t0.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
    Trace(new { @event = "observation", observedUtc = t0, expiresUtc = observation.Evidence.ExpiresUtc, run = intent.Run, task = task.Id });
    var admitted = await workflow.SubmitIntentAsync(intent, source, Resolve, Current, ct);'''

LAUNCH_AT_OFFSET = r'''
    var launchAt = t0.AddSeconds(double.Parse(Env("FIXTURE_LAUNCH_SECONDS"), CultureInfo.InvariantCulture))
        .AddMilliseconds(-int.Parse(Env("FIXTURE_LAUNCH_LEAD_MS"), CultureInfo.InvariantCulture));
    var launchDelay = launchAt - DateTimeOffset.UtcNow;
    Require(launchDelay > TimeSpan.Zero, "launch scheduling before the requested offset");
    await Task.Delay(launchDelay, ct);
    Trace(new { @event = "continue", at = DateTimeOffset.UtcNow });
    var (returned, _) = await workflow.ContinueAsync(workspaceId, task.Id, actor, intent.Run, ct, Current);
    Trace(new { @event = "returned", at = DateTimeOffset.UtcNow, status = returned.Status.ToString(), reason = returned.Reason.ToString(),
        state = returned.Job?.State.ToString(), refused = returned.RefusedResource?.Kind.ToString() });
    if (Env("FIXTURE_FUNDING") == "Subscription") return 75;'''

PROJECTION_BUMP = r'''
if (action == "projection-bump")
{
    Task<BacklogItem> ReadProjection() => store.TransactAsync(tx =>
        tx.ReadBacklog(workspaceId, actor, Guid.Empty, 20)!.Value.Single(item => item.Source == scope), ct);
    var prior = await ReadProjection();
    var changed = await store.TransactAsync(tx => tx.SetSourceMapping(scope, admin, "99", actor,
        tx.ReadWorkSource(scope, admin)?.Version ?? -1), ct);
    var next = await ReadProjection();
    Require(changed == SchedulingStatus.Applied && prior.Id == next.Id && prior.Revision != next.Revision &&
        prior.Issue?.ContentRevision is { } content && next.Issue?.ContentRevision == content,
        "bump the authenticated projection without changing the sealed issue identity");
    return 0;
}
'''

JOINED_RECOVERY_CHECKS = r'''
if (action == "drained-maintenance")
{
    catalog.Controls.StopAll();
    var state = await store.BindBuildRuntimeAsync(ct);
    Require(state is { Enabled: false, ActiveLeases: 0, UnresolvedDispatches: 1 },
        "drain with exactly one unresolved reviewer");
    var id = Guid.Parse(Env("FIXTURE_DEPLOYMENT"));
    var entered = await store.ChangeBuildMaintenanceAsync(id, actor, Guid.NewGuid(), state!.Epoch, true, Current, ct);
    Require(entered is { Status: SchedulingStatus.Applied, State: { Enabled: true, ActiveLeases: 0, UnresolvedDispatches: 1 } },
        "enter maintenance while retaining the original uncertain operation");
    var exited = await store.ChangeBuildMaintenanceAsync(id, actor, Guid.NewGuid(), entered.State!.Epoch, false, Current, ct);
    Require(exited is { Status: SchedulingStatus.Applied, State: { Enabled: false, ActiveLeases: 0, UnresolvedDispatches: 1 } } &&
        exited.State.Epoch == state.Epoch + 2, "leave maintenance without changing the uncertain operation");
    return 0;
}
if (action == "duplicate-submissions")
{
    var intent = acquisition.Intent;
    var currentTask = await store.TransactAsync(tx =>
        tx.ReadBacklog(workspaceId, actor, Guid.Empty, 20)!.Value.Single(item => item.Id == intent.Task), ct);
    var requests = Enumerable.Range(0, 2).Select(_ => PrepareDuplicate()).ToArray();
    var duplicates = await Task.WhenAll(requests);
    await Task.WhenAll(duplicates.Select(SubmitDuplicateAsync));
    return 0;

    async Task<(EngineeringRunIntent Intent, EngineeringSourceBaseline Source)> PrepareDuplicate()
    {
        var request = new EngineeringRunIntentRequest(Guid.NewGuid(), intent.Project, intent.Profile,
            intent.ProfileRevision, WorkflowMode.Build, intent.Task, currentTask.Revision, null);
        var registered = await store.CreateEngineeringRunIntentAsync(workspaceId, actor, request, Resolve, Current, ct);
        Require(registered is { Status: SchedulingStatus.Applied, Intent: not null }, "prepare an authorized duplicate for the same task");
        var competing = registered.Intent!;
        return (competing, await CaptureExactAsync(competing) ?? throw new InvalidOperationException("seal competing exact source"));
    }

    async Task SubmitDuplicateAsync((EngineeringRunIntent Intent, EngineeringSourceBaseline Source) duplicate)
    {
        var result = await workflow.SubmitIntentAsync(duplicate.Intent, duplicate.Source, Resolve, Current, ct);
        for (var retry = 0; retry < 10 && result.Reason == SchedulingReason.WorkUnavailable; retry++)
        {
            await Task.Delay(300, ct);
            result = await workflow.SubmitIntentAsync(duplicate.Intent, duplicate.Source, Resolve, Current, ct);
        }
        Require(result is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.TaskExecutionConflict,
            Job: null, RefusedResource: null }, $"reject the competing run at the task head ({result.Status}/{result.Reason})");
    }
}
if (action == "published-timeline")
{
    var intent = acquisition.Intent;
    var presented = await workflow.ReadGraphPresentationAsync(workspaceId, intent.Task, actor, intent.Run, ct);
    Require(presented?.Value is { Lifecycle.State: "Published" } timeline &&
        timeline.Attempts.Count(item => item is { Stage: "Author", TerminalConfirmed: true }) == 1 &&
        timeline.Attempts.Count(item => item is { Stage: "Review", TerminalConfirmed: true }) == 1 &&
        timeline.Attempts.Count(item => item is { Stage: "Review", State: "ReconciliationRequired", TerminalConfirmed: false }) == 1 &&
        timeline.Attempts.Where(item => item.Stage is "Author" or "Review").All(item => item.Dispatch.HasValue),
        "the authenticated timeline preserves the completed stages and interrupted review");
    Require(await store.ReadBuildMaintenanceAsync(ct) is { Enabled: false, ActiveLeases: 0, UnresolvedDispatches: 1 },
        "publish with no orphaned active occupancy and one retained unresolved review");
    return 0;
}
'''

FIXTURE_TYPES = r'''
sealed class FixtureCatalogue : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri != ChatGptRegistration.ModelsEndpoint ||
            request.Headers.Authorization?.Parameter != "fixture-access")
            throw new InvalidOperationException("Catalogue did not use the activated grant and fixed endpoint.");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"models":[{"slug":"fixture-model","visibility":"list"}]}""", Encoding.UTF8, "application/json")
        });
    }
}

// Offset is zero unless a scenario publishes one, which moves only the Worker's view of time.
sealed class SignalClock(string path) : TimeProvider
{
    public override DateTimeOffset GetUtcNow()
    {
        var now = TimeProvider.System.GetUtcNow();
        try
        {
            return File.Exists(path) && double.TryParse(File.ReadAllText(path), NumberStyles.Float, CultureInfo.InvariantCulture,
                out var seconds) ? now.AddSeconds(seconds) : now;
        }
        catch (IOException)
        {
            return now;
        }
    }
}
'''


def _replace_once(text, old, new):
    if text.count(old) != 1:
        raise AssertionError(f"Driver anchor must occur exactly once: {old[:60]!r}")
    return text.replace(old, new)


def personal_catalogue_driver(typed=False):
    composition = PERSONAL_COMPOSITION
    fixture_types = FIXTURE_TYPES
    if typed:
        composition = _replace_once(composition,
            'SubscriptionInputLimits = new SubscriptionInputLimits(2000, 32768)',
            'SubscriptionInputLimits = new SubscriptionInputLimits(2000, 32768), '
            'PersonalBuildBudget = new(8192, 8192, 131072, 60, 60)')
        composition = _replace_once(composition, 'epoch = verified.EpochSha256, settingsPin',
            'epoch = verified.EpochSha256, stable = verified.StableBuildRoute(), settingsPin')
        composition = _replace_once(composition, 'await ObserveCatalogue(personalPin);',
            'if (action == "execute") await ObserveCatalogue(personalPin);')
        composition = _replace_once(composition, 'personalCatalogue: personalSelection);',
            'personalCatalogue: personalSelection with { CatalogueTransport = _ => new FixtureCatalogue(Env("FIXTURE_RENEWALS")) }, '
            'retainExpiredGatewayMetadata: true);')
        fixture_types = _replace_once(fixture_types, 'sealed class FixtureCatalogue : HttpMessageHandler',
            'sealed class FixtureCatalogue(string? renewals = null) : HttpMessageHandler')
        fixture_types = _replace_once(fixture_types, 'return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)',
            'if (renewals is not null) File.AppendAllText(renewals, "renewed\\n");\n        '
            'return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)')
    driver = USINGS + funded.DRIVER
    if typed:
        driver = _replace_once(driver,
            '    if (intent.Policy.BuildPolicy is not null) return 76; // Restart once before the first author dispatch.\n', '')
        driver = _replace_once(driver, '\nasync Task<EngineeringSourceBaseline?> CaptureExactAsync', JOINED_RECOVERY_CHECKS +
            '\nasync Task<EngineeringSourceBaseline?> CaptureExactAsync')
        driver = _replace_once(driver, '\nif (action == "execute")\n{',
            PROJECTION_BUMP + '\nif (action == "execute")\n{')
    driver = _replace_once(driver,
        'var clock = TimeProvider.System;\n'
        'var catalog = StockEngineeringCatalog.Load(Management("ENGINEERING_FILE"), store, clock, '
        'Env("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"));', composition)
    driver = _replace_once(driver,
        'var independentlyReviewed = PinnedProviderEvidence.Configured("CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS")\n'
        '    ?? throw new InvalidOperationException("Missing fixture model review evidence.");\n'
        'catalog.RequireModelQualifications(new(independentlyReviewed, Guid.Parse(Env("FIXTURE_DEPLOYMENT"))));',
        '// A personal installation catalogue route carries its own model qualification.')
    driver = _replace_once(driver, 'catalog.Register(registry, null, artifacts, store,',
                           'catalog.Register(registry, providerCredentials, artifacts, store,')
    driver = _replace_once(driver, '\n    var admitted = await workflow.SubmitIntentAsync(intent, source, Resolve, Current, ct);',
                           OBSERVE_AT_ADMISSION)
    driver = _replace_once(driver,
        '\n    var (returned, _) = await workflow.ContinueAsync(workspaceId, task.Id, actor, intent.Run, ct, Current);',
        LAUNCH_AT_OFFSET)
    return driver + fixture_types


class InflightRuntime(funded.FundedRuntime):
    @classmethod
    def prepare(cls, case):
        with patch.object(funded, "DRIVER", personal_catalogue_driver(typed=case.typed)):
            super().prepare(case)

    @classmethod
    def prepare_databases(cls):
        # Build a private seed copy for the current inventory. The tracked suite
        # retains its explicit migration assertions.
        count = len(list(MIGRATIONS.glob("portable.*.sql")))
        seed = cls.root / "seed-copy"
        seed.mkdir(mode=0o700)
        for source in SEED_PROJECT.parent.glob("*.cs"):
            text = source.read_text()
            if source.name == "Program.cs":
                import re
                text, rewritten = re.subn(r"Enumerable\.Range\(1001, [0-9]+\)", f"Enumerable.Range(1001, {count})", text)
                if rewritten != 1:
                    raise AssertionError("Expected exactly one migration inventory assertion in the seed.")
            (seed / source.name).write_text(text)
        (seed / "Seed.csproj").write_text(_replace_once(SEED_PROJECT.read_text(),
            "../../../src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj",
            str(installed.ROOT / "src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj")))
        shutil.copy2(installed.ROOT / "global.json", seed / "global.json")
        project, dll = seed / "Seed.csproj", seed / "bin/Debug/net10.0/Seed.dll"
        original = cls.command

        def command(tool, *arguments, **options):
            if tool == "dotnet" and arguments[:2] == ("build", str(SEED_PROJECT)):
                arguments = ("build", str(project), *arguments[2:])
            elif tool == "dotnet" and arguments[:1] == (str(SEED_DLL),):
                arguments = (str(dll), *arguments[1:])
            return original(tool, *arguments, **options)

        cls.command = staticmethod(command)
        super().prepare_databases()
        cls.seed = dll


class InflightScenario(funded.FundedImportedBuild):
    """Shared scenario machinery. Each concrete class owns one disposable database, because a
    cancelled author correctly retains its route concurrency slot as uncertain exposure."""
    test_subscription = None
    test_metered_monetary = None
    typed = False
    recover_and_publish = False

    def __init_subclass__(cls, **kwargs):
        super().__init_subclass__(**kwargs)
        cls.Runtime = type(cls.__name__ + "Runtime", (InflightRuntime,), {})
    def assert_cancelled(self, trace):
        call, = trace["calls"]
        self.assertEqual(75, trace["exit"], trace["driver"])
        self.assertNotIn("replied", call)
        self.assertTrue(call["trigger"] <= call["closed"] <= call["trigger"] + 2.5, call)
        self.assertLess(call["closed"], 30.0)
        revoked = [row for row in trace["events"] if row["kind"] == "dispatch-input" and row["after"] == POLICY_DENIED]
        self.assertEqual(1, len(revoked), trace["events"])
        self.assertTrue(call["trigger"] <= revoked[0]["at"] <= call["trigger"] + 2.5, revoked)
        author = self.stage(trace, call["dispatch"])
        self.assertEqual("ReconciliationRequired", author["state"])
        self.assertFalse(any(row["terminal"] for row in author["settlements"]))

    def stage(self, trace, dispatch):
        job, = (job for job in trace["jobs"] if job["dispatch"] == dispatch)
        return job

    def scenario(self, name, launch, reply_at, trigger=None, trigger_after=3.0, lead_ms=LAUNCH_LEAD_MS, review_at=None):
        runtime = self.runtime
        driver = runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"

        def invoke(action, env):
            return runtime.command("dotnet", str(driver), action, str(runtime.port), runtime.workspace,
                                   runtime.owner, runtime.admin, data=runtime.password + "\n", env=env, expected=None)

        base = {key: runtime.env[key] for key in ("PATH", "PGHOST", "PGPORT", "PGUSER", "PGDATABASE")}
        base["HOME"] = str(runtime.root)
        project_result = invoke("project", base)
        self.assertEqual(0, project_result.returncode)
        project, = [line for line in project_result.stdout.splitlines() if len(line) == 36]
        peer = self.peer
        self.prepare_delivery_source()

        cert, key = self.local / "listener.pem", self.local / "listener.key"
        runtime.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=localhost",
                        "-addext", "subjectAltName=DNS:localhost", "-addext", "extendedKeyUsage=serverAuth",
                        "-keyout", str(key), "-out", str(cert))
        custody = self.local / "provider-custody"
        custody.mkdir(mode=0o700)
        t0_file, clock_signal = self.local / "t0", self.local / "clock-offset"
        renewals = self.local / "catalogue-renewals"
        state = dict(calls=[], failures=[], receiver=None, bindings={}, lookups=[])
        signals = {"withdraw": lambda: self.publish(Path(state["receiver"]) / "withdrawn", b"withdrawn\n"),
                   "expire": lambda: self.publish(clock_signal, b"40")}
        port = self.receiver(state, cert, key, t0_file, reply_at, signals.get(trigger), trigger_after)

        personal = dict(FIXTURE_INSTALLATION=str(uuid.uuid4()), FIXTURE_PROFILE="cx-inflight-" + uuid.uuid4().hex[:8],
                        FIXTURE_CUSTODY_DIR=str(custody), FIXTURE_PROVIDER=PROVIDER, FIXTURE_MODEL=MODEL,
                        FIXTURE_LISTENER_PEM=str(cert), FIXTURE_RECEIVER_PORT=str(port))
        observed = invoke("observe", {**base, **personal})
        self.assertEqual(0, observed.returncode, self.stages(observed.stdout))
        selection = json.loads(next(line for line in reversed(observed.stdout.splitlines()) if line.startswith("{")))
        state["receiver"] = selection["receiverDirectory"]

        catalog = self.local / "qualified-catalog.json"
        excluded = {"context", "jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected", "draftTarget", "includePriorDraftEvidence"}
        config = {k: v for k, v in runtime.base_catalog.items() if k not in excluded}
        config.update(profile="qualified-inference", version=2, checks=[], readPaths=[runtime.source_path], writablePaths=[],
                      gateways={"evidenceFiles": [], "runs": [], "directIntents": True})
        if self.typed:
            config["gateways"]["personalBuildRoute"] = selection["stable"]
        else:
            config["gateways"]["personalCatalogueEpoch"] = selection["epoch"]
        publication_env = {}
        if self.recover_and_publish:
            self.configure_native_publication(config, publication_env)
        catalog_pin = journey._local_policy(catalog, config)
        checker = journey._BOUNDARY_CHECK.replace(
            'exec(compile(source.read(), path, "exec"), namespace)',
            'exec(compile(source.read().split(bytes([96])*3)[1][7:], path, "exec"), namespace)')
        verification = dict(backend="docker", dockerExecutable=self.docker_path, dockerSocket=self.docker_socket,
                            dockerConfigDirectory=str(self.docker_config), image=journey._LOCAL_IMAGE,
                            checks={"python-boundaries": ["/usr/bin/python3", "-I", "-B", "-c", checker, local.SOURCE_PATH, "in_range"]},
                            containmentApproved=True, ownershipDirectory=str(self.local / "ownership"), engineId=self.engine_id)
        observed_at = funded.datetime.fromisoformat(selection["observedUtc"])
        grant_expiry = min(observed_at + funded.timedelta(minutes=15), funded.datetime.fromisoformat(selection["grantExpiresUtc"]))
        build = self.local / "qualified-build.json"
        build_pin = journey._local_policy(build, dict(version=3, catalog=catalog_pin, recipient=PROVIDER, model=MODEL,
            funding="Subscription", maximumUsd=0, reviewImportedBuild=True, writablePaths=[local.SOURCE_PATH],
            qualifiedEvidence=selection["stable"] if self.typed else selection["epoch"],
            grantExpiresAt=grant_expiry.astimezone(funded.timezone.utc).isoformat(),
            verification=verification))
        connection, container = str(uuid.uuid4()), str(peer["repositoryId"])
        policy = dict(id=str(uuid.uuid4()), workspace=runtime.workspace, project=project, repository=self.repo,
                      sourceKind="remote-git", sourcePolicy=self.source_policy, executionPolicy=build_pin,
                      principals=[runtime.owner], workSourceConnection=connection, workSourceContainer=container)
        if self.typed:
            stage = dict(scheduleToStartSeconds=90, startToCloseSeconds=30, scheduleToCloseSeconds=190,
                         heartbeatSeconds=2, maximumAttempts=2)
            stages = [stage] * 9
            if self.recover_and_publish:
                stages[7] = dict(stage, startToCloseSeconds=120, scheduleToCloseSeconds=220)
                stages[8] = dict(stage, startToCloseSeconds=60, scheduleToCloseSeconds=160)
            policy["buildPolicy"] = dict(version=1, runSeconds=600, approvalSeconds=240 if self.recover_and_publish else 120,
                maximumInputBytes=32768, maximumOutputTokensPerAttempt=1024, maximumOutputTokensPerRun=4096,
                maximumFinalOutputBytes=8192, maximumStreamBytes=131072, maximumRunUsd=0, maximumDailyUsd=0,
                maximumRevisionRounds=1, stages=stages)
        profile_file = self.local / "qualified-profiles.json"
        profile_pin = journey._local_policy(profile_file, dict(version=1, policies=[policy]))
        fixture_file = self.local / "qualified-source-fixture.json"
        fixture_pin = journey._local_policy(fixture_file, dict(version=1, origin=peer["uri"],
            certificatePath=peer["cert"], certificateSha256=peer["pin"]))
        owner, repo = peer["repository"].split("/")
        source = dict(workspace=runtime.workspace, connectionId=connection, container=container, kind="github",
                      owner=owner, repository=repo, readers=[runtime.owner], freshnessMinutes=60,
                      credential="CONFLUXOR_WORK_SOURCE_TOKEN_QUALIFIED_FIXTURE")
        prefix = "CONFLUXOR_MANAGEMENT_"
        env = {**base, **personal, **publication_env}
        env.update({prefix + k: v for k, v in dict(ENGINEERING_FILE=str(catalog), LOCAL_BUILD_FILE=str(build),
            LOCAL_BUILD_SHA256=build_pin, PROFILE_POLICY_FILE=str(profile_file), PROFILE_POLICY_SHA256=profile_pin,
            REMOTE_SOURCE_POLICY_DIR=str(self.local / "policies"), LOCAL_SOURCE_ARTIFACT_DIR=str(self.artifacts),
            WORK_SOURCE_FIXTURE_FILE=str(fixture_file), WORK_SOURCE_FIXTURE_SHA256=fixture_pin,
            WORK_SOURCES=json.dumps([source]), LOCAL_PERSONAL_CATALOGUE_DIRECTORY=selection["receiverDirectory"],
            LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256=selection["settingsPin"],
            LOCAL_IDENTITY_DIRECTORY=selection["identityDirectory"]).items()})
        env.update(FIXTURE_FUNDING="Subscription", FIXTURE_PROJECT=project, FIXTURE_POLICY=policy["id"],
                   FIXTURE_OPERATION=str(uuid.uuid4()), FIXTURE_DEPLOYMENT=str(uuid.uuid4()),
                   FIXTURE_RECEIVER_PIN=selection["settingsPin"], FIXTURE_T0_FILE=str(t0_file),
                   FIXTURE_LAUNCH_SECONDS=str(launch), FIXTURE_LAUNCH_LEAD_MS=str(lead_ms))
        if trigger == "expire":
            env["FIXTURE_CLOCK_SIGNAL"] = str(clock_signal)
        if self.typed:
            env.update(FIXTURE_LIFECYCLE="1", FIXTURE_RENEWALS=str(renewals))
        if self.recover_and_publish:
            env["FIXTURE_REVIEW_RECOVERY"] = "1"
        env[source["credential"]] = Path(peer["workSourceCredential"]).read_text().strip()

        def run(action, expected):
            result = invoke(action, env)
            diagnostic = [line for line in result.stdout.splitlines() if line.startswith("Durable checkpoint ")]
            self.assertEqual(expected, result.returncode, self.stages(result.stdout) + diagnostic + state["failures"])
            if expected == 75:
                checkpoint, = diagnostic
                return checkpoint
            return next((line for line in result.stdout.splitlines() if line.startswith("{")), None)

        if self.recover_and_publish:
            state["bump_projection"] = lambda: run("projection-bump", 0)
        result = invoke("execute", env)
        driver_trace = [json.loads(line[6:]) for line in result.stdout.splitlines() if line.startswith("TRACE ")]
        observation = next((row for row in driver_trace if row["event"] == "observation"), None)
        self.assertIsNotNone(observation, self.stages(result.stdout))
        self.assertFalse(state["failures"], state["failures"])
        if self.recover_and_publish:
            first = state["calls"][0]
            self.assertLess(first["arrived"], first["projectionBumped"])
            self.assertLess(first["projectionBumped"], first["replied"])
            print("Authenticated projection changed during the original author dispatch.", flush=True)
        t0 = int(t0_file.read_text()) / 1000
        run_id = observation["run"]
        review_exit = None
        if self.typed:
            self.assertEqual(73, result.returncode, self.stages(result.stdout))
            self.assertEqual(1, len(state["calls"]))
            advance = invoke("resume", env)
            self.assertEqual(75, advance.returncode, self.stages(advance.stdout))
            self.assertIn("Durable checkpoint Reviewing/Review (None)", advance.stdout)
            self.assertEqual(1, len(state["calls"]), "The author output advances without another send")
            real_elapsed = time.time() - t0
            self.assertLess(real_elapsed, review_at)
            # Keep the Worker and PostgreSQL clocks aligned. Only legacy timing
            # probes use a synthetic Worker-only time jump.
            time.sleep(review_at - real_elapsed)
            if self.recover_and_publish:
                self.finish_interrupted_review(driver, env, run, state, run_id, t0)
            else:
                run("interrupt-settled-review", 83)
                review_exit = 83
            self.assertFalse(state["failures"], state["failures"])
        trace = dict(scenario=name, expect=EXPECT, revision=self.revision(), launchSeconds=launch, replySeconds=reply_at,
                     trigger=trigger, launchLeadMs=lead_ms, exit=result.returncode,
                     observationExpires=funded.datetime.fromisoformat(observation["expiresUtc"]).timestamp() - t0,
                     calls=state["calls"], driver=[self.relative(row, t0) for row in driver_trace],
                     jobs=self.jobs(run_id, t0), events=self.events(run_id, t0))
        if self.typed:
            trace["renewals"] = renewals.read_text().splitlines() if renewals.is_file() else []
            trace["reviewExit"] = review_exit
        if result.returncode not in (73, 75):
            trace["stages"] = self.stages(result.stdout)
        self.record(trace)
        return trace

    def finish_interrupted_review(self, driver, env, run, state, run_id, t0):
        run("resume", 78)
        author, uncertain = (call["dispatch"] for call in state["calls"])

        def original():
            return next(job for job in self.jobs(run_id, t0) if job["dispatch"] == uncertain)

        interrupted = original()
        self.assertEqual("ReconciliationRequired", interrupted["state"])
        self.assertFalse(any(item["terminal"] for item in interrupted["settlements"]))
        dispatch = str(uuid.UUID(uncertain))

        def ledger():
            return self.query("SELECT r.reservation_class,r.reserved_amount,r.held_amount,"
                              "coalesce(r.actual_amount::text,''),coalesce(r.settlement_basis::text,'') "
                              "FROM accounting.resource_reservations r JOIN orchestration.scheduled_jobs j USING(job_id) "
                              f"WHERE j.dispatch_id='{dispatch}' ORDER BY r.lease_epoch,r.account_id")

        reservations = ledger()
        self.assertIn(["1", "1", "0", "0", ""], reservations)
        self.assertIn(["2", "1024", "0", "", "2"], reservations)
        run("drained-maintenance", 0)
        self.assertEqual(interrupted, original())
        self.assertEqual(reservations, ledger())
        counts = "SELECT (SELECT count(*) FROM orchestration.scheduled_jobs), " \
                 "(SELECT count(*) FROM accounting.resource_reservations)"
        before_duplicate = self.query(counts)
        run("duplicate-submissions", 0)
        self.assertEqual(before_duplicate, self.query(counts))
        self.assertEqual(2, len(state["calls"]))
        print("Maintenance preserved the uncertain review ledger and concurrent duplicates had no effect.", flush=True)
        run("recover-stage", 77)
        self.assertEqual(2, len(state["calls"]), "Successor registration does not send")
        self.assertEqual("Durable checkpoint Verifying/Verify (None)", run("resume", 75))
        export = json.loads(run("resume", 0))
        successor = state["calls"][-1]["dispatch"]
        self.assertEqual((author, successor), (export["AuthorDispatch"], export["ReviewDispatch"]))
        self.assertEqual(3, len({call["dispatch"] for call in state["calls"]}))
        self.assertEqual(interrupted, original())
        print("The explicit reviewer successor accepted the original author's work and local verification passed.", flush=True)
        manifest = json.loads(run("manifest", 0))
        self.assertEqual(manifest, json.loads(run("manifest", 0)))
        env["FIXTURE_REVIEWED_DRAFT"] = manifest["Digest"]
        run("approve-draft", 0)
        self.verify_interrupted_native_publication(driver, env, manifest, run, precede_with_refusal=False)
        run("published-timeline", 0)
        self.assertEqual(interrupted, original())
        self.assertEqual(reservations, ledger())
        self.assertEqual(3, len(state["calls"]), "Verification and publication do not send")
        self.assertTrue(state["lookups"], "The uncertain reviewer must be queried before a successor is registered")
        self.assertEqual({uncertain}, set(state["lookups"]))
        print("One candidate commit and one reconciled draft remained visible with the original interrupted review.", flush=True)

    def receiver(self, state, cert, key, t0_file, reply_at, trigger, trigger_after):
        case = self

        class Receiver(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, *_):
                pass

            def do_POST(self):
                arrived = time.time()
                try:
                    t0 = int(t0_file.read_text()) / 1000
                    case.assertEqual("/v1/dedicated-subscription", self.path)
                    case.assertEqual("Bearer qualified-fixture-token", self.headers["Authorization"])
                    raw = self.rfile.read(int(self.headers["Content-Length"]))
                    if (case.recover_and_publish and self.headers.get_content_type() ==
                            "application/vnd.confluxor.subscription-outcome+json"):
                        binding = json.loads(raw)
                        dispatch = binding["dispatch"]
                        case.assertTrue(state["bindings"].get(dispatch) == binding)
                        state["lookups"].append(dispatch)
                        self.send_response(404)
                        self.send_header("Content-Length", "0")
                        self.end_headers()
                        return
                    permit = json.loads(raw)
                    dispatch = permit["scope"]["dispatch"]
                    if case.recover_and_publish:
                        state["bindings"][dispatch] = permit["dispatchBinding"]
                    prompt = json.loads(permit["prompt"])
                    expected_stage = "review-v3" if case.typed and state["calls"] else "author-v3"
                    case.assertEqual(expected_stage, prompt["stage"])
                    if expected_stage == "author-v3":
                        grant, = prompt["writable"]
                except (AssertionError, KeyError, ValueError, OSError) as failure:
                    content_type = self.headers.get_content_type()
                    state["failures"].append(f"{type(failure).__name__}: receiver request ({content_type})")
                    self.send_error(400)
                    return
                call = dict(dispatch=dispatch, arrived=round(arrived - t0, 3),
                            permitIssued=round(funded.datetime.fromisoformat(permit["issued"]).timestamp() - t0, 3),
                            permitDeadline=round(funded.datetime.fromisoformat(permit["deadline"]).timestamp() - t0, 3))
                state["calls"].append(call)
                if case.recover_and_publish and len(state["calls"]) == 1:
                    try:
                        state["bump_projection"]()
                        call["projectionBumped"] = round(time.time() - t0, 3)
                    except AssertionError as failure:
                        state["failures"].append(str(failure))
                        self.close_connection = True
                        return
                if case.recover_and_publish and len(state["calls"]) == 2:
                    self.close_connection = True
                    return
                if trigger is not None:
                    def fire():
                        trigger()
                        call["trigger"] = round(time.time() - t0, 3)
                    threading.Timer(max(0.0, arrived + trigger_after - time.time()), fire).start()
                closed = self.closed_before(t0 + reply_at)
                if closed is not None:
                    call["closed"] = round(closed - t0, 3)
                    self.close_connection = True
                    return
                if expected_stage == "author-v3":
                    result = dict(version=3, policy=prompt["policy"], baseRevision=prompt["baseRevision"],
                                  edits=[dict(path=local.SOURCE_PATH, beforeSha256=grant["beforeSha256"],
                                              utf8=local.document(local.BEFORE.replace("lower <", "lower <=")))])
                else:
                    result = dict(version=3, policy=prompt["policy"], diff=prompt["diff"], disposition="accept", findings=[])
                usage = dict(inputTokens=500, outputTokens=160, cachedInputTokens=0,
                             cacheWriteInputTokens=None, reasoningOutputTokens=None)
                body = json.dumps(dict(dispatch=dispatch, permitSha256=wire.digest(raw), status=0,
                                       text=json.dumps(result), usage=usage)).encode()
                try:
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                    self.wfile.flush()
                    call["replied"] = round(time.time() - t0, 3)
                except OSError:
                    call["replyFailed"] = round(time.time() - t0, 3)

            def closed_before(self, deadline):
                connection = self.connection
                while (remaining := deadline - time.time()) > 0:
                    readable, _, _ = select.select([connection], [], [], min(0.05, remaining))
                    if not readable:
                        continue
                    connection.settimeout(0.05)
                    try:
                        if not connection.recv(1):
                            return time.time()
                    except (socket.timeout, ssl.SSLWantReadError):
                        continue
                    except OSError:
                        return time.time()
                    finally:
                        connection.settimeout(None)
                return None

        server = ThreadingHTTPServer(("127.0.0.1", 0), Receiver)
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.minimum_version = ssl.TLSVersion.TLSv1_3
        tls.load_cert_chain(cert, key)
        server.socket = tls.wrap_socket(server.socket, server_side=True)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return server.server_port

    @staticmethod
    def publish(path, contents):
        descriptor = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
        try:
            os.write(descriptor, contents)
        finally:
            os.close(descriptor)

    def query(self, sql):
        rows = self.runtime.sql("orchestrix_test", sql).stdout.strip()
        return [row.split("|") for row in rows.splitlines()] if rows else []

    def jobs(self, run, t0):
        stage = "v02-stage:" + uuid.UUID(run).hex + ":%"
        jobs = []
        for job, state, dispatch, reference in self.query(
                "SELECT job_id, state, coalesce(dispatch_id::text, ''), work_reference FROM orchestration.scheduled_jobs "
                f"WHERE job_id = '{run}' OR work_reference LIKE '{stage}' ORDER BY enqueued_at, job_id"):
            settlements = [dict(terminal=terminal == "t", reference=reference_text, at=round(float(at) - t0, 3))
                           for terminal, reference_text, at in self.query(
                               "SELECT terminal_confirmed, evidence_reference, extract(epoch FROM recorded_at) "
                               f"FROM accounting.settlement_events WHERE job_id = '{job}' ORDER BY recorded_at, event_id")]
            jobs.append(dict(job=job, state=STATES[int(state)], dispatch=dispatch,
                             stage=reference.rsplit(":", 1)[-1] if reference.startswith("v02-stage:") else "run",
                             settlements=settlements))
        return jobs

    def events(self, run, t0):
        return [dict(kind=kind, reason=int(reason) if reason else None, rule=int(rule) if rule else None,
                     outcome=int(outcome) if outcome else None, after=int(after) if after else None,
                     dispatch=dispatch, at=round(float(at) - t0, 3))
                for kind, reason, rule, outcome, after, dispatch, at in self.query(
                    "SELECT kind, coalesce(reason::text, ''), coalesce(governance->>'rule', ''), "
                    "coalesce(governance->>'outcome', ''), "
                    "coalesce(governance->>'after', ''), coalesce(dispatch_id::text, ''), extract(epoch FROM observed_at) "
                    # Continuation denials carry no run; this database belongs to this scenario alone.
                    f"FROM observability.operational_events WHERE (run_id = '{run}' OR run_id IS NULL) "
                    f"AND observed_at >= to_timestamp({t0}) ORDER BY observed_at, sequence")]

    @staticmethod
    def relative(row, t0):
        row = dict(row)
        if "at" in row:
            row["at"] = round(funded.datetime.fromisoformat(row["at"]).timestamp() - t0, 3)
        return row

    @staticmethod
    def stages(output):
        return [line.strip() for line in output.splitlines()
                if "Fixture failed at " in line or line.startswith(("Unhandled exception", "   at "))][:24]

    @staticmethod
    def revision():
        def git(*args):
            return subprocess.run(["git", "-C", str(installed.ROOT), *args], capture_output=True, text=True).stdout.strip()
        return dict(commit=git("rev-parse", "HEAD"), tree=git("rev-parse", "HEAD^{tree}"),
                    clean=git("status", "--porcelain", "--untracked-files=no") == "")

    def record(self, trace):
        print("INFLIGHT " + json.dumps({k: trace[k] for k in ("scenario", "expect", "exit", "calls")}), flush=True)
        directory = os.environ.get("INFLIGHT_TRACE_DIR")
        if directory:
            target = Path(directory) / f"{EXPECT}-{trace['scenario']}.json"
            target.write_text(json.dumps(trace, indent=1, sort_keys=True) + "\n")
            target.chmod(0o600)


class AuthorAnsweredAt40(InflightScenario):
    def test_author_handed_off_at_22_and_answered_at_40(self):
        trace = self.scenario("launch-22-reply-40", launch=22, reply_at=40)
        call, = trace["calls"]
        self.assertTrue(21.0 <= call["arrived"] <= 24.0, call)
        self.assertLess(call["arrived"] + 30, call["permitDeadline"] + 0.5)
        self.assertGreater(call["permitDeadline"], 40.5)
        author = self.stage(trace, call["dispatch"])
        revoked = [row for row in trace["events"] if row["kind"] == "dispatch-input" and row["after"] == POLICY_DENIED]
        if EXPECT == "baseline":
            self.assertEqual(75, trace["exit"], trace["driver"])
            self.assertNotIn("replied", call)
            self.assertTrue(29.5 <= call["closed"] <= 32.0, call)
            self.assertEqual(1, len(revoked), trace["events"])
            self.assertTrue(29.5 <= revoked[0]["at"] <= 32.0, revoked)
            self.assertEqual("ReconciliationRequired", author["state"])
            self.assertFalse(any(row["terminal"] for row in author["settlements"]))
        else:
            self.assertEqual(73, trace["exit"], trace["driver"])
            self.assertNotIn("closed", call)
            self.assertTrue(39.8 <= call["replied"] <= 41.0, call)
            self.assertFalse(revoked, trace["events"])
            self.assertEqual("Completed", author["state"])
            settled, = author["settlements"]
            self.assertTrue(settled["terminal"])
            self.assertEqual("execution:" + uuid.UUID(call["dispatch"]).hex, settled["reference"])


class NewLaunchAt31(InflightScenario):
    def test_new_launch_at_31_is_refused(self):
        # The whole launch starts at t=31, with 29 s of catalogue left, so no check can precede it.
        trace = self.scenario("launch-31", launch=31, reply_at=40, lead_ms=0)
        self.assertEqual(75, trace["exit"], trace["driver"])
        self.assertEqual([], trace["calls"])
        started = next(row for row in trace["driver"] if row["event"] == "continue")
        self.assertGreaterEqual(started["at"], 31.0, started)
        returned = next(row for row in trace["driver"] if row["event"] == "returned")
        self.assertEqual("NotFound", returned["status"], returned)
        # Only the intent authority refusal counts; a capacity or eligibility deferral would prove nothing.
        late = [row for row in trace["events"] if row["at"] >= 31.0]
        refused, = [row for row in late if row["outcome"] == DENIED]
        self.assertEqual((CONTINUATION, POLICY_DENIED), (refused["rule"], refused["after"]), late)
        self.assertFalse([row for row in trace["events"] if row["kind"] == "dispatch-input"], trace["events"])
        self.assertEqual(["run"], [job["stage"] for job in trace["jobs"]], trace["jobs"])


class RouteWithdrawnInFlight(InflightScenario):
    def test_route_withdrawal_cancels_in_flight_author(self):
        self.assert_cancelled(self.scenario("withdraw-at-25", launch=22, reply_at=40, trigger="withdraw"))


class CatalogueExpiredInFlight(InflightScenario):
    def test_catalogue_expiry_cancels_in_flight_author(self):
        self.assert_cancelled(self.scenario("expire-at-25", launch=22, reply_at=40, trigger="expire"))


class TypedCatalogueRenewal(InflightScenario):
    typed = True

    def assert_bounded_renewed_review(self, trace):
        self.assertEqual(73, trace["exit"], trace["driver"])
        self.assertEqual(83, trace["reviewExit"])
        self.assertEqual(["renewed"], trace["renewals"])
        author_call, review_call = trace["calls"]
        self.assertNotEqual(author_call["dispatch"], review_call["dispatch"])
        for call in (author_call, review_call):
            self.assertIn("replied", call)
            stage = self.stage(trace, call["dispatch"])
            self.assertEqual("Completed", stage["state"])
            settlement, = stage["settlements"]
            self.assertTrue(settlement["terminal"])

    def test_typed_launch_renews_once_before_the_execution_window_closes(self):
        self.assert_bounded_renewed_review(self.scenario("typed-renewal-before-expiry", 7, 12, lead_ms=0, review_at=35))

    def test_typed_launch_recovers_an_expired_catalogue_with_one_renewal(self):
        self.assert_bounded_renewed_review(self.scenario("typed-renewal-after-expiry", 7, 12, lead_ms=0, review_at=66))


class TypedReviewPublicationRecovery(InflightScenario):
    typed = True
    recover_and_publish = True

    def test_review_successor_and_native_publication_recover_the_same_author(self):
        trace = self.scenario("typed-review-publication-recovery", 7, 19, lead_ms=0, review_at=35)
        self.assertIn(trace["renewals"], (["renewed"], ["renewed", "renewed"]))


if __name__ == "__main__":
    unittest.main(defaultTest=("AuthorAnsweredAt40",) if EXPECT == "baseline" else
                  ("AuthorAnsweredAt40", "NewLaunchAt31", "RouteWithdrawnInFlight", "CatalogueExpiredInFlight",
                   "TypedCatalogueRenewal", "TypedReviewPublicationRecovery"))
