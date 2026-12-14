using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

var location = OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath();
var root = Directory.CreateDirectory(Path.Combine(location, "confluxor-native-money-" + Guid.NewGuid().ToString("N")));
if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(root.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    var now = DateTimeOffset.UtcNow;
    var clock = new FixtureClock(now);
    foreach (var funding in new[] { "metered", "prepaid" })
    {
        using var issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var route = new NativeInferenceRoute("precision-fixture", NativeInferenceRoute.Responses, "fixture-model-v1",
            "api-key", 16_384, 4_096, 30, Funding: funding);
        var fixture = QualifiedGatewayFixture.Write(Path.Combine(root.FullName, funding), now, funding, route.Id, route.Model,
            data =>
            {
                data["version"] = 4;
                data["contract"] = "bounded-native-inference-v1";
                data["native"] = JsonSerializer.SerializeToNode(route, QualifiedGateway.Json);
                data["instrumentPublicKey"] = Convert.ToBase64String(issuer.ExportSubjectPublicKeyInfo());
            });
        var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, clock);
        await using var registry = new ProviderRegistry();
        gateway.Register(registry);
        foreach (var (ceiling, expectedRequests) in new[] { (0.000001m, 1), (0.0000011m, 0) })
        {
            var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                "fixture-task", "fixture-revision");
            var request = ExecutionRequest.ForPureInference("Fixture prompt.", route.Model, TimeSpan.FromSeconds(3))
                with { AuthorityExpiresAt = now.AddSeconds(30) };
            // Match the shipping adapter fixture's scheduler-bound request seam.
            typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
            var grant = new MonetaryRouteAuthorisation(scope.Workspace, scope.Member, scope.WorkId, scope.Task,
                scope.Revision, gateway.Route, gateway.Funding, gateway.PriceVersion, new(ceiling, "USD"),
                now, now.AddSeconds(30));
            var limit = new MonetaryInvocationLimit(scope.Dispatch, grant, gateway.EvidenceDigest);
            var calls = 0;
            var provider = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities,
                () => new FixtureHandler(async (message, token) =>
                {
                    calls++;
                    using var wire = JsonDocument.Parse(await message.Content!.ReadAsByteArrayAsync(token));
                    if (message.Method != HttpMethod.Post || message.RequestUri != gateway.Endpoint ||
                        wire.RootElement.GetProperty("maximum").GetDecimal() != ceiling)
                        throw new InvalidOperationException("The issuer did not receive the exact authorized ceiling.");
                    return new(HttpStatusCode.ServiceUnavailable);
                }), () => fixture.Credential, _ => throw new InvalidOperationException("Native effect attempted without an issuer mandate."));

            var result = await provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
            if (calls != expectedRequests || result.Status != ExecutionStatus.PolicyUnavailable ||
                result.ChargeReceipt is not null || result.FinalResponse is not null)
                throw new InvalidOperationException($"{funding}: expected {expectedRequests} issuer requests, observed {calls}.");
            Console.WriteLine($"PASS {funding}: {(expectedRequests == 1 ? "exact USD precision reaches only the issuer" : "fractional microdollar denied before issuer contact")}");
        }
    }
    Console.WriteLine("Native funding precision: 4 passed, 0 failed, 0 skipped.");
}
finally
{
    root.Delete(recursive: true);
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
