using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Microsoft.AspNetCore.Http;

if (OperatingSystem.IsWindows()) return 77;
if (OperatingSystem.IsMacOS()) AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
var custody = Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_CUSTODY")
    ?? throw new InvalidOperationException("Persistent test fixture custody is required.");
var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
var root = Directory.CreateDirectory(Path.Combine(custody, $"dedicated-sender-{Guid.NewGuid():N}"), mode | UnixFileMode.UserExecute);
using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var publicKey = key.ExportSubjectPublicKeyInfo();
var now = DateTimeOffset.UtcNow;
var uid = PosixPrivateStorage.User;
string prompt = "Pass synthetic transport fixture only.";
var openAi = new NativeInferenceRoute("test-subscription", NativeInferenceRoute.ChatGpt, "gpt-6.2-sol", "registered-oauth", 4096, 1024, 30);
var bedrock = new NativeInferenceRoute("test-bedrock", NativeInferenceRoute.Converse, "amazon.nova-lite-v1:0",
    "scoped-aws", 4096, 1024, 30, "us-east-1") { RequireInputTokenCount = true };
var framing = new ProviderPreventiveLimits.SubscriptionBound("review-v1", "exact-utf8-byte-partition-with-bounded-framing-v1",
    5, new string('A', 64), now.AddMinutes(2));
var tariff = new ProviderPreventiveLimits.BedrockTariff("000000000001", bedrock.Region!, bedrock.Model,
    bedrock.Endpoint.AbsoluteUri, "test-price", "standard-in-region-text-only-all-in-usd-v1", 1, 2, 0.001m,
    new string('B', 64), now.AddMinutes(2));
var openConfig = new DedicatedProviderSender.Configuration(1, uid, uid + 1, openAi,
    DedicatedProviderSender.Digest(publicKey), 4096, framing.ModelRevision, "included", framing, null);
var bedrockConfig = openConfig with { Route = bedrock, Tariff = tariff, ModelRevision = null, PriceVersion = tariff.PriceVersion, EffectiveInput = null };
var openBytes = OpenAiResponsesProvider.SubscriptionPayload(openAi.Model, prompt);
using var body = JsonContent.Create(new { messages = new[] { new { role = "user", content = new[] { new { text = prompt } } } },
    inferenceConfig = new { maxTokens = bedrock.OutputTokens } });
var bedrockBytes = await body.ReadAsByteArrayAsync();

var used = 0;
try
{
    using var untrusted = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    await Exercise("same-account Worker identity is refused", openConfig with { WorkerUid = uid }, openBytes, false);
    await Exercise("wrong effective sender identity is refused", openConfig with { SenderUid = uid + 2 }, openBytes, false);
    await Exercise("untrusted signed request is refused", openConfig, openBytes, false, signer: untrusted);
    await Exercise("unqualified transport policy cannot downgrade TLS", openConfig with { TransportPolicy = "compatible" }, openBytes, false);
    await Exercise("effective framing evidence is mandatory", openConfig with { EffectiveInput = null }, openBytes, false);
    await Exercise("wrong durable lease binding is refused", openConfig, openBytes, false,
        mutate: permit => permit with { DispatchBinding = permit.DispatchBinding with { LeaseEpoch = 0 } });
    await Exercise("replacement permit ledger refuses original authorization", openConfig, openBytes, false, swapLedger: true);
    await Exercise("approved exact payload cannot drift", openConfig, openBytes, false,
        mutate: permit => permit with { RequestSha256 = new string('C', 64) });
    await Exercise("expired permit never sends", openConfig, openBytes, false,
        mutate: permit => permit with { Deadline = now });
    await Exercise("withdrawn sender never sends", openConfig, openBytes, false, withdrawn: true);
    await Exercise("credential granting access to other identities is refused", openConfig, openBytes, false, grantRead: true);
    await Exercise("subscription uses sender-only bearer and prevents replay", openConfig, openBytes, true);
    await Exercise("Bedrock without all-in tariff is refused before count", bedrockConfig with { Tariff = null }, bedrockBytes, false);
    await Exercise("other AWS account cannot borrow the tariff", bedrockConfig with
        { Sender = new("arn:aws:sts::000000000002:assumed-role/send/f0", new string('B', 64)) }, bedrockBytes, false);
    await Exercise("same Bedrock role cannot provide both identities", bedrockConfig with
        { Sender = new($"arn:aws:sts::{tariff.Account}:assumed-role/count/f1", new string('B', 64)) }, bedrockBytes, false);
    await Exercise("Bedrock insufficient hold is refused before count", bedrockConfig, bedrockBytes, false,
        mutate: permit => permit with { ReservedUsd = 0.001m });
    await Exercise("Bedrock private distinct identities, exact counted input and one send", bedrockConfig, bedrockBytes, true);
    var committedBedrock = bedrockConfig with { RequireCommittedHandoff = true };
    await Exercise("Bedrock committed configuration refuses the standalone sender entry", committedBedrock, bedrockBytes, false);
    await Exercise("Bedrock committed stage refuses a missing monetary funding binding", committedBedrock, bedrockBytes, false,
        mutate: permit => permit with { DispatchBinding = permit.DispatchBinding with { FundingAuthority = null } },
        authorizeLaunch: _ => true);
    await Exercise("Bedrock refuses CountTokens when the committed launch is denied", committedBedrock, bedrockBytes, false,
        authorizeLaunch: _ => false, expectedLaunches: 1);
    await Exercise("Bedrock rechecks committed authority after CountTokens and retains the consumed count", committedBedrock, bedrockBytes, false,
        authorizeLaunch: stage => stage == 1, expectedLaunches: 2, expectedCounts: 1);
    await Exercise("Bedrock committed CountTokens and Converse each enter the launch fence", committedBedrock, bedrockBytes, true,
        authorizeLaunch: _ => true, expectedLaunches: 2);
    await CheckActivation();
    await CheckCommittedHandoff();
    await NativeSubscriptionHostChecks.RunAsync(root.FullName, uid, now, label =>
    {
        used++;
        Console.WriteLine("PASS " + label);
    });
    Console.WriteLine($"PASS Dedicated provider sender ({used} checks)");
    return 0;
}
finally { root.Delete(recursive: true); }

