using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

var path = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath(),
    "confluxor-native-ceiling-" + Guid.NewGuid().ToString("N"));
var scratch = OperatingSystem.IsWindows() ? Directory.CreateDirectory(path) :
    Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    var now = DateTimeOffset.UtcNow;
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var route = new NativeInferenceRoute("fixture-gateway", NativeInferenceRoute.Responses, "fixture-model-v1",
        "api-key", 16_384, 4_096, 30);
    var fixture = QualifiedGatewayFixture.Write(scratch.FullName, now, change: evidence =>
    {
        evidence["version"] = 4;
        evidence["contract"] = "bounded-native-inference-v1";
        evidence["native"] = JsonSerializer.SerializeToNode(route, QualifiedGateway.Json);
        evidence["instrumentPublicKey"] = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
    });
    var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, new FixtureClock(now));
    await using var registry = new ProviderRegistry();
    gateway.Register(registry);
    const decimal ceiling = 0.5m;
    var cases = new (string Name, decimal Amount, bool Final, decimal? Attributable, bool Usable)[]
    {
        ("exact ceiling permits candidate and confirms actual charge", 0.500000m, true, 0.5m, true),
        ("signed overrun retains the actual charge and withholds candidate", 0.500001m, true, 0.500001m, false),
        ("sub-microdollar receipt remains uncertain and withholds candidate", 0.4999999m, true, null, false),
        ("nonterminal receipt remains uncertain and withholds candidate", 0.25m, false, null, false),
    };
    foreach (var test in cases)
    {
        var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "fixture-task", "fixture-revision");
        var request = ExecutionRequest.ForPureInference("Synthetic accounting-only request.", route.Model, TimeSpan.FromSeconds(3))
            with { AuthorityExpiresAt = now.AddSeconds(30) };
        typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
        var approval = new MonetaryRouteAuthorisation(scope.Workspace, scope.Member, scope.WorkId, scope.Task, scope.Revision,
            gateway.Route, gateway.Funding, gateway.PriceVersion, new(ceiling, "USD"), now, now.AddSeconds(30));
        var limit = new MonetaryInvocationLimit(scope.Dispatch, approval, gateway.EvidenceDigest);
        var order = new List<string>();
        var fingerprint = "";
        var instrument = new string('A', 64);
        const string token = "single-use-offline-fixture";
        var provider = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities,
            () => new FixtureHandler(async (message, ct) =>
            {
                if (message.Method == HttpMethod.Post && message.RequestUri == gateway.Endpoint)
                {
                    order.Add("mandate");
                    var bytes = await message.Content!.ReadAsByteArrayAsync(ct);
                    using var wire = JsonDocument.Parse(bytes);
                    Check(wire.RootElement.GetProperty("maximum").GetDecimal() == ceiling &&
                        wire.RootElement.GetProperty("scope").GetProperty("dispatch").GetGuid() == scope.Dispatch,
                        "The signed mandate request changed its exact funded dispatch.");
                    fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
                    var credential = JsonSerializer.Serialize(new { provider = route.Id, endpoint = route.Endpoint.AbsoluteUri,
                        model = route.Model, authentication = route.Authentication, token, expiresAt = now.AddSeconds(30) });
                    return Sign(new NativeInstrumentExecution.Mandate(1, "upstream-bounded-single-use", fingerprint,
                        instrument, now, now.AddSeconds(3), credential));
                }
                Check(message.Method == HttpMethod.Get && message.Content is null &&
                    message.RequestUri == NativeInstrumentExecution.FinalChargeUri(gateway.Endpoint, scope.Dispatch),
                    "Settlement must be a read of the exact dispatch.");
                order.Add("lookup");
                return Sign(new NativeInstrumentExecution.FinalCharge(1, "final-native-charge", fingerprint, instrument,
                    "metered", gateway.PriceVersion, "USD", test.Amount, test.Final));
            }), () => fixture.Credential, endpoint => new FixtureHandler((message, _) =>
            {
                Check(endpoint == route.Endpoint && message.RequestUri == endpoint && message.Method == HttpMethod.Post &&
                    message.Headers.Authorization?.Parameter == token, "Unexpected native destination or credential.");
                order.Add("effect");
                return Task.FromResult(Json(new { @object = "response", model = route.Model, status = "completed",
                    output = new[] { new { type = "message", role = "assistant", status = "completed",
                        content = new[] { new { type = "output_text", text = "candidate" } } } },
                    usage = new { input_tokens = 5, output_tokens = 4, total_tokens = 9, input_tokens_details = new { cached_tokens = 0 } } }));
            }));
        var result = await provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
        var expected = test.Attributable is { } amount ?
            new MonetaryChargeReceipt(scope.Dispatch, approval.Funding, approval.PriceVersion, new(amount, "USD")) : null;
        Check(order.SequenceEqual(["mandate", "effect", "lookup"]) &&
            result.Usage is { InputTokens: 5, OutputTokens: 4 } && result.ChargeReceipt == expected &&
            (test.Usable ? result is { Status: ExecutionStatus.Succeeded, FinalResponse: "candidate" }
                         : result is { Status: ExecutionStatus.InvalidOutput, FinalResponse: null }), test.Name);
        Console.WriteLine($"PASS {test.Name}");
    }
    Console.WriteLine("Native final accounting boundary: 4 passed, 0 failed, 0 skipped.");

    HttpResponseMessage Sign<T>(T payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, QualifiedGateway.Json);
        return Json(new QualifiedGateway.Envelope(1, "ES256", bytes, signer.SignData(bytes, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }
}
finally { scratch.Delete(recursive: true); }

static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK)
{
    Content = new StringContent(JsonSerializer.Serialize(value, QualifiedGateway.Json), Encoding.UTF8, "application/json")
};

static void Check(bool valid, string message)
{
    if (!valid) throw new InvalidOperationException(message);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        send(request, cancellationToken);
}
