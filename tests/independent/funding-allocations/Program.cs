using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

var directory = Directory.CreateTempSubdirectory("funding-allocation-");
try { await Run(directory.FullName); }
finally
{
    foreach (var variable in new[] { "ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE",
        "ORCHESTRIX_MANAGEMENT_FUNDING_ALLOCATIONS_FILE", "ORCHESTRIX_MANAGEMENT_FUNDING_ALLOCATIONS_SHA256" })
        Environment.SetEnvironmentVariable(variable, null);
    directory.Delete(recursive: true);
}

static async Task Run(string directory)
{
    using var duration = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var ct = duration.Token;
    var deployment = Guid.NewGuid();
    var actor = Guid.NewGuid();
    var first = Guid.NewGuid();
    var second = Guid.NewGuid();
    var foreign = Guid.NewGuid();
    var pool = new FundingAllocationPool(Guid.NewGuid(), ResourceKind.MonetarySpend, [first, second]);
    var store = new AllocationStore([first, second]);
    var issuer = new FixtureIdentity(actor);
    var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5),
        CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System), [issuer], "management");
    string Write(string path, object value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        File.WriteAllBytes(path, bytes);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
    var enrollment = Path.Combine(directory, "funding.json");
    var pin = Write(enrollment, new { version = 1, deployment, pools = new[] { pool } });
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_FUNDING_ALLOCATIONS_FILE", enrollment);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_FUNDING_ALLOCATIONS_SHA256", pin);
    var grants = Path.Combine(directory, "grants.json");
    var permission = new[] { InstallationManagementApi.AllocationRead, InstallationManagementApi.AllocationManage }
        .Select(operation => new { principal = actor, operation });
    var active = InstallationGrantActivation.Activate(grants, deployment, InstallationGrantActivation.First,
        Write(grants, new { version = 1, deployment, grants = permission }));
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grants);
    var config = ManagementOperationalConfiguration.Read(key => key.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    InstallationManagementApi.MapWithInfrastructure(app, identity, store, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, null, _ => null, null, null, null, null);
    await app.StartAsync(ct);
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
    { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    const string route = "/api/v1/configuration/installation/funding/metered";
    async Task<(int Status, string Body)> Call(object? body = null, string token = "operator", string address = route)
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, address);
        request.Headers.Authorization = new("Bearer", token);
        if (body != null)
        {
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
            request.Content.Headers.ContentType = new("application/json");
        }
        using var response = await http.SendAsync(request, ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }
    object Create(long expectedVersion, Guid to, string amount) =>
        new { version = 1, operation = Guid.NewGuid(), expectedVersion, action = "create", to, amount };
    object Transfer(long expectedVersion, Guid from, Guid to, string amount) =>
        new { version = 1, operation = Guid.NewGuid(), expectedVersion, action = "transfer", from, to, amount };
    object Reverse(long expectedVersion, long sourceVersion) =>
        new { version = 1, operation = Guid.NewGuid(), expectedVersion, action = "reverse", sourceVersion };
    var passed = 0;
    void Check(bool value, string label)
    {
        if (!value) throw new InvalidDataException(label);
        Console.WriteLine($"PASS {label}");
        passed++;
    }

    var exhausted = ReserveWithAllocation(first, actor, 29);
    var admitted = ReserveWithAllocation(first, actor, 30);
    Check(exhausted is { Status: SchedulingStatus.Deferred, RefusalScope: CapacityScope.Project } &&
        admitted is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Leased },
        "canonical scheduler cannot reserve through a workspace cap below the exact outstanding estimate");

    Check((await Call(token: "read-only")).Status == 200 &&
        (await Call(Create(0, first, "60"), "read-only")).Status == 401,
        "read-only scope cannot create allocation capacity");
    Check((await Call(Create(0, foreign, "25"))).Status == 404 &&
        (await Call(address: route.Replace("metered", "prepaid"))).Status == 404,
        "foreign workspaces and the other funding instrument are refused");

    var opening = Create(0, first, "60");
    Check((await Call(opening)).Status == 201 && (await Call(opening)).Status == 200 &&
        (await Call(Create(0, first, "60"))).Status == 409,
        "allocation creation is exact, idempotent and rejects stale operations");
    Check((await Call(Create(1, second, "41"))).Status == 422,
        "total allocations cannot exceed the effective enrolled ceiling");
    var competing = await Task.WhenAll(Call(Create(1, second, "39")), Call(Create(1, second, "40")));
    Check(competing.Select(response => response.Status).Order().SequenceEqual([201,409]),
        "same-version concurrent allocations have one winner");
    store.Hold(first, 21, 30);
    Check((await Call(Transfer(2, first, second, "10"))).Status == 422,
        "unknown held exposure and settled consumption both prevent a lower source ceiling");
    var prior = store.Balances[second].Limit;
    using var transport = new HttpClient(new Relay(http));
    var output = new StringWriter();
    var cli = new EngineerClient(transport, new Uri("https://management.invalid/"), output);
    cli.SignIn("operator");
    Check(await cli.ExecuteAsync(["platform", "allocation", "metered", "transfer", Guid.NewGuid().ToString("D"), "2",
        first.ToString("D"), second.ToString("D"), "5"], true, true, cancellationToken: ct) == 0 &&
        store.Balances[first] is { Limit: 55, Consumed: 21, Held: 30 } && store.Balances[second].Limit == prior + 5,
        "CLI redistributes only allocation capacity and preserves consumption and held exposure");
    store.Hold(second, prior, 1);
    Check((await Call(Reverse(3, 3))).Status == 422, "new exposure prevents reversal");
    store.Hold(second, 0, 0);
    Check((await Call(Reverse(3, 3))).Status == 201 && store.Balances[first].Limit == 60 &&
        store.Balances[second].Limit == prior && (await Call(Reverse(4, 3))).Status == 409,
        "authorized reversal restores exact caps and cannot be consumed twice");
    store.BeforeHandoff = () => store.Administrators.Clear();
    Check(await Call() == (404, ""), "membership withdrawal after read prevents exact payload delivery");
    store.Administrators.UnionWith([first, second]);
    InstallationGrantActivation.Activate(grants, deployment, active.ToString("D"),
        Write(grants, new { version = 1, deployment, grants = Array.Empty<object>() }));
    Check(await Call() == (404, ""), "installation allocation grant withdrawal prevents reads");
    Console.WriteLine($"Funding allocation checks: {passed} passed, 0 failed, 0 skipped.");
}

