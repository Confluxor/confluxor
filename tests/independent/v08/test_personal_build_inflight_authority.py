"""Reproduce the run 160 in-flight cancellation on the scheduled imported Build path.

A controlled personal subscription receiver replaces the dedicated sender. The
Worker observes its installation catalogue at t=0, hands the author request to
the receiver at t=22 s and receives a valid author result at t=40 s. Permit,
grant, source and provider deadlines stay valid throughout. No provider,
network service or installed profile is contacted.

INFLIGHT_EXPECT=baseline asserts the historical cancellation near t=30 s.
The default asserts durable completion of the same request, refusal of a new
launch at t=31 s, and cancellation on real route withdrawal or catalogue expiry.
The typed cases also exercise the real restricted sender with synthetic S7
responses and the composite recovery path through a loopback draft.
INFLIGHT_TRACE_DIR, when set, receives one JSON trace per scenario.
"""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import select
import shutil
import signal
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
# Replacement F (run 8c5a8283): its sealed base, captured files and stored evidence.
F_SEALED_BASE = "0450674b09278bbf1077ba21bf31858df5c1ee45"
F_CLI = "tools/ConfluxorCli/"
F_FILES = tuple(F_CLI + name for name in ("Program.cs", "README.md", "EngineerClient.cs", "FundingAllocation.cs",
                                          "FundingCeiling.cs", "StopPolicyPlan.cs", "ProviderRegistrationCommand.cs",
                                          "LocalAccountProfile.cs"))
F_ABSENT = ("tests/independent/cli-help/test_cli_help.py", F_CLI + "CommandHelp.cs")
F_WRITABLE = (F_CLI + "Program.cs", F_CLI + "README.md", "tests/independent/cli-help/test_cli_help.py", F_CLI + "CommandHelp.cs")
F_EXCERPTS = {F_CLI + "Program.cs": dict(byteOffset=266, byteLength=14525), F_CLI + "README.md": dict(byteOffset=0, byteLength=27)}
F_AUTHOR_SHA256 = "16cb7920abead3b7c3f3ce7831f8b1f9e8a1c630c8c382b0b728430b3c3ec264"
F_EVIDENCE_SHA256 = "8ff4e3f67c1613054a9eaf9429766493b679ed765caa38736b6838acc49ec08a"
F_ISSUE_SHA256 = "51465b480d15be0ebcd2e9f9f9baf9a8a81127af5dd3efe4794188867e3b50b3"
F_ISSUE_TITLE = "Release-Blocker: V1-010 - Make CLI help and command discovery human-readable"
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
        state = returned.Job?.State.ToString(), refused = returned.RefusedResource?.Kind.ToString(),
        buildReason = returned.BuildReason?.ToString() });
    if (Env("FIXTURE_FUNDING") == "Subscription") return 75;'''

PROJECTION_BUMP = r'''
if (action == "refresh-fixture-source")
{
    using var fixture = new WorkSourceLoopbackFixture(Management("WORK_SOURCE_FIXTURE_FILE"),
        Management("WORK_SOURCE_FIXTURE_SHA256"));
    using var http = WorkSourceConfiguration.CreateFixtureClient(fixture);
    var adapters = WorkSourceConfiguration.Load(Management("WORK_SOURCES"), http, Environment.GetEnvironmentVariable,
        clock, githubFixture: true);
    var backlog = new WorkSourceBacklog(store, adapters, clock) { RequireInvocationAuthority = true };
    await backlog.InitializeAsync(ct);
    var refreshed = await backlog.SyncAsync(scope, admin, Current, ct);
    Require(refreshed is { Status: SchedulingStatus.Applied, More: false, Unavailable: false },
        "renew the exact synthetic WorkSource through the existing adapter");
    return 0;
}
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

# Seal a replacement of the rejected run under the current profile. Its first stage starts with the next "resume".
SUPERSEDE_ACTION = r'''
if (action == "supersede")
{
    var item = await store.TransactAsync(tx =>
        tx.ReadBacklog(workspaceId, actor, Guid.Empty, 20)!.Value.Single(entry => entry.Source == scope), ct);
    var saved = (await store.SaveEngineeringCodeProfileAsync(workspaceId, project, actor, null, Guid.NewGuid(), 0,
        "Qualified replacement fixture", policyBinding, false, Current, ct)).Profile
        ?? throw new InvalidOperationException("save replacement profile");
    var registered = await store.CreateEngineeringRunIntentAsync(workspaceId, actor,
        new(operation, project, saved.Id, saved.Revision, WorkflowMode.Build, item.Id, item.Revision, null)
            { Supersedes = Guid.Parse(Env("FIXTURE_SUPERSEDES")) }, Resolve, Current, ct);
    Require(registered is { Status: SchedulingStatus.Applied, Intent.Imported: true },
        $"register replacement intent ({registered.Status}/{registered.Reason})");
    var intent = registered.Intent!;
    var authority = await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, operation, ResolveForProject, Current, ct)
        ?? throw new InvalidOperationException("read replacement source authority");
    var captured = await capture.CaptureRemoteAsync(intent, allowLoopbackFixture: true, _ => Task.FromResult(true), ct,
        authority.Instruction) ?? throw new InvalidOperationException("capture replacement source");
    var source = await store.SealEngineeringSourceAsync(intent, captured, ResolveForProject, Current, ct)
        ?? throw new InvalidOperationException("seal replacement source");
    var submission = await workflow.SubmitIntentAsync(intent, source, Resolve, Current, ct);
    Require(submission.Status == SchedulingStatus.Applied, $"admit replacement Build ({submission.Status}/{submission.Reason})");
    Console.WriteLine(JsonSerializer.Serialize(new { run = intent.Run }));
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

COMPOSITE_CREDENTIAL_ACTION = r'''
if (action == "rotate-fixture")
{
    var prior = PersonalSubscriptionQualification.Read(receiverDirectory, personalPin, installation, clock,
        clock.GetUtcNow(), allowExpiredCatalogue: true);
    var session = new ChatGptRegistration.Session(personalRoute.Id, personalRoute.Model, "fixture-host", "fixture-client",
        "fixture-subject", "rotated-fixture-access", "rotated-fixture-refresh", clock.GetUtcNow().AddSeconds(double.Parse(
            Environment.GetEnvironmentVariable("FIXTURE_ROTATED_GRANT_SECONDS") ?? "1800", CultureInfo.InvariantCulture)),
        ["resource.invoke", "chatgpt.tokens.use.direct"]);
    new ChatGptCredentialStore(grantDirectory, personalRoute).Replace(session);
    _ = SenderSubscriptionActivation.Activate(receiverDirectory, grantDirectory,
        DedicatedProviderSender.Digest(File.ReadAllBytes(Path.Combine(receiverDirectory, "configuration.json"))), clock);
    var current = await ObserveCatalogue(personalPin);
    Require(current.EpochSha256 != prior.EpochSha256 && current.StableBuildRoute() == prior.StableBuildRoute(),
        "same-account OAuth rotation retains the exact stable Build route");
    Console.WriteLine(JsonSerializer.Serialize(new { current.EpochSha256 }));
    return 0;
}
if (action == "query-fixture-outcome")
{
    // As the native sender reads outcomes (DedicatedSubscriptionNativeHost): an expired grant still
    // serves authenticated outcome readback for its exact epoch.
    var proof = PersonalSubscriptionQualification.Read(receiverDirectory, personalPin, installation, clock,
        clock.GetUtcNow(), allowExpiredCatalogue: true, localRecovery: true);
    var gateway = QualifiedGateway.FromPersonalCatalogue(proof, clock, () => true);
    var sender = new DedicatedSubscriptionAuthority(receiverDirectory, gateway, installation.Deployment, new NeverDispatch())
        { PersonalInstallation = installation };
    var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
    context.Request.Scheme = "https";
    context.Request.ContentType = DedicatedSubscriptionHandoff.OutcomeMediaType;
    context.Request.Headers.Authorization = "Bearer qualified-fixture-token";
    using var input = File.OpenRead(Env("FIXTURE_OUTCOME_BINDING"));
    context.Request.Body = input;
    context.Request.ContentLength = input.Length;
    var reply = await sender.HandleAsync(context);
    if (reply is Microsoft.AspNetCore.Http.IValueHttpResult { Value: DedicatedSubscriptionHandoff.Outcome outcome })
    {
        Console.WriteLine(JsonSerializer.Serialize(outcome, QualifiedGateway.Json));
        return 0;
    }
    Require(reply is Microsoft.AspNetCore.Http.IStatusCodeHttpResult { StatusCode: 404 }, "unknown original outcome remains unknown");
    return 74;
}
'''

COMPOSITE_TYPES = r'''
sealed class NeverDispatch : ISenderDispatchAuthority
{
    public Task<Task<T>?> BeginAsync<T>(ProviderDispatchBinding binding, string task, SubscriptionInputDispatchCheck check,
        DateTimeOffset deadline, Func<CancellationToken, Task<T>> begin, CancellationToken token) =>
        throw new InvalidOperationException("A retained outcome lookup must never acquire provider dispatch authority.");
}

sealed class SuspendBeforeSettlement(IEngineeringOutputStore inner, string ready) : IEngineeringOutputStore
{
    public async Task StageAsync(Guid dispatch, string response, CancellationToken token)
    {
        File.WriteAllText(ready, "sender replied\n");
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
    }

    public Task<string?> ReadAsync(Guid dispatch, CancellationToken token) => inner.ReadAsync(dispatch, token);
}
'''

NATIVE_SENDER_ACTION = r'''
if (action == "execute")
{
    var selectedLimits = personalRoute.SubscriptionInputLimits!;
    var configured = new WorkspaceSubscriptionInputLimit(personalRoute.Id,
        selectedLimits.MaximumWords, selectedLimits.MaximumSerializedBytes);
    var configPin = new string('a', 64);
    // A route above the range of a stored installation override keeps its own limit.
    Require(!selectedLimits.ValidStoredOverride || await store.ChangeSubscriptionInputLimitsAsync(installation.Deployment, admin, configPin,
        new(Guid.NewGuid(), 0, personalRoute.Id, selectedLimits), Current, ct) == 200,
        "install the declared synthetic S7 deployment input ceiling");
    var changed = await store.SetWorkspaceProviderPolicyAsync(workspaceId, admin, installation.Deployment, configPin,
        configPin, [personalRoute.Id], new WorkspaceProviderChange(Guid.NewGuid(), 0, configPin, [personalRoute.Id])
        {
            PreserveProviderEligibility = true,
            SubscriptionInputLimitOverrides = [configured],
            InstallationSubscriptionInputCeilings = [configured]
        }, Current, ct);
    Require(changed.Status == 200, "install the declared synthetic S7 workspace input ceiling");
}
if (action == "signed-fixture")
{
    var proof = PersonalSubscriptionQualification.Read(receiverDirectory, personalPin, installation,
        clock, clock.GetUtcNow());
    var gateway = QualifiedGateway.FromPersonalCatalogue(proof, clock, () => true);
    var pgRoot = Env("FIXTURE_PG_CA");
    await using var restricted = new PostgreSqlSenderDispatchAuthority(new("127.0.0.1", int.Parse(port),
        deployment.Test.Database, "typed_build_fixture_sender", pgRoot, DedicatedProviderSender.Digest(File.ReadAllBytes(pgRoot)),
        Guid.Parse(Env("FIXTURE_AUTHORITY_EPOCH"))), password);
    var sender = new DedicatedSubscriptionAuthority(receiverDirectory, gateway, installation.Deployment, restricted)
    {
        PersonalInstallation = installation, PinnedPersonalTransport = true,
        FixtureTransport = (_, _) => new FixtureSse(personalRoute.Endpoint, Env("FIXTURE_SSE"), int.Parse(Env("FIXTURE_DELAY_MS")),
            Environment.GetEnvironmentVariable("FIXTURE_NATIVE_START"))
    };
    using var input = File.OpenRead(Env("FIXTURE_PERMIT"));
    var receipt = await sender.ExecuteAsync(input, ct);
    Require(receipt is not null, "run native signed transport through the restricted PostgreSQL role");
    Console.WriteLine(JsonSerializer.Serialize(receipt, QualifiedGateway.Json));
    return 0;
}
'''

NATIVE_SENDER_TYPES = r'''
sealed class FixtureSse(Uri endpoint, string path, int milliseconds, string? started) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Post || request.RequestUri != endpoint ||
            request.Headers.Authorization?.Parameter != "fixture-access")
            throw new InvalidOperationException("Unpinned synthetic native provider request.");
        if (started is not null && !File.Exists(started)) File.WriteAllText(started, "native handoff committed\n");
        await Task.Delay(milliseconds, token);
        return new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(await File.ReadAllBytesAsync(path, token))
            { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream") } }
        };
    }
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


CARRIED_REVIEW_ACTIONS = r'''
if (action == "refresh-catalogue")
{
    // The operator's catalogue sync before a renewal: the observation above was taken by this process.
    Console.WriteLine("Catalogue refreshed");
    return 0;
}
if (action == "describe-carried-intent")
{
    var described = acquisition.Intent;
    var carriedCheckpoint = (await store.ReadEngineeringRunAsync(described.Run, ct)).Current
        ?? throw new InvalidOperationException("read the blocked review checkpoint");
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        workspace = described.Workspace, principal = described.Principal, operation = described.Operation, run = described.Run,
        project = described.Project, profile = described.Profile, profileRevision = described.ProfileRevision,
        task = described.Task, taskRevision = described.TaskRevision, requestDigest = described.RequestDigest,
        executionPolicy = described.Policy.ExecutionPolicy, sourceDigest = baseline.Digest,
        grantRevision = carriedCheckpoint.Inputs.EngineeringIntent?.GrantRevision
    }));
    return 0;
}
if (action == "renew-carried-review")
{
    // The same service call the management API makes, with the operator's bounded review evidence.
    var renewing = acquisition.Intent;
    var reviewEvidence = File.ReadAllText(Env("FIXTURE_REVIEW_EVIDENCE"), new System.Text.UTF8Encoding(false, true));
    var refused = await workflow.RenewAdmittedReviewWithReasonAsync(workspaceId, renewing.Task, actor, renewing.Run,
        Guid.Parse(Env("FIXTURE_RENEWAL_OPERATION")), Current, ct, reviewEvidence);
    Console.WriteLine("Renewal " + (refused ?? "accepted"));
    return refused is null ? 0 : 86;
}
if (action == "renew-uncertain-stage")
{
    // The management API's admitted stage renewal: it names the sent, unresolved dispatch the operator will retry.
    var renewing = acquisition.Intent;
    var refused = await workflow.RenewAdmittedStageWithReasonAsync(workspaceId, renewing.Task, actor, renewing.Run,
        Guid.Parse(Env("FIXTURE_RENEWAL_OPERATION")),
        Env("FIXTURE_UNCERTAIN_DISPATCH") is "none" ? null : Guid.Parse(Env("FIXTURE_UNCERTAIN_DISPATCH")), Current, ct);
    Console.WriteLine("Renewal " + (refused ?? "accepted"));
    return refused is null ? 0 : 86;
}
if (action == "recover-uncertain-stage")
{
    // The management API's stage recovery, with or without the explicit uncertain-predecessor authorization.
    var recovering = acquisition.Intent;
    var uncertainDispatch = Guid.Parse(Env("FIXTURE_UNCERTAIN_DISPATCH"));
    var pendingJob = (await store.ReadAsync()).Jobs.Single(job => job.DispatchId == uncertainDispatch);
    var pendingRead = await store.ReadEngineeringRunAsync(pendingJob.Work.Id, ct);
    Require(Env("FIXTURE_UNCERTAIN") == "unsent" ? pendingRead.SenderConfirmedNotSent(uncertainDispatch) :
        pendingRead.SentOutcomeUnresolved(uncertainDispatch), "retain the sent, unresolved attempt or the attested non-send");
    var pendingAttempt = pendingRead.Current?.Inputs.BuildAttempt ?? throw new InvalidOperationException("read prior attempt");
    var successorJob = Guid.NewGuid();
    var recoveryApproval = new BuildStageRecovery(Guid.NewGuid(), actor, pendingJob.Work.Id, uncertainDispatch,
        pendingJob.Version, successorJob, checked(pendingAttempt.Number + 1), DateTimeOffset.UtcNow.AddSeconds(60))
        { UncertainPredecessor = Env("FIXTURE_UNCERTAIN") == "1" };
    var recoveryStarted = DateTimeOffset.UtcNow;
    var (recovered, _) = await workflow.ContinueAsync(workspaceId, recovering.Task, actor, recovering.Run, ct, Current,
        recoveryApproval);
    Console.WriteLine($"Recovery {recovered.Status}/{recovered.Reason}/{recovered.BuildReason}");
    if (recovered.Status != SchedulingStatus.Applied && recoveryApproval.UncertainPredecessor)
    {
        // Diagnostics only: which precondition of the uncertain recovery did not hold.
        var at = DateTimeOffset.UtcNow;
        var snapshot = await store.ReadAsync();
        var parentRead = await store.ReadEngineeringRunAsync(recovering.Run, ct);
        var now = parentRead.Current;
        var after = await store.ReadEngineeringRunAsync(pendingJob.Work.Id, ct);
        string Short(Guid id) => id.ToString("N")[..8];
        var maximum = now?.Inputs.EngineeringIntent?.Intent.Policy.BuildPolicy?.Stage(pendingAttempt.Stage).MaximumAttempts ?? -1;
        Console.WriteLine($"Recovery elapsed={(at - recoveryStarted).TotalSeconds:F1}s expiresIn={(recoveryApproval.ExpiresAt - at).TotalSeconds:F0}s " +
            $"parent={parentRead.Job?.State}/{parentRead.Job?.Version}");
        Console.WriteLine("Recovery checkpoints " + string.Join(" ", snapshot.Clarifications.Where(c => c.JobId == recovering.Run)
            .Select(c => $"{c.Kind}:{Short(c.Id)}")));
        Console.WriteLine($"Recovery current={now?.Kind}:{(now is null ? "-" : Short(now.Id))} names={now?.Inputs.RenewedUncertainDispatch == uncertainDispatch} " +
            $"graph={now?.Inputs.StageGraph is not null} grantIn={(now?.Inputs.StageGraph?.QualifiedGrantExpiresAt - at)?.TotalSeconds:F0}s " +
            $"grantRevision={now?.Inputs.EngineeringIntent?.GrantRevision == now?.Inputs.StageGraph?.QualifiedIntentGrant} " +
            $"covered={now?.Inputs.Evaluate(WorkflowBoundary.Dispatch, at).Covered} " +
            $"carriedAuthor={now?.Inputs.CarriedBuildAuthor?.Valid} carriedReview={now?.Inputs.CarriedStage("review")?.Valid}");
        Console.WriteLine($"Recovery predecessor={after.Job?.State}/{after.Job?.Version}/{after.Job?.TerminalConfirmed} bound={pendingJob.Version} " +
            $"unresolved={after.SentOutcomeUnresolved(uncertainDispatch)} notSent={after.SenderConfirmedNotSent(uncertainDispatch)} " +
            $"checkpoint={pendingJob.Work.WorkReference.Split(':')[2][..8]} max={maximum} " +
            $"matches={recoveryApproval.Matches(after.Job!, successorJob, pendingAttempt.Number, maximum, at, false, null, true)}");
        Console.WriteLine("Recovery stages " + string.Join(" ", snapshot.Jobs
            .Where(job => job.Work.WorkReference.StartsWith($"v02-stage:{recovering.Run:N}:", StringComparison.Ordinal))
            .Select(job => $"{job.Work.WorkReference.Split(':')[3]}@{job.Work.WorkReference.Split(':')[2][..8]}={job.State}/{job.Version}")) +
            $" successor={snapshot.Jobs.Any(job => job.Work.Id == successorJob)}");
    }
    return recovered is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Queued } &&
        recovered.Job.Work.Id == successorJob ? 77 : 88;
}
'''


def renewed_listener_composition(composition):
    """An enrolled installation whose listener certificate was renewed with the enrolled key: the enrollment, its
    settings and the handoff credential still name the enrolled certificate, and TLS presents the renewed one."""
    composition = _replace_once(composition, 'var providerCustody = Env("FIXTURE_CUSTODY_DIR");',
        'var providerCustody = Path.Combine(identityDirectory, "engineering", PersonalProviderEnrollment.RelativeRoot);\n'
        'var providerVersions = Path.Combine(providerCustody, "versions");')
    composition = _replace_once(composition,
        '    var receiverSettingsBytes = JsonSerializer.SerializeToUtf8Bytes(receiverSettings, QualifiedGateway.Json);',
        r'''    var enrolledPem = File.ReadAllBytes(Env("FIXTURE_ENROLLED_LISTENER_PEM"));
    using var enrolledCertificate = X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(enrolledPem));
    var enrolledListener = DedicatedProviderSender.Digest(enrolledCertificate.RawData);
    Require(enrolledListener != receiverSettings.ListenerCertificateSha256, "the fixture renews its listener certificate");
    WritePrivate(receiverDirectory, PersonalCatalogueSelection.EnrolledListenerFile, enrolledPem);
    var enrolledSettings = JsonSerializer.SerializeToUtf8Bytes(
        receiverSettings with { ListenerCertificateSha256 = enrolledListener }, QualifiedGateway.Json);
    WritePrivate(receiverDirectory, PersonalCatalogueSelection.IngressPredecessorFile, enrolledSettings);
    var enrolledPin = DedicatedProviderSender.Digest(enrolledSettings);
    var ingress = Path.Combine(personalRoot, "ingress");
    File.Copy("/usr/bin/true", ingress);
    File.SetUnixFileMode(ingress, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    receiverSettings = receiverSettings with { MacTlsIngressPath = ingress,
        MacTlsIngressSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ingress))) };
    var receiverSettingsBytes = JsonSerializer.SerializeToUtf8Bytes(receiverSettings, QualifiedGateway.Json);''')
    composition = _replace_once(composition, 'var listenerSha256 = verified.Evidence.ListenerCertificateSha256;',
        'var listenerSha256 = enrolledListener;\n'
        '    foreach (var directory in new[] { providerCustody, providerVersions }) Directory.CreateDirectory(directory, PrivateDirectory);')
    composition = _replace_once(composition, 'ProviderCredentialVersion.Stage(providerCustody,',
                                'ProviderCredentialVersion.Stage(providerVersions,')
    composition = _replace_once(composition, 'WritePrivate(providerCustody, "versions.json", versionBytes);',
                                'WritePrivate(providerCustody, "provider-inventory.json", versionBytes);')
    start = composition.index('    WritePrivate(providerCustody, "credential-epoch.json"')
    end = composition.index('    Console.WriteLine(JsonSerializer.Serialize(new { epoch', start)
    composition = composition[:start] + r'''    var enrollmentBytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, phase = "active", generation = 1,
        artifacts = new { provider = Digest(versionBytes) }, approval = (string?)null, proof = (string?)null,
        personalEnrollment = new PersonalProviderEnrollment.Evidence(PersonalProviderEnrollment.Kind, installation.Deployment,
            installation.Profile!, enrolledPin, personalRoute.Id, personalRoute.Model,
            QualifiedGateway.CredentialBinding(personalRoute.Id, recipient, listenerSha256), verified.EpochSha256, receiverPin) },
        QualifiedGateway.Json);
    WritePrivate(providerCustody, "personal-enrollment.json", enrollmentBytes);
    WritePrivate(providerCustody, PersonalProviderEnrollment.Marker, enrollmentBytes);
''' + composition[end:]
    composition = _replace_once(composition, 'settingsPin = receiverPin, receiverDirectory,',
                                'settingsPin = receiverPin, predecessorPin = enrolledPin, receiverDirectory,')
    composition = _replace_once(composition, 'Digest(File.ReadAllBytes(credentialMarker)));',
                                'Digest(File.ReadAllBytes(credentialMarker)), personalSelection);')
    return _replace_once(composition, 'Path.Combine(providerCustody, "versions.json"), providerCustody);',
                         'Path.Combine(providerCustody, "provider-inventory.json"), providerVersions);')


