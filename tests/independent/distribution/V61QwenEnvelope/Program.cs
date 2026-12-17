using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

var deadline = new DateTimeOffset(2026, 12, 17, 17, 0, 0, TimeSpan.Zero);
const string revision = "fixture-model-v1";
const string model = "qwen.qwen3-coder-next";
const string mechanism = "private-qwen-converse-wire-utf8-bound-v1";
var hash = new string('A', 64);
var route = new NativeInferenceRoute("fixture-qwen", NativeInferenceRoute.Converse, model, "scoped-aws", 32768, 2048, 30, "us-east-1")
{
    LocalInputAccounting = new(mechanism, model, revision,
        "https://bedrock-runtime.us-east-1.amazonaws.com/model/qwen.qwen3-coder-next/converse", hash, deadline, 256)
};
var instruction = new string('a', 5499);
var source = "Pinned excerpt \"with escaping\"\n";
var original = JsonSerializer.Serialize(new { stage = "author-v3", task = instruction, source, rules = "retain all acceptance criteria" });
var revise = JsonSerializer.Serialize(new { stage = "author-v3", task = instruction, source,
    proposedEdit = "class Fixture {}\n", review = "Preserve the null case.", rules = "retain all acceptance criteria" });
var count = 0;
foreach (var prompt in new[] { original, revise })
{
    using var body = BedrockConverseProvider.CreateContent(prompt, route.OutputTokens);
    var wire = await body.ReadAsByteArrayAsync();
    var bound = route.LocalInputBound(revision, prompt, 32768, deadline);
    Check(bound == wire.Length + 256 && bound > 4096, $"wire and framing bound for {wire.Length} byte request");
}

route.Validate();
var now = deadline.AddSeconds(-30);
using var qualifier = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var permitKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var settlementKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var permitPublicKey = permitKey.ExportSubjectPublicKeyInfo();
var tariff = new ProviderPreventiveLimits.BedrockTariff("000000000001", route.Region!, route.Model, route.Endpoint.AbsoluteUri,
    "fixture-price", "standard-in-region-text-only-all-in-usd-v1", 1.2m, 5m, .027m, hash, deadline);