static SchedulingResult ReserveWithAllocation(Guid workspace, Guid actor, decimal limit)
{
    var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
    var usd = new ResourceKey(ResourceKind.MonetarySpend, "USD");
    var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
    var account = Guid.NewGuid();
    tx.BootstrapWorkspace(workspace, actor);
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, usd, 100));
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", usd, 80));
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 2));
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 2));
    tx.Configure(CapacityDefinition.WorkspaceFunding(account, workspace, usd, 100, 20));
    var work = new ScheduledWork(Guid.NewGuid(), "fixture", "task", null, "fixture", "v1",
        ExecutionFunding.MeteredMonetary, [new(usd, 10)], now);
    var inputs = new ScheduledStepInputs(new(1, "v1", "build", WorkflowMode.Build, [WorkflowBoundary.Dispatch], []),
        new(new(workspace.ToString("D"), work.TaskId, work.WorkVersion), actor, actor, []), work.Id.ToString("N"), [])
    {
        MembershipRevision = 1,
        RequireWorkspaceFundingAllowance = true
    };
    var snapshot = tx.Snapshot;
    tx = new SchedulingTransaction(snapshot with
    {
        Accounts = snapshot.Accounts.Select(item => item.Definition.Id == account ? item with { ManagedCeiling = limit } : item).ToImmutableArray(),
        Jobs = [new(work, ScheduledState.Queued, now, now, 0, 1, Governed: true)],
        Clarifications = [new(Guid.NewGuid(), work.Id, 1, ClarificationEventKind.Registered, now, actor, inputs, [])]
    }, now);
    return tx.Acquire(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(1));
}

sealed class FixtureIdentity(Guid actor) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "funding-allocation-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer && subject is "operator" or "read-only"
        ? new(actor, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        if (FindVerified(Issuer, token) == null) return null;
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer, token, "management",
            token == "read-only" ? [InstallationManagementApi.AllocationReadScope, "workspace:admin"] :
                [InstallationManagementApi.AllocationReadScope, InstallationManagementApi.AllocationManageScope, "workspace:admin"],
            now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class AllocationStore(IEnumerable<Guid> administrators) : IFundingAllocations, IWorkspaceResponseDelivery, IGovernanceDecisionJournal
{
    public HashSet<Guid> Administrators { get; } = [..administrators];
    public Dictionary<Guid, FundingAllocationBalance> Balances { get; } = new();
    private readonly Dictionary<Guid, FundingAllocationReceipt> operations = new();
    private readonly object gate = new();
    private FundingAllocationReceipt? latest;
    public Action? BeforeHandoff { get; set; }
    public void Hold(Guid workspace, decimal consumed, decimal held) => Balances[workspace] =
        Balances[workspace] with { Consumed = consumed, Held = held };
    public Task<FundingAllocationPage?> ReadFundingAllocationsAsync(Guid deployment, Guid actor, FundingAllocationPool pool,
        Func<bool> current, CancellationToken token) => Task.FromResult<FundingAllocationPage?>(current() ?
            new(pool.Account, pool.Resource, 100, latest?.Version ?? 0, DateTimeOffset.UtcNow, [.. Balances.Values], [.. Administrators], latest) : null);
    public Task<FundingAllocationResult> ChangeFundingAllocationsAsync(Guid deployment, Guid actor, string grant,
        FundingAllocationPool pool, FundingAllocationCommand command, Func<bool> current, CancellationToken token)
    {
        lock (gate)
        {
            if (!current()) return Task.FromResult(new FundingAllocationResult(403));
            var result = FundingAllocationPolicy.Decide(deployment, actor, pool, command, 100, [.. Balances.Values], latest,
                operations.GetValueOrDefault(command.Operation), Administrators);
            if (result is { Status: 201, Receipt: { } receipt })
            {
                latest = receipt;
                operations.Add(command.Operation, receipt);
                foreach (var row in receipt.Effects)
                {
                    var prior = Balances.GetValueOrDefault(row.Workspace) ?? new(row.Workspace, row.Account, 0, 0, 0);
                    Balances[row.Workspace] = prior with { Limit = row.After };
                }
            }
            return Task.FromResult(result);
        }
    }
    public async Task<SchedulingStatus> DeliverCheckedResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> authorize, Func<Func<bool>, CancellationToken, Task> write, CancellationToken ct)
    {
        BeforeHandoff?.Invoke(); BeforeHandoff = null;
        if (projection is not WorkspaceProjection.FundingAllocation expected) throw new InvalidOperationException();
        bool Current() => expected.Workspaces.All(Administrators.Contains) && authorize();
        if (!Current()) return SchedulingStatus.Denied;
        await write(Current, ct);
        return SchedulingStatus.Applied;
    }
    public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> authorize, Func<CancellationToken, Task> write, CancellationToken token) => throw new NotSupportedException();
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution entry, SecurityDecision decision, CancellationToken token) =>
        Task.CompletedTask;
}