async Task CheckActivation()
{
    UnixFileMode directoryMode = mode | UnixFileMode.UserExecute;
    string sender = Directory.CreateDirectory(Path.Combine(root.FullName, "activate"), directoryMode).FullName;
    string grant = Directory.CreateDirectory(Path.Combine(root.FullName, "grant"), directoryMode).FullName;
    string ledger = Directory.CreateDirectory(Path.Combine(root.FullName, "retained-ledger"), directoryMode).FullName;
    using var ledgerHandle = PosixPrivateStorage.OpenDirectory(ledger);
    string sessionName = openAi.CredentialVariable + ".json";
    string pending = Path.Combine(sender, SenderSubscriptionActivation.PendingFile);
    var session = new ChatGptRegistration.Session(openAi.Id, openAi.Model, "urn:uuid:" + Guid.NewGuid().ToString("D"),
        "synthetic-issued-client", "synthetic-account", "synthetic-new-access", "synthetic-refresh", now.AddMinutes(10),
        ["offline_access", "resource.invoke", "chatgpt.tokens.use.direct"]);
    var prior = openConfig with
    {
        SubscriptionCredentialSha256 = new string('A', 64),
        SubscriptionGrantBindingSha256 = SenderSubscriptionActivation.Binding(session),
        PermitLedgerDirectory = ledger, PermitLedgerIdentity = PosixPrivateStorage.Identity(ledgerHandle)
    };
    var snapshot = Encoding.UTF8.GetBytes(ChatGptCredentialStore.ProjectCredential(openAi, session));
    var next = prior with { SubscriptionCredentialSha256 = DedicatedProviderSender.Digest(snapshot) };
    var priorBytes = JsonSerializer.SerializeToUtf8Bytes(prior, QualifiedGateway.Json);
    var nextBytes = JsonSerializer.SerializeToUtf8Bytes(next, QualifiedGateway.Json);
    var priorDigest = DedicatedProviderSender.Digest(priorBytes);
    var nextDigest = DedicatedProviderSender.Digest(nextBytes);
    Store(Path.Combine(grant, "host.json"), JsonSerializer.SerializeToUtf8Bytes(session.HostId));
    Store(Path.Combine(grant, sessionName), JsonSerializer.SerializeToUtf8Bytes(session, QualifiedGateway.Json));
    Store(Path.Combine(grant, ".registration.lock"), []);
    Store(Path.Combine(sender, "configuration.json"), priorBytes);
    using var claim = PosixPrivateStorage.CreateExclusiveDirectory(ledgerHandle, "previous.inference-permit");
    string Activate(string? expected = null) => SenderSubscriptionActivation.Activate(sender, grant, expected ?? priorDigest, new TestClock(now));
    void Passed(string assertion)
    {
        used++;
        Console.WriteLine("PASS " + assertion);
    }
    void Refused(string assertion, string? expected = null)
    {
        try { Activate(expected); }
        catch (Exception failure) when (failure is IOException or InvalidDataException)
        {
            Passed(assertion);
            return;
        }
        throw new InvalidOperationException(assertion);
    }

    Refused("activation refuses a stale configuration pin", new string('B', 64));
    Store(Path.Combine(grant, sessionName + ".refresh-pending"), [1]);
    Refused("activation refuses unresolved refresh");
    File.Delete(Path.Combine(grant, sessionName + ".refresh-pending"));

    string sessionPath = Path.Combine(grant, sessionName);
    File.Delete(sessionPath);
    Store(sessionPath, JsonSerializer.SerializeToUtf8Bytes(session with { Subject = "different-account" }, QualifiedGateway.Json));
    Refused("activation refuses another provider account");
    File.Delete(sessionPath);
    Store(sessionPath, JsonSerializer.SerializeToUtf8Bytes(session, QualifiedGateway.Json));

    Check(PosixPrivateStorage.TryLock(ledgerHandle, shared: true));
    Refused("activation refuses while the original sender ledger is held for dispatch");
    ledgerHandle.Dispose();

    using (var registration = new FileStream(Path.Combine(grant, ".registration.lock"), FileMode.Open,
        FileAccess.ReadWrite, FileShare.None))
        Refused("activation refuses while the grant store registration lock is held");

    Store(pending, JsonSerializer.SerializeToUtf8Bytes(new SenderSubscriptionActivation.Activation(priorDigest, nextDigest),
        QualifiedGateway.Json));
    var fenced = new DedicatedProviderSender(sender, new TestClock(now), (_, _) =>
        throw new InvalidOperationException("Interrupted activation contacted transport."));
    var result = await fenced.ExecuteAsync(Stream.Null, default);
    Check(result.Status == ExecutionStatus.PolicyUnavailable);
    Passed("interrupted activation fences dispatch while the old configuration remains");

    Store(Path.Combine(sender, "subscription.json"), snapshot);
    Check(Activate() == nextDigest && !File.Exists(pending));
    Check(File.ReadAllBytes(Path.Combine(sender, "configuration.json")).SequenceEqual(nextBytes));
    Check(File.ReadAllBytes(Path.Combine(sender, "subscription.json")).SequenceEqual(snapshot));
    Check(Directory.Exists(Path.Combine(ledger, "previous.inference-permit")));
    Check(!Encoding.UTF8.GetString(snapshot).Contains(session.RefreshToken, StringComparison.Ordinal));
    Passed("activation resumes after snapshot persistence and preserves the original claim");

    Store(pending, JsonSerializer.SerializeToUtf8Bytes(new SenderSubscriptionActivation.Activation(priorDigest, nextDigest),
        QualifiedGateway.Json));
    Check(Activate() == nextDigest && !File.Exists(pending));
    Passed("activation resumes after configuration persistence without repeating refresh");

    File.Delete(Path.Combine(sender, "configuration.json"));
    File.Delete(Path.Combine(sender, "subscription.json"));
    Store(Path.Combine(sender, "configuration.json"), priorBytes);
    Check(Activate() == nextDigest && !File.Exists(pending));
    Check(File.ReadAllBytes(Path.Combine(sender, "configuration.json")).SequenceEqual(nextBytes));
    Check(File.ReadAllBytes(Path.Combine(sender, "subscription.json")).SequenceEqual(snapshot));
    Passed("fresh activation publishes the credential and configuration as one dispatch epoch");

    // An expired grant cannot clear the fence, and a newer freshly verified
    // same-account grant can safely supersede the original pending snapshot.
    Store(pending, JsonSerializer.SerializeToUtf8Bytes(new SenderSubscriptionActivation.Activation(priorDigest, nextDigest),
        QualifiedGateway.Json));
    File.Delete(sessionPath);
    Store(sessionPath, JsonSerializer.SerializeToUtf8Bytes(session with { ExpiresAt = now }, QualifiedGateway.Json));
    Refused("expired grant leaves interrupted activation fenced");
    Check(File.Exists(pending));
    var refreshed = session with { AccessToken = "synthetic-later-access", RefreshToken = "synthetic-later-refresh",
        ExpiresAt = now.AddMinutes(20) };
    File.Delete(sessionPath);
    Store(sessionPath, JsonSerializer.SerializeToUtf8Bytes(refreshed, QualifiedGateway.Json));
    var refreshedSnapshot = Encoding.UTF8.GetBytes(ChatGptCredentialStore.ProjectCredential(openAi, refreshed));
    var refreshedConfiguration = prior with { SubscriptionCredentialSha256 = DedicatedProviderSender.Digest(refreshedSnapshot) };
    var refreshedBytes = JsonSerializer.SerializeToUtf8Bytes(refreshedConfiguration, QualifiedGateway.Json);
    var refreshedDigest = DedicatedProviderSender.Digest(refreshedBytes);
    Check(Activate() == refreshedDigest && !File.Exists(pending));
    Check(File.ReadAllBytes(Path.Combine(sender, "configuration.json")).SequenceEqual(refreshedBytes));
    Check(File.ReadAllBytes(Path.Combine(sender, "subscription.json")).SequenceEqual(refreshedSnapshot));
    Check(Directory.Exists(Path.Combine(ledger, "previous.inference-permit")));
    Passed("fresh same-account grant advances an interrupted epoch and preserves the original ledger");

    Store(pending, JsonSerializer.SerializeToUtf8Bytes(
        new SenderSubscriptionActivation.Activation(priorDigest, refreshedDigest, nextDigest), QualifiedGateway.Json));
    File.Delete(Path.Combine(sender, "configuration.json"));
    Store(Path.Combine(sender, "configuration.json"), priorBytes);
    Refused("recovery refuses a rollback behind the pending configuration anchor");
    Check(File.Exists(pending));

    using var pinned = PosixPrivateStorage.OpenDirectory(sender);
    string relocated = sender + "-retained";
    Directory.Move(sender, relocated);
    Directory.CreateDirectory(sender, directoryMode);
    Store(pending, [42]);
    PosixPrivateStorage.PublishReceipt(pinned, "test-receipt", [7]);
    PosixPrivateStorage.RemoveReceipt(pinned, SenderSubscriptionActivation.PendingFile);
    Check(!File.Exists(Path.Combine(sender, "test-receipt")) && File.ReadAllBytes(pending).SequenceEqual(new byte[] { 42 }));
    Check(File.ReadAllBytes(Path.Combine(relocated, "test-receipt")).SequenceEqual(new byte[] { 7 }) &&
        !File.Exists(Path.Combine(relocated, SenderSubscriptionActivation.PendingFile)));
    Passed("publication and cleanup stay on the pinned directory when its pathname is replaced");

    static void Store(string path, byte[] bytes)
    {
        using var writer = new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew,
            Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
        writer.Write(bytes);
    }
}

