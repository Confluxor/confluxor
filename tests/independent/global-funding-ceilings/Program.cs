using Confluxor.Core;
using Confluxor.Core.Scheduling;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Confluxor.Core.Observability;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.Management;

int count = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new InvalidDataException(message);
    Console.WriteLine("PASS " + message);
    count++;
}
if (args is ["native", var lineage, var port] && int.TryParse(port, out var testPort))
{
    await NativeFunding.Run(lineage, testPort, Check);
    Console.WriteLine($"Native funding driver checks: {count} passed, 0 failed, 0 skipped.");
    return;
}
if (args.Length != 0) throw new ArgumentException("Unknown funding fixture mode.");
var root = Directory.CreateTempSubdirectory("managed-global-funding-");
var deployment = Guid.NewGuid(); var actor = Guid.NewGuid();
var grants = Path.Combine(root.FullName, "grants.json");
var store = new Store();
ManagementOperationalConfiguration Baseline() => ManagementOperationalConfiguration.Read(k => k switch
{
    "CONFLUXOR_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID" => deployment.ToString("D"),
    "CONFLUXOR_MANAGEMENT_DISABLED_PROVIDERS" => "external",
    _ => null
});
var baseline = Baseline();
var account = store.Row.Id;
using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
try
{
    var activeReceipt = InstallationGrantActivation.First;
    void Grant(bool allow)
    {
        var operations = allow ? new[] { "read", "manage" } : ["read"];
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, grants = operations.Select(s => new { principal = actor, operation = "installation.finance." + s }) });
        File.WriteAllBytes(grants + ".next", bytes);
        File.Move(grants + ".next", grants, true);
        activeReceipt = InstallationGrantActivation.Activate(grants, deployment, activeReceipt,
            Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
    }
    Grant(true);
    Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE", grants);
    var identity = new ManagementIdentity(new(new Links(actor), new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical),
        TimeProvider.System), [new IssuerAdapter()], "management");
    Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_FUNDING_CEILINGS", "managed");
    Console.WriteLine("Funding fixture: composing HTTP server");
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.Logging.ClearProviders();
    builder.WebHost.UseKestrel(o => { o.Limits.MaxRequestBodySize = 0; o.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    InstallationManagementApi.Map(app, identity, store, baseline, null, _ => Task.FromResult(true), _ => CryptoEvidence.VerifiedClassical, null, _ => null);
    using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    Console.WriteLine("Funding fixture: starting HTTP server");
    await app.StartAsync(startup.Token);
    Console.WriteLine("Funding fixture: server started");
    client.Timeout = TimeSpan.FromSeconds(10);
    client.BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    client.DefaultRequestHeaders.Authorization = new("Bearer", "admin");
    var prefix = "/api/v1/platform/finance";
    async Task<JsonElement> Read() => (await client.GetFromJsonAsync<JsonElement>(prefix)).GetProperty("accounts")[0];
    object Body(Guid op, long expected, string amount, Guid? id = null) => new { version = 1, operation = op, account = id ?? account, expectedVersion = expected, ceiling = amount };
    async Task<(int Code, JsonElement? Event)> Post(string action, object data)
    {
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(data));
        content.Headers.ContentType = new("application/json");
        using var reply = await client.PostAsync(prefix + "/ceiling", content);
        var bytes = await reply.Content.ReadAsByteArrayAsync();
        if (!reply.IsSuccessStatusCode && bytes.Length != 0) throw new InvalidDataException("Denied configuration details leaked.");
        return ((int)reply.StatusCode, bytes.Length == 0 ? null : JsonSerializer.Deserialize<JsonElement>(bytes));
    }
    var initial = await Read();
    Check(initial.GetProperty("managed").GetBoolean() && initial.GetProperty("version").GetInt64() == 0 &&
        initial.GetProperty("declaredCeiling").GetString() == "100", "global account exposes deployment baseline and owned overlay");
    var op = Guid.NewGuid(); var body = Body(op, 0, "25.50");
    var retainedLease = false;
    store.BeforeAppend = () =>
    {
        try { using var writer = InstallationGrantActivation.Hold(grants, writer: true); }
        catch (IOException) { retainedLease = true; return; }
        throw new InvalidDataException("Grant changed during accounting effect.");
    };
    Check((await Post("", body)).Code == 201 && retainedLease, "grant-locked positive lowering appends a single global event");
    Check((await Post("", Body(op, 0, "25.500"))).Code == 200 && store.Events.Count == 1, "equivalent decimal replay preserves the original receipt");
    Check((await Post("", Body(op, 0, "26"))).Code == 409, "same operation with different ceiling conflicts");
    var level = await Read();
    Check(level.GetProperty("version").GetInt64() == 1 && decimal.Parse(level.GetProperty("ceiling").GetString()!) == 25.5m &&
        level.GetProperty("consumed").GetString() == "5" && level.GetProperty("reserved").GetString() == "3", "current effective amount and liabilities reflected in account read");
    Check((await Post("", Body(Guid.NewGuid(), 1, "7.999999"))).Code == 422, "cannot lower below consumed plus outstanding reserve");
    Check((await Post("", Body(Guid.NewGuid(), 1, "100.000001"))).Code == 422, "cannot exceed external capacity");
    Check((await Post("", Body(Guid.NewGuid(), 1, "1e2"))).Code == 400 &&
        (await Post("", Body(Guid.NewGuid(), 1, "0.0000001"))).Code == 400, "nondecimal and excess scale rejected");
    Check((await Post("", Body(Guid.NewGuid(), 0, "20"))).Code == 409, "stale client conflict");
    Check((await Post("", Body(Guid.NewGuid(), 0, "20", Guid.NewGuid()))).Code == 404, "unknown account denied without details");
    store.BeforeAppend = null;
    var concurrent = await Task.WhenAll(Post("", Body(Guid.NewGuid(), 1, "40")), Post("", Body(Guid.NewGuid(), 1, "42")));
    Check(concurrent.Select(r => r.Code).Order().SequenceEqual([201, 409]) && store.Events.Count == 2, "concurrent edits have one winner at identical version");
    Grant(false);
    Check((await Post("", Body(Guid.NewGuid(), 2, "12"))).Code == 403 && store.Events.Count == 2, "withdrawn authority prevents financial mutation");
    Grant(true); store.Offline = true;
    Check((await Post("", Body(Guid.NewGuid(), 2, "12"))).Code == 503 && store.Events.Count == 2, "unavailable mandatory journal preserves financial state");
    SchedulerFunding.Run(Check);
    await WorkspaceFundingWaiters.Run(Check);
    await app.StopAsync();
    Console.WriteLine($"Global funding checks: {count} passed, 0 failed, 0 skipped.");
}
finally { Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE", null); Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_FUNDING_CEILINGS", null); root.Delete(true); }

