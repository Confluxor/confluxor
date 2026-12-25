using System.Collections.Immutable;
using System.Reflection;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Confluxor.Core.Observability;
using Confluxor.Worker.Management;

var admin = Guid.NewGuid();
var other = Guid.NewGuid();
var deployment = Guid.NewGuid();
var root = Directory.CreateTempSubdirectory("installation-reads-");
var grantPath = Path.Combine(root.FullName, "grants.json");
var journal = new Journal();
var count = 0;
var activeRevision = "";
var activeReceipt = "uninitialized";
var lastOperatorOutput = "";
int Operator(string expected, string approved)
{
    var start = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute=false, RedirectStandardOutput=true, RedirectStandardError=true };
    foreach (var arg in new[] { typeof(ManagementHost).Assembly.Location, "installation-grants", "activate", grantPath,
        deployment.ToString("D"), expected, approved }) start.ArgumentList.Add(arg);
    using var child = System.Diagnostics.Process.Start(start) ?? throw new IOException("Missing operator.");
    if (!child.WaitForExit(10000)) throw new TimeoutException("Operator deadline.");
    lastOperatorOutput = child.StandardOutput.ReadToEnd().Trim();
    return child.ExitCode;
}
try
{
    var revision = WriteGrants();
    Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE", grantPath);
    var config = ManagementOperationalConfiguration.Read(name => name.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal) ? deployment.ToString("D") : null);
    var identity = new ManagementIdentity(new(new Links(admin, other), new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [new FixtureIssuer()], "management");
    Console.WriteLine("installation-reads stage=compose");
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel();
    await using var app = builder.Build();
    var type = typeof(ManagementHost).Assembly.GetType("Confluxor.Worker.Management.InstallationManagementApi", throwOnError: true)!;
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
        .Where(route => route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") != false)
        .ToDictionary(route => route.RoutePattern.RawText!);

    async Task<string> Read(string path, string? token, int expected, string? query = null, MemoryStream? destination = null)
    {
        var c = new DefaultHttpContext { RequestServices = app.Services };
        if (token != null) c.Request.Headers.Authorization = "Bearer " + token;
        c.Request.Method = "GET";
        if (query != null) c.Request.QueryString = new QueryString(query);
        using var body = destination ?? new MemoryStream();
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
    WriteGrants(true, "installation.finance.read");
    await Read("platform/finance", "other", 403);
    await Read("platform/finance", "admin", 400, "?workspace=foreign");
    await Read("platform/finance", "admin", 400, "?limit=101");
    await Read("platform/finance", "admin", 400, "?limit=1&limit=2");
    using var accounts = JsonDocument.Parse(await Read("platform/finance", "admin", 200, "?limit=1"));
    var account = accounts.RootElement.GetProperty("accounts").EnumerateArray().Single();
    if (account.GetProperty("ceiling").GetString() != "123456789012345.678901" || account.GetProperty("reserved").GetString() != "0.000001" ||
        accounts.RootElement.GetProperty("nextAfter").GetGuid() != journal.First || journal.Reads != 1)
        throw new InvalidDataException("Monetary precision, bounds or cursor was lost.");
    using var end = JsonDocument.Parse(await Read("platform/finance", "admin", 200, $"?limit=1&after={journal.First}"));
    if (end.RootElement.GetProperty("nextAfter").ValueKind != JsonValueKind.Null ||
        end.RootElement.GetProperty("accounts")[0].GetProperty("currency").ValueKind != JsonValueKind.Null)
        throw new InvalidDataException("Monetary and nonmonetary resources must stay distinct.");
    WriteGrants();
    WriteGrants(true, "installation.governance.read");
    await Read("platform/governance", "other", 403);
    await Read("platform/governance", "admin", 400, "?actor=other");
    using var audit = JsonDocument.Parse(await Read("platform/governance", "admin", 200));
    var evidence = audit.RootElement.GetProperty("decisions").EnumerateArray().Single();
    if (evidence.GetProperty("outcome").GetString() != "Unconfirmed" || evidence.GetProperty("rule").GetString() != "DeploymentControls" ||
        evidence.EnumerateObject().Count() != 6 || audit.RootElement.GetProperty("source").GetString() != "retained-operational-events" ||
        journal.DeploymentRead != deployment) throw new InvalidDataException("Unscoped or misrepresented audit evidence.");
    WriteGrants();
    var firstReceipt = activeReceipt;
    WriteGrants(false);
    var nextReceipt = activeReceipt;
    WriteGrants();
    if (firstReceipt == activeReceipt || Operator(firstReceipt, activeRevision) == 0 ||
        Operator(nextReceipt, activeRevision) != 0 || lastOperatorOutput != activeReceipt)
        throw new InvalidDataException("Reactivated contents accepted stale authority or lost replay identity.");
    count += 3;
    var handoff = new HeldStream();
    var writing = Read("platform/observability", "admin", 200, destination:handoff);
    await handoff.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    try
    {
        if (Operator(activeReceipt, activeRevision) == 0 || journal.Decisions[^1].Outcome != GovernanceOutcome.Unconfirmed)
            throw new InvalidDataException("A concurrent operator acknowledged activation during actual response delivery.");
        count++;
    }
    finally { handoff.Release.SetResult(); }
    await writing;
    if (journal.Decisions[^1].Outcome != GovernanceOutcome.Resolved) throw new InvalidDataException("Server delivery lacked outcome.");
    count++;
    var leaseType = typeof(ManagementHost).Assembly.GetType("Confluxor.Worker.Management.InstallationGrantActivation", true)!;
    var hold = leaseType.GetMethod("Hold", BindingFlags.Static | BindingFlags.NonPublic)!;
    using ((IDisposable)hold.Invoke(null, [grantPath, false])!)
    {
        if (Operator(activeReceipt, activeRevision) == 0) throw new InvalidDataException("Another process acknowledged an activation during a delivery lease.");
        using var second = (IDisposable)hold.Invoke(null, [grantPath, false])!;
        count += 2;
    }
    if (Operator("uninitialized", activeRevision) == 0 || Operator(activeReceipt, new string('0',64)) == 0 ||
        Operator(activeReceipt, activeRevision) != 0) throw new InvalidDataException("Activation CAS failed.");
    count += 3;
    var original = File.ReadAllBytes(grantPath);
    File.WriteAllText(grantPath, JsonSerializer.Serialize(new { version=1, deployment, grants=Array.Empty<object>() }));
    await Read("platform/observability", "admin", 503);
    File.WriteAllBytes(grantPath, original);
    journal.Unavailable = true;
    await Read("platform/observability", "admin", 503);
    journal.Unavailable = false;
    File.WriteAllText(grantPath, "{");
    await Read("platform/observability", "admin", 503);
    Console.WriteLine($"Installation reads: {count} passed, 0 failed, 0 skipped.");
}
finally
{
    Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(true);
}
string WriteGrants(bool enabled = true, string operation = "installation.observability.read")
{
    var operations = enabled ? new[] { operation } : [];
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version=1, deployment, grants=operations.Select(operation => new {principal=admin, operation}) });
    var temp = grantPath + ".new";
    File.WriteAllBytes(temp, bytes);
    File.Move(temp, grantPath, true);
    var next = Convert.ToHexStringLower(SHA256.HashData(bytes));
    if (Operator(activeReceipt, next) != 0 || !Guid.TryParseExact(lastOperatorOutput, "D", out _)) throw new InvalidDataException("Trusted operator activation failed.");
    activeReceipt = lastOperatorOutput;
    return activeRevision = next;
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
            ["identity:read", "platform:observe", "platform:configuration:read", "platform:providers:read", "platform:finance:read", "platform:governance:read"], now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}
