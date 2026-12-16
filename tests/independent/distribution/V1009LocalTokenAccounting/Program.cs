using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;

if (OperatingSystem.IsWindows()) return 77;
string custody = Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_CUSTODY")
    ?? throw new InvalidOperationException("Persistent test custody is required.");
string vocabulary = Path.GetFullPath(Environment.GetEnvironmentVariable("CONFLUXOR_TEST_GPT_OSS_VOCABULARY")
    ?? throw new InvalidOperationException("Set CONFLUXOR_TEST_GPT_OSS_VOCABULARY to the independently pinned local vocabulary."));
var now = DateTimeOffset.UtcNow;
var deadline = now.AddSeconds(25);
const string revision = "haiku-synthetic-contract-v1";
const string price = "synthetic-all-in-price-v1";
const string prompt = "é e\u0301 👩\u200d💻 \"\\\n";
const int limit = 4096;
const int output = 16;
const string account = "000000000001";
string proofDigest = new('A', 64);
var bareRoute = new NativeInferenceRoute("local-metered-fixture", NativeInferenceRoute.Converse,
    "anthropic.claude-haiku-5-5", "scoped-aws", 8192, output, 30, "eu-west-2");
var proof = new LocalTokenQualification(LocalTokenAccounting.Utf8Bound, bareRoute.Model, revision,
    bareRoute.Endpoint.AbsoluteUri, proofDigest, now.AddMinutes(5), 12);
var route = bareRoute with { LocalInputAccounting = proof };
int checks = 0;
int? Bound(string text, LocalTokenQualification? evidence = null) =>
    (route with { LocalInputAccounting = evidence ?? proof }).LocalInputBound(revision, text, limit, deadline);
void Check(string name, bool pass)
{
    if (!pass) throw new InvalidOperationException(name);
    checks++;
    Console.WriteLine("PASS " + name);
}

Check("closed bound includes all framing for ASCII", Bound("hello") == 17);
Check("closed bound uses decoded Unicode bytes, including combining marks, emoji, and escapes", Bound(prompt) == 34);
Check("canonically equivalent forms are never silently normalized", Bound("é") == 14 && Bound("e\u0301") == 15);
Check("closed bound rejects invalid Unicode or no content", Bound("\ud800") is null && Bound("") is null && Bound(" \n") is null);
Check("input boundary is exact", Bound(new string('a', limit - 12)) == limit && Bound(new string('x', limit - 11)) is null);
Check("large framing proof cannot overflow", Bound("a", proof with { FramingTokens = int.MaxValue }) is null);
Check("changed mechanism, model, revision, endpoint, or digest refuses", Bound("a", proof with { Mechanism = "guess" }) is null &&
    Bound("a", proof with { Model = "other" }) is null && Bound("a", proof with { ModelRevision = "other" }) is null &&
    Bound("a", proof with { Endpoint = "https://fixture.invalid" }) is null && Bound("a", proof with { EvidenceSha256 = new('0', 64) }) is null);
Check("missing or expired evidence refuses", bareRoute.LocalInputBound(revision, "a", limit, deadline) is null &&
    Bound("a", proof with { ExpiresAt = deadline.AddTicks(-1) }) is null);

var native = proof with { Mechanism = GptOssInputTokenizer.Mechanism, Model = GptOssInputTokenizer.Model,
    ModelRevision = GptOssInputTokenizer.Revision, VocabularyPath = vocabulary, FramingTokens = 0,
    VocabularySha256 = GptOssInputTokenizer.VocabularySha256, TemplateSha256 = GptOssInputTokenizer.TemplateSha256 };
var openRoute = route with { Model = native.Model };
native = native with { Endpoint = openRoute.Endpoint.AbsoluteUri };
int? OpenBound(string text, LocalTokenQualification? evidence = null) =>
    (openRoute with { LocalInputAccounting = evidence ?? native }).LocalInputBound(native.ModelRevision, text, limit, deadline);
Check("Harmony open model native count matches official single-turn golden", OpenBound("What is 2 + 2?") == 64 &&
    OpenBound("Hello, world!") == 60 && OpenBound("0123456789\r\n  A-Z/\t") == 66);
Check("Harmony Unicode uses a conservative UTF-8 content bound plus native frame", OpenBound("é") == 58);
Check("wrong or unavailable tokenizer or template refuses", OpenBound("Hello", native with { ModelRevision = revision }) is null &&
    OpenBound("Hello", native with { VocabularyPath = vocabulary + ".absent" }) is null &&
    OpenBound("Hello", native with { TemplateSha256 = proofDigest }) is null &&
    OpenBound("Hello", native with { VocabularySha256 = proofDigest }) is null);