async Task CheckCommittedHandoff()
{
    var native = openAi with { SubscriptionInputLimits = SubscriptionInputLimits.Default };
    var state = Directory.CreateDirectory(Path.Combine(root.FullName, "committed-sender"), mode | UnixFileMode.UserExecute);
    var ledger = Directory.CreateDirectory(Path.Combine(root.FullName, "committed-ledger"), mode | UnixFileMode.UserExecute);
    using var ledgerHandle = PosixPrivateStorage.OpenDirectory(ledger.FullName);
    using var approvalKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    const string appToken = "synthetic-subscription-credential";
    var credential = JsonSerializer.SerializeToUtf8Bytes(new { provider = native.Id, endpoint = native.Endpoint.AbsoluteUri,
        model = native.Model, authentication = native.Authentication, token = appToken, expiresAt = now.AddMinutes(2),
        issuedClientId = "fixture-client", grantedScopes = new[] { "resource.invoke", "chatgpt.tokens.use.direct" } });
    var configuration = openConfig with { Route = native, ModelRevision = null, EffectiveInput = null,
        RequireCommittedHandoff = true, PermitLedgerDirectory = ledger.FullName,
        PermitLedgerIdentity = PosixPrivateStorage.Identity(ledgerHandle),
        SubscriptionCredentialSha256 = DedicatedProviderSender.Digest(credential) };
    var configBytes = JsonSerializer.SerializeToUtf8Bytes(configuration, QualifiedGateway.Json);
    var configurationDigest = DedicatedProviderSender.Digest(configBytes);
    Store("configuration.json", configBytes);
    Store("authorization.der", publicKey);
    Store("permit-authority.pkcs8", key.ExportPkcs8PrivateKey());
    Store("subscription.json", credential);
    const string handoffToken = "fixture-authority-only-token";
    Store("handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes(handoffToken)));
    Store("qualification.der", approvalKey.ExportSubjectPublicKeyInfo());
    var document = new QualifiedGateway.Document(5, "dedicated-subscription-v1", native.Id, native.Model, "subscription",
        "https://localhost" + DedicatedSubscriptionHandoff.Path, new string('D', 64), "fixture", "outside",
        "entitlement-only-v2", true, true, new string('C', 64), null, 1, configuration.PriceVersion, "USD", 0, null,
        native.InputBytes, configuration.InputTokens, native.OutputTokens, 4096, now, now.AddSeconds(50), now.AddMinutes(2),
        [new("first", "v1", now, 1, 5, true), new("second", "v1", now, 1, 5, true)],
        new("fixture-quota", 23, 60, now.AddMinutes(20), true, false), TransportPolicy: "tls13")
    {
        SubscriptionInputLimits = SubscriptionInputLimits.Default,
        DedicatedSubscription = new(configurationDigest, configuration.AuthorizationKeySha256)
    };
    Store("qualification.json", Envelope(document, approvalKey));
    var clock = new TestClock(now);
    var qualification = QualifiedGateway.Load(Path.Combine(state.FullName, "qualification.json"),
        Path.Combine(state.FullName, "qualification.der"), clock);
    var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "revision");
    var binding = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch, 5,
        native.Id, native.Model, ExecutionFunding.Subscription, qualification.EvidenceDigest, null, scope.Revision, new string('B', 64));
    var storage = new TestHandoffStorage(binding, scope.Task);
    var deployment = Guid.NewGuid();
    byte[] wire = OpenAiResponsesProvider.SubscriptionPayload(native.Model, prompt);
    int requests = 0;
    int reportedOutput = 3;
    var expectedBinding = binding;
    var authority = new DedicatedSubscriptionAuthority(state.FullName, qualification, deployment, storage)
    {
        FixtureTransport = (_, _) => new Handler(async (message, ct) =>
        {
            Check(storage.InLaunch && storage.Check is { CommittedDispatch: { } held } && held == expectedBinding &&
                storage.Check.Deployment == deployment && storage.Check.Bytes == wire.Length);
            Check(message.RequestUri == native.Endpoint && message.Headers.Authorization?.Parameter == appToken &&
                (await message.Content!.ReadAsByteArrayAsync(ct)).SequenceEqual(wire));
            requests++;
            return CreateSubscriptionResponse(native.Model, reportedOutput);
        })
    };
    var permit = new DedicatedProviderSender.Permit(1, "exclusive-provider-send-v1", scope, configurationDigest,
        native.Endpoint.AbsoluteUri, native.Model, prompt, DedicatedProviderSender.Digest(wire), configuration.InputTokens,
        native.OutputTokens, configuration.PriceVersion, 0, now, now.AddSeconds(20), binding)
    { WorkspaceSubscriptionInputLimits = SubscriptionInputLimits.Default };

    var broker = new DefaultHttpContext();
    broker.Request.Scheme = "http";
    broker.Request.ContentType = "application/json";
    broker.Request.Headers.Authorization = "Bearer " + handoffToken;
    Check(await authority.HandleAsync(broker) is IStatusCodeHttpResult { StatusCode: 403 } && storage.Attempts == 0);
    Pass("the receiver refuses plaintext before the effect-time authority check");
    broker.Request.Scheme = "https";
    broker.Request.Headers.Authorization = "Bearer wrong-receiver-token";
    Check(await authority.HandleAsync(broker) is IStatusCodeHttpResult { StatusCode: 403 } && storage.Attempts == 0);
    Pass("the receiver refuses a wrong handoff bearer before the effect-time authority check");
    using (var directFrame = new MemoryStream(Envelope(permit, key)))
    {
        var direct = new DedicatedProviderSender(state.FullName, new TestClock(now), (_, _) =>
            throw new InvalidOperationException("An ungated request accessed provider transport."));
        Check((await direct.ExecuteAsync(directFrame, default)).Status == ExecutionStatus.PolicyUnavailable);
        Pass("committed sender refuses the one-shot CLI even with a correctly signed permit");
    }

    Check(await Receive(permit with { RequestSha256 = new string('C', 64) }) is null && storage.Attempts == 0 && requests == 0);
    Pass("authority rejects the mutated complete wire before custody or scheduler access");
    Check(await Receive(permit with { DispatchBinding = binding with { Qualification = new string('C', 64) } }) is null &&
        storage.Attempts == 0 && requests == 0);
    Pass("authority rejects an unrelated signed gateway qualification");
    Check(await Receive(permit with { DispatchBinding = binding with { ReservationDigest = new string('D', 64) } })
        is { Status: ExecutionStatus.AuthenticationUnavailable } &&
        storage.Attempts == 1 && requests == 0 && !Directory.EnumerateFileSystemEntries(ledger.FullName).Any());
    Pass("effect-time authority rejects a mismatched committed reservation before claim or transport");
    storage.Allowed = false;
    Check((await Receive(permit)) is { Status: ExecutionStatus.AuthenticationUnavailable or ExecutionStatus.PolicyUnavailable } &&
        requests == 0 && !Directory.EnumerateFileSystemEntries(ledger.FullName).Any());
    Pass("effect-time scheduler denial prevents egress and leaves the permit unconsumed");
    storage.Allowed = true;
    broker.Request.Headers.Authorization = "Bearer " + handoffToken;
    using var requestBody = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(permit, QualifiedGateway.Json));
    broker.Request.Body = requestBody;
    Check(await authority.HandleAsync(broker) is IValueHttpResult
        { Value: DedicatedSubscriptionHandoff.Receipt { Status: ExecutionStatus.Succeeded } } && requests == 1 &&
        Directory.Exists(Path.Combine(ledger.FullName, $"{scope.WorkId:N}.inference-permit")));
    Pass("exact committed reservation signs and launches one provider send within the authoritative fence");
    Check((await Receive(permit)) is { Status: not ExecutionStatus.Succeeded } && requests == 1);
    Pass("replaying the exact committed reservation cannot send twice");

    var cancellation = NewDispatch();
    string cancelledClaim = Path.Combine(ledger.FullName, $"{cancellation.Scope.WorkId:N}.inference-permit");
    bool cancelledDuringClaim = false;
    clock.BeforeRead = () =>
    {
        if (storage.InLaunch && Directory.Exists(cancelledClaim))
        {
            cancelledDuringClaim = true;
            storage.CancelLaunch();
        }
    };
    Check((await Receive(cancellation)) is { Status: not ExecutionStatus.Succeeded } &&
        cancelledDuringClaim && requests == 1 && Directory.Exists(cancelledClaim));
    clock.BeforeRead = null;
    Pass("a launch deadline cancelled during synchronous claim publication prevents transport");

    var oversizeOutput = NewDispatch();
    reportedOutput = native.OutputTokens + 1;
    Check(await Receive(oversizeOutput) is
        { Status: ExecutionStatus.InvalidOutput, Text: null, Usage: { } observed } &&
        observed.OutputTokens == reportedOutput && requests == 2);
    Pass("locally rejected output retains attributable validated provider usage");

    await using var registry = new ProviderRegistry();
    qualification.Register(registry);
    var registration = registry.ListRegistered().Single();
    Check(registration.Enabled && registration.Capabilities.ProviderId == native.Id);
    Pass("the signed dedicated route registers without an ordinary gateway or Worker-local permit ledger");
    return;

    DedicatedProviderSender.Permit NewDispatch()
    {
        var nextScope = scope with { WorkId = Guid.NewGuid(), Dispatch = Guid.NewGuid() };
        expectedBinding = binding with { Job = nextScope.WorkId, Dispatch = nextScope.Dispatch };
        storage.Binding = expectedBinding;
        return permit with { Scope = nextScope, DispatchBinding = expectedBinding };
    }

    async Task<DedicatedSubscriptionHandoff.Receipt?> Receive(DedicatedProviderSender.Permit value)
    {
        using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json));
        return await authority.ExecuteAsync(stream, default);
    }
    void Store(string name, byte[] value)
    {
        using var stream = new FileStream(Path.Combine(state.FullName, name), new FileStreamOptions
            { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = mode });
        stream.Write(value);
    }
    void Pass(string assertion)
    {
        used++;
        Console.WriteLine("PASS " + assertion);
    }
}