def personal_catalogue_driver(typed=False, large_native=False, composite=False, oversized=False, long_author=False,
                              outcome_lookup=False, carry=False, f_limits=False, compact=False, renewed_listener=False):
    composition = PERSONAL_COMPOSITION
    if renewed_listener:
        composition = renewed_listener_composition(composition)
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
    if large_native:
        # A long author uses the whole technical transport bound (PersonalBuildTechnicalBounds.TransportSeconds).
        execution, coordination, validity = (900, 960, 1020) if long_author or carry else (300, 360, 420)
        request = 262144 if f_limits else 229376
        words, final = 32768, 131072
        if compact:
            request, words, final = 786432, 131072, 262144    # PersonalBuildTechnicalBounds, exactly
        composition = _replace_once(composition,
            '"registered-oauth", 32768, 1024, 30) { SubscriptionInputLimits = new SubscriptionInputLimits(2000, 32768), '
            'PersonalBuildBudget = new(8192, 8192, 131072, 60, 60) };',
            f'''"registered-oauth", 4096, 45056, {execution})
{{
    SubscriptionInputLimits = new({words}, {request}),
    PersonalBuildBudget = new({final}, 120000, 12582912, {coordination}, {validity})
        {{ Ceilings = new(new({words}, {request}), 45056, {execution}, {coordination}, {validity}, {final}, 120000, 12582912) }}
}};''')
    if large_native or composite or oversized:
        composition = _replace_once(composition, 'WritePrivate(receiverDirectory, "authorization.der", authorityKey);',
            'WritePrivate(receiverDirectory, "authorization.der", authorityKey);\n'
            '    WritePrivate(receiverDirectory, "permit-authority.pkcs8", permitAuthority.ExportPkcs8PrivateKey());')
        composition = _replace_once(composition, 'var personalPin = Env("FIXTURE_RECEIVER_PIN");',
            'var personalPin = Env("FIXTURE_RECEIVER_PIN");\n' +
            (COMPOSITE_CREDENTIAL_ACTION if composite else "") + NATIVE_SENDER_ACTION)
        fixture_types += NATIVE_SENDER_TYPES
    if outcome_lookup and not composite:
        # Only the composite fixture's authenticated journal readback; no credential rotation.
        query = COMPOSITE_CREDENTIAL_ACTION[COMPOSITE_CREDENTIAL_ACTION.index('if (action == "query-fixture-outcome")'):]
        composition = _replace_once(composition, 'var personalPin = Env("FIXTURE_RECEIVER_PIN");',
            'var personalPin = Env("FIXTURE_RECEIVER_PIN");\n' + query)
        composition = _replace_once(composition, 'WritePrivate(receiverDirectory, "authorization.der", authorityKey);',
            'WritePrivate(receiverDirectory, "authorization.der", authorityKey);\n'
            '    WritePrivate(receiverDirectory, "handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes("qualified-fixture-token")));')
        fixture_types += COMPOSITE_TYPES[:COMPOSITE_TYPES.index('sealed class SuspendBeforeSettlement')]
    if composite:
        composition = composition.replace('["resource.invoke", "chatgpt.tokens.use.direct"]',
            '["offline_access", "resource.invoke", "chatgpt.tokens.use.direct"]')
        composition = _replace_once(composition, 'WritePrivate(grantDirectory, "host.json", JsonSerializer.SerializeToUtf8Bytes(session.HostId));',
            'WritePrivate(grantDirectory, "host.json", JsonSerializer.SerializeToUtf8Bytes(session.HostId));\n'
            '    using (PosixPrivateStorage.OpenLockFile(grantDirectory, ".registration.lock")) { }')
        composition = _replace_once(composition, 'WritePrivate(receiverDirectory, "authorization.der", authorityKey);',
            'WritePrivate(receiverDirectory, "authorization.der", authorityKey);\n'
            '    WritePrivate(receiverDirectory, "handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes("qualified-fixture-token")));')
        composition = _replace_once(composition, 'var providerCustody = Env("FIXTURE_CUSTODY_DIR");',
            'var providerCustody = Env("FIXTURE_CUSTODY_DIR");\n'
            'var syntheticAccess = action == "rotate-fixture" || Environment.GetEnvironmentVariable("FIXTURE_ROTATED") == "1" '
            '? "rotated-fixture-access" : "fixture-access";')
        composition = composition.replace('new FixtureCatalogue()', 'new FixtureCatalogue(expectedAccess: syntheticAccess)')
        composition = composition.replace('new FixtureCatalogue(Env("FIXTURE_RENEWALS"))',
            'new FixtureCatalogue(Env("FIXTURE_RENEWALS"), syntheticAccess)')
        composition = composition.replace('new FixtureSse(personalRoute.Endpoint,',
            'new FixtureSse(syntheticAccess, personalRoute.Endpoint,')
        fixture_types = _replace_once(fixture_types, 'FixtureCatalogue(string? renewals = null)',
            'FixtureCatalogue(string? renewals = null, string expectedAccess = "fixture-access")')
        fixture_types = _replace_once(fixture_types, 'FixtureSse(Uri endpoint,',
            'FixtureSse(string expectedAccess, Uri endpoint,')
        fixture_types = fixture_types.replace('!= "fixture-access"', '!= expectedAccess')
        fixture_types += COMPOSITE_TYPES
    driver = USINGS + funded.DRIVER
    if composite:
        driver = _replace_once(driver, 'IEngineeringOutputStore outputs = action is',
            'IEngineeringOutputStore outputs = action == "crash-review" '
            '? new SuspendBeforeSettlement(artifacts, Env("FIXTURE_PRE_SETTLEMENT")) : action is')
        driver = _replace_once(driver, 'if (action is "resume" or "interrupt-settled-review")',
            'if (action is "resume" or "interrupt-settled-review" or "crash-review")')
    if large_native:
        driver = _replace_once(driver, 'new CancellationTokenSource(TimeSpan.FromMinutes(3))',
            f'new CancellationTokenSource(TimeSpan.FromMinutes({16 if long_author or carry else 7}))')
    if typed:
        driver = _replace_once(driver,
            '    if (intent.Policy.BuildPolicy is not null) return 76; // Restart once before the first author dispatch.\n', '')
        driver = _replace_once(driver, '\nasync Task<EngineeringSourceBaseline?> CaptureExactAsync', JOINED_RECOVERY_CHECKS +
            '\nasync Task<EngineeringSourceBaseline?> CaptureExactAsync')
        driver = _replace_once(driver, '\nif (action == "execute")\n{',
            PROJECTION_BUMP + SUPERSEDE_ACTION + '\nif (action == "execute")\n{')
    if carry:
        # The pilot refreshes its token (60 min) right before renewing; this session must outlive the original grant too.
        composition = _replace_once(composition, '"fixture-refresh", DateTimeOffset.UtcNow.AddMinutes(30),',
            '"fixture-refresh", DateTimeOffset.UtcNow.AddMinutes(90),')
        # As on an installation, the operator syncs the personal catalogue immediately before renewing.
        composition = _replace_once(composition, 'if (action == "execute") await ObserveCatalogue(personalPin);',
            'if (action is "execute" or "refresh-catalogue") await ObserveCatalogue(personalPin);')
        # The personal profile directory enables a pinned accepted-intent execution renewal.
        driver = _replace_once(driver, 'capture, store, store, policies, registry, allowLocal: false, allowRemote: true);',
            'capture, store, store, policies, registry, allowLocal: false, allowRemote: true, '
            'personalProfileDirectory: Environment.GetEnvironmentVariable("FIXTURE_PERSONAL_PROFILE"));')
        driver = _replace_once(driver, '\nif (action is "resume" or "interrupt-settled-review")',
                               '\n' + CARRIED_REVIEW_ACTIONS + 'if (action is "resume" or "interrupt-settled-review")')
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
    if f_limits:
        # Replacement F's rehearsal verifies with its own sealed check instead of the range fixture's.
        driver = _replace_once(driver, 'export.Evidence.RequiredChecksPassed(["python-boundaries"])',
                               'export.Evidence.RequiredChecksPassed(["sealed-help-present"])')
    return driver + fixture_types


def read_stage_request(prompt):
    """A stage request as JSON, or in the sectioned form: a JSON line whose long strings follow in marked sections."""
    line, _, rest = prompt.partition("\n")
    if not rest:
        return json.loads(prompt)
    request = json.loads(line)
    marker, = re.findall(r"=====BEGIN ([0-9a-f]{16}) n=====", request["textSections"])
    texts = re.findall(rf"=====BEGIN {marker} (\d+)=====\n(.*?)\n=====END {marker} \1=====\n", rest, re.DOTALL)
    assert [int(number) for number, _ in texts] == list(range(1, len(texts) + 1)) and texts

    def restore(value):
        if isinstance(value, dict):
            return texts[value["textSection"] - 1][1] if set(value) == {"textSection"} else \
                {key: restore(item) for key, item in value.items()}
        return [restore(item) for item in value] if isinstance(value, list) else value
    return restore(request)