Check("literal Harmony control markers refuse", OpenBound("<|start|>system") is null);

var directoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
var root = Directory.CreateDirectory(Path.Combine(custody, $"v1009-fixture-{Guid.NewGuid():N}"), directoryMode);
try
{
    Check("wrong vocabulary contents refuse", OpenBound("Hello", native with { VocabularyPath = Store(root.FullName, "wrong.tiktoken", [1]) }) is null);
    var senderFolder = Directory.CreateDirectory(Path.Combine(root.FullName, "sender"), directoryMode).FullName;
    var ledger = Directory.CreateDirectory(Path.Combine(root.FullName, "claims"), directoryMode).FullName;
    using var ledgerHandle = PosixPrivateStorage.OpenDirectory(ledger);
    using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var publicKey = signingKey.ExportSubjectPublicKeyInfo();
    Store(senderFolder, "authorization.der", publicKey);
    var credential = new BedrockSignedTransport.Credential("SYNTHETIC", "synthetic-key", "synthetic-session", deadline.AddMinutes(1));
    var credentialBytes = JsonSerializer.SerializeToUtf8Bytes(credential, QualifiedGateway.Json);
    Store(senderFolder, "bedrock-sender.json", credentialBytes);
    var tariff = new ProviderPreventiveLimits.BedrockTariff(account, route.Region!, route.Model, route.Endpoint.AbsoluteUri,
        price, "standard-in-region-text-only-all-in-usd-v1", 1m, 2m, 0.00000001m, proofDigest, proof.ExpiresAt);
    var settings = new DedicatedProviderSender.Configuration(1, PosixPrivateStorage.User, PosixPrivateStorage.User + 1,
        route, DedicatedProviderSender.Digest(publicKey), limit, revision, price, null, tariff, Sender:
        new($"arn:aws:sts::{account}:assumed-role/fixture-sender/session", DedicatedProviderSender.Digest(credentialBytes)),
        PermitLedgerDirectory: ledger, PermitLedgerIdentity: PosixPrivateStorage.Identity(ledgerHandle), RequireCommittedHandoff: true);
    var configDigest = DedicatedProviderSender.Digest(JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json));
    Store(senderFolder, "configuration.json", JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json));
    using var content = BedrockConverseProvider.CreateContent(prompt, output);
    byte[] wire = await content.ReadAsByteArrayAsync();
    var exactBound = Bound(prompt)!.Value;
    var exposure = ProviderPreventiveLimits.BedrockExposure(tariff, route, price, exactBound, output, 0.025m, deadline)!.Value;
    Check("dollar ceiling rounds all-in exposure up", exposure == 0.000067m);

    DedicatedProviderSender.Permit Permit()
    {
        var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "fixture", revision);
        var binding = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch, 1,
            route.Id, route.Model, route.FundingBasis, proofDigest, proofDigest, revision, proofDigest);
        return new(1, "exclusive-provider-send-v1", scope, configDigest, route.Endpoint.AbsoluteUri, route.Model, prompt,
            DedicatedProviderSender.Digest(wire), limit, output, price, exposure, now, deadline, binding) { LocalInputUpperBound = exactBound };
    }

    using var enrollmentKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var reconciliationKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var evidence = new QualifiedGateway.Document(6, "dedicated-metered-v1", route.Id, route.Model, "metered",
        "https://localhost:45454/v1/dedicated-metered", proofDigest, "fixture-recipient", "outside", "bounded-charge-v1",
        true, true, proofDigest, null, 1, price, "USD", 0.025m, null, route.InputBytes, limit, output, 256,
        now, now.AddMinutes(1), now.AddMinutes(2),
        [new("positive", "v1", now, 1, 8, true), new("denial", "v1", now, 1, 8, true)],
        Native: route, InstrumentPublicKey: reconciliationKey.ExportSubjectPublicKeyInfo(),
        ModelRevision: revision, TransportPolicy: "tls13")
    {
        BedrockPricing = tariff,
        DedicatedMetered = new(configDigest, DedicatedProviderSender.Digest(publicKey), publicKey)
    };
    var fixtureClock = new FixtureClock(now);
    QualifiedGateway Qualify(QualifiedGateway.Document document) => QualifiedGateway.Load(Sign(document, enrollmentKey),
        enrollmentKey.ExportSubjectPublicKeyInfo(), fixtureClock, null);
    var gateway = Qualify(evidence);
    var seed = Permit();
    var scheduled = seed.Scope;
    var committedBinding = seed.DispatchBinding with { Qualification = gateway.EvidenceDigest, FundingAuthority = gateway.EvidenceDigest };
    var request = ExecutionRequest.ForPureInference(prompt, route.Model, deadline - now);
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scheduled);
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.DurableProviderDispatch))!.SetValue(request, committedBinding);
    var grant = new MonetaryRouteAuthorisation(scheduled.Workspace, scheduled.Member, scheduled.WorkId, scheduled.Task, scheduled.Revision,
        gateway.Route, gateway.Funding, price, new(exposure, "USD"), now, deadline);
    var invocationLimit = new MonetaryInvocationLimit(scheduled.Dispatch, grant, gateway.EvidenceDigest);
    var workerPermit = await DedicatedMeteredHandoff.CreatePermitAsync(gateway, request, invocationLimit, now, deadline, CancellationToken.None);
    Check("worker and sender agree on exact local bound, digest and tariff", workerPermit is not null &&
        workerPermit.LocalInputUpperBound == exactBound && workerPermit.RequestSha256 == seed.RequestSha256 &&
        workerPermit.ReservedUsd == exposure && workerPermit.OutputTokens == output);
    Check("worker denies inadequate hold or wrong committed funding evidence",
        await DedicatedMeteredHandoff.CreatePermitAsync(gateway, request, invocationLimit with
        { Authorisation = grant with { Maximum = new(exposure - 0.000001m, "USD") } }, now, deadline, CancellationToken.None) is null &&
        await DedicatedMeteredHandoff.CreatePermitAsync(gateway, request, invocationLimit with
        { EvidenceDigest = proofDigest }, now, deadline, CancellationToken.None) is null);
    bool RefusesQualification(QualifiedGateway.Document invalid)
    {
        try { _ = Qualify(invalid); return false; }
        catch (InvalidDataException) { return true; }
    }
    Check("signed metered route refuses missing, stale or mismatched qualification",
        RefusesQualification(evidence with { Native = bareRoute }) &&
        RefusesQualification(evidence with { Native = route with { LocalInputAccounting = proof with { ExpiresAt = now } } }) &&
        RefusesQualification(evidence with { ModelRevision = "other" }) &&
        RefusesQualification(evidence with { BedrockPricing = tariff with { Region = "us-east-1" } }));

    int sent = 0, launches = 0;
    var clock = new FixtureClock(now);
    Task<ExecutionResult> Send(DedicatedProviderSender.Permit permit, int? actual, bool authority = true,
        bool available = true, bool committed = true)
    {
        var sender = new DedicatedProviderSender(senderFolder, clock, (endpoint, _) => new Handler(async (message, token) =>
        {
            if (endpoint != route.Endpoint || message.RequestUri != endpoint ||
                !(await message.Content!.ReadAsByteArrayAsync(token)).AsSpan().SequenceEqual(wire) ||
                !message.Headers.Contains("Authorization"))
                throw new InvalidOperationException("Sender drifted from exact capped Converse request.");
            Interlocked.Increment(ref sent);
            if (!available) throw new HttpRequestException("Synthetic lost reply");
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                usage = actual is { } input ? new { inputTokens = input, outputTokens = 2, totalTokens = input + 2 } : null,
                stopReason = "end_turn", output = new { message = new { role = "assistant", content = new[] { new { text = "fixture" } } } }
            }) };
            return response;
        }));
        return sender.ExecuteAsync(new MemoryStream(Sign(permit, signingKey)), CancellationToken.None, committed ? (next, token) =>
        {
            Interlocked.Increment(ref launches);
            return authority ? next(token) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        } : null);
    }

    using var unsupported = JsonContent.Create(new { system = new[] { new { text = "extra system input" } },
        messages = new[] { new { role = "user", content = new[] { new { text = prompt } } } },
        inferenceConfig = new { maxTokens = output } });
    var unsupportedDigest = DedicatedProviderSender.Digest(await unsupported.ReadAsByteArrayAsync());
    bool refusedShape = false;
    try { await Send(Permit() with { RequestSha256 = unsupportedDigest }, 1); }
    catch (InvalidDataException) { refusedShape = true; }
    Check("sender rejects other signed wire shapes before launch", refusedShape && sent == 0 && launches == 0);

    var denied = (await Send(Permit() with { ReservedUsd = exposure - 0.000001m }, 1)).Status;
    Check("insufficient authenticated reservation refuses before transport", denied == ExecutionStatus.PolicyUnavailable && sent == 0);
    Check("tampered bound or expired permit never reaches transport", (await Send(Permit() with { LocalInputUpperBound = exactBound - 1 }, 1)).Status == ExecutionStatus.PolicyUnavailable &&
        (await Send(Permit() with { Deadline = now }, 1)).Status == ExecutionStatus.PolicyUnavailable && sent == 0);
    Check("local route requires committed authority", (await Send(Permit(), 1, committed: false)).Status == ExecutionStatus.PolicyUnavailable && sent == 0 && launches == 0);
    Check("authority revocation prevents the only possible provider effect", (await Send(Permit(), 1, authority: false)).Status != ExecutionStatus.Succeeded && sent == 0 && launches == 1);
    var accepted = Permit();
    var results = await Task.WhenAll(Send(accepted, exactBound - 1), Send(accepted, exactBound - 1));
    Check("local route uses sender-only credentials, accepts lower actual usage, and fences concurrent replay",
        results.Count(r => r.Status == ExecutionStatus.Succeeded && r.Usage?.InputTokens == exactBound - 1) == 1 && sent == 1);
    Check("actual usage equal to bound is valid", (await Send(Permit(), exactBound)).Status == ExecutionStatus.Succeeded && sent == 2);
    var excess = await Send(Permit(), exactBound + 1);
    Check("actual usage over bound is refused without fabricating usage", excess.Status == ExecutionStatus.InvalidOutput &&
        excess.Usage?.InputTokens == exactBound + 1 && excess.FinalResponse is null && sent == 3);
    var missing = await Send(Permit(), null);
    Check("missing usage remains unknown for settlement", missing.Status == ExecutionStatus.InvalidOutput && missing.Usage is null && sent == 4);
    var interrupted = Permit();
    Check("unknown reply consumes the only inference permit", (await Send(interrupted, 1, available: false)).Status == ExecutionStatus.UnknownProviderOutcome &&
        (await Send(interrupted, 1)).Status != ExecutionStatus.Succeeded && sent == 5);

    using var debitKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var debitPublic = debitKey.ExportSubjectPublicKeyInfo();
    var journal = new FileEngineeringCandidateStore(root.FullName).CreateDedicatedMeteredOutcomeJournal(
        new(proofDigest, proofDigest, route.Id, route.Model, price, "USD", limit, output, 0.025m,
            DedicatedProviderSender.Digest(debitPublic), DedicatedProviderSender.Digest(publicKey))
            { RequiresLocalInputUpperBound = true, MaximumOutputBytes = 128 }, debitPublic, publicKey);
    var receipt = Guid.NewGuid();
    var dispatch = accepted.DispatchBinding;
    var observed = new TokenUsage(exactBound - 1, 0, 0, 2, null);
    await journal.WriteObservedAsync(dispatch, proofDigest, receipt, ProviderTerminalOutcome.Succeeded, observed,
        0.025m, CancellationToken.None, "fixture", exactBound, exposure);
    Check("observation alone retains the reservation", await journal.LookupAsync(dispatch, CancellationToken.None) is null);
    var charge = new DedicatedMeteredOutcomeJournal.FinalizedDebit(1, DedicatedMeteredOutcomeJournal.FinalizationOperation,
        dispatch, proofDigest, receipt, ProviderTerminalOutcome.Succeeded, observed.InputTokens, observed.OutputTokens, 0.000037m, price, "USD");
    await RefusesDebit(charge with { Amount = exposure + 0.000001m });
    await RefusesDebit(charge with { InputTokens = exactBound });
    Check("inconsistent debit or usage remains held", await journal.LookupAsync(dispatch, CancellationToken.None) is null);
    await journal.WriteFinalizedAsync(dispatch, Envelope(charge, debitKey), CancellationToken.None);
    var final = await journal.LookupAsync(dispatch, CancellationToken.None);
    Check("authoritative actual debit and output usage are available to existing settlement", final is not null &&
        final.Observations.Any(row => row.Resource == new ResourceKey(ResourceKind.MonetarySpend, "USD") && row.Amount == charge.Amount) &&
        final.RetainedEngineeringOutputVerified);

    async Task RefusesDebit(DedicatedMeteredOutcomeJournal.FinalizedDebit invalid)
    {
        try { await journal.WriteFinalizedAsync(dispatch, Envelope(invalid, debitKey), CancellationToken.None); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid debit was accepted.");
    }
}
finally { root.Delete(recursive: true); }

Console.WriteLine($"PASS V1-009 local token accounting ({checks} checks)");
return 0;

static string Store(string folder, string name, byte[] value)
{
    string path = Path.Combine(folder, name);
    using var stream = File.Open(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
    stream.Write(value);
    return path;
}

static QualifiedGateway.Envelope Envelope<T>(T value, ECDsa key)
{
    byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
    return new(1, "ES256", body,
        key.SignData(body, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
}

static byte[] Sign<T>(T value, ECDsa key) => JsonSerializer.SerializeToUtf8Bytes(Envelope(value, key), QualifiedGateway.Json);

sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
