using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return 77;
var directory = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, "diagnostics", "v02", $"provider-limits-{Guid.NewGuid():N}"),
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
var now = DateTimeOffset.UtcNow;
var deadline = now.AddSeconds(20);
const string model = "gpt-6.2-sol";
var bound = new ProviderPreventiveLimits.SubscriptionBound("reviewed-revision",
    "exact-utf8-byte-partition-with-bounded-framing-v1", 6, new string('1', 64), now.AddMinutes(1));
var route = new NativeInferenceRoute("test-route", NativeInferenceRoute.Converse, "amazon.nova-lite-v1:0",
    "scoped-aws", 4096, 1024, 30, "us-east-1") { RequireInputTokenCount = true };
var tariff = new ProviderPreventiveLimits.BedrockTariff("000000000001", route.Region!, route.Model,
    route.Endpoint.AbsoluteUri, "fixture-price-v1", "standard-in-region-text-only-all-in-usd-v1",
    1m, 2m, 0.001m, new string('2', 64), now.AddMinutes(1));

try
{
    Check("ASCII plus proved frame fits exactly", Input(new string('a', 4090)) == 4096);
    Check("effective bound refuses overflow", Input(new string('a', 4091)) is null);
    Check("count uses UTF-8 bytes, including supplementary scalars", Input("é𐐷") == 12);
    Check("invalid Unicode cannot reach tokenizer", Input("\ud800") is null);
    Check("no proof or obsolete revision refuses before send",
        ProviderPreventiveLimits.SubscriptionInput(null, bound.ModelRevision, "test", 4096, deadline) is null &&
        ProviderPreventiveLimits.SubscriptionInput(bound, "wrong", "test", 4096, deadline) is null);
    Check("frame proof must last until authorized deadline",
        ProviderPreventiveLimits.SubscriptionInput(bound with { ExpiresAt = deadline.AddTicks(-1) },
            bound.ModelRevision, "x", 4096, deadline) is null);
    Check("Bedrock ceiling covers input, max generated output and accessories", Exposure(tariff) == 0.007144m);
    Check("Bedrock exposure refuses a below-bound reservation", Exposure(tariff, 0.007143m) is null);
    Check("Bedrock ceiling rounds upward", Exposure(tariff with { OtherMaximumUsd = 0.00100001m }) == 0.007145m);
    Check("wrong account form, endpoint, region and stale tariff refuse",
        Exposure(tariff with { Account = "unbound" }) is null &&
        Exposure(tariff with { Region = "us-west-2" }) is null &&
        Exposure(tariff with { Endpoint = "https://fixture.invalid/converse" }) is null &&
        Exposure(tariff with { ExpiresAt = deadline.AddTicks(-1) }) is null);
    Check("missing tariff, metered output drift and oversized authorization refuse",
        Exposure(null) is null && Exposure(tariff, 0.026m) is null &&
        ProviderPreventiveLimits.BedrockExposure(tariff, route, tariff.PriceVersion, 4096, 1025, 0.025m, deadline) is null);

    var fixture = QualifiedGatewayFixture.Write(directory.FullName, now, "subscription", model: model, change: p =>
    {
        p["modelRevision"] = bound.ModelRevision;
        p["inputTokens"] = 4096;
        p["outputTokens"] = 1024;
        p["effectiveInput"] = JsonSerializer.SerializeToNode(bound, QualifiedGateway.Json);
    });
    var service = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, new FixtureClock(now));
    await using (var withoutStore = new ProviderRegistry())
    {
        service.Register(withoutStore);
        Check("reference route is disabled without durable sender custody", !withoutStore.ListEnabled().Any());
    }
    await using var registry = new ProviderRegistry();
    service.Register(registry, null, new FileEngineeringCandidateStore(directory.FullName));
    var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        "fixture-task", "fixture-revision");
    const string prompt = "Synthetic fixture only.";
    var request = ExecutionRequest.ForPureInference(prompt, model, deadline - now) with { AuthorityExpiresAt = deadline };
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
    int sent = 0;
    var adapter = new GatewayInferenceProvider(service, registry.ListEnabled().Single().Capabilities,
        () => new Handler(async (message, token) =>
        {
            sent++;
            var wire = await message.Content!.ReadAsByteArrayAsync(token);
            var invocation = JsonSerializer.Deserialize<GatewayInferenceProvider.Invocation>(wire, QualifiedGateway.Json)!;
            if (invocation.Scope != scope || invocation.EffectiveInputUpperBound != prompt.Length + 6 ||
                invocation.UpstreamRequestSha256 != Convert.ToHexString(SHA256.HashData(OpenAiResponsesProvider.SubscriptionPayload(model, prompt))))
                throw new Exception("Upstream request binding differs.");
            if (!Directory.Exists(Path.Combine(directory.FullName, $"{scope.Dispatch:N}.inference-permit")))
                throw new Exception("Transmission began before the durable permit existed.");
            byte[] reply = JsonSerializer.SerializeToUtf8Bytes(new GatewayInferenceProvider.Receipt(2, scope.Dispatch,
                Convert.ToHexString(SHA256.HashData(wire)), model, "subscription", service.PriceVersion, "USD",
                0, "fixture", prompt.Length, 0, null, 1, null, 0), QualifiedGateway.Json);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(reply) };
            response.Content.Headers.ContentType = new("application/json");
            return response;
        }), () => fixture.Credential) { ExclusiveDispatch = new(directory.FullName, new FixtureClock(now)) };
    var result = await adapter.ExecuteAsync(request);
    Check("subscription gateway binds the exact official request and sends once after the claim",
        result.Status == ExecutionStatus.Succeeded && sent == 1);
    var repeat = await adapter.ExecuteAsync(request);
    Check("subscription gateway replay does not reach transport", repeat.Status != ExecutionStatus.Succeeded && sent == 1);
    await CheckBedrockAsync();
    Console.WriteLine("Preventive provider limits: 17 passed, 0 failed, 0 skipped.");
    return 0;
}
finally { directory.Delete(recursive: true); }

