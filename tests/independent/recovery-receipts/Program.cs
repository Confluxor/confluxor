using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

var directory = Directory.CreateTempSubdirectory("recovery-receipts-");
try
{
    await ValidateAsync(directory.FullName);
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    directory.Delete(recursive: true);
}

static async Task ValidateAsync(string directory)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    var ct = timeout.Token;
    var deployment = Guid.NewGuid();
    var actor = Guid.NewGuid();
    var key = new RecoveryReceiptKey(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 20);
    var store = new Store(new(key, ScheduledState.Completed, DateTimeOffset.UtcNow));
    var issuer = new FixtureIdentity(actor);
    var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [issuer], "management");
    var path = Path.Combine(directory, "grants.json");
    string WriteGrant(bool allowed)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment,
            grants = allowed ? new[] { new { principal = actor, operation = InstallationManagementApi.RecoveryRead } } : [] });
        File.WriteAllBytes(path, bytes);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
    var active = InstallationGrantActivation.Activate(path, deployment, InstallationGrantActivation.First, WriteGrant(true));
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", path);
    var config = ManagementOperationalConfiguration.Read(name => name.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    await using var app = builder.Build();
    var service = new WorkspaceReconciliation(store, (_, _) => throw new InvalidOperationException("No execution reads authorized."),
        TimeProvider.System);
    InstallationManagementApi.MapWithInfrastructure(app, identity, store, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, null, _ => null, null, null, service, null);
    await app.StartAsync(ct);
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress =
        new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    async Task<(HttpStatusCode Status, string Body)> Get(RecoveryReceiptKey target, string bearer = "operator", string suffix = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, FormattableString.Invariant(
            $"/api/v1/platform/recovery/receipts?workspace={target.Workspace:D}&job={target.Job:D}&receipt={target.Receipt:D}&version={target.ExpectedVersion}{suffix}"));
        request.Headers.Authorization = new("Bearer", bearer);
        using var response = await http.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }
    var passed = 0;
    void Check(bool value, string label)
    {
        if (!value) throw new InvalidDataException(label);
        Console.WriteLine($"PASS {label}");
        passed++;
    }
    Check((await Get(key, "workspace-only")).Status == HttpStatusCode.Unauthorized &&
        (await Get(key, "installation-only")).Status == HttpStatusCode.Unauthorized,
        "separate installation and workspace scope required");
    Check((await Get(key, suffix: "&version=20")).Status == HttpStatusCode.BadRequest,
        "duplicates and override filters rejected");
    var known = await Get(key);
    var body = JsonSerializer.Deserialize<JsonElement>(known.Body);
    Check(known.Status == HttpStatusCode.OK && body.GetProperty("receipt").GetGuid() == key.Receipt &&
        body.GetProperty("expectedVersion").GetInt64() == key.ExpectedVersion &&
        body.GetProperty("state").GetString() == "Completed" && store.Handoffs == 1,
        "known receipt delivered once with its exact confirmed version");
    Check((await Get(key with { Workspace = Guid.NewGuid() })).Status == HttpStatusCode.NotFound &&
        (await Get(key with { Job = Guid.NewGuid() })).Status == HttpStatusCode.NotFound &&
        (await Get(key with { Receipt = Guid.NewGuid() })).Status == HttpStatusCode.NotFound &&
        (await Get(key with { ExpectedVersion = 19 })).Status == HttpStatusCode.NotFound &&
        store.Handoffs == 1, "wrong workspace, job, dispatch or version cannot retrieve a receipt");
    using var cliTransport = new HttpClient(new Relay(http));
    var output = new StringWriter();
    var cli = new EngineerClient(cliTransport, new Uri("https://management.invalid/"), output);
    cli.SignIn("operator");
    Check(await cli.ExecuteAsync(["platform", "recovery-receipt", key.Workspace.ToString("D"), key.Job.ToString("D"),
        key.Receipt.ToString("D"), "20"], true, true) == 0 &&
        JsonSerializer.Deserialize<JsonElement>(output.ToString()).GetProperty("data").GetProperty("receipt").GetGuid() == key.Receipt,
        "same canonical receipt is readable through the headless client");
    store.BeforeHandoff = () => store.WorkspaceAdmin = false;
    var revoked = await Get(key);
    Check(revoked == (HttpStatusCode.NotFound, "") && store.Handoffs == 2,
        "withdrawn workspace authority after projection prevents physical disclosure");
    store.WorkspaceAdmin = true;
    store.AfterRead = () => InstallationGrantActivation.Activate(path, deployment, active.ToString("D"), WriteGrant(false));
    var withdrawn = await Get(key);
    Check(withdrawn == (HttpStatusCode.NotFound, "") && store.Handoffs == 2 &&
        (await Get(key)).Status == HttpStatusCode.NotFound, "withdrawn installation activation prevents disclosure");
    Console.WriteLine($"Recovery receipt checks: {passed} passed, 0 failed, 0 skipped.");
}

sealed class FixtureIdentity(Guid actor) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "recovery-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == Issuer && subject == "user" ? new(actor, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        string[]? scopes = bearer switch
        {
            "operator" => [InstallationManagementApi.RecoveryScope, "workspace:admin"],
            "workspace-only" => ["workspace:admin"],
            "installation-only" => [InstallationManagementApi.RecoveryScope],
            _ => null
        };
        if (scopes == null) return null;
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer, "user", "management", [..scopes], now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class Store(RecoveryReceipt saved) : IRecoveryReceiptReader, IGovernanceDecisionJournal, IAtomicSchedulingStorage
{
    public int Handoffs { get; private set; }
    public bool WorkspaceAdmin { get; set; } = true;
    public Action? BeforeHandoff { get; set; }
    public Action? AfterRead { set => afterRead = value; }

    public Task<RecoveryReceipt?> ReadRecoveryReceiptAsync(Guid actor, RecoveryReceiptKey key, CancellationToken token)
    {
        var value = WorkspaceAdmin && key == saved.Key ? saved : null;
        Interlocked.Exchange(ref afterRead, null)?.Invoke();
        return Task.FromResult(value);
    }

    private Action? afterRead;

    public async Task<SchedulingStatus> DeliverCheckedResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> body,
        Func<bool> current, Func<Func<bool>, CancellationToken, Task> write, CancellationToken token)
    {
        BeforeHandoff?.Invoke();
        BeforeHandoff = null;
        if (projection is not WorkspaceProjection.TerminalRecovery target || target.Receipt != saved || !WorkspaceAdmin || !current()) return SchedulingStatus.Denied;
        Handoffs++;
        await write(() => WorkspaceAdmin && current(), token);
        return SchedulingStatus.Applied;
    }
    public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> body,
        Func<bool> current, Func<CancellationToken, Task> write, CancellationToken token) => throw new NotSupportedException();
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
        Task.CompletedTask;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token) => throw new NotSupportedException();
}
