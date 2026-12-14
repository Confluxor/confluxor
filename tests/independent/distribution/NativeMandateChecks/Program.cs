using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Worker.Inference;

var directory = Directory.CreateTempSubdirectory("confluxor-native-mandate-");
try
{
    var now = DateTimeOffset.UtcNow;
    var clock = new FixtureClock(now);
    using var issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var route = new NativeInferenceRoute("fixture-gateway", NativeInferenceRoute.Responses,
        "fixture-model-v1", "api-key", 16_384, 4_096, 30);
    var fixture = QualifiedGatewayFixture.Write(directory.FullName, now, change: data =>
    {
        data["version"] = 4;
        data["contract"] = "bounded-native-inference-v1";
        data["native"] = JsonSerializer.SerializeToNode(route, QualifiedGateway.Json);
        data["instrumentPublicKey"] = Convert.ToBase64String(issuer.ExportSubjectPublicKeyInfo());
    });
    var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, clock);
    await using var registry = new ProviderRegistry();
    gateway.Register(registry);
    foreach (var scenario in new[] { "bounded", "changed-digest", "wrong-dispatch" })
    {
        var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "rev");
        var request = ExecutionRequest.ForPureInference("Synthetic native mandate check.", route.Model, TimeSpan.FromSeconds(3))
            with { AuthorityExpiresAt = now.AddSeconds(30) };
        // The adapter fixture supplies the scheduler's internal scope, as does the existing qualified gateway contract test.
        typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
        var maximum = new MonetaryAmount(0.25m, "USD");
        var grant = new MonetaryRouteAuthorisation(scope.Workspace, scope.Member, scope.WorkId, scope.Task,
            scope.Revision, gateway.Route, gateway.Funding, gateway.PriceVersion, maximum, now, now.AddSeconds(30));
        var limit = new MonetaryInvocationLimit(scenario == "wrong-dispatch" ? Guid.NewGuid() : scope.Dispatch, grant, gateway.EvidenceDigest);
        var issued = 0;
        var lookedUp = 0;
        var nativeRequests = 0;
        var provider = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities,
            () => new FixtureHandler(async (message, token) =>
            {
                if (message.Method == HttpMethod.Get)
                {
                    Require(message.RequestUri!.AbsolutePath.EndsWith("/" + scope.Dispatch.ToString("D"), StringComparison.Ordinal),
                        "Read-only lookup was not scoped to the exact dispatch");
                    lookedUp++;
                    return new HttpResponseMessage(HttpStatusCode.Accepted);
                }
                Require(message.Method == HttpMethod.Post && message.RequestUri == gateway.Endpoint,
                    "Issuer authorization left its qualified endpoint");
                issued++;
                var bytes = await message.Content!.ReadAsByteArrayAsync(token);
                using var document = JsonDocument.Parse(bytes);
                var mandate = document.RootElement;
                Require(mandate.GetProperty("maximumRequests").GetInt32() == 1 &&
                    mandate.GetProperty("maximumInputBytes").GetInt32() == 16_384 &&
                    mandate.GetProperty("maximumInputTokens").GetInt32() == 8_192 &&
                    mandate.GetProperty("maximumOutputTokens").GetInt32() == 4_096 &&
                    mandate.GetProperty("maximumOutputBytes").GetInt32() == 8_192 &&
                    mandate.GetProperty("maximum").GetDecimal() == maximum.Amount &&
                    mandate.GetProperty("scope").GetProperty("dispatch").GetGuid() == scope.Dispatch &&
                    mandate.GetProperty("promptSha256").GetString() ==
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Prompt))) &&
                    !mandate.TryGetProperty("prompt", out _), "Wire mandate was missing an exact budget or prompt/disclosure fence");

                var approvedBytes = bytes;
                if (scenario == "changed-digest")
                {
                    var changed = JsonNode.Parse(bytes)!.AsObject();
                    changed["maximumRequests"] = 2;
                    approvedBytes = Encoding.UTF8.GetBytes(changed.ToJsonString());
                }
                var credential = JsonSerializer.Serialize(new { provider = route.Id, endpoint = route.Endpoint.AbsoluteUri,
                    model = route.Model, authentication = route.Authentication, token = "single-use-fixture",
                    expiresAt = now.AddSeconds(30) });
                var payload = JsonSerializer.SerializeToUtf8Bytes(new NativeInstrumentExecution.Mandate(1,
                    "upstream-bounded-single-use", Convert.ToHexString(SHA256.HashData(approvedBytes)), new string('A', 64),
                    now, now.AddSeconds(3), credential), QualifiedGateway.Json);
                var envelope = new QualifiedGateway.Envelope(1, "ES256", payload, issuer.SignData(payload,
                    HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    JsonSerializer.Serialize(envelope, QualifiedGateway.Json), Encoding.UTF8, "application/json") };
            }), () => fixture.Credential, endpoint => new FixtureHandler((message, _) =>
            {
                Require(endpoint == route.Endpoint && message.RequestUri == endpoint &&
                    message.Headers.Authorization?.Parameter == "single-use-fixture",
                    "Single-use fixture credential left its bound native endpoint");
                nativeRequests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }));
        var result = await provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
        Require(result.ChargeReceipt is null && result.FinalResponse is null, "Unknown settlement produced confirmed usage or output");
        Require((issued, nativeRequests, lookedUp) == scenario switch
        {
            "bounded" => (1, 1, 1),
            "changed-digest" => (1, 0, 0),
            _ => (0, 0, 0),
        }, "Unexpected issuer, native request or lookup count for " + scenario);
        Console.WriteLine("PASS " + scenario);
    }
    Console.WriteLine("Native mandate wire checks: 3 passed, 0 failed, 0 skipped.");
}
finally { directory.Delete(recursive: true); }

static void Require(bool condition, string message)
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