async Task CheckBedrockAsync()
{
    var bedrockRoot = Path.Combine(directory.FullName, "bedrock");
    Directory.CreateDirectory(bedrockRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var fixture = QualifiedGatewayFixture.Write(bedrockRoot, now, provider: route.Id, model: route.Model, change: p =>
    {
        p["version"] = 4;
        p["contract"] = "bounded-native-inference-v1";
        p["maximumUsd"] = 0.025m;
        p["inputBytes"] = route.InputBytes;
        p["inputTokens"] = 4096;
        p["outputTokens"] = route.OutputTokens;
        p["native"] = JsonSerializer.SerializeToNode(route, QualifiedGateway.Json);
        p["instrumentPublicKey"] = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
        p["bedrockPricing"] = JsonSerializer.SerializeToNode(tariff, QualifiedGateway.Json);
    });
    var service = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, new FixtureClock(now));
    await using var registry = new ProviderRegistry();
    service.Register(registry, null, new FileEngineeringCandidateStore(bedrockRoot));
    var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        "fixture-task", "fixture-revision");
    var request = ExecutionRequest.ForPureInference("Synthetic Bedrock limit fixture.", route.Model, deadline - now)
        with { AuthorityExpiresAt = deadline };
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
    var auth = new MonetaryRouteAuthorisation(scope.Workspace, scope.Member, scope.WorkId, scope.Task, scope.Revision,
        service.Route, service.Funding, service.PriceVersion, new(0.025m, "USD"), now, deadline);
    var limit = new MonetaryInvocationLimit(scope.Dispatch, auth, service.EvidenceDigest);
    int mandates = 0, counts = 0, sends = 0;
    string? fingerprint = null;
    var instrument = new string('F', 64);
    var adapter = new GatewayInferenceProvider(service, registry.ListEnabled().Single().Capabilities,
        () => new Handler(async (message, token) =>
        {
            if (message.Method == HttpMethod.Get)
                return Signed(new NativeInstrumentExecution.FinalCharge(1, "final-native-charge", fingerprint!, instrument,
                    "metered", service.PriceVersion, "USD", 0.005m, true));
            mandates++;
            if (!Directory.Exists(Path.Combine(bedrockRoot, $"{scope.Dispatch:N}.mandate-permit")))
                throw new Exception("The issuer was reached before durable permit consumption.");
            fingerprint = Convert.ToHexString(SHA256.HashData(await message.Content!.ReadAsByteArrayAsync(token)));
            return Signed(new NativeInstrumentExecution.Mandate(1, "upstream-bounded-single-use", fingerprint,
                instrument, now, deadline, Mounted(route.Endpoint, "SENDER"))
                { CountCredential = Mounted(route.CountTokensEndpoint, "COUNTER"), AwsAccount = tariff.Account });
        }), () => fixture.Credential, endpoint => new Handler((_, _) =>
        {
            if (endpoint == route.CountTokensEndpoint)
            {
                counts++;
                if (!Directory.Exists(Path.Combine(bedrockRoot, $"{scope.Dispatch:N}.count-permit")))
                    throw new Exception("CountTokens was reached before durable permit consumption.");
                return Task.FromResult(Reply(new { inputTokens = 12 }));
            }
            sends++;
            if (counts != 1 || !Directory.Exists(Path.Combine(bedrockRoot, $"{scope.Dispatch:N}.inference-permit")))
                throw new Exception("Converse was reached before exact counting and durable permit consumption.");
            return Task.FromResult(Reply(new { output = new { message = new { role = "assistant", content = new[] { new { text = "fixture" } } } },
                stopReason = "end_turn", usage = new { inputTokens = 12, outputTokens = 3, totalTokens = 15 } }));
        })) { ExclusiveDispatch = new(bedrockRoot, new FixtureClock(now)) };

    var insufficient = limit with { Authorisation = auth with { Maximum = new(0.001m, "USD") } };
    var denied = await adapter.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, insufficient, default);
    Check("Bedrock denies an insufficient whole-envelope hold before issuer or counter",
        denied.Status == ExecutionStatus.PolicyUnavailable && mandates + counts + sends == 0);
    var accepted = await adapter.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
    Check("Bedrock uses the same durable boundary for issuer, count and exact Converse",
        accepted is { Status: ExecutionStatus.Succeeded, ChargeReceipt.Actual.Amount: 0.005m } &&
        mandates == 1 && counts == 1 && sends == 1);
    var replay = await adapter.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
    Check("Bedrock replay cannot reacquire a mandate, count or invoke",
        replay.Status != ExecutionStatus.Succeeded && mandates == 1 && counts == 1 && sends == 1);

    string Mounted(Uri endpoint, string identity) =>
        JsonSerializer.Serialize(new { provider = route.Id, endpoint = endpoint.AbsoluteUri,
            identity = new BedrockSignedTransport.Credential(identity, "test-secret", identity + "-session", deadline) }, QualifiedGateway.Json);
    HttpResponseMessage Signed<T>(T envelope)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(envelope, QualifiedGateway.Json);
        return Reply(new QualifiedGateway.Envelope(1, "ES256", data,
            signer.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }
}

static HttpResponseMessage Reply<T>(T value)
{
    var response = new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json)) };
    response.Content.Headers.ContentType = new("application/json");
    return response;
}

int? Input(string text) => ProviderPreventiveLimits.SubscriptionInput(bound, bound.ModelRevision, text, 4096, deadline);
decimal? Exposure(ProviderPreventiveLimits.BedrockTariff? proof, decimal reserved = 0.025m) =>
    ProviderPreventiveLimits.BedrockExposure(proof, route, tariff.PriceVersion, 4096, 1024, reserved, deadline);
static void Check(string name, bool ok)
{
    if (!ok) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> run) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken) =>
        run(message, cancellationToken);
}