static byte[] Envelope<T>(T value, ECDsa signer)
{
    var body = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
    return JsonSerializer.SerializeToUtf8Bytes(new QualifiedGateway.Envelope(1, "ES256", body,
        signer.SignData(body, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)), QualifiedGateway.Json);
}

static HttpResponseMessage CreateSubscriptionResponse(string model, int outputTokens)
{
    var completed = JsonSerializer.Serialize(new { type = "response.completed", response = new
    {
        @object = "response", model, status = "completed",
        usage = new { input_tokens = 13, input_tokens_details = new { cached_tokens = 0 }, output_tokens = outputTokens, total_tokens = 13 + outputTokens },
        output = new[] { new { type = "message", role = "assistant", status = "completed",
            content = new[] { new { type = "output_text", text = "fixture" } } } }
    } });
    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " + completed + "\n\n",
        Encoding.UTF8, "text/event-stream") };
}

async Task Exercise(string label, DedicatedProviderSender.Configuration configuration, byte[] wire, bool permitted,
    Func<DedicatedProviderSender.Permit, DedicatedProviderSender.Permit>? mutate = null, ECDsa? signer = null, bool withdrawn = false, bool grantRead = false, bool swapLedger = false,
    Func<int, bool>? authorizeLaunch = null, int expectedLaunches = 0, int expectedCounts = 0)
{
    var directory = Directory.CreateDirectory(Path.Combine(root.FullName, Guid.NewGuid().ToString("N")), mode | UnixFileMode.UserExecute);
    var ledger = Directory.CreateDirectory(Path.Combine(root.FullName, Guid.NewGuid().ToString("N")), mode | UnixFileMode.UserExecute);
    using var ledgerHandle = PosixPrivateStorage.OpenDirectory(ledger.FullName);
    configuration = configuration with { PermitLedgerDirectory = ledger.FullName, PermitLedgerIdentity = PosixPrivateStorage.Identity(ledgerHandle) };
    if (swapLedger)
    {
        Directory.Move(ledger.FullName, ledger.FullName + "-retained");
        Directory.CreateDirectory(ledger.FullName, mode | UnixFileMode.UserExecute);
    }
    var route = configuration.Route;
    byte[] subscriptionCredential = JsonSerializer.SerializeToUtf8Bytes(new { provider = route.Id, endpoint = route.Endpoint.AbsoluteUri,
        model = route.Model, authentication = route.Authentication, token = "synthetic-sender-bearer",
        expiresAt = now.AddMinutes(1), issuedClientId = "synthetic-client", grantedScopes = new[] { "resource.invoke", "chatgpt.tokens.use.direct" } });
    byte[] AwsCredential(string role) => JsonSerializer.SerializeToUtf8Bytes(new BedrockSignedTransport.Credential(
        role + "-key", role + "-secret", role + "-session", now.AddMinutes(1)), QualifiedGateway.Json);
    byte[] counterCredential = AwsCredential("counter"), senderCredential = AwsCredential("sender");
    configuration = configuration with { SubscriptionCredentialSha256 = DedicatedProviderSender.Digest(subscriptionCredential),
        Counter = configuration.Counter ?? new($"arn:aws:sts::{tariff.Account}:assumed-role/count/f0", DedicatedProviderSender.Digest(counterCredential)),
        Sender = configuration.Sender ?? new($"arn:aws:sts::{tariff.Account}:assumed-role/send/f0", DedicatedProviderSender.Digest(senderCredential)) };
    byte[] configurationBytes = JsonSerializer.SerializeToUtf8Bytes(configuration, QualifiedGateway.Json);
    var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "test-task", "test-revision");
    var binding = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch,
        1, route.Id, route.Model, route.FundingBasis, new string('A', 64), new string('A', 64), scope.Revision, new string('B', 64));
    var permit = new DedicatedProviderSender.Permit(1, "exclusive-provider-send-v1", scope,
        DedicatedProviderSender.Digest(configurationBytes), route.Endpoint.AbsoluteUri, route.Model, prompt,
        DedicatedProviderSender.Digest(wire), configuration.InputTokens, route.OutputTokens, configuration.PriceVersion,
        route.Protocol == NativeInferenceRoute.Converse ? 0.025m : 0, now, now.AddSeconds(20), binding);
    Store("configuration.json", configurationBytes);
    Store("authorization.der", publicKey);
    Store("subscription.json", subscriptionCredential);
    Store("bedrock-counter.json", counterCredential);
    Store("bedrock-sender.json", senderCredential);
    if (withdrawn) Store("withdrawn", [1]);
    if (grantRead)
    {
        var credential = Path.Combine(directory.FullName, "subscription.json");
        if (OperatingSystem.IsMacOS())
        {
            var start = new ProcessStartInfo("/bin/chmod") { UseShellExecute = false };
            foreach (var argument in new[] { "+a", "everyone allow read", credential }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("chmod unavailable");
            await process.WaitForExitAsync();
            Check(process.ExitCode == 0 && File.GetUnixFileMode(credential) == mode);
        }
        else
            File.SetUnixFileMode(credential, mode | UnixFileMode.OtherRead);
    }

    var permitBytes = JsonSerializer.SerializeToUtf8Bytes(mutate?.Invoke(permit) ?? permit, QualifiedGateway.Json);
    var envelope = JsonSerializer.SerializeToUtf8Bytes(new QualifiedGateway.Envelope(1, "ES256", permitBytes,
        (signer ?? key).SignData(permitBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)), QualifiedGateway.Json);
    int sent = 0, counts = 0, launches = 0;
    DedicatedProviderSender Sender() => new(directory.FullName, new TestClock(now), (endpoint, policy) => new Handler(async (message, ct) =>
    {
        Check(policy == configuration.TransportPolicy && policy == "tls13");
        byte[] bytes = await message.Content!.ReadAsByteArrayAsync(ct);
        if (endpoint == bedrock.CountTokensEndpoint)
        {
            Check(Directory.Exists(Path.Combine(ledger.FullName, $"{scope.Dispatch:N}.count-permit")));
            Check(BedrockSignedTransport.CountedInput(wire, bedrock.OutputTokens, prompt).SequenceEqual(bytes));
            Check(message.Headers.NonValidated["Authorization"].ToString().Contains("Credential=counter-key/"));
            counts++;
            return Reply(new { inputTokens = 13 });
        }
        Check(endpoint == route.Endpoint && message.RequestUri == route.Endpoint && bytes.SequenceEqual(wire));
        Check(Directory.Exists(Path.Combine(ledger.FullName, $"{scope.Dispatch:N}.inference-permit")));
        sent++;
        if (route == bedrock)
        {
            Check(counts == 1 && message.Headers.NonValidated["Authorization"].ToString().Contains("Credential=sender-key/"));
            return Reply(new { output = new { message = new { role = "assistant", content = new[] { new { text = "fixture" } } } },
                stopReason = "end_turn", usage = new { inputTokens = 13, outputTokens = 3, totalTokens = 16 } });
        }
        Check(message.Headers.Authorization?.Parameter == "synthetic-sender-bearer");
        var finished = JsonSerializer.Serialize(new { type = "response.completed", response = new { @object = "response",
            model = route.Model, status = "completed", usage = new { input_tokens = 13, input_tokens_details = new { cached_tokens = 0 }, output_tokens = 3, total_tokens = 16 },
            output = new[] { new { type = "message", role = "assistant", status = "completed",
                content = new[] { new { type = "output_text", text = "fixture" } } } } } });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " + finished + "\n\n",
            Encoding.UTF8, "text/event-stream") };
    }));
    ExecutionResult first;
    try
    {
        first = await Sender().ExecuteAsync(new MemoryStream(envelope), default, authorizeLaunch is null ? null : Launch);
    }
    catch (IOException) when (grantRead && sent == 0 && counts == 0)
    {
        used++;
        Console.WriteLine("PASS " + label);
        return;
    }
    if (grantRead) throw new InvalidOperationException("Nonexclusive credential must be rejected at its private file boundary.");
    if (launches != expectedLaunches || !(permitted ? first.Status == ExecutionStatus.Succeeded && sent == 1
        : first.Status != ExecutionStatus.Succeeded && sent == 0 && counts == expectedCounts))
        throw new InvalidOperationException($"{label}: returned {first.Status}, {sent} sends, {counts} counts, {launches} launch checks.");
    if (permitted || expectedCounts > 0)
    {
        int originalSends = sent, originalCounts = counts;
        var repeat = await Sender().ExecuteAsync(new MemoryStream(envelope), default, authorizeLaunch is null ? null : Launch);
        Check(repeat.Status != ExecutionStatus.Succeeded && sent == originalSends && counts == originalCounts);
        if (permitted)
            Check(sent == 1 && counts == (route == bedrock ? 1 : 0));
        else
            Check(!Directory.Exists(Path.Combine(ledger.FullName, $"{scope.Dispatch:N}.inference-permit")));
    }
    used++;
    Console.WriteLine("PASS " + label);

    Task<HttpResponseMessage> Launch(Func<CancellationToken, Task<HttpResponseMessage>> start, CancellationToken ct) =>
        authorizeLaunch!(++launches) ? start(ct) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));

    void Store(string name, byte[] bytes)
    {
        using var writer = new FileStream(Path.Combine(directory.FullName, name),
            new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = mode });
        writer.Write(bytes);
    }
}