sealed class Journal : IGovernanceDecisionJournal, IGlobalFundingReader, IInstallationAuditReader
{
    public List<GovernanceAttribution> Decisions { get; } = [];
    public Guid First { get; } = new("11111111-0000-0000-0000-000000000001");
    public int Reads { get; private set; }
    public Guid? DeploymentRead { get; private set; }
    public Task<IReadOnlyList<InstallationAuditEvent>> ReadInstallationAuditAsync(Guid deployment, int maximumRows, CancellationToken token)
    {
        if (maximumRows != 101) throw new InvalidDataException("Unbounded audit projection.");
        DeploymentRead = deployment;
        return Task.FromResult<IReadOnlyList<InstallationAuditEvent>>([new(Guid.NewGuid(), GovernanceRule.DeploymentControls,
            GovernanceOutcome.Unconfirmed, DateTimeOffset.UnixEpoch, null, null)]);
    }
    public Task<IReadOnlyList<GlobalFundingAccount>> ReadGlobalFundingAsync(Guid after, int limit, CancellationToken token)
    {
        Reads++;
        if (limit != 2) throw new InvalidDataException("Wrong accounting page bound.");
        GlobalFundingAccount[] all = [new(First, ResourceKind.MonetarySpend, "USD", null, 123456789012345.678901m, 4m, 0.000001m, null, null),
            new(new("22222222-0000-0000-0000-000000000002"), ResourceKind.UsageCredits, null, null, 5m, 1m, 2m, null, null)];
        return Task.FromResult<IReadOnlyList<GlobalFundingAccount>>(all.Where(x => x.Id.CompareTo(after) > 0).Take(limit).ToArray());
    }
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


sealed class HeldStream : MemoryStream
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        Started.SetResult();
        await Release.Task.WaitAsync(token);
        await base.WriteAsync(buffer, token);
    }
}
