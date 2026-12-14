using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

var scratch = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath(),
    $"confluxor-native-debit-{Guid.NewGuid():N}");
var directory = OperatingSystem.IsWindows() ? Directory.CreateDirectory(scratch) :
    Directory.CreateDirectory(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    var now = DateTimeOffset.UtcNow;
    using var issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var foreignSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var route = new NativeInferenceRoute("fixture-gateway", NativeInferenceRoute.Responses,
        "fixture-model-v1", "api-key", 16_384, 4_096, 30);
    var fixture = QualifiedGatewayFixture.Write(directory.FullName, now, change: data =>
    {
        data["version"] = 4;
        data["contract"] = "bounded-native-inference-v1";
        data["native"] = JsonSerializer.SerializeToNode(route, QualifiedGateway.Json);
        data["instrumentPublicKey"] = Convert.ToBase64String(issuer.ExportSubjectPublicKeyInfo());
    });
    var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, new FixtureClock(now));
    await using var registry = new ProviderRegistry();
    gateway.Register(registry);

    var cases = new (string Name, Func<NativeInstrumentExecution.FinalCharge, NativeInstrumentExecution.FinalCharge> Debit,
        ECDsa Signer, bool Accept)[]
    {
        ("exact signed final debit attaches to the approved dispatch", charge => charge, issuer, true),
        ("signed debit for another instrument remains unattributed", charge => charge with { Instrument = new string('B', 64) }, issuer, false),
        ("signed debit using another price remains unattributed", charge => charge with { PriceVersion = "foreign-price" }, issuer, false),
        ("signed debit for another intent remains unattributed", charge => charge with { IntentSha256 = new string('C', 64) }, issuer, false),
        ("matching debit signed by a foreign key remains unattributed", charge => charge, foreignSigner, false),
    };

    foreach (var (name, debit, signer, accept) in cases)
    {
        var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "revision");
        var request = ExecutionRequest.ForPureInference("Synthetic native final debit check.", route.Model, TimeSpan.FromSeconds(3))
            with { AuthorityExpiresAt = now.AddSeconds(30) };
        typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
        var maximum = new MonetaryAmount(0.5m, "USD");
        var grant = new MonetaryRouteAuthorisation(scope.Workspace, scope.Member, scope.WorkId, scope.Task,
            scope.Revision, gateway.Route, gateway.Funding, gateway.PriceVersion, maximum, now, now.AddSeconds(30));
        var limit = new MonetaryInvocationLimit(scope.Dispatch, grant, gateway.EvidenceDigest);
        var order = new List<string>();
        const string instrument = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        const string nativeToken = "one-use-offline-fixture";
        var intentDigest = "";
        HttpMessageHandler Issuer() => new FixtureHandler(async (message, token) =>
        {
            Need(message.Headers.Authorization?.Parameter == "fixture", "Issuer credential was missing from its bound recipient.");
            if (message.Method == HttpMethod.Post && message.RequestUri == gateway.Endpoint)
            {
                order.Add("mandate");
                var bytes = await message.Content!.ReadAsByteArrayAsync(token);
                using var wire = JsonDocument.Parse(bytes);
                var intent = wire.RootElement;
                Need(intent.GetProperty("scope").GetProperty("dispatch").GetGuid() == scope.Dispatch &&
                    intent.GetProperty("priceVersion").GetString() == grant.PriceVersion &&
                    intent.GetProperty("maximum").GetDecimal() == grant.Maximum.Amount,
                    "Mandate did not carry the exact approved scope and price.");
                intentDigest = Convert.ToHexString(SHA256.HashData(bytes));
                var credential = JsonSerializer.Serialize(new { provider = route.Id, endpoint = route.Endpoint.AbsoluteUri,
                    model = route.Model, authentication = route.Authentication, token = nativeToken, expiresAt = now.AddSeconds(30) });
                return Sign(new NativeInstrumentExecution.Mandate(1, "upstream-bounded-single-use", intentDigest,
                    instrument, now, now.AddSeconds(3), credential), issuer);
            }

            Need(message.Method == HttpMethod.Get && message.RequestUri?.AbsoluteUri ==
                gateway.Endpoint.AbsoluteUri + "/" + scope.Dispatch.ToString("D") && message.Content is null,
                "Final debit lookup did not remain read-only and bound to the exact dispatch.");
            order.Add("lookup");
            return Sign(debit(new(1, "final-native-charge", intentDigest, instrument,
                "metered", gateway.PriceVersion, "USD", 0.25m, true)), signer);
        });

        HttpMessageHandler Native(Uri endpoint) => new FixtureHandler((message, _) =>
        {
            Need(endpoint == route.Endpoint && message.RequestUri == endpoint && message.Method == HttpMethod.Post &&
                message.Headers.Authorization?.Parameter == nativeToken, "Native effect left its exact route or instrument.");
            order.Add("effect");
            return Task.FromResult(Json(new { @object = "response", model = route.Model, status = "completed",
                output = new[] { new { type = "message", role = "assistant", status = "completed",
                    content = new[] { new { type = "output_text", text = "qualified result" } } } },
                usage = new { input_tokens = 5, output_tokens = 4, total_tokens = 9,
                    input_tokens_details = new { cached_tokens = 0 } } }));
        });

        var provider = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities,
            Issuer, () => fixture.Credential, Native);
        var result = await provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
        Need(order.SequenceEqual(["mandate", "effect", "lookup"]), "Expected one effect and one exact lookup, without retry.");
        Need(result.Usage is { InputTokens: 5, OutputTokens: 4 }, "Expected a completed upstream inference, even when settlement is uncertain.");
        if (accept)
        {
            Need(result.Status == ExecutionStatus.Succeeded && result.FinalResponse == "qualified result" &&
                result.ChargeReceipt == new MonetaryChargeReceipt(scope.Dispatch, grant.Funding, grant.PriceVersion, new(0.25m, "USD")),
                "The exact final debit did not produce an independently attributable charge and output.");
        }
        else
        {
            Need(result.Status == ExecutionStatus.InvalidOutput && result.ChargeReceipt is null && result.FinalResponse is null,
                "A mismatched debit produced attributable USD or usable output from an uncertain effect.");
        }
        Console.WriteLine("PASS " + name);
    }
    Console.WriteLine($"PASS V09.1 native final debit ({cases.Length} checks)");
}
finally
{
    directory.Delete(recursive: true);
}

static HttpResponseMessage Sign<T>(T payload, ECDsa signer)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, QualifiedGateway.Json);
    return Json(new QualifiedGateway.Envelope(1, "ES256", bytes, signer.SignData(bytes, HashAlgorithmName.SHA256,
        DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
}

static HttpResponseMessage Json<T>(T payload) => new(HttpStatusCode.OK)
{
    Content = new StringContent(JsonSerializer.Serialize(payload, QualifiedGateway.Json), Encoding.UTF8, "application/json")
};

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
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
