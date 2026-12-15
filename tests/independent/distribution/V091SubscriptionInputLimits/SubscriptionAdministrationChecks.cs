using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

internal static class SubscriptionAdministrationChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        if (OperatingSystem.IsWindows() || !OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException();
        var deployment = Guid.NewGuid();
        var admin = Guid.NewGuid();
        const string model = "gpt-6.2-sol";
        const string path = "/api/v1/platform/provider-configuration/input-limits";
        var directory = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, "diagnostics", "v02", $"subscription-admin-{Guid.NewGuid():N}"),
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var prior = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE");
        try
        {
            var grants = Path.Combine(directory.FullName, "grants.json");
            var grantBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, deployment,
                grants = new[] { "installation.providers.read", "installation.engineering.read", "installation.providers.configure" }
                    .Select(operation => new { principal = admin, operation })
            });
            File.WriteAllBytes(grants, grantBytes);
            InstallationGrantActivation.Activate(grants, deployment, InstallationGrantActivation.First,
                Convert.ToHexStringLower(SHA256.HashData(grantBytes)));
            Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE", grants);
            var fixture = QualifiedGatewayFixture.Write(directory.FullName, DateTimeOffset.UtcNow, "subscription", model: model, change: document =>
            {
                document["outputTokens"] = 1024;
                document["subscriptionInputLimits"] = JsonSerializer.SerializeToNode(SubscriptionInputLimits.Default, QualifiedGateway.Json);
            });
            var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey);
            await using var registry = new ProviderRegistry();
            gateway.Register(registry, null, new FileEngineeringCandidateStore(directory.FullName));
            var capabilities = registry.ListEnabled().Single().Capabilities;
            var issuer = new FixtureIssuer(admin);
            var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
                CryptoRequirement.Classical), TimeProvider.System), [issuer], "management");
            var settings = ManagementOperationalConfiguration.Read(key => key == "CONFLUXOR_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID"
                ? deployment.ToString("D") : null);
            var store = new FixtureStore();
            var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
            builder.Services.AddRouting();
            builder.WebHost.UseKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
            await using var app = builder.Build();
            InstallationManagementApi.MapWithInfrastructure(app, identity, store, settings, null, _ => Task.FromResult(true),
                _ => CryptoEvidence.VerifiedClassical, registry, _ => model, null, null, null, null,
                qualifiedRoute: id => id == gateway.Route.ProviderId ? gateway : null);
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(address) };
            async Task<(HttpStatusCode Status, JsonElement Body)> Send(string bearer = "admin", object? body = null)
            {
                using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
                request.Headers.Authorization = new("Bearer", bearer);
                if (body is not null)
                {
                    request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
                    request.Content.Headers.ContentType = new("application/json");
                }
                using var response = await http.SendAsync(request);
                var bytes = await response.Content.ReadAsByteArrayAsync();
                return (response.StatusCode, bytes.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(bytes));
            }
            object Update(Guid operation, long expectedRevision, int maximumWords, int maximumSerializedBytes = 16384) =>
                new { version = 1, operation, expectedRevision, provider = gateway.Route.ProviderId, maximumWords, maximumSerializedBytes };
            var first = Guid.NewGuid();
            var baseline = await Send();
            check(baseline.Status == HttpStatusCode.OK &&
                baseline.Body.GetProperty("routes")[0].GetProperty("maximumWords").GetInt32() == 2000, "authorized route default read");
            check((await Send("viewer", Update(first, 0, 4))).Status == HttpStatusCode.Unauthorized && store.Changes.Count == 0,
                "ordinary provider viewer cannot set a limit");
            check((await Send(body: Update(first, 0, 0))).Status == HttpStatusCode.BadRequest && store.Changes.Count == 0,
                "server rejects invalid limits before the persistence call");
            var changed = await Send(body: Update(first, 0, 4));
            check(changed.Status == HttpStatusCode.OK && changed.Body.GetProperty("revision").GetInt64() == 1 &&
                changed.Body.GetProperty("routes")[0].GetProperty("source").GetString() == "route", "authorized limit is auditable as route configuration");
            check((await Send(body: Update(Guid.NewGuid(), 1, 2))).Status == HttpStatusCode.OK &&
                (await Send(body: Update(first, 0, 4))).Body.GetProperty("routes")[0].GetProperty("maximumWords").GetInt32() == 4 &&
                (await Send()).Body.GetProperty("routes")[0].GetProperty("maximumWords").GetInt32() == 2,
                "exact replay returns historical revision and latest read still uses current revision");

            int calls = 0;
            var adapter = new GatewayInferenceProvider(gateway, capabilities, () => new Handler(async (message, token) =>
            {
                calls++;
                var wire = await message.Content!.ReadAsByteArrayAsync(token);
                var call = JsonSerializer.Deserialize<GatewayInferenceProvider.Invocation>(wire, QualifiedGateway.Json)!;
                if (call.MaximumInputTokens is not null || call.LocalSubscriptionInputLimits != new SubscriptionInputLimits(2, 16384) ||
                    call.UpstreamRequestSha256 != Convert.ToHexString(SHA256.HashData(OpenAiResponsesProvider.SubscriptionPayload(model, "one two"))))
                    throw new InvalidOperationException("Upstream digest differed.");
                var receipt = new GatewayInferenceProvider.Receipt(2, call.Scope.Dispatch, Convert.ToHexString(SHA256.HashData(wire)),
                    model, "subscription", gateway.PriceVersion, "USD", 0, "ok", 9000, 0, null, 1, null, 0);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(receipt, options: QualifiedGateway.Json) };
            }), () => fixture.Credential)
            {
                Deployment = deployment, InputLimits = store, ExclusiveDispatch = new(directory.FullName, TimeProvider.System)
            };
            var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), admin, Guid.NewGuid(), "test", "test");
            ExecutionRequest Request(string prompt, ScheduledProviderScope value)
            {
                var request = ExecutionRequest.ForPureInference(prompt, model, TimeSpan.FromSeconds(3)) with
                    { AuthorityExpiresAt = DateTimeOffset.UtcNow.AddSeconds(10) };
                typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, value);
                return request;
            }
            var refused = await adapter.ExecuteAsync(Request("one two three", scope));
            check(refused.Status == ExecutionStatus.PolicyUnavailable && calls == 0, "configured limit refuses complete payload before dispatch");
            var accepted = await adapter.ExecuteAsync(Request("one two", scope));
            check(accepted.Status == ExecutionStatus.Succeeded && accepted.Usage?.InputTokens == 9000 && calls == 1,
                "configured exact boundary dispatches once and records observed tokens without a token ceiling");
            var retry = await adapter.ExecuteAsync(Request("one two", scope with { Dispatch = Guid.NewGuid() }));
            check(retry.Status != ExecutionStatus.Succeeded && calls == 1, "fresh dispatch ID cannot replay the same subscription work");
        }
        finally
        {
            Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE", prior);
            directory.Delete(true);
        }
    }

    private sealed class FixtureIssuer(Guid id) : IApiIdentityLinks, IApiIssuerAdapter
    {
        public string Issuer => "subscription-input-fixture";
        public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer && subject == "operator"
            ? new(id, ApiIdentityKind.User) : null;
        public VerifiedApiToken? VerifyAccessToken(string token)
        {
            var now = DateTimeOffset.UtcNow.AddSeconds(-1);
            if (token is not ("viewer" or "admin")) return null;
            return new(Issuer, "operator", "management", token == "admin"
                ? ["platform:providers:read", "platform:engineering:read", "platform:providers:configure"]
                : ["platform:providers:read"], now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
        }
    }

    private sealed class FixtureStore : ISubscriptionInputLimitConfiguration, IGovernanceDecisionJournal
    {
        public List<SubscriptionInputLimitChange> Changes { get; } = [];
        public Task<SubscriptionInputLimitState> ReadSubscriptionInputLimitsAsync(Guid deployment, CancellationToken token,
            long? throughRevision = null)
        {
            var changes = Changes.Take((int)(throughRevision ?? Changes.Count)).ToArray();
            return Task.FromResult(new SubscriptionInputLimitState(changes.Length,
                changes.GroupBy(change => change.Provider).Select(group =>
                    new SubscriptionInputCeiling(group.Key, group.Last().Limits)).ToArray()));
        }

        public async Task<SubscriptionInputLimits> ResolveSubscriptionInputLimitsAsync(Guid deployment, Guid workspace,
            string provider, SubscriptionInputLimits baseline, CancellationToken token) =>
            (await ReadSubscriptionInputLimitsAsync(deployment, token)).Ceilings.SingleOrDefault(item => item.Provider == provider)?.Limits ?? baseline;

        public Task<int> ChangeSubscriptionInputLimitsAsync(Guid deployment, Guid actor, string grantRevision,
            SubscriptionInputLimitChange change, Func<bool> current, CancellationToken token)
        {
            if (!current()) return Task.FromResult(403);
            if (Changes.Contains(change)) return Task.FromResult(200);
            if (change.ExpectedRevision != Changes.Count) return Task.FromResult(409);
            Changes.Add(change);
            return Task.FromResult(200);
        }

        public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
            Task.CompletedTask;
    }
}

internal sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
