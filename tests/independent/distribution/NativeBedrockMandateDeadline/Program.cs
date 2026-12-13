using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

if (OperatingSystem.IsWindows()) return 2;
var baseDirectory = OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetFullPath(Path.GetTempPath());
var root = Directory.CreateDirectory(Path.Combine(baseDirectory, "confluxor-bedrock-deadline-" + Guid.NewGuid().ToString("N")),
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    var now = DateTimeOffset.UtcNow;
    var route = new NativeInferenceRoute("fixture-gateway", NativeInferenceRoute.Converse, "fixture-model-v1",
        "scoped-aws", 16_384, 4_096, 30, "us-east-1");
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var fixture = QualifiedGatewayFixture.Write(root.FullName, now, change: data =>
    {
        data["version"] = 4;
        data["contract"] = "bounded-native-inference-v1";
        data["native"] = JsonSerializer.SerializeToNode(route, QualifiedGateway.Json);
        data["instrumentPublicKey"] = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
    });
    var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, new FixtureClock(now));
    await using var registry = new ProviderRegistry();
    gateway.Register(registry);
    var deadline = now.AddSeconds(5);
    foreach (var (name, expires, permitted) in new[]
    {
        ("exact mandate deadline", deadline, true),
        ("credential valid beyond the mandate but below the route maximum", deadline.AddSeconds(1), true),
        ("credential expires before the mandate deadline", deadline.AddMilliseconds(-1), false),
    })
    {
        var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "fixture-task", "fixture-revision");
        var request = ExecutionRequest.ForPureInference("Synthetic bounded Bedrock invocation.", route.Model, TimeSpan.FromSeconds(5))
            with { AuthorityExpiresAt = deadline };
        typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
        var authorization = new MonetaryRouteAuthorisation(scope.Workspace, scope.Member, scope.WorkId, scope.Task, scope.Revision,
            gateway.Route, gateway.Funding, gateway.PriceVersion, new(0.5m, "USD"), now, deadline);
        var limit = new MonetaryInvocationLimit(scope.Dispatch, authorization, gateway.EvidenceDigest);
        int mandates = 0, effects = 0, lookups = 0;
        string fingerprint = "";
        var instrument = new string('A', 64);
        var provider = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities,
            () => new FixtureHandler(async (message, token) =>
            {
                if (message.Method == HttpMethod.Post && message.RequestUri == gateway.Endpoint)
                {
                    mandates++;
                    var bytes = await message.Content!.ReadAsByteArrayAsync(token);
                    using var body = JsonDocument.Parse(bytes);
                    Check(body.RootElement.GetProperty("deadline").GetDateTimeOffset() == deadline, "Issuer deadline differs");
                    fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
                    var credential = JsonSerializer.Serialize(new { provider = route.Id, endpoint = route.Endpoint.AbsoluteUri,
                        identity = new BedrockSignedTransport.Credential("EXAMPLEACCESS", "fixture-secret", "fixture-session", expires) }, QualifiedGateway.Json);
                    return Sign(new NativeInstrumentExecution.Mandate(1, "upstream-bounded-single-use", fingerprint,
                        instrument, now, deadline, credential));
                }
                Check(message.Method == HttpMethod.Get && message.Content is null &&
                    message.RequestUri == NativeInstrumentExecution.FinalChargeUri(gateway.Endpoint, scope.Dispatch), "Lookup escaped dispatch");
                lookups++;
                return Sign(new NativeInstrumentExecution.FinalCharge(1, "final-native-charge", fingerprint, instrument,
                    "metered", gateway.PriceVersion, "USD", permitted && effects == 1 ? 0.1m : 0, true));
            }), () => fixture.Credential, endpoint => new FixtureHandler((message, _) =>
            {
                Check(endpoint == route.Endpoint && message.RequestUri == endpoint && message.Method == HttpMethod.Post &&
                    message.Headers.Contains("x-amz-security-token"), "Unexpected signed native destination or credential");
                effects++;
                return Task.FromResult(Json(new { output = new { message = new { role = "assistant",
                    content = new[] { new { text = "qualified result" } } } }, stopReason = "end_turn",
                    usage = new { inputTokens = 5, outputTokens = 4, totalTokens = 9 } }));
            }));
        var result = await provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
        Check(mandates == 1 && lookups == 1 && effects == (permitted ? 1 : 0) &&
            result.ChargeReceipt == new MonetaryChargeReceipt(scope.Dispatch, authorization.Funding, authorization.PriceVersion,
                new(permitted ? 0.1m : 0, "USD")) &&
            (permitted ? result is { Status: ExecutionStatus.Succeeded, FinalResponse: "qualified result" }
                       : result.FinalResponse is null), $"{name}: effects={effects}, status={result.Status}");
        Console.WriteLine("PASS " + name);
    }
    Console.WriteLine("Native Bedrock mandate deadline: 3 passed, 0 failed, 0 skipped.");

    HttpResponseMessage Sign<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
        return Json(new QualifiedGateway.Envelope(1, "ES256", bytes, signer.SignData(bytes, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }
}
finally { root.Delete(recursive: true); }
return 0;


static void Check(bool valid, string message)
{
    if (!valid) throw new InvalidOperationException(message);
}

static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK)
{
    Content = new StringContent(JsonSerializer.Serialize(value, QualifiedGateway.Json), Encoding.UTF8, "application/json")
};
sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        send(request, cancellationToken);
}