var evidence = new QualifiedGateway.Document(6, "dedicated-metered-v1", route.Id, route.Model,
    "metered", "https://localhost:4443/v1/dedicated-metered", hash, route.Id, "outside", "bounded-charge-v1",
    true, true, hash, null, 1, tariff.PriceVersion, "USD", .1m, null, route.InputBytes, 32768, route.OutputTokens,
    8192, now, deadline, deadline.AddMinutes(1), [
        new("fixture-request-fit", "fixture-v1", now, 10, 100, true),
        new("fixture-price", "fixture-v1", now, 11, 100, true)
    ], Native: route, InstrumentPublicKey: settlementKey.ExportSubjectPublicKeyInfo(),
    ModelRevision: revision, TransportPolicy: "tls13")
{
    BedrockPricing = tariff,
    DedicatedMetered = new(hash, Convert.ToHexString(SHA256.HashData(permitPublicKey)), permitPublicKey)
};
QualifiedGateway Load(QualifiedGateway.Document signed)
{
    var payload = JsonSerializer.SerializeToUtf8Bytes(signed, QualifiedGateway.Json);
    var envelope = new QualifiedGateway.Envelope(1, "ES256", payload,
        qualifier.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    return QualifiedGateway.Load(JsonSerializer.SerializeToUtf8Bytes(envelope, QualifiedGateway.Json),
        qualifier.ExportSubjectPublicKeyInfo(), new FixtureClock(now), null);
}

var qualified = Load(evidence);
Check(qualified.HasPreventiveLimits(deadline), "signed worker qualification accepts the full input, output and price envelope");
Refused(() => Load(evidence with { Native = route with { LocalInputAccounting = null } }), "missing input evidence is refused");
Refused(() => Load(evidence with { MaximumUsd = .500001m }), "a reservation above the private cap is refused");
Refused(() => Load(evidence with { MaximumUsd = .03m }), "a tariff that exceeds the total reservation is refused");
Refused(() => Load(evidence with { InputTokens = 65537 }), "oversized input qualification is refused");
Refused(() => Load(evidence with { Native = route with { Region = "us-west-2" } }), "wrong region is refused");
Refused(() => Load(evidence with { Native = route with { RequireInputTokenCount = true } }), "counter fallback is refused");
Refused(() => Load(evidence with { Native = route with { TimeoutSeconds = 31 } }), "duration above the current SQL cutoff is refused");
Refused(() => Load(evidence with { Native = route with { LocalInputAccounting = route.LocalInputAccounting! with
    { ExpiresAt = deadline.AddTicks(-1) } } }), "qualification expiring during the call is refused");
Check(route.LocalInputBound("other-model-revision", original, 32768, deadline) is null, "a different model revision is refused");
Check(route.LocalInputBound(revision, "\ud800", 32768, deadline) is null, "ill-formed UTF-16 is refused");
Check((route with { InputBytes = original.Length }).LocalInputBound(revision, original, 32768, deadline) is null,
    "escaped wire bytes cannot borrow prompt-only headroom");
var legacy = route with { OutputTokens = 1024, LocalInputAccounting = route.LocalInputAccounting! with
    { Mechanism = LocalTokenAccounting.Utf8Bound } };
Check(legacy.LocalInputBound(revision, original, 4096, deadline) is null &&
    ProviderPreventiveLimits.BedrockExposure(tariff, legacy, tariff.PriceVersion, 512, 512, .1m, deadline) is null,
    "legacy input and pricing ceilings remain in force");

var limits = SubscriptionInputLimits.Default;
foreach (var edit in new[] { "Proposed text", "Revised text \"quoted\" \u03bb" })
{
    var reviewer = JsonSerializer.Serialize(new { stage = "review-v3", task = instruction,
        source, proposedDiff = edit, conditions = "Include all required verification." });
    var payload = ProviderPreventiveLimits.LocalSubscriptionPayload("fixture-reviewer", reviewer, limits);
    Check(payload is not null && payload.Length > 5499 && payload.Length <= limits.MaximumSerializedBytes,
        $"synthetic reviewer request fits its separate serialized limit at {payload?.Length} bytes");
}

using var oldContent = JsonContent.Create(new { messages = new[] { new { role = "user", content = new[] { new { text = revise } } } },
    inferenceConfig = new { maxTokens = route.OutputTokens } });
var previousBytes = await oldContent.ReadAsByteArrayAsync();
using var transport = new OfflineConverse();
using var adapter = new BedrockConverseProvider(route.Region!, route.Model, route.InputBytes, route.OutputTokens,
    TimeSpan.FromSeconds(route.TimeoutSeconds), transport);
var result = await adapter.ExecuteAsync(ExecutionRequest.ForPureInference(revise, model, TimeSpan.FromSeconds(30)));
Check(result is { Status: ExecutionStatus.Succeeded, Usage.InputTokens: 2, Usage.OutputTokens: 1 } &&
    transport.Target == route.Endpoint && transport.Calls == 1 && transport.Body!.SequenceEqual(previousBytes),
    "the adapter sends the measured wire unchanged and preserves attributable usage");

void Refused(Func<QualifiedGateway> attempt, string label)
{
    try { _ = attempt(); }
    catch (InvalidDataException) { Check(true, label); return; }
    Check(false, label);
}

void Check(bool passed, string label)
{
    if (!passed) throw new InvalidOperationException(label);
    count++;
    Console.WriteLine("PASS " + label);
}
Console.WriteLine($"{count} private Qwen envelope checks passed.");


sealed class FixtureClock(DateTimeOffset instant) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => instant;
}

sealed class OfflineConverse : HttpMessageHandler
{
    public byte[]? Body { get; private set; }
    public Uri? Target { get; private set; }
    public int Calls { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++;
        Target = request.RequestUri;
        Body = await request.Content!.ReadAsByteArrayAsync(token);
        return new(HttpStatusCode.OK) { Content = new StringContent(
            """{"stopReason":"end_turn","usage":{"inputTokens":2,"outputTokens":1,"totalTokens":3},"output":{"message":{"role":"assistant","content":[{"text":"fixture"}]}}}""",
            System.Text.Encoding.UTF8, "application/json") };
    }
}