class InflightRuntime(funded.FundedRuntime):
    @classmethod
    def prepare(cls, case):
        with patch.object(funded, "DRIVER", personal_catalogue_driver(typed=case.typed, large_native=case.large_native,
                                                                     composite=case.composite, oversized=case.oversized,
                                                                     long_author=bool(case.long_author),
                                                                     outcome_lookup=case.refused_call is not None,
                                                                     carry=case.carry_author,
                                                                     f_limits=bool(case.f_author),
                                                                     compact=case.compact is not None,
                                                                     renewed_listener=case.renewed_listener)):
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
    large_native = False
    composite = False
    oversized = False
    # Seconds the synthetic provider holds the first author response under a sealed 900 s window.
    long_author = None
    # Withdraw the sender authority row just before the first author send, so the database refuses it.
    refuse_author = False
    # The request, counted from 0, that is refused this way; every other request is sent.
    refused_call = None
    # Refuse the second revision round's review; renew the blocked run and retry that review once under a recovery.
    unsent_review = False
    # Block the never-dispatched review, renew it with operator evidence and carry the completed author.
    carry_author = False
    # Replacement F's sealed source, Issue #50 text and actual author edits instead of the synthetic document.
    f_author = False
    # Sealed with one attempt per stage, drop the revision's connection after it is sent; renew the stage naming that
    # dispatch and retry it once under an explicit uncertain-predecessor authorization.
    uncertain_revision = False
    # The sealed number of revision rounds and the synthetic reviewer's behaviour: it asks for a revision until the
    # review of `accepted_round`, or always when that is None. The dropped revision belongs to round `uncertain_round`.
    revision_rounds = 1
    accepted_round = 1
    uncertain_round = 1
    # Let the admitted grant lapse before the second revision round is registered, then renew without a dispatch.
    lapsed_round = False
    # The final verification finds no global compute slot until its window has passed; provisioning adds the slot and a renewal
    # without a dispatch reopens only the verification.
    lapsed_verification = False
    # The reviewer accepts every candidate; the contained check fails the ones before `accepted_round` (all when None).
    failed_checks = False
    checked_candidates = False
    # Only errors block: the last reviewer asks for changes with warnings alone, and the draft lists them.
    warnings_only = False
    open_severity = "warning"
    # The lapsed round is recorded as blocked on an input limit instead of a deadline.
    input_blocked = False
    # The second revision's first answer exceeds the sealed response limit; its renewal retires it and later revisions
    # answer with replacements. Uses the lapsed round's renewal after the admitted grant ends.
    output_limited = False
    # Sealed with compact revisions at the largest personal limits. Per revision round, the synthetic author's answer:
    # "partial" misquotes one of two replacements, "missing" misquotes both and "final" applies completely. The reviewer
    # accepts a partial candidate and rejects an unchanged one, which the engine must not follow.
    compact = None
    # After the run is rejected, seal a replacement that continues from its last candidate. Per round of the replacement,
    # its author's answer as in `compact`, or "damaged" when the recorded candidate no longer matches.
    continuation = None
    # Quoted source makes every request after the first author exceed the route limit as compact JSON.
    sectioned = False
    # The installation enrolled an earlier listener certificate; the served one was renewed with the same key.
    renewed_listener = False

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
            if self.large_native:
                return subprocess.run([runtime.tools["dotnet"], str(driver), action, str(runtime.port), runtime.workspace,
                                       runtime.owner, runtime.admin], input=runtime.password + "\n", text=True,
                                      stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=env,
                                      timeout=1200 if self.long_author or self.carry_author else 420, check=False)
            return runtime.command("dotnet", str(driver), action, str(runtime.port), runtime.workspace,
                                   runtime.owner, runtime.admin, data=runtime.password + "\n", env=env, expected=None)

        base = {key: runtime.env[key] for key in ("PATH", "PGHOST", "PGPORT", "PGUSER", "PGDATABASE")}
        base["HOME"] = str(runtime.root)
        project_result = invoke("project", base)
        self.assertEqual(0, project_result.returncode)
        project, = [line for line in project_result.stdout.splitlines() if len(line) == 36]
        peer = self.peer
        if self.f_author:
            self.prepare_f_source()
        elif self.large_native:
            document = local.document
            with patch.object(local, "document", lambda code: "# " + "fixture " * 14500 + "\n" + document(code)):
                self.prepare_delivery_source()
        else:
            self.prepare_delivery_source()
        if self.carry_author and not self.f_author:
            self.extend_source_credential()

        cert, key = self.local / "listener.pem", self.local / "listener.key"
        runtime.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=localhost",
                        "-addext", "subjectAltName=DNS:localhost", "-addext", "extendedKeyUsage=serverAuth",
                        "-keyout", str(key), "-out", str(cert))
        if self.renewed_listener:
            enrolled = self.local / "listener.enrolled.pem"
            cert.rename(enrolled)
            runtime.openssl("req", "-x509", "-key", str(key), "-days", "2", "-subj", "/CN=localhost",
                            "-addext", "subjectAltName=DNS:localhost", "-addext", "extendedKeyUsage=serverAuth",
                            "-out", str(cert))
        custody = self.local / "provider-custody"
        custody.mkdir(mode=0o700)
        t0_file, clock_signal = self.local / "t0", self.local / "clock-offset"
        renewals = self.local / "catalogue-renewals"
        state = dict(calls=[], failures=[], receiver=None, bindings={}, lookups=[])
        signals = {"withdraw": lambda: self.publish(Path(state["receiver"]) / "withdrawn", b"withdrawn\n"),
                   "expire": lambda: self.publish(clock_signal, b"40"),
                   "renew": lambda: self.renew_catalogue(state, reply_at - launch - trigger_after - 1.0)}
        port = self.receiver(state, cert, key, t0_file, reply_at, signals.get(trigger), trigger_after)

        personal = dict(FIXTURE_INSTALLATION=str(uuid.uuid4()), FIXTURE_PROFILE="cx-inflight-" + uuid.uuid4().hex[:8],
                        FIXTURE_CUSTODY_DIR=str(custody), FIXTURE_PROVIDER=PROVIDER, FIXTURE_MODEL=MODEL,
                        FIXTURE_LISTENER_PEM=str(cert), FIXTURE_RECEIVER_PORT=str(port))
        if self.renewed_listener:
            personal["FIXTURE_ENROLLED_LISTENER_PEM"] = str(enrolled)
        observed = invoke("observe", {**base, **personal})
        self.assertEqual(0, observed.returncode, self.stages(observed.stdout))
        selection = json.loads(next(line for line in reversed(observed.stdout.splitlines()) if line.startswith("{")))
        state["receiver"] = selection["receiverDirectory"]
        native_sender = self.large_native or self.composite or self.oversized
        if native_sender:
            personal.update(self.native_fixture_authority(personal["FIXTURE_INSTALLATION"], selection["epoch"]))
            state["sender"] = dict(deployment=personal["FIXTURE_INSTALLATION"], epoch=personal["FIXTURE_AUTHORITY_EPOCH"],
                                   ca=personal["FIXTURE_PG_CA"])
        if native_sender and not self.composite:
            state["signed_sender"] = lambda permit, response, delay: self.send_native(
                invoke, {**base, **personal, "FIXTURE_RECEIVER_PIN": selection["settingsPin"]}, permit, response, delay)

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
        if self.recover_and_publish or self.warnings_only or self.lapsed_verification:
            self.configure_native_publication(config, publication_env)
        catalog_pin = journey._local_policy(catalog, config)
        checker = journey._BOUNDARY_CHECK.replace(
            'exec(compile(source.read(), path, "exec"), namespace)',
            'exec(compile(source.read().split(bytes([96])*3)[1][7:], path, "exec"), namespace)')
        if self.failed_checks or self.checked_candidates:
            checker = checker.replace("sys.exit(1)", 'sys.exit(f"FAIL in_range({value}, 0, 2): expected {expected}, got {result.stdout}")')
        docker_config, ownership = self.docker_config, self.local / "ownership"
        if self.carry_author:
            # An execution renewal needs the personal profile; its verifier storage must lie inside it.
            engineering = Path(selection["identityDirectory"]) / "engineering"
            engineering.mkdir(mode=0o700, exist_ok=True)
            docker_config, ownership = engineering / "docker-config", engineering / "ownership"
            docker_config.mkdir(mode=0o700)
            ownership.mkdir(mode=0o700)
        verification = dict(backend="docker", dockerExecutable=self.docker_path, dockerSocket=self.docker_socket,
                            dockerConfigDirectory=str(docker_config), image=journey._LOCAL_IMAGE,
                            checks={"python-boundaries": ["/usr/bin/python3", "-I", "-B", "-c", checker, local.SOURCE_PATH, "in_range"]},
                            containmentApproved=True, ownershipDirectory=str(ownership), engineId=self.engine_id)
        observed_at = funded.datetime.fromisoformat(selection["observedUtc"])
        grant_expiry = min(observed_at + funded.timedelta(minutes=20 if self.carry_author else 45 if self.long_author else
                                                          25 if self.large_native else 15),
                           funded.datetime.fromisoformat(selection["grantExpiresUtc"]))
        build = self.local / "qualified-build.json"
        sealed_build = dict(version=3, catalog=catalog_pin, recipient=PROVIDER, model=MODEL,
            funding="Subscription", maximumUsd=0, reviewImportedBuild=True, writablePaths=[local.SOURCE_PATH],
            qualifiedEvidence=selection["stable"] if self.typed else selection["epoch"],
            grantExpiresAt=grant_expiry.astimezone(funded.timezone.utc).isoformat(),
            verification=verification)
        if self.f_author:
            # Replacement F's sealed Build policy: its four writable paths and two excerpts. The pilot's container
            # checks need the CLI build image, so this rehearsal verifies with one check that only reads the source.
            sealed_build.update(writablePaths=list(F_WRITABLE), writableExcerpts=F_EXCERPTS)
            verification["checks"] = {"sealed-help-present": ["/usr/bin/python3", "-I", "-B", "-c",
                "import pathlib, sys; sys.exit(0 if pathlib.Path('tools/ConfluxorCli/CommandHelp.cs').stat().st_size else 1)"]}
        build_pin = journey._local_policy(build, sealed_build)
        connection, container = str(uuid.uuid4()), str(peer["repositoryId"])
        policy = dict(id=str(uuid.uuid4()), workspace=runtime.workspace, project=project, repository=self.repo,
                      sourceKind="remote-git", sourcePolicy=self.source_policy, executionPolicy=build_pin,
                      principals=[runtime.owner], workSourceConnection=connection, workSourceContainer=container)
        if self.typed:
            stage = dict(scheduleToStartSeconds=90, startToCloseSeconds=30, scheduleToCloseSeconds=190,
                         heartbeatSeconds=2, maximumAttempts=1 if self.uncertain_revision or self.unsent_review else 2)
            stages = [stage] * 9
            if self.recover_and_publish or self.warnings_only or self.lapsed_verification:
                stages[7] = dict(stage, startToCloseSeconds=120, scheduleToCloseSeconds=220)
                stages[8] = dict(stage, startToCloseSeconds=60, scheduleToCloseSeconds=160)
            if self.warnings_only:
                # The owner asks for the manifest after this window: publish_open_findings waits past it.
                stages[6] = dict(stage, scheduleToStartSeconds=1, startToCloseSeconds=20, scheduleToCloseSeconds=21)
            policy["buildPolicy"] = dict(version=1, runSeconds=600, approvalSeconds=240 if self.recover_and_publish or self.warnings_only or self.lapsed_verification else 120,
                maximumInputBytes=32768, maximumOutputTokensPerAttempt=1024, maximumOutputTokensPerRun=4096,
                maximumFinalOutputBytes=8192, maximumStreamBytes=131072, maximumRunUsd=0, maximumDailyUsd=0,
                maximumRevisionRounds=1, stages=stages)
            if self.large_native:
                inference = dict(stage, scheduleToStartSeconds=120, startToCloseSeconds=300, scheduleToCloseSeconds=480)
                if self.long_author:
                    inference.update(startToCloseSeconds=900, scheduleToCloseSeconds=1020)
                stages[1:5] = [inference] * 4
                if self.carry_author:
                    # Replacement F's sealed windows: authors 900/1020 s, reviews 300/600 s. The review must start
                    # within 30 s, so the scenario can let it lapse undispatched.
                    author_window = dict(inference, startToCloseSeconds=900, scheduleToCloseSeconds=1020)
                    review_window = dict(inference, startToCloseSeconds=300, scheduleToCloseSeconds=600)
                    first_review = review_window if self.uncertain_revision else dict(review_window, scheduleToStartSeconds=30)
                    stages[1:5] = [author_window, first_review, author_window, review_window]
                policy["buildPolicy"].update(runSeconds=2400 if self.long_author or self.carry_author else 1500,
                    maximumInputBytes=262144 if self.f_author else 229376, maximumOutputTokensPerAttempt=45056,
                    maximumOutputTokensPerRun=(2 + 2 * self.revision_rounds) * 45056, maximumFinalOutputBytes=131072,
                    maximumStreamBytes=12582912, maximumRevisionRounds=self.revision_rounds)
                if self.compact is not None:
                    policy["buildPolicy"].update(maximumInputBytes=786432, maximumFinalOutputBytes=262144, compactRevisions=True)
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
        if self.renewed_listener:
            env[prefix + "LOCAL_PERSONAL_CATALOGUE_INGRESS_PREDECESSOR_SHA256"] = selection["predecessorPin"]
        env.update(FIXTURE_FUNDING="Subscription", FIXTURE_PROJECT=project, FIXTURE_POLICY=policy["id"],
                   FIXTURE_OPERATION=str(uuid.uuid4()),
                   FIXTURE_DEPLOYMENT=personal["FIXTURE_INSTALLATION"] if native_sender else str(uuid.uuid4()),
                   FIXTURE_RECEIVER_PIN=selection["settingsPin"], FIXTURE_T0_FILE=str(t0_file),
                   FIXTURE_LAUNCH_SECONDS=str(launch), FIXTURE_LAUNCH_LEAD_MS=str(lead_ms))
        if trigger == "expire":
            env["FIXTURE_CLOCK_SIGNAL"] = str(clock_signal)
        if self.typed:
            env.update(FIXTURE_LIFECYCLE="1", FIXTURE_RENEWALS=str(renewals))
        if self.carry_author:
            env["FIXTURE_PERSONAL_PROFILE"] = selection["identityDirectory"]
        if self.recover_and_publish or self.uncertain_revision or self.unsent_review:
            # A stage recovery is authorized by the run's own principal as a workspace administrator.
            env["FIXTURE_REVIEW_RECOVERY"] = "1"
        env[source["credential"]] = Path(peer["workSourceCredential"]).read_text().strip()

        self.driver_env = env

        def run(action, expected):
            result = invoke(action, env)
            diagnostic = [line for line in result.stdout.splitlines() if line.startswith("Durable checkpoint ")]
            if result.returncode != expected:
                # Bounded, secret-free context: the provider calls seen so far and the driver's last diagnostic lines.
                calls = [{key: call.get(key) for key in ("ordinal", "promptBytes", "outputBytes", "senderStatus")}
                         for call in state["calls"]]
                kept = [line[:300] for line in ((result.stdout or "") + (result.stderr or "")).splitlines()
                        if not re.search(r"(?i)bearer|authorization|token|credential|password", line)]
                if os.environ.get("INFLIGHT_TRACE_DIR"):
                    trace = Path(os.environ["INFLIGHT_TRACE_DIR"]) / f"driver-{action}-{expected}-{result.returncode}.log"
                    trace.write_text("\n".join(kept[-400:]) + "\n")
                    trace.chmod(0o600)
                diagnostic = diagnostic + [f"calls={calls}"] + kept[-20:]
            self.assertEqual(expected, result.returncode, self.stages(result.stdout) + diagnostic + state["failures"])
            if expected == 75:
                checkpoint, = diagnostic
                return checkpoint
            return next((line for line in result.stdout.splitlines() if line.startswith("{")), None)

        if self.recover_and_publish:
            state["bump_projection"] = lambda: run("projection-bump", 0)
        if self.composite:
            self.configure_composite(state, env, invoke, connection)
        if self.refused_call is not None:
            def lookup(raw):
                binding_path = self.local / f"{uuid.uuid4().hex}.fixture-outcome-query"
                self.publish(binding_path, raw)
                probe = invoke("query-fixture-outcome", {**env, "FIXTURE_OUTCOME_BINDING": str(binding_path)})
                self.assertIn(probe.returncode, (0, 74), self.stages(probe.stdout))
                return next((line.encode() for line in probe.stdout.splitlines() if line.startswith("{")), None)
            state.update(lookup_outcome=lookup, outcome_results=[])
        result = invoke("execute", env)
        driver_trace = [json.loads(line[6:]) for line in result.stdout.splitlines() if line.startswith("TRACE ")]
        observation = next((row for row in driver_trace if row["event"] == "observation"), None)
        self.assertIsNotNone(observation, self.stages(result.stdout))
        self.assertFalse(state["failures"], state["failures"])
        if self.recover_and_publish:
            first = state["calls"][0]
            self.assertLess(first["arrived"], first["projectionBumped"])
            if not self.composite:
                self.assertLess(first["projectionBumped"], first["replied"])
            print("Authenticated projection changed during the original author dispatch.", flush=True)
        t0 = int(t0_file.read_text()) / 1000
        run_id = observation["run"]
        review_exit = None
        if self.refuse_author:
            return self.finish_unsent_author(result, run, state, run_id, t0)
        if self.oversized:
            self.assertEqual(75, result.returncode)
            call, = state["calls"]
            self.assertTrue(call["outputLimitExceeded"])
            identity = uuid.UUID(run_id)
            dispatch = uuid.UUID(call["dispatch"])
            self.assertEqual([["11", "7"]], self.query(
                f"SELECT state,blocked_reason FROM orchestration.engineering_runs WHERE run_id='{identity}'"))
            self.assertEqual([["0"]], self.query(
                f"SELECT count(*) FROM orchestration.engineering_stage_outputs WHERE run_id='{identity}'"))
            self.assertEqual([["160"]], self.query("SELECT DISTINCT r.actual_amount "
                "FROM accounting.resource_reservations r JOIN orchestration.scheduled_jobs j USING(job_id) "
                "JOIN accounting.capacity_accounts a USING(account_id) "
                f"WHERE j.dispatch_id='{dispatch}' AND j.terminal_confirmed AND a.resource_kind=5"))
            self.assertTrue(self.stage({"jobs": self.jobs(run_id, t0)}, call["dispatch"])["settlements"][-1]["terminal"])
            print("Native oversized author output retained exact usage and staged no candidate.", flush=True)
            return {"calls": state["calls"]}
        if self.typed:
            disposition = [row for row in driver_trace if row["event"] == "returned"]
            if self.composite:
                self.finish_composite_author(result, state, env, run, selection["epoch"])
            elif result.returncode != 73:
                native_diagnostics = [
                    line for line in result.stdout.splitlines()
                    if line.startswith(("Subscription response", "Dedicated subscription", "Provider"))
                ]
                self.record(dict(scenario=name + "-author-refusal", expect=EXPECT, exit=result.returncode,
                                 revision=self.revision(), driver=driver_trace,
                                 jobs=self.jobs(run_id, t0), events=self.events(run_id, t0),
                                 calls=state["calls"], diagnostics=native_diagnostics))
                self.fail(f"Author exit {result.returncode}, receiver requests {len(state['calls'])}, "
                          f"disposition {disposition}, diagnostics {native_diagnostics + self.stages(result.stdout)}")
            self.assertEqual(1, len(state["calls"]))
            if not self.composite:
                self.assertEqual("Durable checkpoint Reviewing/Review (None)", run("resume", 75))
            self.assertEqual(1, len(state["calls"]), "The author output advances without another send")
            if review_at is not None:
                real_elapsed = time.time() - t0
                self.assertLess(real_elapsed, review_at)
                # Keep the Worker and PostgreSQL clocks aligned. Only legacy timing
                # probes use a synthetic Worker-only time jump.
                time.sleep(review_at - real_elapsed)
            if self.unsent_review:
                return self.finish_unsent_review(run, env, state, run_id, build, build_pin, grant_expiry, selection)
            if self.uncertain_revision:
                return self.finish_uncertain_revision(run, env, state, run_id, build, build_pin, grant_expiry, selection)
            if self.output_limited:
                return self.finish_retired_output(run, env, state, run_id, build, build_pin, grant_expiry, selection)
            if self.lapsed_verification:
                return self.finish_lapsed_verification(run, env, state, run_id, build, build_pin, grant_expiry, selection)
            if self.lapsed_round:
                return self.finish_lapsed_round(run, env, state, run_id, build, build_pin, grant_expiry, selection)
            if self.failed_checks:
                return self.finish_failed_checks(run, state, run_id)
            if self.continuation is not None:
                return self.finish_continued_run(run, env, state, run_id, policy, profile_file)
            if self.compact is not None:
                return self.finish_compact_revisions(run, state, run_id)
            if self.accepted_round is None:
                return self.finish_exhausted_revisions(run, state, run_id)
            if self.carry_author:
                return self.finish_carried_author(run, env, state, run_id, build, build_pin, grant_expiry, selection)
            if self.large_native:
                for checkpoint in ("Revising/AuthorRevision", "Reviewing/ReviewRevision", "Verifying/Verify"):
                    self.assertEqual(f"Durable checkpoint {checkpoint} (None)", run("resume", 75))
                verified = json.loads(run("resume", 0))
                self.assertEqual([state["calls"][-2]["dispatch"], state["calls"][-1]["dispatch"]],
                                 [verified["AuthorDispatch"], verified["ReviewDispatch"]])
            elif self.recover_and_publish:
                self.finish_interrupted_review(driver, env, run, state, run_id, t0)
            else:
                run("interrupt-settled-review", 83)
                review_exit = 83
            self.assertFalse(state["failures"], state["failures"])
        if "renewer" in state:
            state["renewalStop"].set()
            state["renewer"].join(timeout=10)
        trace = dict(scenario=name, expect=EXPECT, revision=self.revision(), launchSeconds=launch, replySeconds=reply_at,
                     trigger=trigger, launchLeadMs=lead_ms, exit=result.returncode,
                     observationExpires=funded.datetime.fromisoformat(observation["expiresUtc"]).timestamp() - t0,
                     calls=state["calls"], driver=[self.relative(row, t0) for row in driver_trace],
                     jobs=self.jobs(run_id, t0), events=self.events(run_id, t0))
        if "probes" in state:
            trace["probes"] = state["probes"]
        if "catalogueRenewals" in state:
            trace["catalogueRenewals"] = state["catalogueRenewals"]
        if self.typed:
            trace["renewals"] = renewals.read_text().splitlines() if renewals.is_file() else []
            trace["reviewExit"] = review_exit
        if result.returncode not in (73, 75):
            trace["stages"] = self.stages(result.stdout)
        self.record(trace)
        return trace

    def finish_carried_author(self, run, env, state, run_id, build, build_pin, grant_expiry, selection):
        identity = uuid.UUID(run_id)

        def position():
            return self.query("SELECT state, coalesce(blocked_reason::text,''), coalesce(resume_to::text,''), stage "
                              f"FROM orchestration.engineering_runs WHERE run_id='{identity}'")

        def author_jobs():
            return self.query("SELECT count(*) FROM orchestration.scheduled_jobs "
                              f"WHERE work_reference LIKE 'v02-stage:{identity.hex}:%:author:%'")

        # The review is never dispatched within its start window: the run blocks at Review.
        time.sleep(31)
        blocked = self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                       "resume", str(self.runtime.port), self.runtime.workspace, self.runtime.owner,
                                       self.runtime.admin, data=self.runtime.password + "\n", env=env, expected=None)
        self.assertEqual([["11", "12", "4", "3"]], position(),
                         ["ExecutionDeadlineExceeded, resumable to Reviewing", blocked.returncode] + self.stages(blocked.stdout))
        self.assertEqual(1, len(state["calls"]))
        self.assertEqual([["0"]], self.query("SELECT count(*) FROM orchestration.scheduled_jobs "
                                             f"WHERE work_reference LIKE 'v02-stage:{identity.hex}:%:review:%'"))
        # An execution renewal starts no earlier than the admitted grant's expiry.
        time.sleep(max(0.0, grant_expiry.timestamp() - time.time() + 1))
        described = json.loads(run("describe-carried-intent", 0))
        starts = funded.datetime.now(funded.timezone.utc).replace(microsecond=0)
        renewal = {key: described[key] for key in ("workspace", "principal", "operation", "run", "project", "profile",
                                                   "profileRevision", "task", "taskRevision", "requestDigest", "sourceDigest")}
        renewal.update(executionPolicy=build_pin, qualification=selection["epoch"], startsAt=starts.isoformat(),
                       admittedGrantRevision=described["grantRevision"])
        self.assertEqual(build_pin, described["executionPolicy"])
        evidence = ("regression-and-docs exit 1: test_parser_contract_and_coverage failed: "
                    "Execution parser mismatch (2) <route> \"restrict\" é")
        if self.f_author and self.f_evidence() is not None:
            # The reviewer evidence the pilot recovery sends: the failing parser-contract test, credential-free.
            evidence = self.f_evidence()
        evidence_file = self.local / "review-evidence.txt"
        self.publish(evidence_file, evidence.encode())
        before = self.query("SELECT r.job_id, r.account_id, r.reserved_amount, r.held_amount, coalesce(r.actual_amount::text,'') "
                            "FROM accounting.resource_reservations r JOIN orchestration.scheduled_jobs j USING (job_id) "
                            f"WHERE j.work_reference LIKE 'v02-stage:{identity.hex}:%:author:%' ORDER BY 1, 2")

        def renew(minutes, name):
            inventory = self.local / f"qualified-build-inventory-{name}.json"
            window = dict(renewal, expiresAt=min(starts + funded.timedelta(minutes=minutes),
                                                 funded.datetime.fromisoformat(selection["grantExpiresUtc"])).isoformat())
            inventory_pin = journey._local_policy(inventory, dict(version=1, policies=[
                dict(file=str(build), sha256=build_pin, workspace=self.runtime.workspace)], executionRenewal=window))
            env.update(CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE=str(inventory), CONFLUXOR_MANAGEMENT_LOCAL_BUILD_SHA256=inventory_pin,
                       FIXTURE_REVIEW_EVIDENCE=str(evidence_file), FIXTURE_RENEWAL_OPERATION=str(uuid.uuid4()))
            # As on the pilot: sync the personal catalogue immediately before renewing.
            run("refresh-catalogue", 0)
            result = self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                          "renew-carried-review", str(self.runtime.port), self.runtime.workspace,
                                          self.runtime.owner, self.runtime.admin, data=self.runtime.password + "\n",
                                          env=env, expected=None)
            return result, [line for line in result.stdout.splitlines() if line.startswith("Renewal ")]

        # The former 12-minute limit: valid, but no 900 s stage fits in it, so the renewal is refused and changes nothing.
        result, renewed = renew(12, "12min")
        self.assertEqual((86, ["Renewal execution-renewal"]), (result.returncode, renewed), self.stages(result.stdout))
        self.assertEqual([["11", "12", "4", "3"]], position(), "A refused renewal leaves the run blocked")
        self.assertEqual([["0"]], self.query("SELECT count(*) FROM orchestration.clarification_events "
                                             f"WHERE job_id='{identity}' AND event_kind=8"))
        # Enough for a review, a revision and a final review at the route's 900 s bound.
        result, renewed = renew(50, "50min")
        self.assertEqual((0, ["Renewal accepted"]), (result.returncode, renewed), self.stages(result.stdout))
        self.assertEqual([["4", "", "", "3"]], position(), "The renewal reopens the review")
        self.assertEqual([["1"]], self.query("SELECT count(*) FROM orchestration.clarification_events "
                                             f"WHERE job_id='{identity}' AND event_kind=8 AND payload::text LIKE '%arriedBuildAuthor%' "
                                             f"AND payload::text LIKE '%{hashlib.sha256(evidence.encode()).hexdigest()}%'"))
        for checkpoint in ("Revising/AuthorRevision", "Reviewing/ReviewRevision", "Verifying/Verify"):
            self.assertEqual(f"Durable checkpoint {checkpoint} (None)", run("resume", 75))
        verified = json.loads(run("resume", 0))
        calls = state["calls"]
        self.assertEqual([0, 1, 2, 3], [call["ordinal"] for call in calls])
        self.assertEqual([calls[2]["dispatch"], calls[3]["dispatch"]], [verified["AuthorDispatch"], verified["ReviewDispatch"]])
        self.assertEqual([["1"]], author_jobs(), "The completed author is carried, never registered or dispatched again")
        digest = hashlib.sha256(evidence.encode()).hexdigest()
        self.assertEqual([None, digest, digest, digest], [call["evidence"] for call in calls],
                         "The review, revision and final review receive the operator evidence")
        for call in calls:
            self.assertTrue(call["rawMarkup"] and not call["escapedMarkup"], "Stage requests are compact JSON")
        self.assertEqual(before, self.query("SELECT r.job_id, r.account_id, r.reserved_amount, r.held_amount, "
                                            "coalesce(r.actual_amount::text,'') FROM accounting.resource_reservations r "
                                            "JOIN orchestration.scheduled_jobs j USING (job_id) "
                                            f"WHERE j.work_reference LIKE 'v02-stage:{identity.hex}:%:author:%' ORDER BY 1, 2"),
                         "The carried author's reservations are unchanged")
        self.assertEqual([["0"]], self.query("SELECT count(*) FROM accounting.resource_reservations r "
                                             "JOIN orchestration.scheduled_jobs j USING (job_id) WHERE r.held_amount > 0 AND "
                                             f"(j.job_id='{identity}' OR j.work_reference LIKE 'v02-stage:{identity.hex}:%')"))
        print("A renewed review carried the completed author through revision, final review and verification.", flush=True)
        trace = dict(scenario="typed-native-carried-f-author" if self.f_author else "typed-native-carried-author",
                     expect=EXPECT, exit=0, revision=self.revision(), calls=calls,
                     evidenceSha256=hashlib.sha256(evidence.encode()).hexdigest(),
                     jobs=self.jobs(run_id, 0), events=self.events(run_id, 0))
        self.record(trace)
        return trace

    def finish_uncertain_revision(self, run, env, state, run_id, build, build_pin, grant_expiry, selection):
        """The review asks for a revision; the revision is sent and its connection dropped, so its outcome stays
        unresolved. The run was sealed with one attempt per stage, so neither the scheduler nor an ordinary recovery
        may retry it. After an admitted stage renewal names that dispatch, one explicitly authorized successor retries
        it under the renewed checkpoint with the same inputs; the final review and verification accept the successor's
        work. The dropped attempt keeps its uncertain outcome and assumed-ceiling accounting throughout."""
        identity = uuid.UUID(run_id)
        dropped = 2 * self.uncertain_round
        suffix = f"-{self.uncertain_round}" if self.uncertain_round > 1 else ""
        author_role, review_role = "author-revision" + suffix, "review-revision" + suffix

        def position():
            return self.query("SELECT state, coalesce(blocked_reason::text,''), coalesce(resume_to::text,''), stage "
                              f"FROM orchestration.engineering_runs WHERE run_id='{identity}'")

        def role_jobs(role):
            return self.query("SELECT count(*) FROM orchestration.scheduled_jobs "
                              f"WHERE work_reference LIKE 'v02-stage:{identity.hex}:%:{role}:%'")

        self.assertEqual("Durable checkpoint Revising/AuthorRevision (None)", run("resume", 75))
        for _ in range(1, self.uncertain_round):
            self.assertEqual("Durable checkpoint Reviewing/ReviewRevision (None)", run("resume", 75))
            self.assertEqual("Durable checkpoint Revising/AuthorRevision (None)", run("resume", 75))
        run("resume", 78)
        calls = state["calls"]
        self.assertEqual(list(range(dropped + 1)), [call["ordinal"] for call in calls])
        self.assertTrue(calls[dropped].get("dropped"))
        uncertain = str(uuid.UUID(calls[dropped]["dispatch"]))
        interrupted = self.stage({"jobs": self.jobs(run_id, 0)}, calls[dropped]["dispatch"])
        self.assertEqual("ReconciliationRequired", interrupted["state"])
        self.assertFalse(any(item["terminal"] for item in interrupted["settlements"]))

        def ledger():
            return self.query("SELECT r.reservation_class,r.reserved_amount,r.held_amount,"
                              "coalesce(r.actual_amount::text,''),coalesce(r.settlement_basis::text,'') "
                              "FROM accounting.resource_reservations r JOIN orchestration.scheduled_jobs j USING(job_id) "
                              f"WHERE j.dispatch_id='{uncertain}' ORDER BY r.lease_epoch,r.account_id")

        def history():
            return self.query("SELECT j.job_id,j.state,j.version,j.terminal_confirmed,"
                              "(SELECT count(*) FROM accounting.settlement_events s WHERE s.job_id=j.job_id) "
                              f"FROM orchestration.scheduled_jobs j WHERE j.dispatch_id='{uncertain}'")

        reservations, retained = ledger(), history()
        self.assertTrue(reservations)
        env.update(FIXTURE_UNCERTAIN_DISPATCH=uncertain, FIXTURE_RENEWAL_OPERATION=str(uuid.uuid4()))

        def recover(uncertain_flag):
            env["FIXTURE_UNCERTAIN"] = "1" if uncertain_flag else "0"
            return self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                        "recover-uncertain-stage", str(self.runtime.port), self.runtime.workspace,
                                        self.runtime.owner, self.runtime.admin, data=self.runtime.password + "\n",
                                        env=env, expected=None)

        def outcome(result):
            return self.stages(result.stdout) + [line.strip() for line in result.stdout.splitlines()
                                                 if line.startswith(("Recovery ", "Durable checkpoint "))][:12]

        def renew_stage():
            result = self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                          "renew-uncertain-stage", str(self.runtime.port), self.runtime.workspace,
                                          self.runtime.owner, self.runtime.admin, data=self.runtime.password + "\n",
                                          env=env, expected=None)
            return result.returncode, [line for line in result.stdout.splitlines() if line.startswith("Renewal ")]

        # The sealed cap refuses an ordinary recovery, and an uncertain one needs a renewal that names the dispatch.
        for flag in (False, True):
            refused = recover(flag)
            self.assertEqual(88, refused.returncode, self.stages(refused.stdout))
        # Without a later grant the stage renewal is refused and changes nothing.
        self.assertEqual(86, renew_stage()[0])
        self.assertEqual([["0"]], self.query("SELECT count(*) FROM orchestration.clarification_events "
                                             f"WHERE job_id='{identity}' AND payload::text LIKE '%RenewedUncertainDispatch%'"))
        self.assertEqual([["1"]], role_jobs(author_role))
        self.assertEqual(dropped + 1, len(calls))

        # An execution renewal starts no earlier than the admitted grant's expiry.
        time.sleep(max(0.0, grant_expiry.timestamp() - time.time() + 1))
        described = json.loads(run("describe-carried-intent", 0))
        starts = funded.datetime.now(funded.timezone.utc).replace(microsecond=0)
        renewal = {key: described[key] for key in ("workspace", "principal", "operation", "run", "project", "profile",
                                                   "profileRevision", "task", "taskRevision", "requestDigest", "sourceDigest")}
        renewal.update(executionPolicy=build_pin, qualification=selection["epoch"], startsAt=starts.isoformat(),
                       admittedGrantRevision=described["grantRevision"],
                       expiresAt=min(starts + funded.timedelta(minutes=50),
                                     funded.datetime.fromisoformat(selection["grantExpiresUtc"])).isoformat())
        inventory = self.local / "qualified-build-inventory-uncertain.json"
        inventory_pin = journey._local_policy(inventory, dict(version=1, policies=[
            dict(file=str(build), sha256=build_pin, workspace=self.runtime.workspace)], executionRenewal=renewal))
        env.update(CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE=str(inventory), CONFLUXOR_MANAGEMENT_LOCAL_BUILD_SHA256=inventory_pin)
        run("refresh-catalogue", 0)
        self.assertEqual((0, ["Renewal accepted"]), renew_stage())
        self.assertEqual((0, ["Renewal accepted"]), renew_stage(), "The same operation replays idempotently")
        self.assertEqual("5", position()[0][0], "The renewal keeps the run revising")
        # An installation's engineering pump keeps continuing the run between the renewal and the recovery. Without
        # the explicit authorization it can neither send, register a stage nor block the run.
        pumped = self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                      "resume", str(self.runtime.port), self.runtime.workspace, self.runtime.owner,
                                      self.runtime.admin, data=self.runtime.password + "\n", env=env, expected=None)
        self.assertEqual((dropped + 1, [["1"]], "5"), (len(calls), role_jobs(author_role), position()[0][0]),
                         outcome(pumped))
        self.assertEqual([["1"]], self.query("SELECT count(*) FROM orchestration.clarification_events "
                                             f"WHERE job_id='{identity}' AND event_kind=8 "
                                             f"AND payload::text LIKE '%{uncertain}%' AND payload::text LIKE '%arriedBuildReview%' "
                                             f"AND payload::text {'LIKE' if self.uncertain_round > 1 else 'NOT LIKE'} "
                                             "'%arriedBuildRounds%'"))
        refused = recover(False)
        self.assertEqual(88, refused.returncode, ["Without the explicit authorization the cap still applies"] + outcome(refused))
        registered = recover(True)
        self.assertEqual(77, registered.returncode, outcome(registered) + outcome(pumped) + [str(position())])
        self.assertEqual(88, recover(True).returncode, "One successor only")
        self.assertEqual(dropped + 1, len(calls), "Successor registration does not send")
        for checkpoint in ("Reviewing/ReviewRevision", "Verifying/Verify"):
            self.assertEqual(f"Durable checkpoint {checkpoint} (None)", run("resume", 75))
        verified = json.loads(run("resume", 0))
        self.assertEqual(list(range(dropped + 3)), [call["ordinal"] for call in calls])
        self.assertEqual([calls[-2]["dispatch"], calls[-1]["dispatch"]], [verified["AuthorDispatch"], verified["ReviewDispatch"]])
        self.assertEqual(calls[dropped]["promptBytes"], calls[dropped + 1]["promptBytes"], "The successor resends the same request")
        self.assertEqual(([["1"]], [["2"]], [["1"]]), (role_jobs("review"), role_jobs(author_role), role_jobs(review_role)))
        self.assertEqual([["2", "0"], ["3", "0"]] + [[stage, str(number)] for number in range(1, self.uncertain_round + 1)
                                                     for stage in ("4", "5")], self.query(
            "SELECT stage, ordinal FROM orchestration.engineering_stage_outputs "
            f"WHERE run_id='{identity}' ORDER BY ordinal, stage"), "One accepted output per stage and round")
        self.assertEqual([["0"]], self.query("SELECT count(*) FROM orchestration.engineering_stage_outputs "
                                             f"WHERE run_id='{identity}' AND artifact_ref='{uuid.UUID(uncertain).hex}'"))
        self.assertEqual((reservations, retained), (ledger(), history()),
                         "The dropped revision keeps its uncertain outcome and accounting")
        print("An explicitly authorized successor retried the unresolved revision once; the final review and "
              "verification accepted its work.", flush=True)
        trace = dict(scenario="typed-native-uncertain-revision" + suffix, expect=EXPECT, exit=0, revision=self.revision(),
                     calls=calls, jobs=self.jobs(run_id, 0), events=self.events(run_id, 0))
        self.record(trace)
        return trace

    def finish_lapsed_round(self, run, env, state, run_id, build, build_pin, grant_expiry, selection):
        """The grant ends between two revision rounds. The next round is never registered under the lapsed authority; a
        stage renewal that names no dispatch carries every accepted stage, and the run continues with that round."""
        identity = uuid.UUID(run_id)
        for checkpoint in ("Revising/AuthorRevision", "Reviewing/ReviewRevision", "Revising/AuthorRevision"):
            self.assertEqual(f"Durable checkpoint {checkpoint} (None)", run("resume", 75))
        calls = state["calls"]
        self.assertEqual(4, len(calls))

        def driver(action):
            return self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                        action, str(self.runtime.port), self.runtime.workspace, self.runtime.owner,
                                        self.runtime.admin, data=self.runtime.password + "\n", env=env, expected=None)

        def later_jobs():
            return self.query("SELECT count(*) FROM orchestration.scheduled_jobs "
                              f"WHERE work_reference LIKE 'v02-stage:{identity.hex}:%:author-revision-2:%'")

        def position():
            return self.query("SELECT state, coalesce(blocked_reason::text,''), coalesce(resume_to::text,''), stage, "
                              f"stage_ordinal FROM orchestration.engineering_runs WHERE run_id='{identity}'")

        time.sleep(max(0.0, grant_expiry.timestamp() - time.time() + 1))
        lapsed = driver("resume")
        self.assertNotEqual(0, lapsed.returncode)
        self.assertEqual((4, [["0"]]), (len(calls), later_jobs()), "A lapsed grant registers and sends nothing")
        self.assertEqual([["11", "12", "5", "4", "2"]], position(), self.stages(lapsed.stdout))
        if self.input_blocked:
            # The same unregistered round, blocked because its request exceeded an input limit.
            self.query(f"UPDATE orchestration.engineering_runs SET blocked_reason=23 WHERE run_id='{identity}' RETURNING state")
        described = json.loads(run("describe-carried-intent", 0))
        starts = funded.datetime.now(funded.timezone.utc).replace(microsecond=0)
        renewal = {key: described[key] for key in ("workspace", "principal", "operation", "run", "project", "profile",
                                                   "profileRevision", "task", "taskRevision", "requestDigest", "sourceDigest")}
        renewal.update(executionPolicy=build_pin, qualification=selection["epoch"], startsAt=starts.isoformat(),
                       admittedGrantRevision=described["grantRevision"],
                       expiresAt=min(starts + funded.timedelta(minutes=50),
                                     funded.datetime.fromisoformat(selection["grantExpiresUtc"])).isoformat())
        inventory = self.local / "qualified-build-inventory-lapsed.json"
        inventory_pin = journey._local_policy(inventory, dict(version=1, policies=[
            dict(file=str(build), sha256=build_pin, workspace=self.runtime.workspace)], executionRenewal=renewal))
        env.update(CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE=str(inventory), CONFLUXOR_MANAGEMENT_LOCAL_BUILD_SHA256=inventory_pin,
                   FIXTURE_RENEWAL_OPERATION=str(uuid.uuid4()))
        run("refresh-catalogue", 0)

        def renew(dispatch):
            env["FIXTURE_UNCERTAIN_DISPATCH"] = dispatch
            result = driver("renew-uncertain-stage")
            return result.returncode, [line for line in result.stdout.splitlines() if line.startswith("Renewal ")]

        # An input-limit block is renewed only without a dispatch, so naming one is refused before the attempt is examined.
        refusal = "lifecycle" if self.input_blocked else "uncertain-attempt"
        self.assertEqual((86, [f"Renewal {refusal}"]), renew(str(uuid.UUID(calls[2]["dispatch"]))),
                         "A settled earlier dispatch cannot be named")
        self.assertEqual((0, ["Renewal accepted"]), renew("none"))
        self.assertEqual((0, ["Renewal accepted"]), renew("none"), "The same operation replays idempotently")
        self.assertEqual([["5", "", "", "4", "2"]], position(), "The renewal reopens the same round")
        for checkpoint in ("Reviewing/ReviewRevision", "Verifying/Verify"):
            self.assertEqual(f"Durable checkpoint {checkpoint} (None)", run("resume", 75))
        verified = json.loads(run("resume", 0))
        self.assertEqual(list(range(6)), [call["ordinal"] for call in calls], "Each stage was requested exactly once")
        self.assertEqual([calls[4]["dispatch"], calls[5]["dispatch"]], [verified["AuthorDispatch"], verified["ReviewDispatch"]])
        env["FIXTURE_RENEWAL_OPERATION"] = str(uuid.uuid4())
        self.assertEqual(86, renew("none")[0], "A finished run cannot be renewed")
        print("A grant that lapsed between revision rounds was renewed and the run finished without repeating a stage.", flush=True)
        trace = dict(scenario="typed-native-lapsed-round", expect=EXPECT, exit=0, revision=self.revision(),
                     calls=calls, jobs=self.jobs(run_id, 0), events=self.events(run_id, 0))
        self.record(trace)
        return trace

    def finish_lapsed_verification(self, run, env, state, run_id, build, build_pin, grant_expiry, selection):
        """The scheduler refuses the final verification until its window has passed, so the accepted run is blocked. The
        renewal carries both rounds; the verification then runs once and no stage is requested again."""
        identity = uuid.UUID(run_id)
        for checkpoint in ("Revising/AuthorRevision", "Reviewing/ReviewRevision", "Verifying/Verify"):
            self.assertEqual(f"Durable checkpoint {checkpoint} (None)", run("resume", 75))
        calls = state["calls"]
        self.assertEqual(4, len(calls))

        def driver(action):
            return self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                        action, str(self.runtime.port), self.runtime.workspace, self.runtime.owner,
                                        self.runtime.admin, data=self.runtime.password + "\n", env=env, expected=None)

        def position():
            return self.query("SELECT state, coalesce(blocked_reason::text,''), coalesce(resume_to::text,''), stage, "
                              f"stage_ordinal FROM orchestration.engineering_runs WHERE run_id='{identity}'")

        def claims():
            return self.query(f"SELECT state, claims FROM orchestration.scheduled_jobs WHERE job_id='{identity}'")

        # As on an installation whose approved plan names only the provider's slot.
        slots = ",".join(f"'{row[0]}'" for row in self.query(
            "SELECT account_id FROM accounting.capacity_accounts WHERE scope=0 AND resource_kind=10"))
        self.assertTrue(slots)
        self.query(f"UPDATE accounting.capacity_accounts SET resource_kind=8 WHERE account_id IN ({slots}) RETURNING 1")
        refused = driver("resume")
        self.assertNotEqual(0, refused.returncode, self.stages(refused.stdout))
        self.assertEqual(([["6", "", "", "6", "1"]], [["0", "0"]]), (position(), claims()), "No claim without a global slot")
        time.sleep(max(0.0, grant_expiry.timestamp() - time.time() + 1))
        self.assertNotEqual(0, driver("resume").returncode)
        self.assertEqual(([["11", "12", "6", "6", "1"]], [["0", "0"]]), (position(), claims()))
        self.query(f"UPDATE accounting.capacity_accounts SET resource_kind=10 WHERE account_id IN ({slots}) RETURNING 1")

        described = json.loads(run("describe-carried-intent", 0))
        starts = funded.datetime.now(funded.timezone.utc).replace(microsecond=0)
        renewal = {key: described[key] for key in ("workspace", "principal", "operation", "run", "project", "profile",
                                                   "profileRevision", "task", "taskRevision", "requestDigest", "sourceDigest")}
        renewal.update(executionPolicy=build_pin, qualification=selection["epoch"], startsAt=starts.isoformat(),
                       admittedGrantRevision=described["grantRevision"],
                       expiresAt=min(starts + funded.timedelta(minutes=50),
                                     funded.datetime.fromisoformat(selection["grantExpiresUtc"])).isoformat())
        inventory = self.local / "qualified-build-inventory-verification.json"
        inventory_pin = journey._local_policy(inventory, dict(version=1, policies=[
            dict(file=str(build), sha256=build_pin, workspace=self.runtime.workspace)], executionRenewal=renewal))
        env.update(CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE=str(inventory), CONFLUXOR_MANAGEMENT_LOCAL_BUILD_SHA256=inventory_pin,
                   FIXTURE_RENEWAL_OPERATION=str(uuid.uuid4()))
        run("refresh-catalogue", 0)

        def renew(dispatch):
            env["FIXTURE_UNCERTAIN_DISPATCH"] = dispatch
            result = driver("renew-uncertain-stage")
            return result.returncode, [line for line in result.stdout.splitlines() if line.startswith("Renewal ")]

        self.assertEqual((86, ["Renewal stage"]), renew(str(uuid.UUID(calls[3]["dispatch"]))), "A verification has no dispatch")
        self.assertEqual((0, ["Renewal accepted"]), renew("none"))
        self.assertEqual((0, ["Renewal accepted"]), renew("none"), "The same operation replays idempotently")
        self.assertEqual([["6", "", "", "6", "1"]], position(), "The renewal reopens the verification")
        verified = json.loads(run("resume", 0))
        self.assertEqual(4, len(calls), "No stage was requested again")
        self.assertEqual([calls[2]["dispatch"], calls[3]["dispatch"]], [verified["AuthorDispatch"], verified["ReviewDispatch"]])
        self.assertEqual([["1"]], self.query(f"SELECT claims FROM orchestration.scheduled_jobs WHERE job_id='{identity}'"))
        env["FIXTURE_RENEWAL_OPERATION"] = str(uuid.uuid4())
        self.assertEqual(86, renew("none")[0], "A finished run cannot be renewed")
        # Export, approval and publication confirm every carried stage against the checkpoint it ran under.
        manifest = json.loads(run("manifest", 0))
        self.assertEqual(manifest, json.loads(run("manifest", 0)))
        env["FIXTURE_REVIEWED_DRAFT"] = manifest["Digest"]
        self.assertEqual("Applied", json.loads(run("approve-draft", 0))["Status"])
        self.verify_interrupted_native_publication(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll", env,
                                                   manifest, run, precede_with_refusal=False)
        self.assertEqual(4, len(calls), "Publication does not send")
        print("A verification that missed its window was renewed, completed and published without repeating a stage.", flush=True)
        trace = dict(scenario="typed-native-lapsed-verification", expect=EXPECT, exit=0, revision=self.revision(),
                     calls=calls, jobs=self.jobs(run_id, 0), events=self.events(run_id, 0))
        self.record(trace)
        return trace

    def finish_unsent_review(self, run, env, state, run_id, build, build_pin, grant_expiry, selection):
        """The second round's review is refused before it is sent, and the sender attests that. Nothing retries it, so the
        run blocks on its stage deadline. A stage renewal that names no dispatch reopens the stage; only an approved
        recovery then registers one successor. The refused attempt keeps its zero settlement."""
        identity = uuid.UUID(run_id)
        for checkpoint in ("Revising/AuthorRevision", "Reviewing/ReviewRevision", "Revising/AuthorRevision",
                           "Reviewing/ReviewRevision"):
            self.assertEqual(f"Durable checkpoint {checkpoint} (None)", run("resume", 75))
        calls = state["calls"]
        self.assertEqual(5, len(calls))

        def driver(action):
            return self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                        action, str(self.runtime.port), self.runtime.workspace, self.runtime.owner,
                                        self.runtime.admin, data=self.runtime.password + "\n", env=env, expected=None)

        def position():
            return self.query("SELECT state, coalesce(blocked_reason::text,''), coalesce(resume_to::text,''), stage, "
                              f"stage_ordinal FROM orchestration.engineering_runs WHERE run_id='{identity}'")

        def review_jobs():
            return self.query("SELECT count(*) FROM orchestration.scheduled_jobs "
                              f"WHERE work_reference LIKE 'v02-stage:{identity.hex}:%:review-revision-2:%'")

        # The sender refuses the send; the next continuation reconciles its attestation. Neither sends again.
        for _ in range(2):
            refused = driver("resume")
            self.assertNotEqual(0, refused.returncode, self.stages(refused.stdout))
        epoch = uuid.UUID(state["sender"]["epoch"])
        self.assertEqual([["t"]], self.query("UPDATE orchestration.subscription_sender_authority SET enabled=true "
                                             f"WHERE authority_epoch='{epoch}' RETURNING enabled")[:1])
        self.assertEqual((6, [["1"]]), (len(calls), review_jobs()))
        self.assertNotEqual(0, calls[5]["senderStatus"])
        unsent = str(uuid.UUID(calls[5]["dispatch"]))
        (job, state_id, confirmed), = self.query("SELECT job_id, state, terminal_confirmed FROM orchestration.scheduled_jobs "
                                                 f"WHERE dispatch_id='{unsent}'")
        self.assertEqual(("5", "t"), (state_id, confirmed), "The sender attested the refused review as never sent")

        def retained():
            return (self.query(f"SELECT * FROM orchestration.scheduled_jobs WHERE job_id='{job}'"),
                    self.query(f"SELECT * FROM accounting.settlement_events WHERE job_id='{job}' ORDER BY event_id"),
                    self.query(f"SELECT * FROM accounting.resource_reservations WHERE job_id='{job}' ORDER BY lease_epoch, account_id"))

        history = retained()
        self.assertEqual([[f"build-not-sent:{uuid.UUID(unsent).hex}"]], self.query(
            f"SELECT evidence_reference FROM accounting.settlement_events WHERE job_id='{job}' AND terminal_confirmed"))
        self.assertEqual([["0", "0"]], self.query("SELECT coalesce(sum(held_amount),0)::text, coalesce(sum(actual_amount),0)::text "
                                                  f"FROM accounting.resource_reservations WHERE job_id='{job}'"))

        time.sleep(max(0.0, grant_expiry.timestamp() - time.time() + 1))
        lapsed = driver("resume")
        self.assertNotEqual(0, lapsed.returncode)
        self.assertEqual((6, [["1"]], [["11", "12", "4", "5", "2"]]), (len(calls), review_jobs(), position()),
                         self.stages(lapsed.stdout))
        described = json.loads(run("describe-carried-intent", 0))
        starts = funded.datetime.now(funded.timezone.utc).replace(microsecond=0)
        renewal = {key: described[key] for key in ("workspace", "principal", "operation", "run", "project", "profile",
                                                   "profileRevision", "task", "taskRevision", "requestDigest", "sourceDigest")}
        renewal.update(executionPolicy=build_pin, qualification=selection["epoch"], startsAt=starts.isoformat(),
                       admittedGrantRevision=described["grantRevision"],
                       expiresAt=min(starts + funded.timedelta(minutes=50),
                                     funded.datetime.fromisoformat(selection["grantExpiresUtc"])).isoformat())
        inventory = self.local / "qualified-build-inventory-unsent.json"
        inventory_pin = journey._local_policy(inventory, dict(version=1, policies=[
            dict(file=str(build), sha256=build_pin, workspace=self.runtime.workspace)], executionRenewal=renewal))
        env.update(CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE=str(inventory), CONFLUXOR_MANAGEMENT_LOCAL_BUILD_SHA256=inventory_pin,
                   FIXTURE_RENEWAL_OPERATION=str(uuid.uuid4()), FIXTURE_UNCERTAIN="unsent")
        run("refresh-catalogue", 0)

        def renew(dispatch):
            env["FIXTURE_UNCERTAIN_DISPATCH"] = dispatch
            result = driver("renew-uncertain-stage")
            return result.returncode, [line for line in result.stdout.splitlines() if line.startswith("Renewal ")]

        def altered(change, restore, reason):
            """One differing fact of the same history refuses the renewal; it is then put back."""
            replica = "SET session_replication_role=replica; "
            self.query(replica + change)
            try:
                self.assertEqual((86, [f"Renewal {reason}"]), renew("none"), change)
            finally:
                self.query(replica + restore)

        self.assertEqual((86, ["Renewal uncertain-attempt"]), renew(unsent), "An unsent attempt is never named as sent")
        jobs, settlements = "orchestration.scheduled_jobs", "accounting.settlement_events"
        reference = f"UPDATE {settlements} SET evidence_reference='%s' WHERE job_id='{job}' AND terminal_confirmed"
        exact = reference % f"build-not-sent:{uuid.UUID(unsent).hex}"
        for other in (f"execution:{uuid.UUID(unsent).hex}", f"v02-invalid-output:{uuid.UUID(unsent).hex}",
                      f"build-not-sent:{uuid.uuid4().hex}"):
            altered(reference % other, exact, "stage-attempted")
        (reason,), = self.query(f"SELECT reason FROM {jobs} WHERE job_id='{job}'")
        altered(f"UPDATE {settlements} SET terminal_confirmed=false WHERE job_id='{job}' AND evidence_reference LIKE "
                f"'build-not-sent:%'; UPDATE {jobs} SET state=4, reason=10, terminal_confirmed=false WHERE job_id='{job}'",
                f"UPDATE {settlements} SET terminal_confirmed=true WHERE job_id='{job}' AND evidence_reference LIKE "
                f"'build-not-sent:%'; UPDATE {jobs} SET state=5, reason={reason}, terminal_confirmed=true WHERE job_id='{job}'",
                "stage-attempted")
        output = (f"INSERT INTO orchestration.engineering_stage_outputs SELECT '{identity}',5,2,1,'{job}',repeat('a',64),"
                  f"repeat('b',64),'{uuid.UUID(unsent).hex}'")
        altered(output, f"DELETE FROM orchestration.engineering_stage_outputs WHERE job_id='{job}'", "history")
        self.assertEqual((history, [["11", "12", "4", "5", "2"]]), (retained(), position()), "Refused renewals change nothing")

        self.assertEqual((0, ["Renewal accepted"]), renew("none"))
        self.assertEqual((0, ["Renewal accepted"]), renew("none"), "The same operation replays idempotently")
        self.assertEqual([["4", "", "", "5", "2"]], position(), "The renewal reopens the same round")
        # The installation's pump keeps continuing the run; without the recovery it neither sends nor registers.
        pumped = driver("resume")
        self.assertEqual((6, [["1"]], [["4", "", "", "5", "2"]]), (len(calls), review_jobs(), position()),
                         self.stages(pumped.stdout))
        env["FIXTURE_UNCERTAIN_DISPATCH"] = unsent
        registered = driver("recover-uncertain-stage")
        self.assertEqual(77, registered.returncode, [line for line in registered.stdout.splitlines() if line.startswith("Recovery ")])
        self.assertEqual(88, driver("recover-uncertain-stage").returncode, "One successor only")
        self.assertEqual((6, [["2"]]), (len(calls), review_jobs()), "Successor registration does not send")
        self.assertEqual("Durable checkpoint Verifying/Verify (None)", run("resume", 75))
        verified = json.loads(run("resume", 0))
        self.assertEqual(list(range(7)), [call["ordinal"] for call in calls], "Only the unsent review was requested again")
        self.assertEqual(calls[5]["promptBytes"], calls[6]["promptBytes"], "The successor sends the same request")
        self.assertEqual([calls[4]["dispatch"], calls[6]["dispatch"]], [verified["AuthorDispatch"], verified["ReviewDispatch"]])
        self.assertEqual(history, retained(), "The unsent review keeps its history and zero settlement")
        print("A later review that was never sent was renewed and retried once, and the run finished.", flush=True)
        trace = dict(scenario="typed-native-unsent-review", expect=EXPECT, exit=0, revision=self.revision(),
                     calls=calls, jobs=self.jobs(run_id, 0), events=self.events(run_id, 0))
        self.record(trace)
        return trace

    def finish_retired_output(self, run, env, state, run_id, build, build_pin, grant_expiry, selection):
        """The second revision's answer exceeds the sealed limit, which blocks the run with BudgetExhausted. A stage
        renewal that names exactly that confirmed attempt retires it once; every other attempt or state is refused. The
        round then runs as attempt 2 and, like the later round, answers with replacements."""
        identity = uuid.UUID(run_id)
        for checkpoint in ("Revising/AuthorRevision", "Reviewing/ReviewRevision", "Revising/AuthorRevision"):
            self.assertEqual(f"Durable checkpoint {checkpoint} (None)", run("resume", 75))
        calls = state["calls"]
        self.assertEqual(4, len(calls))

        def driver(action):
            return self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                        action, str(self.runtime.port), self.runtime.workspace, self.runtime.owner,
                                        self.runtime.admin, data=self.runtime.password + "\n", env=env, expected=None)

        def position():
            return self.query("SELECT state, coalesce(blocked_reason::text,''), coalesce(resume_to::text,''), stage, "
                              f"stage_ordinal FROM orchestration.engineering_runs WHERE run_id='{identity}'")

        blocked = driver("resume")
        self.assertNotEqual(0, blocked.returncode)
        self.assertEqual((5, [["11", "7", "5", "4", "2"]]), (len(calls), position()), self.stages(blocked.stdout))
        limited = str(uuid.UUID(calls[4]["dispatch"]))
        job, = self.query("SELECT job_id, state, reason, terminal_confirmed, attempt, claims FROM orchestration.scheduled_jobs "
                          f"WHERE dispatch_id='{limited}'")
        self.assertEqual(["5", "0", "t", "1", "1"], job[1:])
        job = job[0]

        def retained():
            return (self.query(f"SELECT * FROM orchestration.scheduled_jobs WHERE job_id='{job}'"),
                    self.query(f"SELECT * FROM accounting.settlement_events WHERE job_id='{job}' ORDER BY event_id"),
                    self.query(f"SELECT * FROM accounting.resource_reservations WHERE job_id='{job}' ORDER BY lease_epoch, account_id"),
                    self.query(f"SELECT * FROM orchestration.clarification_events WHERE job_id='{job}' ORDER BY job_version"))

        history = retained()
        self.assertEqual([["1"]], self.query("SELECT count(*) FROM accounting.settlement_events WHERE terminal_confirmed AND "
                                             f"job_id='{job}' AND evidence_reference='build-output-limit:{uuid.UUID(limited).hex}'"))
        self.assertNotEqual(0, driver("resume").returncode)
        self.assertEqual((5, [["11", "7", "5", "4", "2"]], history), (len(calls), position(), retained()),
                         "Continuing the blocked run sends and changes nothing")

        time.sleep(max(0.0, grant_expiry.timestamp() - time.time() + 1))
        described = json.loads(run("describe-carried-intent", 0))
        starts = funded.datetime.now(funded.timezone.utc).replace(microsecond=0)
        renewal = {key: described[key] for key in ("workspace", "principal", "operation", "run", "project", "profile",
                                                   "profileRevision", "task", "taskRevision", "requestDigest", "sourceDigest")}
        renewal.update(executionPolicy=build_pin, qualification=selection["epoch"], startsAt=starts.isoformat(),
                       admittedGrantRevision=described["grantRevision"],
                       expiresAt=min(starts + funded.timedelta(minutes=50),
                                     funded.datetime.fromisoformat(selection["grantExpiresUtc"])).isoformat())
        inventory = self.local / "qualified-build-inventory-retired.json"
        inventory_pin = journey._local_policy(inventory, dict(version=1, policies=[
            dict(file=str(build), sha256=build_pin, workspace=self.runtime.workspace)], executionRenewal=renewal))
        env.update(CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE=str(inventory), CONFLUXOR_MANAGEMENT_LOCAL_BUILD_SHA256=inventory_pin,
                   FIXTURE_RENEWAL_OPERATION=str(uuid.uuid4()))
        run("refresh-catalogue", 0)

        def renew(dispatch):
            env["FIXTURE_UNCERTAIN_DISPATCH"] = dispatch
            result = driver("renew-uncertain-stage")
            return result.returncode, [line for line in result.stdout.splitlines() if line.startswith("Renewal ")]

        def checkpoints():
            return self.query("SELECT count(*) FROM orchestration.clarification_events "
                              f"WHERE job_id='{identity}' AND event_kind=8")

        def altered(change, restore, reason):
            """One differing fact of the same history refuses the renewal without a change; it is then put back."""
            replica = "SET session_replication_role=replica; "
            self.query(replica + change)
            try:
                before = checkpoints()
                self.assertEqual(((86, [f"Renewal {reason}"]), before), (renew(limited), checkpoints()), change)
            finally:
                self.query(replica + restore)

        self.assertEqual((86, ["Renewal lifecycle"]), renew("none"), "An output-limited attempt must be named")
        self.assertEqual((86, ["Renewal uncertain-attempt"]), renew(str(uuid.UUID(calls[2]["dispatch"]))),
                         "An accepted earlier attempt cannot be named")
        self.assertEqual((86, ["Renewal uncertain-attempt"]), renew(str(uuid.uuid4())))
        runs, jobs = "orchestration.engineering_runs", "orchestration.scheduled_jobs"
        settlements, held = "accounting.settlement_events", "accounting.resource_reservations"
        reference = f"UPDATE {settlements} SET evidence_reference='%s' WHERE job_id='{job}' AND terminal_confirmed"
        exact = reference % f"build-output-limit:{uuid.UUID(limited).hex}"
        # Without its exact block reason the attempt is only a named attempt, and that must be unresolved.
        altered(f"UPDATE {runs} SET blocked_reason=11 WHERE run_id='{identity}'",
                f"UPDATE {runs} SET blocked_reason=7 WHERE run_id='{identity}'", "uncertain-attempt")
        altered(f"UPDATE {runs} SET blocked_reason=17 WHERE run_id='{identity}'",
                f"UPDATE {runs} SET blocked_reason=7 WHERE run_id='{identity}'", "lifecycle")
        for other in (f"execution:{uuid.UUID(limited).hex}", f"build-not-sent:{uuid.UUID(limited).hex}",
                      f"v02-invalid-output:{uuid.UUID(limited).hex}", f"build-output-limit:{uuid.uuid4().hex}"):
            altered(reference % other, exact, "output-limited-attempt")
        altered(f"UPDATE {settlements} SET terminal_confirmed=false WHERE job_id='{job}' AND "
                f"evidence_reference LIKE 'build-output-limit:%'; UPDATE {jobs} SET state=4, reason=10, terminal_confirmed=false "
                f"WHERE job_id='{job}'",
                f"UPDATE {settlements} SET terminal_confirmed=true WHERE job_id='{job}' AND evidence_reference LIKE "
                f"'build-output-limit:%'; UPDATE {jobs} SET state=5, reason=0, terminal_confirmed=true WHERE job_id='{job}'",
                "output-limited-attempt")
        altered(f"UPDATE {jobs} SET reason=16 WHERE job_id='{job}'", f"UPDATE {jobs} SET reason=0 WHERE job_id='{job}'",
                "output-limited-attempt")
        account = self.query(f"SELECT account_id, held_amount, actual_amount, settlement_basis FROM {held} WHERE job_id='{job}' AND "
                             "reservation_class=2 AND actual_amount>0 ORDER BY account_id LIMIT 1")[0]
        altered(f"UPDATE {held} SET held_amount=reserved_amount, actual_amount=NULL, settlement_basis=3 WHERE job_id='{job}' "
                f"AND account_id='{account[0]}'",
                f"UPDATE {held} SET held_amount={account[1]}, actual_amount={account[2]}, settlement_basis={account[3]} "
                f"WHERE job_id='{job}' AND account_id='{account[0]}'", "uncertain-attempt")
        output = (f"INSERT INTO orchestration.engineering_stage_outputs SELECT '{identity}',4,2,1,'{job}',repeat('a',64),"
                  f"repeat('b',64),'{uuid.UUID(limited).hex}'")
        altered(output, f"DELETE FROM orchestration.engineering_stage_outputs WHERE job_id='{job}'", "history")
        # A stage round that already retired an attempt retires no other: its record is planted for this check only.
        current = (f"job_id='{identity}' AND job_version=(SELECT max(job_version) FROM orchestration.clarification_events "
                   f"WHERE job_id='{identity}')")
        record = (f"jsonb_build_array(jsonb_build_object('Version',1,'Role','author-revision-2','Checkpoint',event_id,'Job','{job}',"
                  f"'Dispatch','{limited}','Attempt',1,'Operation','{uuid.uuid4()}'))")
        altered("UPDATE orchestration.clarification_events SET payload=jsonb_set(payload,'{Inputs,RetiredBuildStages}'," + record +
                f") WHERE {current}", "UPDATE orchestration.clarification_events SET payload=payload #- '{Inputs,RetiredBuildStages}' "
                f"WHERE {current}", "stage-already-retired")
        self.assertEqual((history, 5, [["0"]]), (retained(), len(calls), checkpoints()), "Refused renewals leave no trace")

        self.assertEqual((0, ["Renewal accepted"]), renew(limited))
        self.assertEqual((0, ["Renewal accepted"]), renew(limited), "The same operation replays idempotently")
        self.assertEqual(86, renew("none")[0], "The same operation cannot change what it named")
        self.assertEqual(([["5", "", "", "4", "2"]], [["1"]], history), (position(), checkpoints(), retained()),
                         "The renewal reopens the round and leaves the retired attempt unchanged")
        self.assertEqual([["author-revision-2", limited, "1", ""]], self.query(
            "SELECT retired->>'Role', retired->>'Dispatch', retired->>'Attempt', coalesce(payload#>>'{Inputs,RenewedUncertainDispatch}','') "
            "FROM orchestration.clarification_events, jsonb_array_elements(payload#>'{Inputs,RetiredBuildStages}') retired "
            f"WHERE job_id='{identity}' AND event_kind=8"))
        for checkpoint in ("Reviewing/ReviewRevision", "Revising/AuthorRevision", "Reviewing/ReviewRevision", "Verifying/Verify"):
            self.assertEqual(f"Durable checkpoint {checkpoint} (None)", run("resume", 75))
        verified = json.loads(run("resume", 0))
        self.assertEqual(list(range(9)), [call["ordinal"] for call in calls], "Only the retired round was requested twice")
        self.assertEqual([calls[7]["dispatch"], calls[8]["dispatch"]], [verified["AuthorDispatch"], verified["ReviewDispatch"]])
        for number in (5, 7):
            self.assertLess(calls[number]["outputBytes"], 2048, "A compact answer states only its changes")
        self.assertEqual([["author", "1"], ["review", "1"], ["author-revision", "1"], ["review-revision", "1"],
                          ["author-revision-2", "1"], ["author-revision-2", "2"], ["review-revision-2", "1"],
                          ["author-revision-3", "1"], ["review-revision-3", "1"]], self.query(
            "SELECT split_part(work_reference,':',4), attempt FROM orchestration.scheduled_jobs "
            f"WHERE work_reference LIKE 'v02-stage:{identity.hex}:%' ORDER BY enqueued_at"))
        self.assertEqual([["2", "0", "1"], ["3", "0", "1"], ["4", "1", "1"], ["5", "1", "1"], ["4", "2", "2"], ["5", "2", "1"],
                          ["4", "3", "1"], ["5", "3", "1"]], self.query(
            "SELECT stage, ordinal, attempt FROM orchestration.engineering_stage_outputs "
            f"WHERE run_id='{identity}' ORDER BY ordinal, stage"))
        self.assertEqual(history, retained(), "The retired attempt keeps its history and settlement")
        env["FIXTURE_RENEWAL_OPERATION"] = str(uuid.uuid4())
        self.assertEqual(86, renew(limited)[0], "A finished run cannot be renewed")
        print("A confirmed output-limited revision was retired once and compact answers completed the run.", flush=True)
        trace = dict(scenario="typed-native-retired-output", expect=EXPECT, exit=0, revision=self.revision(),
                     calls=calls, jobs=self.jobs(run_id, 0), events=self.events(run_id, 0))
        self.record(trace)
        return trace

    def finish_failed_checks(self, run, state, run_id):
        """The review accepts a candidate that fails the contained check. With a sealed round left, the run returns to its
        author with the captured output; without one it ends with RequiredChecksFailed."""
        identity = uuid.UUID(run_id)
        rounds = self.revision_rounds if self.accepted_round is None else self.accepted_round
        for number in range(rounds + 1):
            self.assertEqual("Durable checkpoint Verifying/Verify (None)", run("resume", 75))
            if number < rounds:
                self.assertEqual("Durable checkpoint Revising/AuthorRevision (None)", run("resume", 75))
                # The sender rebind guard relies on this: each claim keeps its own reservation, released at zero use.
                self.assertEqual([[str(number + 1), str(number + 1), "0"]], self.query(
                    "SELECT job.claims, count(DISTINCT own.lease_epoch), count(*) FILTER (WHERE own.held_amount<>0 OR "
                    "own.actual_amount IS DISTINCT FROM 0) FROM orchestration.scheduled_jobs job JOIN "
                    f"accounting.resource_reservations own USING (job_id) WHERE job.job_id='{identity}' GROUP BY job.claims"))
                self.assertEqual("Durable checkpoint Reviewing/ReviewRevision (None)", run("resume", 75))
        calls = state["calls"]
        self.assertEqual(2 + 2 * rounds, len(calls))
        if self.accepted_round is None:
            final = self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                         "resume", str(self.runtime.port), self.runtime.workspace, self.runtime.owner,
                                         self.runtime.admin, data=self.runtime.password + "\n", env=self.driver_env, expected=None)
            self.assertNotIn(final.returncode, (0, 75))
            self.assertEqual([["12", str(rounds), "16"]], self.query(
                "SELECT run.state, run.stage_ordinal, job.reason_code FROM orchestration.engineering_runs run "
                f"JOIN orchestration.scheduled_jobs job ON job.job_id=run.run_id WHERE run.run_id='{identity}'"),
                self.stages(final.stdout))
        else:
            verified = json.loads(run("resume", 0))
            self.assertEqual([calls[-2]["dispatch"], calls[-1]["dispatch"]],
                             [verified["AuthorDispatch"], verified["ReviewDispatch"]])
        recorded = self.query("SELECT ordinal, author_dispatch, review_dispatch, report_digest FROM "
                              f"orchestration.engineering_verification_failures WHERE run_id='{identity}' ORDER BY ordinal")
        self.assertEqual([[str(number), str(uuid.UUID(calls[2 * number]["dispatch"])), str(uuid.UUID(calls[2 * number + 1]["dispatch"]))]
                          for number in range(rounds)], [row[:3] for row in recorded])
        # Each later author and reviewer receives the report of the latest failed round, and nobody receives one earlier.
        self.assertEqual([None, None] + [recorded[number][3] for number in range(rounds) for _ in range(2)],
                         [call["failedChecks"] for call in calls])
        for call in calls[2:]:
            self.assertIn("FAIL in_range(2, 0, 2): expected b'False\\n', got b'True\\n'", call["failedReport"])
        self.assertEqual([["accept", str(rounds + 1)]], self.query(
            "SELECT disposition, count(DISTINCT candidate_digest) FROM observability.review_observations "
            f"WHERE run_id='{identity}' GROUP BY disposition"))
        self.assertEqual([["0"]], self.query("SELECT count(*) FROM accounting.resource_reservations r "
                                             "JOIN orchestration.scheduled_jobs j USING (job_id) WHERE r.held_amount > 0 AND "
                                             f"(j.job_id='{identity}' OR j.work_reference LIKE 'v02-stage:{identity.hex}:%')"))
        print("Failed contained checks used the sealed revision rounds and reached the author as evidence.", flush=True)
        trace = dict(scenario="typed-native-failed-checks" + ("" if self.accepted_round else "-exhausted"), expect=EXPECT, exit=0,
                     revision=self.revision(), calls=calls, jobs=self.jobs(run_id, 0), events=self.events(run_id, 0))
        self.record(trace)
        return trace

    def finish_compact_revisions(self, run, state, run_id):
        """Each resume is a new Worker process that rebuilds every earlier candidate and unapplied list from the stored
        answers. A candidate that lacks part of its revision never reaches verification, whatever its reviewer answers."""
        identity = uuid.UUID(run_id)
        completes = self.compact[-1] == "final"
        rounds = len(self.compact)
        self.assertEqual("Durable checkpoint Revising/AuthorRevision (None)", run("resume", 75))
        for number in range(1, rounds + 1 if completes else rounds):
            self.assertEqual("Durable checkpoint Reviewing/ReviewRevision (None)", run("resume", 75))
            expected = "Verifying/Verify" if completes and number == rounds else "Revising/AuthorRevision"
            self.assertEqual(f"Durable checkpoint {expected} (None)", run("resume", 75))
        calls = state["calls"]
        history = "SELECT disposition, errors, candidate_digest FROM observability.review_observations " + \
            f"WHERE run_id='{identity}' AND dispatch_id='%s'"
        reviews = [self.query(history % uuid.UUID(call["dispatch"]))[0] for call in calls[1::2]]
        self.assertEqual(["revise"] * (rounds if completes else len(reviews)) + ["accept"] * completes, [row[0] for row in reviews])
        self.assertTrue(all(int(row[1]) > 0 for row in reviews if row[0] == "revise"), "A withheld approval records its error")
        if completes:
            verified = json.loads(run("resume", 0))
            self.assertEqual(2 + 2 * rounds, len(calls))
            self.assertEqual([calls[-2]["dispatch"], calls[-1]["dispatch"]], [verified["AuthorDispatch"], verified["ReviewDispatch"]])
            for number, answer in enumerate(self.compact, 1):
                same = calls[2 * number - 1]["diff"] == calls[2 * number + 1]["diff"]
                self.assertEqual(answer == "missing", same, "Only a revision without any match keeps its candidate")
            position = ["7", str(rounds)]
        else:
            final = self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                         "resume", str(self.runtime.port), self.runtime.workspace, self.runtime.owner,
                                         self.runtime.admin, data=self.runtime.password + "\n", env=self.driver_env, expected=None)
            self.assertNotIn(final.returncode, (0, 75))
            self.assertEqual(1 + 2 * rounds, len(calls), "No review is requested that could not lead to an approval")
            position = ["12", str(rounds)]
        self.assertEqual([position], self.query("SELECT state, stage_ordinal FROM orchestration.engineering_runs "
                                                f"WHERE run_id='{identity}'"))
        if not completes:
            self.assertEqual([["7", "0", "14"]], self.query(
                "SELECT job.state, job.claims, job.reason_code FROM orchestration.scheduled_jobs job "
                f"WHERE job.job_id='{identity}'"), "The unsuccessful run never claimed a verification")
        self.assertGreater(calls[1]["promptBytes"], 262144)
        self.assertTrue(all(262144 < call["promptBytes"] < 524288 for call in calls[1:]), [call["promptBytes"] for call in calls])
        self.assertTrue(131072 < calls[0]["outputBytes"] <= 262144, calls[0]["outputBytes"])
        self.assertTrue(all(call["outputBytes"] < 4096 for call in calls[2::2]), "Every revision answered with replacements")
        self.assertEqual([["0"]], self.query("SELECT count(*) FROM accounting.resource_reservations r "
                                             "JOIN orchestration.scheduled_jobs j USING (job_id) WHERE r.held_amount > 0 AND "
                                             f"(j.job_id='{identity}' OR j.work_reference LIKE 'v02-stage:{identity.hex}:%')"))
        print("Compact revisions reported their unapplied edits and only a complete candidate could be approved.", flush=True)
        trace = dict(scenario="typed-native-compact-" + "-".join(self.compact), expect=EXPECT, exit=0, revision=self.revision(),
                     calls=calls, jobs=self.jobs(run_id, 0), events=self.events(run_id, 0))
        self.record(trace)
        return trace

    def finish_continued_run(self, run, env, state, run_id, policy, profile_file):
        """The reviewer rejects the last sealed round. The replacement's author receives that exact candidate and its open
        review, and answers with replacements. Its own reviews and verification decide; the rejected run never changes."""
        rejected = uuid.UUID(run_id)
        self.assertEqual("Durable checkpoint Revising/AuthorRevision (None)", run("resume", 75))
        self.assertEqual("Durable checkpoint Reviewing/ReviewRevision (None)", run("resume", 75))

        def refused():
            result = self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                          "resume", str(self.runtime.port), self.runtime.workspace, self.runtime.owner,
                                          self.runtime.admin, data=self.runtime.password + "\n", env=self.driver_env, expected=None)
            self.assertNotEqual(0, result.returncode)
            return self.stages(result.stdout)

        refused()
        calls = state["calls"]
        self.assertEqual(4, len(calls))

        def retained():
            jobs = f"(j.job_id='{rejected}' OR j.work_reference LIKE 'v02-stage:{rejected.hex}:%')"
            return (self.query(f"SELECT state, stage_ordinal, version FROM orchestration.engineering_runs WHERE run_id='{rejected}'"),
                    self.query(f"SELECT j.job_id, j.state, j.version FROM orchestration.scheduled_jobs j WHERE {jobs} ORDER BY 1"),
                    self.query("SELECT r.reservation_class, r.reserved_amount, r.held_amount, r.actual_amount "
                               "FROM accounting.resource_reservations r JOIN orchestration.scheduled_jobs j USING (job_id) "
                               f"WHERE {jobs} ORDER BY j.job_id, r.account_id"),
                    self.query("SELECT stage, ordinal, output_digest FROM orchestration.engineering_stage_outputs "
                               f"WHERE run_id='{rejected}' ORDER BY 1, 2"))

        before = retained()
        self.assertEqual(["12", "1"], before[0][0][:2])
        policy["buildPolicy"]["continuePredecessor"] = policy["buildPolicy"]["reviewHistory"] = True
        if self.checked_candidates:
            policy["buildPolicy"].update(candidateChecks=True, excerptContext=True)
        if self.warnings_only:
            policy["buildPolicy"]["warningsDoNotBlock"] = True
            if self.open_severity == "error":
                policy["buildPolicy"]["openErrorsFromRound"] = 0
        profile_pin = journey._local_policy(profile_file.with_name("qualified-replacement-profiles.json"),
                                            dict(version=1, policies=[policy]))
        env.update({"CONFLUXOR_MANAGEMENT_PROFILE_POLICY_FILE": str(profile_file.with_name("qualified-replacement-profiles.json")),
                    "CONFLUXOR_MANAGEMENT_PROFILE_POLICY_SHA256": profile_pin,
                    "FIXTURE_OPERATION": str(uuid.uuid4()), "FIXTURE_SUPERSEDES": str(rejected)})
        replacement = uuid.UUID(json.loads(run("supersede", 0))["run"])
        self.assertEqual(4, len(calls), "Sealing a replacement sends nothing")
        state["replaced"] = 4
        position = f"SELECT state, stage_ordinal FROM orchestration.engineering_runs WHERE run_id='{replacement}'"
        if self.continuation == ("damaged",):
            self.query("BEGIN; ALTER TABLE observability.review_observations DISABLE TRIGGER USER; "
                       f"UPDATE observability.review_observations SET candidate_digest='{'0' * 64}' WHERE run_id='{rejected}'; "
                       "ALTER TABLE observability.review_observations ENABLE TRIGGER USER; COMMIT")
            refused()
            self.assertEqual(4, len(calls), "A candidate that cannot be proven reaches no provider")
            self.assertEqual([["11", "0"]], self.query(position))
            self.assertEqual([["0"]], self.query("SELECT count(*) FROM orchestration.scheduled_jobs "
                                                 f"WHERE work_reference LIKE 'v02-stage:{replacement.hex}:%'"))
        else:
            rounds = len(self.continuation) - 1
            for number in range(rounds + 1):
                review = "Reviewing/ReviewRevision" if number else "Reviewing/Review"
                self.assertEqual(f"Durable checkpoint {review} (None)", run("resume", 75))
                expected = "Verifying/Verify" if number == rounds else "Revising/AuthorRevision"
                self.assertEqual(f"Durable checkpoint {expected} (None)", run("resume", 75))
            verified = json.loads(run("resume", 0))
            self.assertEqual(4 + 2 * (rounds + 1), len(calls))
            self.assertEqual([calls[-2]["dispatch"], calls[-1]["dispatch"]], [verified["AuthorDispatch"], verified["ReviewDispatch"]])
            self.assertEqual([["7", str(rounds)]], self.query(position))
            self.assertTrue(all(call["outputBytes"] < 4096 for call in calls[4::2]), "The replacement restated only its changes")
            self.assertEqual(["revise"] * rounds + ["accept"], [self.query(
                "SELECT disposition FROM observability.review_observations "
                f"WHERE run_id='{replacement}' AND dispatch_id='{uuid.UUID(call['dispatch'])}'")[0][0] for call in calls[5::2]])
        checked = "SELECT to_regclass('orchestration.engineering_candidate_checks') IS NOT NULL"
        self.assertEqual([["t"]], self.query(checked))
        recorded = self.query("SELECT ordinal, author_dispatch, passed FROM orchestration.engineering_candidate_checks "
                              f"WHERE run_id IN ('{rejected}', '{replacement}') ORDER BY ordinal")
        self.assertEqual([[str(number), str(uuid.UUID(calls[4 + 2 * number]["dispatch"])), "t" if answer == "final" else "f"]
                          for number, answer in enumerate(self.continuation)] if self.checked_candidates else [], recorded)
        if self.warnings_only:
            self.publish_open_findings(env, run, replacement)
        self.assertEqual(before, retained(), "The rejected run and its accounting are unchanged")
        print("A replacement continued from the last candidate of a rejected run.", flush=True)
        trace = dict(scenario="typed-native-continued-" + "-".join(self.continuation), expect=EXPECT, exit=0,
                     revision=self.revision(), calls=calls, jobs=self.jobs(str(replacement), 0),
                     events=self.events(str(replacement), 0))
        self.record(trace)
        return trace

    OPEN_FINDING = "Kept for the reader. @someone <!-- x --> [link](https://example.invalid)\n~~~\nStill quoted."

    def publish_open_findings(self, env, run, replacement):
        """Both reviews ask for changes. Only the failed check sent the first candidate back; the second is accepted,
        and the published draft, read from the approved candidate, lists its open finding."""
        counts = ["1", "0"] if self.open_severity == "error" else ["0", "1"]
        self.assertEqual([["revise", *counts], ["accept", *counts]], self.query(
            "SELECT disposition, errors, warnings FROM observability.review_observations "
            f"WHERE run_id='{replacement}' ORDER BY recorded_at"))
        time.sleep(22)  # past the commit stage's own window, which starts with the request that creates the commit
        expected = f"{self.open_severity}: {local.SOURCE_PATH}: " + " ".join(self.OPEN_FINDING.split()) + " Requested change: Look again."
        manifest = json.loads(run("manifest", 0))
        env["FIXTURE_REVIEWED_DRAFT"] = manifest["Digest"]
        self.assertEqual("Applied", json.loads(run("approve-draft", 0))["Status"])
        driver = self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"
        self.verify_interrupted_native_publication(driver, env, manifest, run, precede_with_refusal=False)
        pull, = json.loads(Path(self.peer["pulls"]).read_bytes())
        _, fence, quoted, _ = re.fullmatch(
            r"(Approved draft for run [0-9a-f-]{36}\.\n\n" + ("This candidate passed the required checks, but the independent review "
            "found errors that are still open. All open " if self.open_severity == "error" else
            "The independent review accepted this candidate with these open ") +
            r"findings:\n\n)(~{4,})text\n(.*)\n\2\n\n(<!-- orchestrix-draft:[0-9a-f]{64} -->)", pull["body"], re.S).groups()
        self.assertEqual("1. " + expected, " ".join(quoted.split()))
        self.assertNotIn(fence, quoted)

    def compact_author(self, state, prompt, ordinal):
        """The synthetic author of a run sealed with compact revisions, and the unapplied list its next readers must see."""
        self.assert_history(state, prompt)
        self.assert_checks(state, prompt, None if ordinal == 0 or "replaced" not in state else False)
        grant, = prompt["writable"]
        number, base = ordinal // 2, dict(path=local.SOURCE_PATH, beforeSha256=grant["beforeSha256"])
        continuing = "replaced" in state
        if continuing:
            number += 10
            # The rejected run's open review first. Later rounds quote their own reviewer, whose accept was withheld.
            self.assertEqual("revise" if number == 10 or self.warnings_only else "accept", prompt["review"]["disposition"])
            self.assertEqual(prompt["policy"], prompt["review"]["policy"])
        if number == 0:
            self.assertNotIn("revisionAnswer", prompt)
            code = local.BEFORE.replace("lower <", "lower <=").replace("value < upper", "value <= upper")
            state["candidate"] = "# " + "fixture " * 24000 + "\n" + local.document(code + "\n# revision marker 0\n")
            return [dict(base, utf8=state["candidate"])]
        self.assertIn("left out while the others apply", prompt["revisionAnswer"])
        self.assertEqual(state["candidate"], prompt["previousEdits"][0]["utf8"], "The author continues from the exact partial candidate")
        self.assert_unapplied(state, prompt)
        marker = re.search(r"# revision marker \d+", state["candidate"]).group()
        good = [(marker, f"# revision marker {number}"), ("value <= upper", "value < upper")]
        bad = [("value  <= upper", "value < upper"), ("# revision markers", "x" * 200)]
        swaps, left = dict(partial=([bad[0], good[0]], [(0, bad[0])]), missing=(bad, list(enumerate(bad))),
                           final=(good, []), short=(good[:1], []))[
                               self.continuation[number - 10] if continuing else self.compact[number - 1]]
        for swap in swaps:
            if swap in good:
                self.assertEqual(1, state["candidate"].count(swap[0]))
                state["candidate"] = state["candidate"].replace(*swap)
        state["unapplied"] = [dict(path=local.SOURCE_PATH, index=index, reason="missing", find=find, findCharacters=len(find))
                              for index, (find, _) in left]
        return [dict(base, replacements=[dict(find=find, replace=replace) for find, replace in swaps])]

    def assert_history(self, state, prompt):
        """Only the replacement was sealed with it: both reviews of the rejected run, then also its own first review."""
        listed = prompt.get("reviewHistory")
        self.assertEqual("replaced" in state, listed is not None)
        if listed:
            own = 1 if len(state["calls"]) - state["replaced"] > 2 else 0
            self.assertEqual((2 + own, list(range(1, 3 + own))), (listed["total"], [entry["review"] for entry in listed["reviews"]]))
            self.assertEqual(["error", "error"] + [self.open_severity] * own,
                             [finding["severity"] for entry in listed["reviews"] for finding in entry["findings"]])

    def assert_checks(self, state, prompt, passed):
        """Only a run sealed with candidate checks states them: the result of exactly the supplied candidate."""
        checks = prompt.get("candidateChecks")
        self.assertEqual(self.checked_candidates and passed is not None, checks is not None)
        if checks:
            self.assertEqual(passed, checks["passed"])
            self.assertEqual(hashlib.sha256(checks["report"].encode()).hexdigest(), checks["reportSha256"])
            self.assertEqual(not passed, "FAIL in_range(2, 0, 2): expected b'False\\n', got b'True\\n'" in checks["report"])
            if "diff" in prompt:
                self.assertEqual(prompt["diff"].lower(), checks["candidate"].lower())

    def compact_review(self, state, prompt, ordinal):
        self.assert_history(state, prompt)
        self.assert_checks(state, prompt, self.continuation[ordinal // 2] == "final" if "replaced" in state else None)
        number = ordinal // 2
        self.assertEqual(state["candidate"], prompt["edits"][0]["utf8"], "The reviewer judges the resulting candidate")
        continuing = "replaced" in state
        answer = self.continuation[number] if continuing else self.compact[number - 1] if number else None
        if number or continuing:
            self.assert_unapplied(state, prompt)
        self.assertEqual(answer == "missing", "unchangedCandidate" in prompt)
        if answer == "missing":
            self.assertIn("previousReview", prompt["unchangedCandidate"])
        # The engine must continue after an accept of a partial candidate and a reject of an unchanged one.
        disposition = {None: "revise", "short": "revise", "partial": "accept", "missing": "reject", "final": "accept"}[answer]
        if continuing and self.checked_candidates:
            disposition = "accept"     # Only the failed check withholds the approval of a completely applied candidate.
        # Longer than the former undisclosed limit of 512 characters, and on several lines, as real reviewers write.
        self.assertIn("at most 1000 characters", prompt["responseContract"])
        self.assertEqual(continuing and self.warnings_only, "Never lower a severity" in prompt["responseContract"])
        if continuing and self.warnings_only:
            self.assertEqual(self.open_severity == "error", "accepted even with an error" in prompt["responseContract"])
            return "revise", [dict(severity=self.open_severity, path=local.SOURCE_PATH, finding=self.OPEN_FINDING, requestedChange="Look again.")]
        if continuing and answer != "final" and disposition == "accept":
            return disposition, [dict(severity="warning", path=local.SOURCE_PATH, finding="Kept for the next round.", requestedChange="Look again.")]
        return disposition, [] if disposition == "accept" else [dict(severity="error", path=local.SOURCE_PATH,
            finding="Upper endpoint included.\n" + "The interval must exclude it. " * 30,
            requestedChange="Exclude the upper endpoint.\n" + "Keep the lower endpoint. " * 30)]

    def assert_unapplied(self, state, prompt):
        expected = state.get("unapplied") or []
        listed = prompt.get("unappliedEdits")
        self.assertEqual(bool(expected), listed is not None)
        if listed:
            self.assertEqual((len(expected), expected), (listed["total"], listed["edits"]))

    def finish_exhausted_revisions(self, run, state, run_id):
        """Every review asks for a revision: the run uses each sealed round once, then ends rejected without verification."""
        identity = uuid.UUID(run_id)
        self.assertEqual("Durable checkpoint Revising/AuthorRevision (None)", run("resume", 75))
        for _ in range(1, self.revision_rounds):
            self.assertEqual("Durable checkpoint Reviewing/ReviewRevision (None)", run("resume", 75))
            self.assertEqual("Durable checkpoint Revising/AuthorRevision (None)", run("resume", 75))
        self.assertEqual("Durable checkpoint Reviewing/ReviewRevision (None)", run("resume", 75))
        final = self.runtime.command("dotnet", str(self.runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"),
                                     "resume", str(self.runtime.port), self.runtime.workspace, self.runtime.owner,
                                     self.runtime.admin, data=self.runtime.password + "\n", env=self.driver_env, expected=None)
        self.assertNotEqual(0, final.returncode)
        calls = state["calls"]
        self.assertEqual(2 + 2 * self.revision_rounds, len(calls), "The last review never starts another round")
        # A failed run is not blocked; its run job records the terminal reason, ReviewRejected.
        self.assertEqual([["12", "", str(self.revision_rounds), "17"]], self.query(
            "SELECT run.state, coalesce(run.blocked_reason::text,''), run.stage_ordinal, job.reason_code "
            "FROM orchestration.engineering_runs run JOIN orchestration.scheduled_jobs job ON job.job_id=run.run_id "
            f"WHERE run.run_id='{identity}'"), self.stages(final.stdout))
        self.assertEqual([[str(self.revision_rounds + 1)]], self.query(
            "SELECT count(DISTINCT candidate_digest) FROM observability.review_observations "
            f"WHERE run_id='{identity}' AND disposition='revise'"), "Each round reviewed a different candidate")
        self.assertEqual([["0"]], self.query("SELECT count(*) FROM accounting.resource_reservations r "
                                             "JOIN orchestration.scheduled_jobs j USING (job_id) WHERE r.held_amount > 0 AND "
                                             f"(j.job_id='{identity}' OR j.work_reference LIKE 'v02-stage:{identity.hex}:%')"))
        print("Every sealed revision round was used once; the last revision request rejected the run.", flush=True)
        trace = dict(scenario="typed-native-exhausted-revisions", expect=EXPECT, exit=0, revision=self.revision(),
                     calls=calls, jobs=self.jobs(run_id, 0), events=self.events(run_id, 0))
        self.record(trace)
        return trace

    def finish_unsent_author(self, result, run, state, run_id, t0):
        """The database refused the only author send. While an approved successor could still start, the run
        waits in Authoring. Once none can, the next continuation blocks it with ExecutionDeadlineExceeded,
        without a new attempt, send or reservation, and the unsent attempt keeps its zero settlement."""
        call, = state["calls"]
        identity, dispatch = uuid.UUID(run_id), uuid.UUID(call["dispatch"])
        self.assertNotEqual(0, call["senderStatus"], "The database refused the send")
        author = self.stage({"jobs": self.jobs(run_id, t0)}, call["dispatch"])
        if author["state"] == "ReconciliationRequired":
            # As on the pilot: the next continuation reconciles through the sender's authenticated journal.
            self.assertFalse(any(row["terminal"] for row in author["settlements"]))
            checkpoint = run("resume", 75)
            self.assertIn((call["dispatch"], True), state["outcome_results"])
            author = self.stage({"jobs": self.jobs(run_id, t0)}, call["dispatch"])
        else:
            checkpoint = None
        self.assertEqual("Completed", author["state"], result.stdout[-2000:])
        self.assertEqual([f"build-not-sent:{dispatch.hex}"],
                         [row["reference"] for row in author["settlements"] if row["terminal"]])
        exposure = ("SELECT coalesce(sum(r.held_amount),0)::text, coalesce(sum(coalesce(r.actual_amount,0)),0)::text "
                    "FROM accounting.resource_reservations r JOIN orchestration.scheduled_jobs j USING(job_id) "
                    f"WHERE j.dispatch_id='{dispatch}'")
        self.assertEqual([["0", "0"]], self.query(exposure), "The attested non-send holds and uses nothing")

        def position():
            return self.query("SELECT state::text, coalesce(blocked_reason::text,''), coalesce(resume_to::text,''), "
                              f"stage::text FROM orchestration.engineering_runs WHERE run_id='{identity}'")

        def stage_jobs():
            return self.query("SELECT count(*)::text FROM orchestration.scheduled_jobs "
                              f"WHERE work_reference LIKE 'v02-stage:{identity.hex}:%'")
        jobs_before = stage_jobs()
        if checkpoint is not None:
            self.assertEqual("Durable checkpoint Authoring/Author (PolicyDeferred)", checkpoint)
        self.assertEqual("Durable checkpoint Authoring/Author (PolicyDeferred)", run("resume", 75))
        self.assertEqual([["3", "", "", "2"]], position(), "A recovery may still start: the run waits for the operator")
        # No successor fits once start + StartToClose passes StageAvailableAt + ScheduleToClose (300 s / 480 s).
        (available,), = self.query(f"SELECT extract(epoch FROM updated_at)::text FROM orchestration.engineering_runs "
                                   f"WHERE run_id='{identity}'")
        remaining = float(available) + 480 - 300 + 2 - time.time()
        self.assertGreater(remaining, 0)
        time.sleep(remaining)
        self.assertEqual("Durable checkpoint Blocked/Author (PolicyDeferred)", run("resume", 75))
        self.assertEqual([["11", "12", "3", "2"]], position(), "ExecutionDeadlineExceeded, resumable to Authoring")
        self.assertEqual("Durable checkpoint Blocked/Author (PolicyDeferred)", run("resume", 75), "Idempotent")
        self.assertEqual(jobs_before, stage_jobs(), "No new author attempt")
        self.assertEqual(1, len(state["calls"]), "No further send")
        self.assertEqual([["0", "0"]], self.query(exposure))
        blocked = [row for row in self.events(run_id, t0) if row["rule"] == CONTINUATION and row["outcome"] == DENIED
                   and row["after"] == 12]
        self.assertEqual(1, len(blocked), "One governance record names the deadline block")
        self.record(dict(scenario="typed-native-unsent-author-blocks", expect=EXPECT, exit=result.returncode,
                         revision=self.revision(), calls=state["calls"], jobs=self.jobs(run_id, t0),
                         events=self.events(run_id, t0), position=position()))
        return {"calls": state["calls"]}

    def native_fixture_authority(self, deployment, qualification):
        runtime = self.runtime
        cert, key = self.docker_root / "native-build-postgres.pem", self.docker_root / "native-build-postgres.key"
        runtime.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=127.0.0.1",
                        "-addext", "subjectAltName=IP:127.0.0.1", "-keyout", str(key), "-out", str(cert))
        for filename in (cert, key):
            self.docker("cp", str(filename), f"{runtime.container}:/tmp/{filename.name}")
            self.docker("exec", runtime.container, "chown", "postgres:postgres", f"/tmp/{filename.name}")
        self.docker("exec", runtime.container, "chmod", "600", f"/tmp/{key.name}")
        for variable, value in (("ssl_cert_file", f"/tmp/{cert.name}"), ("ssl_key_file", f"/tmp/{key.name}"), ("ssl", "on")):
            runtime.sql("orchestrix_test", f"ALTER SYSTEM SET {variable}='{value}'")
        runtime.sql("orchestrix_test", "SELECT pg_reload_conf()")
        runtime.sql("orchestrix_test", "CREATE ROLE typed_build_fixture_sender LOGIN NOINHERIT NOSUPERUSER NOCREATEDB "
                    f"NOCREATEROLE NOREPLICATION NOBYPASSRLS CONNECTION LIMIT 2 PASSWORD '{runtime.password}'")
        epoch = str(uuid.uuid4())
        runtime.sql("orchestrix_test", f"""
            SET ROLE orchestrix_test_owner;
            GRANT CONNECT ON DATABASE orchestrix_test TO typed_build_fixture_sender;
            GRANT USAGE ON SCHEMA orchestration TO typed_build_fixture_sender;
            GRANT EXECUTE ON FUNCTION orchestration.read_subscription_sender_dispatch(
                uuid,uuid,text,text,uuid,uuid,bigint,uuid,uuid,text,text,text,text,timestamptz)
                TO typed_build_fixture_sender;
            INSERT INTO orchestration.subscription_sender_authority
                (login_role,deployment_id,workspace_id,provider_ref,qualification_sha256,authority_epoch,enabled)
            VALUES ('typed_build_fixture_sender','{deployment}','{runtime.workspace}','{PROVIDER}','{qualification}','{epoch}',true);
        """)
        return dict(FIXTURE_PG_CA=str(cert), FIXTURE_AUTHORITY_EPOCH=epoch)

    def configure_composite(self, state, env, invoke, connection):
        def native(permit, response, delay):
            body, status, diagnostics = self.send_native(invoke, env, permit, response, delay)
            job = uuid.UUID(json.loads(permit)["scope"]["workId"])
            claim = Path(state["receiver"]).parents[3] / "l" / f"{job.hex}.inference-permit"
            self.assertTrue((claim / "request.sha256").is_file(), "The restricted sender consumed the exact permit")
            if status == 0:
                self.assertTrue((claim / "subscription-outcome.json").is_file(), "The sender journal predates Worker settlement")
            return body, status, diagnostics

        def lookup(raw):
            binding_path = self.local / f"{uuid.uuid4().hex}.fixture-outcome-query"
            self.publish(binding_path, raw)
            probe = invoke("query-fixture-outcome", {**env, "FIXTURE_OUTCOME_BINDING": str(binding_path)})
            self.assertIn(probe.returncode, (0, 74), self.stages(probe.stdout))
            return next((line.encode() for line in probe.stdout.splitlines() if line.startswith("{")), None)

        def expire_author():
            self.query("UPDATE orchestration.work_sources SET payload=jsonb_set(payload,'{Checkpoint,FreshUntil}',"
                       f"to_jsonb(clock_timestamp()-interval '1 second')) WHERE connection_id='{uuid.UUID(connection)}'")
            catalogue = Path(state["receiver"]) / "personal-subscription-qualification.json"
            receipt = json.loads(catalogue.read_bytes())
            receipt["expiresUtc"] = (funded.datetime.now(funded.timezone.utc) - funded.timedelta(milliseconds=100)).isoformat()
            replacement = catalogue.with_name("fixture-expired-catalogue.json")
            self.publish(replacement, json.dumps(receipt).encode())
            replacement.replace(catalogue)
            state["author_expired"] = time.time()

        state.update(signed_sender=native, lookup_outcome=lookup, expire_author=expire_author, outcome_results=[],
                     author_sender_done=threading.Event(), native_start=self.local / "original-author-started")
        env["FIXTURE_NATIVE_START"] = str(state["native_start"])
        env["FIXTURE_PRE_SETTLEMENT"] = str(self.local / "review-before-settlement")

    def finish_composite_author(self, result, state, env, run, original_epoch):
        self.assertIn(result.returncode, (73, 75), self.stages(result.stdout))
        self.assertTrue(state["author_sender_done"].wait(12))
        self.assertIn("author_expired", state)
        run("refresh-fixture-source", 0)
        self.assertEqual("Durable checkpoint Reviewing/Review (None)", run("resume", 75))
        rotated = json.loads(run("rotate-fixture", 0))["EpochSha256"]
        self.assertNotEqual(original_epoch, rotated)
        self.assertRegex(rotated, r"^[A-F0-9]{64}$")
        epoch = uuid.UUID(env["FIXTURE_AUTHORITY_EPOCH"])
        self.query(f"UPDATE orchestration.subscription_sender_authority SET enabled=false WHERE authority_epoch='{epoch}'")
        self.query(f"UPDATE orchestration.subscription_sender_authority SET qualification_sha256='{rotated}' "
                   f"WHERE authority_epoch='{epoch}' AND NOT enabled")
        self.query(f"UPDATE orchestration.subscription_sender_authority SET enabled=true WHERE authority_epoch='{epoch}'")
        env["FIXTURE_ROTATED"] = "1"

    def send_native(self, invoke, env, permit, response, delay):
        binding = json.loads(permit)["scope"]["dispatch"]
        suffix = uuid.UUID(binding).hex
        frame = self.local / f"{suffix}.fixture-permit"
        sse = self.local / f"{suffix}.fixture-sse"
        self.publish(frame, permit)
        self.publish(sse, response)
        result = invoke("signed-fixture", {**env, "FIXTURE_PERMIT": str(frame), "FIXTURE_SSE": str(sse),
                                           "FIXTURE_DELAY_MS": str(delay)})
        self.assertEqual(0, result.returncode, self.stages(result.stdout))
        encoded = next(line.encode() for line in result.stdout.splitlines() if line.startswith("{"))
        receipt = json.loads(encoded)
        diagnostics = [line.rsplit(" ", 1)[-1] for line in result.stdout.splitlines()
                       if line.startswith("Subscription response rejected:")]
        return encoded, receipt["status"], diagnostics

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
        if self.composite:
            run("recover-stage", 77)
            self.assertEqual(2, len(state["calls"]))
            self.crash_and_resume_review(driver, env, run, state)
        run("drained-maintenance", 0)
        self.assertEqual(interrupted, original())
        self.assertEqual(reservations, ledger())
        counts = "SELECT (SELECT count(*) FROM orchestration.scheduled_jobs), " \
                 "(SELECT count(*) FROM accounting.resource_reservations)"
        before_duplicate = self.query(counts)
        run("duplicate-submissions", 0)
        self.assertEqual(before_duplicate, self.query(counts))
        self.assertEqual(3 if self.composite else 2, len(state["calls"]))
        print("Maintenance preserved the uncertain review ledger and concurrent duplicates had no effect.", flush=True)
        if not self.composite:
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
        if self.composite:
            self.assertIn((uncertain, False), state["outcome_results"])
            self.assertIn((successor, True), state["outcome_results"])
            identity = uuid.UUID(run_id)
            accepted = self.query("SELECT stage,count(*) FROM orchestration.engineering_stage_outputs "
                                  f"WHERE run_id='{identity}' GROUP BY stage ORDER BY stage")
            self.assertEqual([["2", "1"], ["3", "1"]], [row for row in accepted if row[0] in ("2", "3")])
            leaked = self.query("SELECT count(*) FROM accounting.resource_reservations r "
                                "JOIN orchestration.scheduled_jobs j USING(job_id) "
                                "WHERE r.reservation_class=1 AND r.held_amount>0 AND "
                                f"(j.job_id='{identity}' OR j.work_reference LIKE 'v02-stage:{identity.hex}:%')")
            self.assertEqual([["0"]], leaked, "The published workflow leaves no held occupancy")
        else:
            self.assertEqual({uncertain}, set(state["lookups"]))
        print("One candidate commit and one reconciled draft remained visible with the original interrupted review.", flush=True)

    def crash_and_resume_review(self, driver, env, run, state):
        runtime = self.runtime
        invocation = [runtime.tools["dotnet"], str(driver), "crash-review", str(runtime.port), runtime.workspace,
                      runtime.owner, runtime.admin]
        ready = Path(env["FIXTURE_PRE_SETTLEMENT"])
        with subprocess.Popen(invocation, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL,
                              stderr=subprocess.DEVNULL, text=True, env=env, start_new_session=True) as worker:
            try:
                worker.stdin.write(runtime.password + "\n")
                worker.stdin.close()
                until = time.monotonic() + 30
                while not ready.is_file() and worker.poll() is None and time.monotonic() < until:
                    time.sleep(0.05)
                self.assertTrue(ready.is_file(), "The reply must reach the Worker before settlement")
                self.assertIsNone(worker.poll())
            finally:
                if worker.poll() is None:
                    os.killpg(worker.pid, signal.SIGKILL)
                worker.wait(timeout=10)
        self.assertEqual(-signal.SIGKILL, worker.returncode)
        successor = uuid.UUID(state["calls"][-1]["dispatch"])
        (pending,), = self.query("SELECT extract(epoch FROM lease_expires_at) FROM orchestration.scheduled_jobs "
                                 f"WHERE dispatch_id='{successor}' AND state=3 AND NOT terminal_confirmed")
        self.assertEqual(3, len(state["calls"]))
        run("resume", 75)
        self.assertEqual(3, len(state["calls"]), "Restart before lease expiry cannot duplicate the dispatch")
        time.sleep(max(0, float(pending) - time.time() + 0.1))
        self.assertEqual("Durable checkpoint Verifying/Verify (None)", run("resume", 75))
        self.assertEqual(3, len(state["calls"]), "The sender journal supplies the completed review without another send")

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
                    if ((case.recover_and_publish or case.refused_call is not None or case.uncertain_revision) and
                            self.headers.get_content_type() ==
                            "application/vnd.confluxor.subscription-outcome+json"):
                        binding = json.loads(raw)
                        dispatch = binding["dispatch"]
                        case.assertTrue(state["bindings"].get(dispatch) == binding)
                        state["lookups"].append(dispatch)
                        if case.composite or case.refused_call is not None:
                            outcome = state["lookup_outcome"](raw)
                            state["outcome_results"].append((dispatch, outcome is not None))
                            if outcome is not None:
                                self.reply(None, t0, outcome)
                                return
                        self.send_response(404)
                        self.send_header("Content-Length", "0")
                        self.end_headers()
                        return
                    permit = json.loads(raw)
                    dispatch = permit["scope"]["dispatch"]
                    if case.recover_and_publish or case.refused_call is not None or case.uncertain_revision:
                        state["bindings"][dispatch] = permit["dispatchBinding"]
                    prompt = read_stage_request(permit["prompt"])
                    ordinal = len(state["calls"])
                    # The dropped revision is retried once; the stages after it shift by one request.
                    dropped = 2 * case.uncertain_round
                    position = ordinal - 1 if case.uncertain_revision and ordinal > dropped else ordinal
                    # So is the round whose first answer was larger than its limit.
                    position = ordinal - 1 if case.output_limited and ordinal > 4 else position
                    # And the review that was refused before it was sent.
                    position = ordinal - 1 if case.unsent_review and ordinal > case.refused_call else position
                    position -= state.get("replaced", 0)
                    if case.large_native:
                        case.assertLess(position, 2 + 2 * case.revision_rounds)
                        expected_stage = ("author-v3", "review-v3")[position % 2]
                        case.assertEqual(45056, permit["outputTokens"])
                    else:
                        expected_stage = "review-v3" if case.typed and ordinal else "author-v3"
                    case.assertEqual(expected_stage, prompt["stage"])
                    if expected_stage == "author-v3" and case.f_author:
                        # Replacement F's sealed policy grants its four writable paths, and only those.
                        case.assertEqual(sorted(F_WRITABLE), sorted(grant["path"] for grant in prompt["writable"]))
                    elif expected_stage == "author-v3":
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
                if case.oversized:
                    upstream = dict(type="response.completed", response=dict(id="offline-output-limit", object="response",
                        model=MODEL, status="completed", usage=dict(input_tokens=500, output_tokens=160,
                            input_tokens_details=dict(cached_tokens=0), total_tokens=660),
                        output=[dict(type="message", role="assistant", status="completed",
                            content=[dict(type="output_text", text="x" * 9000)])]))
                    try:
                        body, _, diagnostics = state["signed_sender"](raw, ("data: " + json.dumps(upstream) + "\n\n").encode(), 0)
                        receipt = json.loads(body)
                        case.assertIsNone(receipt["text"])
                        call["outputLimitExceeded"] = receipt.get("outputLimitExceeded", False)
                        self.reply(call, t0, body)
                    except (AssertionError, KeyError, ValueError, OSError, subprocess.TimeoutExpired) as failure:
                        state["failures"].append(f"{type(failure).__name__}: oversized native fixture: {failure}")
                        self.send_error(503)
                    return
                if case.uncertain_revision and ordinal == dropped:
                    # Received, never answered: the Worker cannot learn whether the revision ran.
                    call.update(ordinal=ordinal, dropped=True, promptBytes=len(permit["prompt"].encode()))
                    self.close_connection = True
                    return
                if case.large_native:
                    try:
                        body, status, sender_diagnostics = case.large_native_receipt(state, call, raw, permit, prompt,
                                                                                     position)
                        call["senderStatus"] = status
                        if status != 0 and ordinal != case.refused_call:
                            state["failures"].append(f"Native sender status {status}, diagnostics {sender_diagnostics}")
                        self.reply(call, t0, body)
                    except (AssertionError, KeyError, ValueError, OSError, subprocess.TimeoutExpired) as failure:
                        state["failures"].append(f"{type(failure).__name__}: signed native fixture: {failure}")
                        self.send_error(503)
                    return
                if case.composite:
                    try:
                        body = case.composite_receipt(state, call, raw, prompt, ordinal, t0)
                        self.reply(call, t0, body)
                    except (AssertionError, KeyError, ValueError, OSError, subprocess.TimeoutExpired) as failure:
                        state["failures"].append(f"{type(failure).__name__}: composite fixture: {failure}")
                        self.send_error(503)
                    return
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
                self.reply(call, t0, body)

            def reply(self, call, t0, body):
                try:
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(body)))
                    if case.composite:
                        self.close_connection = True
                        self.send_header("Connection", "close")
                    self.end_headers()
                    self.wfile.write(body)
                    self.wfile.flush()
                    if call is not None:
                        call["replied"] = round(time.time() - t0, 3)
                except OSError:
                    if call is not None:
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

    def composite_receipt(self, state, call, raw, prompt, ordinal, t0):
        if ordinal == 1:
            truncated = b'data: {"type":"response.output_text.delta","delta":"fixture incomplete"}\n\n'
            reply, _, _ = state["signed_sender"](raw, truncated, 0)
            self.assertIsNone(json.loads(reply)["usage"])
            return reply
        if ordinal == 0:
            state["bump_projection"]()
            call["projectionBumped"] = round(time.time() - t0, 3)
            grant, = prompt["writable"]
            result = dict(version=3, policy=prompt["policy"], baseRevision=prompt["baseRevision"],
                          edits=[dict(path=local.SOURCE_PATH, beforeSha256=grant["beforeSha256"],
                                      utf8=local.document(local.BEFORE.replace("lower <", "lower <=")))])
        else:
            result = dict(version=3, policy=prompt["policy"], diff=prompt["diff"], disposition="accept", findings=[])
        upstream = dict(type="response.completed", response=dict(id="offline-composite", object="response", model=MODEL,
            status="completed", usage=dict(input_tokens=500, output_tokens=160,
                input_tokens_details=dict(cached_tokens=0), total_tokens=660),
            output=[dict(type="message", role="assistant", status="completed",
                         content=[dict(type="output_text", text=json.dumps(result))])]))
        event = ("data: " + json.dumps(upstream) + "\n\n").encode()
        def exact(delay):
            reply, status, diagnostics = state["signed_sender"](raw, event, delay)
            if status != 0:
                state["failures"].append(f"Native sender status {status}, diagnostics {diagnostics}")
            return reply

        if ordinal != 0:
            return exact(0)

        def expire_after_send():
            try:
                until = time.monotonic() + 5
                while not state["native_start"].is_file() and time.monotonic() < until:
                    time.sleep(0.03)
                self.assertTrue(state["native_start"].is_file(), "The sender must claim before authority expires")
                state["expire_author"]()
            except (AssertionError, OSError, ValueError) as failure:
                state["failures"].append(str(failure))

        with_expiry = threading.Thread(target=expire_after_send, daemon=True)
        with_expiry.start()
        try:
            return exact(6500)
        finally:
            with_expiry.join(timeout=6)
            state["author_sender_done"].set()

    SENDER_FUNCTION = "orchestration.read_subscription_sender_dispatch"

    def sender_binding(self, permit):
        """Read the committed dispatch binding as the fixture administrator (the sender role cannot read tables)."""
        job = uuid.UUID(permit["scope"]["workId"])
        row, = self.query(
            "SELECT b->>'Workspace',b->>'Provider',b->>'Qualification',b->>'Job',b->>'LeaseEpoch',b->>'Dispatch',"
            "b->>'Principal',b->>'Model',t.task_id::text,b->>'WorkRevision',b->>'ReservationDigest',j.state::text,"
            "extract(epoch FROM j.lease_expires_at)::text,"
            "e.payload #>> '{Inputs,ContextReceipt,SubscriptionBudget,ExecutionSeconds}' "
            "FROM (SELECT job_id,payload,payload->'ProviderDispatch' b FROM orchestration.clarification_events "
            f"WHERE job_id='{job}' ORDER BY job_version DESC LIMIT 1) e "
            "JOIN orchestration.scheduled_jobs j USING(job_id) JOIN orchestration.tasks t USING(task_key)")
        names = ("workspace", "provider", "qualification", "job", "leaseEpoch", "dispatch", "principal", "model",
                 "task", "workRevision", "reservationDigest", "state", "leaseExpires", "executionSeconds")
        return dict(zip(names, row))

    def sender_probe(self, permit, state, deadline=None, deadline_seconds=None, role="typed_build_fixture_sender",
                     epoch=None, dispatch=None):
        """Call the restricted sender authorization function exactly as the native sender does, over verified TLS."""
        binding, sender = self.sender_binding(permit), state["sender"]
        if deadline_seconds is not None:
            deadline_sql = f"clock_timestamp() + make_interval(secs => {deadline_seconds})"
        else:
            deadline_sql = "'" + deadline + "'::timestamptz"
        def literal(value):
            if not re.fullmatch(r"[A-Za-z0-9:._+-]{1,128}", value):
                raise AssertionError("Unexpected binding literal")
            return "'" + value + "'"
        arguments = [literal(sender["deployment"]) + "::uuid", literal(binding["workspace"]) + "::uuid",
                     literal(binding["provider"]), literal(binding["qualification"]),
                     literal(epoch or sender["epoch"]) + "::uuid", literal(binding["job"]) + "::uuid",
                     literal(binding["leaseEpoch"]) + "::bigint", literal(dispatch or binding["dispatch"]) + "::uuid",
                     literal(binding["principal"]) + "::uuid", literal(binding["model"]), literal(binding["task"]),
                     literal(binding["workRevision"]), literal(binding["reservationDigest"]), deadline_sql]
        statement = ("SET client_min_messages = log; SELECT count(*) FROM " + self.SENDER_FUNCTION +
                     "(" + ",".join(arguments) + ");")
        runtime = self.runtime
        connection = (f"host=127.0.0.1 port={runtime.port} dbname=orchestrix_test user={role} "
                      f"sslmode=verify-full sslrootcert={sender['ca']} connect_timeout=5")
        result = subprocess.run([runtime.tools["psql"], "-XqAt", "-v", "ON_ERROR_STOP=1", connection, "-c", statement],
                                env={"PATH": runtime.env["PATH"], "PGPASSWORD": runtime.password},
                                capture_output=True, text=True, timeout=30, check=False)
        reasons = re.findall(r"subscription_sender_authority (granted|refused)[^\n]*?(?:reason=([a-z0-9-]+))?$",
                             result.stderr, re.MULTILINE)
        rows = result.stdout.strip().splitlines()
        return dict(exit=result.returncode, rows=int(rows[-1]) if result.returncode == 0 and rows else None,
                    decision=reasons[-1][0] if reasons else None, reason=(reasons[-1][1] or None) if reasons else None,
                    denied="permission denied" in result.stderr, jobState=binding["state"],
                    executionSeconds=binding["executionSeconds"])

    def sender_probes(self, permit, state):
        """While the author dispatch is live: the exact request is authorized; expired, excessive and
        unauthorized variants are refused by the database before any provider effect."""
        probes = dict(exact=self.sender_probe(permit, state, deadline=permit["deadline"]),
                      expired=self.sender_probe(permit, state, deadline_seconds=-1),
                      beyondWindow=self.sender_probe(permit, state, deadline_seconds=901),
                      wrongEpoch=self.sender_probe(permit, state, deadline=permit["deadline"], epoch=str(uuid.uuid4())),
                      wrongDispatch=self.sender_probe(permit, state, deadline=permit["deadline"], dispatch=str(uuid.uuid4())),
                      runtimeRole=self.sender_probe(permit, state, deadline=permit["deadline"], role="orchestrix_test"))
        binding = self.sender_binding(permit)
        probes["leaseSeconds"] = round(float(binding["leaseExpires"]) - time.time(), 1)
        if float(binding["leaseExpires"]) - time.time() > 905:
            probes["withinLeaseBeyondWindow"] = self.sender_probe(permit, state, deadline_seconds=903)
        return probes

    def large_native_receipt(self, state, call, raw, permit, prompt, ordinal):
        authored = ordinal % 2 == 0
        if self.f_author:
            result = self.f_stage_result(prompt, ordinal)
        elif self.compact is not None and authored:
            result = dict(version=3, policy=prompt["policy"], baseRevision=prompt["baseRevision"],
                          edits=self.compact_author(state, prompt, ordinal))
        elif self.compact is not None:
            disposition, findings = self.compact_review(state, prompt, ordinal)
            result = dict(version=3, policy=prompt["policy"], diff=prompt["diff"], disposition=disposition, findings=findings)
        elif authored:
            grant, = prompt["writable"]
            code = local.BEFORE.replace("lower <", "lower <=")
            if self.accepted_round is None or ordinal < 2 * self.accepted_round:
                code = code.replace("value < upper", "value <= upper")
            if ordinal > 0 and (self.revision_rounds > 1 or self.accepted_round is None):
                # Every round changes the candidate: an unchanged one is refused before its review.
                code += f"\n# revision round {ordinal // 2}\n"
            # Quotation marks cost four bytes in the compact JSON form of a request and two in its sectioned form.
            filler = '"' * 40000 if self.sectioned else "fixture " * 9600
            text = "# " + filler + "\n" + local.document(code)
            replaced = self.output_limited and len(state["calls"]) > 5
            self.assertEqual(replaced, "revisionAnswer" in prompt, "Only the retired round and later revisions accept replacements")
            result = dict(version=3, policy=prompt["policy"], baseRevision=prompt["baseRevision"],
                          edits=[dict(path=local.SOURCE_PATH, beforeSha256=grant["beforeSha256"], utf8=text)])
            if replaced:
                # The compact answer: only what differs from the text in previousEdits.
                old = f"# revision round {ordinal // 2 - 1}"
                swaps = [(old, f"# revision round {ordinal // 2}")]
                if ordinal == 2 * self.accepted_round:
                    swaps.append(("value <= upper", "value < upper"))
                expected = state["authored"]
                for find, replace in swaps:
                    self.assertEqual(1, expected.count(find))
                    expected = expected.replace(find, replace)
                self.assertEqual(text, expected)
                result["edits"] = [dict(path=local.SOURCE_PATH, beforeSha256=grant["beforeSha256"],
                                        replacements=[dict(find=find, replace=replace) for find, replace in swaps])]
        else:
            revise = not self.failed_checks and (self.accepted_round is None or ordinal < 2 * self.accepted_round + 1)
            findings = [dict(severity="error", path=local.SOURCE_PATH, finding="Upper endpoint included.",
                             requestedChange="Exclude the upper endpoint.")] if revise else []
            result = dict(version=3, policy=prompt["policy"], diff=prompt["diff"],
                          disposition="revise" if revise else "accept", findings=findings)
        output = json.dumps(result)
        over_limit = self.output_limited and len(state["calls"]) == 5
        if over_limit:
            output += " " * 131072
        states_limit = self.compact is not None and (ordinal >= 2 or authored and "replaced" in state) or self.output_limited and len(state["calls"]) > 5
        self.assertEqual(states_limit, "responseLimit" in prompt)
        if "responseLimit" in prompt:
            self.assertEqual(131072 if self.compact is None else 262144, prompt["responseLimit"]["maximumUtf8Bytes"])
        if self.f_author:
            # Every request the provider receives fits the route's enforced input limit.
            self.assertLessEqual(len(permit["prompt"].encode()), 262144, (ordinal, prompt["stage"]))
        if self.sectioned:
            edits = prompt.get("edits") or prompt.get("previousEdits")
            self.assertEqual(ordinal > 0, "textSections" in prompt, "Only a request over the limit uses the sectioned form")
            if ordinal > 0:
                self.assertEqual(state["authored"], edits[0]["utf8"], "The sectioned request carries the complete edit")
            room = prompt.get("editRoom")
            self.assertEqual(authored and ordinal > 0, room is not None)
            if room:
                self.assertEqual(len(state["authored"].encode()), room["previousEditsUtf8Bytes"])
                self.assertGreater(room["maximumUtf8Bytes"], room["previousEditsUtf8Bytes"])
                self.assertEqual((prompt.get("responseLimit") or {}).get("maximumUtf8Bytes"), room.get("maximumResponseUtf8Bytes"))
            if authored and not over_limit:
                state["authored"] = text
        call.update(ordinal=len(state["calls"]) - 1, position=ordinal, permitBytes=len(raw),
                    promptBytes=len(permit["prompt"].encode()),
                    outputBytes=len(output.encode()), diff=prompt.get("diff"), outputTokens=32000 if authored else 160,
                    evidence=(prompt.get("operatorEvidence") or {}).get("sha256"),
                    failedChecks=(prompt.get("failedChecks") or {}).get("reportSha256"),
                    failedReport=(prompt.get("failedChecks") or {}).get("report"),
                    rawMarkup="<" in permit["prompt"], escapedMarkup="\\u003c" in permit["prompt"].lower())
        upstream = dict(type="response.completed", response=dict(id="offline-s7", object="response", model=MODEL,
            status="completed", usage=dict(input_tokens=14200, output_tokens=call["outputTokens"],
                                               input_tokens_details=dict(cached_tokens=0), total_tokens=14200 + call["outputTokens"]),
            output=[dict(type="message", role="assistant", status="completed",
                         content=[dict(type="output_text", text=output)])]))
        event = ("data: " + json.dumps(upstream) + "\n\n").encode()
        delay = 122000 if authored and not self.carry_author else 0
        if len(state["calls"]) - 1 == self.refused_call:
            epoch = uuid.UUID(state["sender"]["epoch"])
            self.query("UPDATE orchestration.subscription_sender_authority SET enabled=false "
                       f"WHERE authority_epoch='{epoch}' RETURNING enabled")
            delay = 0
        if self.long_author and ordinal == 0:
            state["probes"] = self.sender_probes(permit, state)
            self.long_probe = (permit, state)
            delay = self.long_author * 1000
        return state["signed_sender"](raw, event, delay)

    def prepare_f_source(self):
        """Replacement F's sealed source: the eight captured files at 0450674b, CommandHelp.cs and the CLI help test
        absent, and Issue #50's F text."""
        peer, git = self.peer, self.runtime.git
        checkout = Path(peer["bareRepository"]).parents[2] / "checkout"
        for path in F_FILES:
            target = checkout / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(subprocess.run(["git", "-C", str(installed.ROOT), "show", f"{F_SEALED_BASE}:{path}"],
                                              capture_output=True, check=True).stdout)
            git("-C", str(checkout), "add", path)
        git("-C", str(checkout), "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "commit", "-qm", "Add replacement F's sealed source")
        git("--git-dir", peer["bareRepository"], "fetch", "--quiet", str(checkout), "main:main")
        peer["commit"] = git("-C", str(checkout), "rev-parse", "HEAD")
        peer["tree"] = git("-C", str(checkout), "rev-parse", "HEAD^{tree}")
        self.state(sha=peer["commit"], issueTitle=F_ISSUE_TITLE, issueBody=self.f_inputs()[1])
        source = dict(version=1, repository=self.repo, repositoryId=peer["repositoryId"],
                      repositoryName=peer["repository"], principal=self.runtime.owner, scmActorId=42, branch="main",
                      commit=peer["commit"], files=list(F_FILES), absentPaths=list(F_ABSENT),
                      gitExecutable=str(Path(self.runtime.tools["git"]).resolve()),
                      apiCredential=peer["apiCredential"], gitCredential=peer["gitCredential"],
                      credentialExpiresAt=(funded.datetime.now(funded.timezone.utc) + funded.timedelta(minutes=120)).isoformat(),
                      gitPublicKeyPin=peer["gitPublicKeyPin"], fixtureApiOrigin=peer["uri"], fixtureGitOrigin=peer["uri"],
                      fixtureCa=peer["cert"], fixtureCaSha256=peer["pin"])
        changed = self.local / "policies" / "qualified-source.json"
        digest = journey._local_policy(changed, source)
        changed.rename(changed.with_name(digest + ".json"))
        self.source_policy = digest

    def extend_source_credential(self):
        """As on the pilot, whose source credential is valid for months, the source authority outlives the run: a
        renewal re-checks the remote repository and is refused once the source credential has expired."""
        policies = self.local / "policies"
        source = json.loads((policies / f"{self.source_policy}.json").read_bytes())
        source["credentialExpiresAt"] = (funded.datetime.now(funded.timezone.utc) + funded.timedelta(minutes=120)).isoformat()
        changed = policies / "qualified-source-carried.json"
        digest = journey._local_policy(changed, source)
        changed.rename(changed.with_name(digest + ".json"))
        self.source_policy = digest

    @staticmethod
    def f_inputs():
        """Replacement F's stored author response (dispatch afd70ab9) and Issue #50 text, at their pinned digests."""
        author, issue = (Path(os.environ.get(name, "")) for name in ("INFLIGHT_F_AUTHOR", "INFLIGHT_F_ISSUE"))
        if not author.is_file() or not issue.is_file():
            raise unittest.SkipTest("INFLIGHT_F_AUTHOR and INFLIGHT_F_ISSUE name replacement F's stored evidence")
        if (hashlib.sha256(author.read_bytes()).hexdigest(), hashlib.sha256(issue.read_bytes()).hexdigest()) != \
                (F_AUTHOR_SHA256, F_ISSUE_SHA256):
            raise AssertionError("replacement F's stored author response or issue text differs from its pinned digest")
        return json.loads(author.read_bytes()), issue.read_text(encoding="utf-8")

    @staticmethod
    def f_evidence():
        """Optional: the recovery's reviewer evidence (INFLIGHT_F_EVIDENCE) at its pinned digest."""
        path = Path(os.environ.get("INFLIGHT_F_EVIDENCE", ""))
        if not path.is_file():
            return None
        if hashlib.sha256(path.read_bytes()).hexdigest() != F_EVIDENCE_SHA256:
            raise AssertionError("the recovery's reviewer evidence differs from its pinned digest")
        return path.read_bytes().decode("utf-8")

    def f_stage_result(self, prompt, ordinal):
        grants = {grant["path"]: grant.get("beforeSha256") for grant in prompt.get("writable") or []}
        stored, _ = self.f_inputs()
        if ordinal == 0:
            # F's actual edits, bound to this run's policy and base revision; their before digests are the sealed ones.
            self.assertEqual({edit["path"]: edit["beforeSha256"] for edit in stored["edits"]}, grants)
            return dict(version=3, policy=prompt["policy"], baseRevision=prompt["baseRevision"], edits=stored["edits"])
        if ordinal == 2:
            # The revision answers the finding with one more comment line in the new help file; F's other edits stand.
            help_file = F_CLI + "CommandHelp.cs"
            edit, = (edit for edit in stored["edits"] if edit["path"] == help_file)
            edits = [dict(edit, beforeSha256=grants[help_file], utf8=edit["utf8"] + "// Revised for the review finding.\n")]
            return dict(version=3, policy=prompt["policy"], baseRevision=prompt["baseRevision"], edits=edits)
        findings = [dict(severity="error", path="tools/ConfluxorCli/CommandHelp.cs",
                         finding="The parser contract test fails (see the operator evidence).",
                         requestedChange="Make test_parser_contract_and_coverage pass.")] if ordinal == 1 else []
        return dict(version=3, policy=prompt["policy"], diff=prompt["diff"],
                    disposition="revise" if ordinal == 1 else "accept", findings=findings)

    def renew_catalogue(self, state, seconds):
        """Renew the qualification receipt in place for `seconds`, as catalogue observations do: each renewal is a
        complete file with a later observation instant, renamed over the receipt, about every 10 ms. The observation
        expiry is unchanged, so only the replacement itself and the later instant can affect the in-flight call."""
        catalogue = Path(state["receiver"]) / "personal-subscription-qualification.json"
        receipt = json.loads(catalogue.read_bytes())
        until = time.time() + seconds
        stop = state["renewalStop"] = threading.Event()
        state["catalogueRenewals"] = 0

        def renew():
            while time.time() < until and not stop.is_set():
                receipt["observedUtc"] = funded.datetime.now(funded.timezone.utc).isoformat()
                staged = catalogue.with_name(f"fixture-renewed-catalogue-{state['catalogueRenewals']}.json")
                self.publish(staged, json.dumps(receipt).encode())
                staged.replace(catalogue)
                state["catalogueRenewals"] += 1
                time.sleep(0.01)

        state["renewer"] = threading.Thread(target=renew, daemon=True)
        state["renewer"].start()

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


class CatalogueRenewedInFlight(InflightScenario):
    """Replacement F (run 8c5a8283): a catalogue observation replaced the qualification receipt while the author
    revision was in flight, and the next authority poll cancelled the call. Continuous renewal from t=25 s to t=39 s
    must leave the same request durable: it completes at t=40 s with no revocation."""

    def test_catalogue_renewal_keeps_the_in_flight_author(self):
        trace = self.scenario("renew-from-25", launch=22, reply_at=40, trigger="renew")
        call, = trace["calls"]
        self.assertTrue(24.0 <= call["trigger"] <= 27.0, call)
        revoked = [row for row in trace["events"] if row["kind"] == "dispatch-input" and row["after"] == POLICY_DENIED]
        if EXPECT == "baseline":
            # Before the correction the first poll that met a renewal cancelled the call.
            self.assertGreater(trace["catalogueRenewals"], 0)
            self.assertEqual(75, trace["exit"], trace["driver"])
            self.assertNotIn("replied", call)
            self.assertTrue(call["trigger"] <= call["closed"] <= call["trigger"] + 2.5, call)
            self.assertEqual(1, len(revoked), trace["events"])
            return
        self.assertGreater(trace["catalogueRenewals"], 300)
        self.assertEqual(73, trace["exit"], trace["driver"])
        self.assertNotIn("closed", call)
        self.assertTrue(39.8 <= call["replied"] <= 41.0, call)
        self.assertFalse(revoked, trace["events"])
        author = self.stage(trace, call["dispatch"])
        self.assertEqual("Completed", author["state"])
        settled, = author["settlements"]
        self.assertTrue(settled["terminal"])
        self.assertEqual("execution:" + uuid.UUID(call["dispatch"]).hex, settled["reference"])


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


class TypedNativeS7Build(InflightScenario):
    typed = True
    large_native = True

    def test_full_size_four_stage_build_renews_native_sender_authority(self):
        trace = self.scenario("typed-native-s7-four-stages", launch=7, reply_at=130, lead_ms=0)
        calls = trace["calls"]
        self.assertEqual([0, 1, 2, 3], [call["ordinal"] for call in calls])
        self.assertNotEqual(calls[1]["diff"], calls[3]["diff"])
        self.assertGreaterEqual(len(trace["renewals"]), 2)
        for call in calls:
            self.assertGreaterEqual(call["promptBytes"], 110 * 1024)
            self.assertLessEqual(call["promptBytes"], 190 * 1024)
            self.assertLessEqual(call["permitDeadline"] - call["permitIssued"], 300.01)
            attempt = self.stage(trace, call["dispatch"])
            self.assertEqual("Completed", attempt["state"])
            exact, = attempt["settlements"]
            self.assertTrue(exact["terminal"])
            if call["ordinal"] % 2 == 0:
                self.assertGreaterEqual(call["replied"] - call["arrived"], 120)
                self.assertGreaterEqual(call["outputBytes"], 75 * 1024)
                self.assertEqual(32000, call["outputTokens"])


class TypedNativeRenewedListener(TypedNativeS7Build):
    """The enrolled handoff credential must serve all four stages after a listener certificate renewal."""
    renewed_listener = True


class TypedNativeLongAuthor(InflightScenario):
    """A sealed 900 s execution window admits an author that answers after 330 s through the restricted
    PostgreSQL sender role. Migration 1056 refused any window above 300 s before transmission."""
    typed = True
    large_native = True
    long_author = 330

    def test_author_beyond_300_seconds_completes_and_variants_are_refused(self):
        trace = self.scenario("typed-native-long-author", launch=7, reply_at=0, lead_ms=0)
        calls = trace["calls"]
        self.assertEqual([0, 1, 2, 3], [call["ordinal"] for call in calls])
        first = calls[0]
        self.assertGreaterEqual(first["replied"] - first["arrived"], self.long_author)
        self.assertGreater(first["permitDeadline"] - first["permitIssued"], 300.5)
        for call in calls:
            self.assertLessEqual(call["permitDeadline"] - call["permitIssued"], 900.01)
            attempt = self.stage(trace, call["dispatch"])
            self.assertEqual("Completed", attempt["state"])
            exact, = attempt["settlements"]
            self.assertTrue(exact["terminal"])
        probes = trace["probes"]
        self.assertEqual("900", probes["exact"]["executionSeconds"])
        self.assertEqual("3", probes["exact"]["jobState"])
        self.assertEqual((0, 1, "granted"), (probes["exact"]["exit"], probes["exact"]["rows"], probes["exact"]["decision"]))
        expected = dict(expired="deadline-passed", wrongEpoch="sender-role", wrongDispatch="job-lease-state",
                        withinLeaseBeyondWindow="execution-window")
        for name, reason in expected.items():
            if name in probes:
                self.assertEqual((0, 0, "refused", reason), (probes[name]["exit"], probes[name]["rows"],
                                 probes[name]["decision"], probes[name]["reason"]), name)
        beyond = probes["beyondWindow"]
        self.assertEqual((0, 0, "refused"), (beyond["exit"], beyond["rows"], beyond["decision"]))
        self.assertIn(beyond["reason"], ("job-lease-state", "execution-window"))
        self.assertTrue(probes["runtimeRole"]["exit"] != 0 and probes["runtimeRole"]["denied"] or
                        probes["runtimeRole"]["rows"] == 0, probes["runtimeRole"])
        # The settled author can never be authorized again, even inside its original lease epoch.
        after = self.sender_probe(*self.long_probe, deadline_seconds=60)
        self.assertEqual((0, 0, "refused", "job-lease-state"), (after["exit"], after["rows"], after["decision"], after["reason"]))
        self.assertEqual("5", after["jobState"])


class TypedNativeUnsentAuthorBlocks(InflightScenario):
    """The replacement D shape: the database refuses the author before transmission and the sender fences it
    as not sent. The run must not stay in Authoring with a pending review after no recovery could start."""
    typed = True
    large_native = True
    refuse_author = True
    refused_call = 0

    def test_unsent_author_blocks_after_its_recovery_window(self):
        self.scenario("typed-native-unsent-author", launch=7, reply_at=0, lead_ms=0)


class TypedNativeComposite(InflightScenario):
    typed = True
    composite = True
    recover_and_publish = True

    def test_composite_lifecycle_recovery_publishes_one_exact_draft(self):
        trace = self.scenario("typed-native-composite", launch=7, reply_at=0, lead_ms=0)
        self.assertEqual(3, len(trace["calls"]))


class TypedNativeCarriedAuthor(InflightScenario):
    """A typed author completes, its review is never dispatched and the run blocks at Review. An authenticated
    renewal with bounded operator evidence carries the completed author through review, revision and verification."""
    typed = True
    large_native = True
    carry_author = True

    def test_renewed_review_carries_the_completed_author(self):
        self.scenario("typed-native-carried-author", launch=7, reply_at=0, lead_ms=0)


class TypedNativeCarriedFAuthor(TypedNativeCarriedAuthor):
    """The carried-author recovery on replacement F's own material: its sealed source at 0450674b, Issue #50's F text,
    its four writable paths and two excerpts, the 262,144-byte route and its actual author edits (dispatch afd70ab9).
    Every stage request the product composes must fit the limit, and the operator evidence reaches every reviewer."""
    f_author = True

    def test_renewed_review_carries_the_completed_author(self):
        self.f_inputs()
        self.scenario("typed-native-carried-f-author", launch=7, reply_at=0, lead_ms=0)


class TypedNativeUncertainRevision(InflightScenario):
    """Sealed with one attempt per stage, a revision is sent and its outcome stays unresolved. An admitted stage renewal
    names it and one explicitly authorized successor retries it; the dropped attempt keeps its uncertain accounting."""
    typed = True
    large_native = True
    carry_author = True
    uncertain_revision = True

    def test_explicit_successor_retries_an_unresolved_revision_once(self):
        self.scenario("typed-native-uncertain-revision", launch=7, reply_at=0, lead_ms=0)


class TypedNativeLaterRoundRecovery(TypedNativeUncertainRevision):
    """A run sealed with three rounds: the second review also asks for a revision and that second revision's outcome
    stays unresolved. The renewal carries the author, the review and the whole first round; the explicit successor
    finishes round 2 and its review accepts, so the export proves both earlier revision requests."""
    revision_rounds = 3
    accepted_round = 2
    uncertain_round = 2

    def test_explicit_successor_retries_an_unresolved_revision_once(self):
        self.scenario("typed-native-later-round-recovery", launch=7, reply_at=0, lead_ms=0)


class TypedNativeLapsedRound(InflightScenario):
    """The admitted grant lapses after the second review also asked for a revision, before that round is registered."""
    typed = True
    large_native = True
    carry_author = True
    revision_rounds = 3
    accepted_round = 2
    lapsed_round = True

    def test_a_renewal_continues_with_the_unregistered_round(self):
        self.scenario("typed-native-lapsed-round", launch=7, reply_at=0, lead_ms=0)


class TypedNativeLapsedVerification(InflightScenario):
    """The accepted candidate's verification has no global compute slot before its window ends."""
    typed = True
    large_native = True
    carry_author = True
    revision_rounds = 2
    accepted_round = 1
    lapsed_verification = True

    def test_a_renewal_reopens_only_the_verification(self):
        self.scenario("typed-native-lapsed-verification", launch=7, reply_at=0, lead_ms=0)


class TypedNativeUnsentReview(InflightScenario):
    """The review of the second revision round is refused before it is sent. The blocked run is renewed without naming a
    dispatch and one approved recovery retries exactly that review."""
    typed = True
    large_native = True
    carry_author = True
    revision_rounds = 3
    accepted_round = 2
    unsent_review = True
    refused_call = 5

    def test_a_renewal_and_one_recovery_retry_a_later_review_that_was_never_sent(self):
        self.scenario("typed-native-unsent-review", launch=7, reply_at=0, lead_ms=0)


class TypedNativeInputBlockedRound(TypedNativeLapsedRound):
    """The unregistered round was blocked on an input limit; the renewal continues with it under the installed limits."""
    input_blocked = True


class TypedNativeRetiredOutput(InflightScenario):
    """The second revision answers with more than the sealed response limit. Its renewal retires that attempt, and the
    round and the next one complete with replacement answers, in the sectioned request form."""
    typed = True
    large_native = True
    carry_author = True
    revision_rounds = 3
    accepted_round = 3
    output_limited = True
    sectioned = True

    def test_a_renewal_retires_a_confirmed_output_limited_attempt_once(self):
        self.scenario("typed-native-retired-output", launch=7, reply_at=0, lead_ms=0)


class TypedNativeCompactRevisions(InflightScenario):
    """Sealed with compact revisions at the largest personal limits. Round 1 misquotes one of two replacements and its
    reviewer accepts anyway; round 2 misquotes both and its reviewer rejects; round 3 applies completely. The run uses each
    sealed round, never verifies an incomplete candidate and completes. Its requests exceed 262,144 bytes."""
    typed = True
    large_native = True
    carry_author = True
    revision_rounds = 3
    compact = ("partial", "missing", "final")

    def test_only_a_completely_applied_revision_is_verified(self):
        self.scenario("typed-native-compact-revisions", launch=7, reply_at=0, lead_ms=0)


class TypedNativeCompactExhausted(TypedNativeCompactRevisions):
    """The last sealed round misquotes one replacement: the run ends unsuccessfully without a review or a verification."""
    revision_rounds = 1
    compact = ("partial",)


class TypedNativeContinuedRun(TypedNativeCompactRevisions):
    """The last sealed round is reviewed and sent back. The replacement continues from that candidate: its first answer
    misquotes one replacement, so an accepting reviewer cannot approve it, and its revision completes the run."""
    revision_rounds = 1
    compact = ("short",)
    continuation = ("partial", "final")


class TypedNativeCheckedCandidates(TypedNativeContinuedRun):
    """The replacement runs its check before each review. The reviewer accepts a wrong candidate; the engine does not, the
    next author receives the failure, and the corrected candidate passes before its review and again before completion."""
    continuation = ("short", "final")
    checked_candidates = True


class TypedNativeOpenFindings(TypedNativeCheckedCandidates):
    """Only errors block. Both reviewers ask for changes with a warning alone: the failed check still sends the first
    candidate back, and the second is accepted, approved by a person and published with the open finding listed."""
    warnings_only = True


class TypedNativeOpenErrors(TypedNativeOpenFindings):
    """Sealed to list open errors from the first round: a failed check still sends the candidate back, and the next one,
    whose checks pass, is accepted, approved by a person and published with its open error listed first."""
    open_severity = "error"


class TypedNativeContinuedDamaged(TypedNativeContinuedRun):
    """The recorded digest of the rejected candidate no longer matches: the replacement sends nothing and is blocked."""
    continuation = ("damaged",)


class TypedNativeCompactLapsedRound(TypedNativeCompactRevisions):
    """The admitted grant ends after a partially applied round whose reviewer accepted it. The renewal carries that round,
    rebuilds the same partial candidate and list from its stored answers, and the next round completes the run."""
    revision_rounds = 3
    accepted_round = 2
    compact = ("partial", "final")
    lapsed_round = True


class TypedNativeExhaustedRevisions(InflightScenario):
    """Sealed with two rounds and never satisfied, the reviewer ends the run after exactly six provider requests."""
    typed = True
    large_native = True
    carry_author = True
    revision_rounds = 2
    accepted_round = None

    def test_the_last_sealed_round_rejects_the_run(self):
        self.scenario("typed-native-exhausted-revisions", launch=7, reply_at=0, lead_ms=0)


class TypedNativeFailedChecks(InflightScenario):
    """The reviewer accepts a wrong candidate, the contained check fails it and the next sealed round corrects it."""
    typed = True
    large_native = True
    carry_author = True
    revision_rounds = 2
    failed_checks = True

    def test_failed_checks_return_the_run_to_its_author(self):
        self.scenario("typed-native-failed-checks", launch=7, reply_at=0, lead_ms=0)


class TypedNativeFailedChecksExhausted(TypedNativeFailedChecks):
    """Every accepted candidate fails the check: the last sealed round ends the run with RequiredChecksFailed."""
    revision_rounds = 1
    accepted_round = None


class TypedNativeSectionedRevision(TypedNativeFailedChecks):
    """The same journey with quoted source: every request after the first author exceeds the route limit as compact JSON,
    so the run completes only because those requests are sent, complete, in the sectioned form."""
    sectioned = True


class TypedNativeOversizedAuthor(InflightScenario):
    typed = True
    oversized = True

    def test_oversized_output_preserves_reported_usage_and_stages_nothing(self):
        self.scenario("typed-native-oversized-author", launch=7, reply_at=0, lead_ms=0)


if __name__ == "__main__":
    unittest.main(defaultTest=("AuthorAnsweredAt40",) if EXPECT == "baseline" else
                  ("AuthorAnsweredAt40", "NewLaunchAt31", "RouteWithdrawnInFlight", "CatalogueExpiredInFlight",
                   "CatalogueRenewedInFlight", "TypedCatalogueRenewal", "TypedReviewPublicationRecovery", "TypedNativeS7Build", "TypedNativeComposite",
                   "TypedNativeLongAuthor", "TypedNativeUnsentAuthorBlocks", "TypedNativeCarriedAuthor"))
