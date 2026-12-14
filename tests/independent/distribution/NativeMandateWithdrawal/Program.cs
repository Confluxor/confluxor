using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

var scratch = OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetFullPath(Path.GetTempPath());
var root = Directory.CreateDirectory(Path.Combine(scratch, "confluxor-mandate-revocation-" + Guid.NewGuid().ToString("N")));
if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(root.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    var now = DateTimeOffset.UtcNow;
    var clock = new FixtureClock(now);
    foreach (var protocol in new[] { NativeInferenceRoute.Responses, NativeInferenceRoute.Converse })
    {
        var converse = protocol == NativeInferenceRoute.Converse;
        using var issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var native = new NativeInferenceRoute("effect-authority", protocol, "fixture-model-v1",
            converse ? "scoped-aws" : "api-key", 16_384, 4_096, 30, converse ? "us-east-1" : null);
        var fixture = QualifiedGatewayFixture.Write(Path.Combine(root.FullName, protocol), now, provider: native.Id, model: native.Model,
            change: document =>
            {
                document["version"] = 4;
                document["contract"] = "bounded-native-inference-v1";
                document["native"] = JsonSerializer.SerializeToNode(native, QualifiedGateway.Json);
                document["instrumentPublicKey"] = Convert.ToBase64String(issuer.ExportSubjectPublicKeyInfo());
            });
        var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, clock);
        var qualified = true;
        gateway.RequireModelQualification(() => qualified);
        await using var registry = new ProviderRegistry();
        gateway.Register(registry);
        var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "fixture-task", "fixture-revision");
        var request = ExecutionRequest.ForPureInference("Disposable fixture.", native.Model, TimeSpan.FromSeconds(5))
            with { AuthorityExpiresAt = now.AddSeconds(30) };
        // The production scheduler owns this internal accessor. The fixture exercises the adapter boundary.
        typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
        var grant = new MonetaryRouteAuthorisation(scope.Workspace, scope.Member, scope.WorkId, scope.Task, scope.Revision,
            gateway.Route, gateway.Funding, gateway.PriceVersion, new(0.25m, "USD"), now, now.AddSeconds(30));
        var limit = new MonetaryInvocationLimit(scope.Dispatch, grant, gateway.EvidenceDigest);
        var post = 0;
        var get = 0;
        var effects = 0;
        var fingerprint = string.Empty;
        var instrument = new string('B', 64);
        var provider = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities,
            () => new FixtureHandler(async (message, token) =>
            {
                if (message.Method == HttpMethod.Get && message.RequestUri == new Uri(gateway.Endpoint.AbsoluteUri + "/" + scope.Dispatch.ToString("D")))
                {
                    get++;
                    return Sign(new NativeInstrumentExecution.FinalCharge(1, "final-native-charge", fingerprint,
                        instrument, "metered", gateway.PriceVersion, "USD", 0m, true));
                }
                if (message.Method != HttpMethod.Post || message.RequestUri != gateway.Endpoint || ++post != 1)
                    throw new InvalidOperationException("Unexpected issuer operation.");
                var wire = await message.Content!.ReadAsByteArrayAsync(token);
                fingerprint = Convert.ToHexString(SHA256.HashData(wire));
                string credential = converse
                    ? JsonSerializer.Serialize(new { provider = native.Id, endpoint = native.Endpoint.AbsoluteUri,
                        identity = new BedrockSignedTransport.Credential("FIXTUREONLY", "local-test-secret", "local-session", now.AddSeconds(30)) })
                    : JsonSerializer.Serialize(new { provider = native.Id, endpoint = native.Endpoint.AbsoluteUri, model = native.Model,
                        authentication = native.Authentication, token = "local-test-token", expiresAt = now.AddSeconds(30) });
                var issued = Sign(new NativeInstrumentExecution.Mandate(1, "upstream-bounded-single-use", fingerprint,
                    instrument, now, now.AddSeconds(5), credential));
                qualified = false;
                return issued;
            }), () => fixture.Credential, _ => new FixtureHandler((_, _) =>
            {
                effects++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }));

        var result = await provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
        if (post != 1 || get != 1 || effects != 0 || result.Status != ExecutionStatus.PolicyUnavailable ||
            result.FinalResponse is not null || result.ChargeReceipt is not { } charge ||
            charge.Dispatch != scope.Dispatch || charge.Actual.Amount != 0)
            throw new InvalidOperationException($"Withdrawal fence failed for {protocol}: {result.Status}, posts={post}, lookups={get}, effects={effects}.");
        Console.WriteLine($"PASS {protocol}: withdrawal fenced native effect and preserved exact zero settlement lookup");

        HttpResponseMessage Sign<T>(T data)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(data, QualifiedGateway.Json);
            var envelope = new QualifiedGateway.Envelope(1, "ES256", payload, issuer.SignData(payload, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(envelope, QualifiedGateway.Json), Encoding.UTF8, "application/json") };
        }
    }
    Console.WriteLine("Native mandate withdrawal: 2 passed, 0 failed, 0 skipped.");
}
finally { root.Delete(recursive: true); }

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        send(request, cancellationToken);
}