static HttpResponseMessage Reply<T>(T obj) => new(HttpStatusCode.OK) { Content = JsonContent.Create(obj) };
static void Check(bool condition) { if (!condition) throw new InvalidOperationException("Dedicated sender assertion failed."); }

sealed class TestClock(DateTimeOffset value) : TimeProvider
{
    internal Action? BeforeRead { get; set; }
    public override DateTimeOffset GetUtcNow()
    {
        BeforeRead?.Invoke();
        return value;
    }
}
sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
}

sealed class TestHandoffStorage(ProviderDispatchBinding? binding, string task) : ISenderDispatchAuthority
{
    private CancellationTokenSource? launch;
    internal ProviderDispatchBinding? Binding { get; set; } = binding;
    internal int Attempts { get; private set; }
    internal bool Allowed { get; set; } = true;
    internal bool InLaunch { get; private set; }
    internal SubscriptionInputDispatchCheck? Check { get; private set; }

    internal void CancelLaunch() => launch!.Cancel();

    public async Task<Task<T>?> BeginAsync<T>(ProviderDispatchBinding candidate, string requestedTask,
        SubscriptionInputDispatchCheck check, DateTimeOffset deadline, Func<CancellationToken, Task<T>> begin, CancellationToken token)
    {
        Attempts++;
        Check = check;
        if (!Allowed || Binding != candidate || candidate != check.CommittedDispatch || task != requestedTask)
            return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        launch = budget;
        InLaunch = true;
        try { return Task.FromResult(await begin(budget.Token)); }
        finally { InLaunch = false; launch = null; }
    }
}