sealed class Links(Guid actor) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == "fixture" && subject == "operator" ? new(actor, ApiIdentityKind.User) : null;
}
sealed class IssuerAdapter : IApiIssuerAdapter
{
    public string Issuer => "fixture";
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddSeconds(-1);
        return bearer == "admin" ? new(Issuer, "operator", "management", ["platform:finance:read", "platform:finance:manage"], now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical) : null;
    }
}
sealed class Store : IGovernanceDecisionJournal, IGlobalFundingReader, IGlobalFundingCeilings
{
    public GlobalFundingAccount Row = new(Guid.NewGuid(), ResourceKind.MonetarySpend, "USD", null, 100, 5, 3, null, null);
    public List<FundingCeilingReceipt> Events { get; } = [];
    public bool Offline { get; set; }
    public Action? BeforeAppend { get; set; }
    public Task<IReadOnlyList<GlobalFundingAccount>> ReadGlobalFundingAsync(Guid after, int limit, CancellationToken token)
    {
        lock (Events) return Task.FromResult<IReadOnlyList<GlobalFundingAccount>>([Row]);
    }
    public Task<FundingCeilingChange> SetCeilingAsync(Guid deployment, Guid actor, string grant, FundingCeilingCommand command, Func<bool> current, CancellationToken token)
    {
        lock (Events)
        {
            if (!current()) return Task.FromResult(new FundingCeilingChange(403));
            var result = GlobalFundingCeilings.Decide(deployment, actor, command, Row, Events.LastOrDefault(), Events.SingleOrDefault(e => e.Operation == command.Operation));
            if (result is { Status: 201, Receipt: { } accepted }) { BeforeAppend?.Invoke(); Events.Add(accepted); Row = Row with { Ceiling = accepted.Ceiling, Version = accepted.Version }; }
            return Task.FromResult(result);
        }
    }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution entry, SecurityDecision decision, CancellationToken token) =>
        Offline ? throw new IOException("Synthetic journal outage") : Task.CompletedTask;
}
