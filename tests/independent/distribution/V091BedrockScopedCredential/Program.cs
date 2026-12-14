using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

if (OperatingSystem.IsWindows()) return 77;
var baseDirectory = OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetFullPath(Path.GetTempPath());
var directory = Directory.CreateDirectory(Path.Combine(baseDirectory, $"confluxor-scoped-bedrock-{Guid.NewGuid():N}"),
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    var now = DateTimeOffset.UtcNow;
    var deadline = now.AddSeconds(5);
    var route = new NativeInferenceRoute("fixture-gateway", NativeInferenceRoute.Converse, "fixture-model-v1",
        "scoped-aws", 16384, 4096, 30, "us-east-1");
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var fixture = QualifiedGatewayFixture.Write(directory.FullName, now, change: data =>
    {
        data["version"] = 4;
        data["contract"] = "bounded-native-inference-v1";
        data["native"] = JsonSerializer.SerializeToNode(route, QualifiedGateway.Json);
        data["instrumentPublicKey"] = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
    });
    var clock = new FixtureClock(now);
    var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, clock);
    await using var registry = new ProviderRegistry();
    gateway.Register(registry);
    var permittedCredential = new BedrockSignedTransport.Credential("EXAMPLEACCESS", "fixture-secret", "fixture-session", deadline);
    var cases = new (string Name, BedrockSignedTransport.Credential Credential, bool Permitted)[]
    {
        ("signed mandate cannot authorize ambient static credentials", permittedCredential with { SessionToken = null, Expiration = null }, false),
        ("a claimed expiry does not turn an access key into a session credential", permittedCredential with { SessionToken = null }, false),
        ("a session token without a verified expiry cannot sign", permittedCredential with { Expiration = null }, false),
        ("a complete session credential may sign through the exact mandate deadline", permittedCredential, true)
    };
    foreach (var (name, credential, permitted) in cases)
    {
        var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "fixture-task", "fixture-revision");
        var request = ExecutionRequest.ForPureInference("Disposable synthetic prompt.", route.Model, TimeSpan.FromSeconds(5))
            with { AuthorityExpiresAt = deadline };
        typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
        var authorization = new MonetaryRouteAuthorisation(scope.Workspace, scope.Member, scope.WorkId, scope.Task, scope.Revision,
            gateway.Route, gateway.Funding, gateway.PriceVersion, new(0.5m, "USD"), now, deadline);
        var limit = new MonetaryInvocationLimit(scope.Dispatch, authorization, gateway.EvidenceDigest);
        const decimal charge = 0.125m;
        int mandates = 0, nativeRequests = 0, reads = 0;
        string? intent = null;
        string instrument = new('A', 64);
        var provider = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities,
            () => new FixtureHandler(async (message, token) =>
            {
                if (message.Method == HttpMethod.Post && message.RequestUri == gateway.Endpoint)
                {
                    mandates++;
                    intent = Convert.ToHexString(SHA256.HashData(await message.Content!.ReadAsByteArrayAsync(token)));
                    return Sign(new NativeInstrumentExecution.Mandate(1, "upstream-bounded-single-use", intent,
                        instrument, now, deadline, Mounted(credential)));
                }
                Check(message.Method == HttpMethod.Get && message.Content is null &&
                    message.RequestUri == NativeInstrumentExecution.FinalChargeUri(gateway.Endpoint, scope.Dispatch), "exact scoped final read");
                reads++;
                return Sign(new NativeInstrumentExecution.FinalCharge(1, "final-native-charge", intent!, instrument,
                    "metered", gateway.PriceVersion, "USD", nativeRequests == 1 ? charge : 0, true));
            }), () => fixture.Credential, endpoint => new FixtureHandler((message, _) =>
            {
                nativeRequests++;
                Check(message.Method == HttpMethod.Post && endpoint == route.Endpoint && message.RequestUri == endpoint,
                    "exact upstream destination");
                var sessionHeader = message.Headers.TryGetValues("x-amz-security-token", out var values) ? values.Single() : null;
                Check(sessionHeader == credential.SessionToken, "SigV4 session header differed from the exact credential");
                return Task.FromResult(Json(new { output = new { message = new { role = "assistant",
                    content = new[] { new { text = "synthetic result" } } } }, stopReason = "end_turn",
                    usage = new { inputTokens = 5, outputTokens = 4, totalTokens = 9 } }));
            }));
        var observed = await provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
        Check(mandates == 1 && reads == 1 && nativeRequests == (permitted ? 1 : 0) &&
            observed.ChargeReceipt?.Actual.Amount == (permitted ? charge : 0) &&
            (permitted ? observed.Status == ExecutionStatus.Succeeded && observed.FinalResponse == "synthetic result"
                       : observed.Status == ExecutionStatus.AuthenticationUnavailable && observed.FinalResponse is null),
            $"{name}: expected native requests {(permitted ? 1 : 0)}, observed {nativeRequests}, result {observed.Status}");
        Console.WriteLine("PASS " + name);
    }

    var standalone = 0;
    using var client = new HttpClient(new BedrockSignedTransport(route, clock,
        variable => variable == route.CredentialVariable
            ? Mounted(permittedCredential with { SessionToken = null, Expiration = null }) : null,
        endpoint => new FixtureHandler((message, _) =>
        {
            Check(endpoint == route.Endpoint && message.RequestUri == endpoint &&
                message.Headers.TryGetValues("Authorization", out var headers) &&
                headers.Single().StartsWith("AWS4-HMAC-SHA256 Credential=EXAMPLEACCESS/", StringComparison.Ordinal) &&
                !message.Headers.Contains("x-amz-security-token"), "standalone static signer remains scoped");
            standalone++;
            return Task.FromResult(Json(new { }));
        })));
    using var response = await client.PostAsync(route.Endpoint, new StringContent("{}", Encoding.UTF8, "application/json"));
    Check(response.StatusCode == HttpStatusCode.OK && standalone == 1, "standalone static credential contract");
    Console.WriteLine("PASS standalone mounted static credential behavior remains scoped");
    Console.WriteLine("V09.1 Bedrock scoped credentials: 5 passed, 0 failed, 0 skipped.");

    string Mounted(BedrockSignedTransport.Credential credential) =>
        JsonSerializer.Serialize(new { provider = route.Id, endpoint = route.Endpoint.AbsoluteUri, identity = credential }, QualifiedGateway.Json);

    HttpResponseMessage Sign<T>(T value)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
        return Json(new QualifiedGateway.Envelope(1, "ES256", body, signer.SignData(body, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }
}
finally { directory.Delete(recursive: true); }
return 0;

static HttpResponseMessage Json<T>(T body) => new(HttpStatusCode.OK)
{
    Content = new StringContent(JsonSerializer.Serialize(body, QualifiedGateway.Json), Encoding.UTF8, "application/json")
};

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token) => send(message, token);
}
