using System.Collections.Immutable;
using System.Reflection;
using Orchestrix.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

var admin = Guid.NewGuid();
var other = Guid.NewGuid();
var deployment = Guid.NewGuid();
var root = Directory.CreateTempSubdirectory("installation-reads-");
var grantPath = Path.Combine(root.FullName, "grants.json");
var journal = new Journal();
var count = 0;
try
{
    var revision = WriteGrants();
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grantPath);
    var config = ManagementOperationalConfiguration.Read(name => name.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal) ? deployment.ToString("D") : null);
    var identity = new ManagementIdentity(new(new Links(admin, other), new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [new FixtureIssuer()], "management");
    Console.WriteLine("installation-reads stage=compose");
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel();
    await using var app = builder.Build();
    var type = typeof(ManagementHost).Assembly.GetType("Orchestrix.Worker.Management.InstallationManagementApi", throwOnError: true)!;
    var map = type.GetMethod("Map", BindingFlags.NonPublic | BindingFlags.Static)!;
    Func<CancellationToken,Task<bool>> ready = _ => Task.FromResult(true);
    Func<HttpContext,CryptoEvidence> transport = _ => CryptoEvidence.VerifiedClassical;
    await using var registry = new ProviderRegistry();
    var descriptor = new ProviderCapabilities("fixture", ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty,
        CapabilitySupport.Unverified, CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown,
        CapabilitySupport.Unknown, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty);
    registry.Register(descriptor, false, _ => throw new InvalidOperationException("Inventory must not invoke a provider."));
    map.Invoke(null, [app, identity, journal, config, null, ready, transport, registry, (Func<string, string?>)(_ => null)]);
    Console.WriteLine("installation-reads stage=routes");
    var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
        .ToDictionary(route => route.RoutePattern.RawText!);

    async Task<string> Read(string path, string? token, int expected)
    {
        var c = new DefaultHttpContext { RequestServices = app.Services };
        if (token != null) c.Request.Headers.Authorization = "Bearer " + token;
        c.Request.Method = "GET";
        using var body = new MemoryStream();
        c.Response.Body = body;
        await routes["/api/v1/" + path].RequestDelegate!(c);
        if (c.Response.StatusCode != expected) throw new InvalidOperationException($"{path} expected {expected}, got {c.Response.StatusCode}");
        if (expected != 200 && body.Length != 0) throw new InvalidDataException("Denial disclosed a projection.");
        count++;
        return Encoding.UTF8.GetString(body.ToArray());
    }
    using var caps = JsonDocument.Parse(await Read("session/capabilities", "admin", 200));
    var grant = caps.RootElement.GetProperty("installationGrants").EnumerateArray().Single();
    if (grant.GetProperty("revision").GetString() != revision || grant.GetProperty("operation").GetString() != "installation.observability.read")
        throw new InvalidDataException("Grant revision is not bound to the trusted declaration.");
    using var health = JsonDocument.Parse(await Read("platform/observability", "admin", 200));
    if (health.RootElement.GetProperty("measurement").ValueKind != JsonValueKind.Null ||
        !health.RootElement.GetProperty("ready").GetBoolean() || health.RootElement.EnumerateObject().Count() != 3)
        throw new InvalidDataException("Wrong scope or fabricated measurement.");
    await Read("platform/configuration", "admin", 403);
    await Read("platform/providers", "admin", 403);
    await Read("platform/observability", "other", 403);
    await Read("platform/observability", "service", 401);
    await Read("platform/observability", "limited", 401);
    await Read("platform/observability", null, 401);
    journal.Interrupt = () => WriteGrants(false);
    await Read("platform/observability", "admin", 403);
    if (journal.Decisions[^1] is not {Outcome:GovernanceOutcome.Denied} last || last.Actor != admin || last.Deployment != deployment ||
        last.Request != journal.Decisions[^2].Request) throw new InvalidDataException("Missing correlated withdrawal evidence.");
    using var withdrawn = JsonDocument.Parse(await Read("session/capabilities", "admin", 200));
    if (withdrawn.RootElement.GetProperty("installationGrants").GetArrayLength() != 0) throw new InvalidDataException("Withdrawn grant restored.");
    WriteGrants();
    WriteGrants(true, "installation.providers.read");
    using var providers = JsonDocument.Parse(await Read("platform/providers", "admin", 200));
    var item = providers.RootElement.GetProperty("providers").EnumerateArray().Single();
    if (item.GetProperty("id").GetString() != "fixture" || item.GetProperty("enabled").GetBoolean() ||
        item.GetProperty("configuredModel").ValueKind != JsonValueKind.Null || item.GetProperty("modelDiscovery").GetString() != "Unverified")
        throw new InvalidDataException("Provider registration projection changed the source or fabricated a model.");
    WriteGrants();
    journal.Unavailable = true;
    await Read("platform/observability", "admin", 503);
    journal.Unavailable = false;
    File.WriteAllText(grantPath, "{");
    await Read("platform/observability", "admin", 503);
    Console.WriteLine($"Installation reads: {count} passed, 0 failed, 0 skipped.");
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(true);
}
string WriteGrants(bool enabled = true, string operation = "installation.observability.read")
{
    var operations = enabled ? new[] { operation } : [];
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version=1, deployment, grants=operations.Select(operation => new {principal=admin, operation}) });
    var temp = grantPath + ".new";
    File.WriteAllBytes(temp, bytes);
    File.Move(temp, grantPath, true);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}
sealed class Links(Guid admin, Guid other) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == "fixture" ? subject switch
    {
        "admin" or "limited" => new(admin, ApiIdentityKind.User),
        "service" => new(admin, ApiIdentityKind.Service),
        "other" => new(other, ApiIdentityKind.User),
        _ => null
    } : null;
}
sealed class FixtureIssuer : IApiIssuerAdapter
{
    public string Issuer => "fixture";
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer, bearer, "management", bearer == "limited" ? ["identity:read"] :
            ["identity:read", "platform:observe", "platform:configuration:read", "platform:providers:read"], now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}
sealed class Journal : IGovernanceDecisionJournal
{
    public List<GovernanceAttribution> Decisions { get; } = [];
    public Action? Interrupt { get; set; }
    public bool Unavailable { get; set; }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token)
    {
        if (Unavailable) throw new IOException("Synthetic journal unavailable.");
        Decisions.Add(decision);
        var callback = Interrupt;
        Interrupt = null;
        callback?.Invoke();
        return Task.CompletedTask;
    }
}
