using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

if (args is ["native", var lineage, var port])
{
    await NativeWorkspaceLists.Run(lineage, int.Parse(port));
    return;
}
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var store = new ListStore();
await using var fixture = await ListFixture.Start(store, deadline.Token);
var count = 0;
var first = fixture.Runs.Min();
var second = fixture.Runs.Max();
var taskRuns = $"/backlog/{fixture.TaskId:D}/runs";
var mappings = $"/work-sources/{fixture.Source.Connection:D}/mappings?container=fixture";
Check(First(await fixture.Get("/runs?limit=1"), "id") == first &&
    First(await fixture.Get(taskRuns + $"?after={first:D}&limit=1"), "id") == second,
    "workspace and task runs retain cursor, page size and wire identity");
Check(First(await fixture.Get("/questions?limit=1"), "run") == first &&
    First(await fixture.Get($"/questions?after={first:D}&limit=1"), "run") == second &&
    store.Last is WorkspaceProjection.SchedulerResource.Questions { Until: not null },
    "scoped query pages preserve question cursor, version and source expiry");
Check(await fixture.Get("/questions", "other") == (200, "[]") &&
    await fixture.Get(taskRuns, "other") == (404, ""),
    "unassigned workspace member receives no private question or task run");
Check(First(await fixture.Get("/work-sources?limit=1", "admin"), "connection") == fixture.Source.Connection &&
    await fixture.Get($"/work-sources?afterConnection={fixture.Source.Connection:D}&afterContainer=fixture", "admin") == (200, "[]"),
    "source list preserves its connection/container cursor and JSON identity");
using (var page = JsonDocument.Parse((await fixture.Get(mappings + "&afterAccount=first&limit=1", "admin")).Body))
    Check(page.RootElement.GetArrayLength() == 1 && page.RootElement[0].GetProperty("account").GetString() == "owner" &&
        store.Last is WorkspaceProjection.SchedulerResource.Mappings { AfterAccount: "first", Limit: 1 },
        "ordinal mapping cursor preserves exact account and page size");
Check(await fixture.Get(mappings) == (404, "") &&
    await fixture.Get("/work-sources?limit=101") == (404, "") &&
    await fixture.Get("/work-sources?limit=101", "admin") == (400, "") &&
    await fixture.Get("/questions?limit=101") == (400, ""),
    "invalid pages preserve access masking and the authorized bad-request response");

store.BeforeWrite = () => store.Advance();
Check(await fixture.Get("/runs") == (409, "") && await fixture.Get("/questions") == (409, "") &&
    await fixture.Get("/work-sources", "admin") == (409, "") && await fixture.Get(mappings, "admin") == (409, ""),
    "an intervening scheduler revision suppresses all selected private pages");
store.BeforeWrite = () => store.Time = store.Time.AddHours(2);
Check(await fixture.Get("/runs") == (404, "") && await fixture.Get("/questions") == (200, "[]"),
    "run handoff stops at source expiry and a later question query omits expired rows");
store.Time = store.InitialTime;
Check(await fixture.Get("/questions") == (404, ""), "selected question page stops at source expiry before writing");
store.Time = store.InitialTime;
store.BeforeWrite = null;

foreach (var (path, bearer, label) in new[]
{
    ("/runs", "member", "run list"),
    ("/questions", "member", "question list"),
    ("/work-sources", "admin", "source list"),
    (mappings, "admin", "mapping list")
})
{
    var completed = store.Handoffs;
    var raw = await fixture.WithdrawAtStart(path, bearer, deadline.Token);
    var separator = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
    Check(!fixture.TransportCurrent && (separator < 0 || raw.Length == separator + 4) && store.Handoffs == completed,
        $"Kestrel transport withdrawal prevents {label} body");
    fixture.TransportCurrent = true;
}
store.BeforeWrite = () => store.TransactAsync(tx => tx.ChangeMembership(fixture.Workspace, fixture.Admin,
    fixture.Member, 2, MembershipChange.Disable)).GetAwaiter().GetResult();
Check(await fixture.Get("/runs") == (404, "") && await fixture.Get("/questions") == (404, ""),
    "late membership withdrawal prevents staged and subsequent private pages");
Console.WriteLine($"Workspace private lists checks: {count} passed, 0 failed, 0 skipped.");

void Check(bool condition, string name)
{
    if (!condition) throw new InvalidDataException(name);
    ++count;
    Console.WriteLine("PASS " + name);
}

static Guid First((int, string) response, string property)
{
    if (response.Item1 != 200) throw new InvalidDataException("Fixture expected a successful list.");
    using var page = JsonDocument.Parse(response.Item2);
    if (page.RootElement.GetArrayLength() != 1) throw new InvalidDataException("Fixture expected exactly one row.");
    return page.RootElement[0].GetProperty(property).GetGuid();
}

sealed class ListFixture(WebApplication app, HttpClient client, ListIdentity identity, Guid workspace, WorkSourceKey source,
    Guid task, ImmutableArray<Guid> runs) : IAsyncDisposable
{
    internal Guid Workspace { get; } = workspace;
    internal WorkSourceKey Source { get; } = source;
    internal Guid TaskId { get; } = task;
    internal Guid Admin => identity.Admin;
    internal Guid Member => identity.Member;
    internal ImmutableArray<Guid> Runs { get; } = runs;
    internal bool TransportCurrent { get; set; } = true;

    internal static async Task<ListFixture> Start(IAtomicSchedulingStorage storage, CancellationToken token)
    {
        var issuer = new ListIdentity();
        var workspace = Guid.NewGuid();
        var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
        var now = DateTimeOffset.UtcNow;
        var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
        var (task, authority) = await storage.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, issuer.Admin);
            foreach (var member in new[] { issuer.Member, issuer.Other })
            {
                tx.ChangeMembership(workspace, issuer.Admin, member, 0, MembershipChange.Invite);
                tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept);
            }
            tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromHours(1), [issuer.Member, issuer.Other])]);
            tx.ApplyWorkSourcePage(source, issuer.Admin, 0, new([new("issue", "LIST-1", "https://fixture.invalid/list",
                now, now, "v1", "Synthetic question", null, "open", ["owner"])]), now, null);
            tx.SetSourceMapping(source, issuer.Admin, "first", issuer.Other, tx.ReadWorkSource(source, issuer.Admin)!.Version);
            tx.SetSourceMapping(source, issuer.Admin, "owner", issuer.Member, tx.ReadWorkSource(source, issuer.Admin)!.Version);
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 10));
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 10));
            var taskId = tx.ReadBacklog(workspace, issuer.Member, Guid.Empty, 10)!.Value.Single().Id;
            return (taskId, tx.ResolveBacklogAuthority(workspace, taskId, issuer.Member)!);
        }, token);
        var scheduling = new DurableScheduling(storage);
        var runs = ImmutableArray.Create(Guid.NewGuid(), Guid.NewGuid());
        var definition = new StepInputDefinition(1, "v1", "analyze", WorkflowMode.Analyze,
            Enum.GetValues<WorkflowBoundary>().ToImmutableArray(),
            [new("scope", "Include active rows?", TimeSpan.FromHours(1), [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes", "no"])]);
        var inputs = new ScheduledStepInputs(definition, authority, "fixture", [])
        { UsageQuote = new("fixture-v1", now, now.AddHours(1), 0, true) };
        foreach (var run in runs)
            if ((await scheduling.EnqueueWorkspaceAsync(new(run, "fixture", task.ToString("D"), null, "fixture", authority.Scope.Revision,
                ExecutionFunding.Local, [new(concurrency, 1)], now), inputs, token)).Job is not { State: ScheduledState.AwaitingClarification })
                throw new InvalidDataException("Synthetic question seed failed.");

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };
        var fixture = new ListFixture(app, http, issuer, workspace, source, task, runs);
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.ContainsKey("Fixture-Cutoff"))
                context.Response.OnStarting(() => { fixture.TransportCurrent = false; return Task.CompletedTask; });
            await next(context);
        });
        var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
            CryptoRequirement.Classical), TimeProvider.System), [issuer], ListIdentity.Resource);
        WorkspaceClientApi.Map(app, storage, identity, _ => fixture.TransportCurrent ? CryptoEvidence.VerifiedClassical : CryptoEvidence.Unverified);
        await app.StartAsync(token);
        http.BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        return fixture;
    }

    internal async Task<(int Code, string Body)> Get(string path, string bearer = "member")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/workspaces/{Workspace:D}" + path);
        request.Headers.Authorization = new("Bearer", bearer);
        using var response = await client.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    internal async Task<string> WithdrawAtStart(string path, string bearer, CancellationToken token)
    {
        var origin = client.BaseAddress!;
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, origin.Port, token);
        await using var stream = socket.GetStream();
        var request = $"GET /api/v1/workspaces/{Workspace:D}{path} HTTP/1.1\r\nHost: {origin.Authority}\r\n" +
            $"Authorization: Bearer {bearer}\r\nFixture-Cutoff: yes\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(request), token);
        using var wire = new MemoryStream();
        try { await stream.CopyToAsync(wire, token); }
        catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
        return Encoding.UTF8.GetString(wire.ToArray());
    }

    public async ValueTask DisposeAsync()
    {
        client.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
    }
}

sealed class ListIdentity : IApiIdentityLinks, IApiIssuerAdapter
{
    internal const string Resource = "synthetic-workspace-client";
    private readonly DateTimeOffset issuedAt = DateTimeOffset.UtcNow;
    internal Guid Admin { get; } = Guid.NewGuid();
    internal Guid Member { get; } = Guid.NewGuid();
    internal Guid Other { get; } = Guid.NewGuid();
    public string Issuer => "fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer
        ? subject switch
        {
            "admin" => new(Admin, ApiIdentityKind.User),
            "member" => new(Member, ApiIdentityKind.User),
            "other" => new(Other, ApiIdentityKind.User),
            _ => null
        }
        : null;

    public VerifiedApiToken? VerifyAccessToken(string bearer) => new(Issuer, bearer, Resource,
        ["workflow:run", "workspace:admin", "question:read"], issuedAt, issuedAt, issuedAt.AddMinutes(4), CryptoEvidence.VerifiedClassical);
}

sealed class ListStore : IAtomicSchedulingStorage, IWorkspaceQuestionPageReader, IWorkspaceResourceObservations, IWorkspaceResponseDelivery
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    private long version;
    internal DateTimeOffset InitialTime { get; } = DateTimeOffset.UtcNow;
    private DateTimeOffset? time;
    internal DateTimeOffset Time { get => time ?? InitialTime; set => time = value; }
    internal int Handoffs { get; private set; }
    internal WorkspaceProjection.SchedulerResource? Last { get; private set; }
    internal Action? BeforeWrite { get; set; }
    private SchedulingTransaction Current() => SchedulingTransaction.ReadAtCurrentTime(snapshot, new ListClock(Time));
    internal void Advance() => version++;

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
    {
        var tx = Current();
        var result = transition(tx);
        snapshot = tx.Snapshot;
        Advance();
        return Task.FromResult(result);
    }

    public Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(
        Func<SchedulingTransaction, WorkspaceResourceValue<T>?> project, CancellationToken token) =>
        Task.FromResult(new WorkspaceResourceObservation<T>(version, project(Current())));

    public Task<WorkspaceResourceObservation<ImmutableArray<ClarificationEvent>>> ObserveQuestionPageAsync(
        Guid workspace, Guid actor, Guid after, int limit, CancellationToken token) => ObserveWorkspaceResourceAsync(tx =>
    {
        if (!tx.IsActiveMember(workspace, actor)) return null;
        var page = tx.Snapshot.Clarifications.Where(row => row.Kind == ClarificationEventKind.Registered && row.JobId.CompareTo(after) > 0)
            .Select(row => tx.ReadQuestion(row.JobId, row.Inputs.Authority.Scope, actor)).OfType<ClarificationEvent>()
            .OrderBy(row => row.JobId).Take(limit).ToImmutableArray();
        var until = page.Select(row => tx.BacklogSourceFreshUntil(workspace, Guid.Parse(row.Inputs.Authority.Scope.Task))).Min();
        return new WorkspaceResourceValue<ImmutableArray<ClarificationEvent>>(page, until);
    }, token);

    public Task<ImmutableArray<ClarificationEvent>?> ReadQuestionsAsync(Guid workspace, Guid actor, Guid after, int limit, CancellationToken token) =>
        throw new InvalidOperationException("Stock handoff must call the observed question page.");
    public Task<WorkspaceRunEvidence?> ReadRunStatusAsync(Guid workspace, Guid task, Guid actor, Guid run, CancellationToken token) =>
        throw new NotSupportedException();

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> bytes,
        Func<bool> current, Func<CancellationToken, Task> beginWrite, CancellationToken token)
    {
        BeforeWrite?.Invoke();
        var (workspace, admin) = projection switch
        {
            WorkspaceProjection.SchedulerResource.Runs runs => (runs.Workspace, false),
            WorkspaceProjection.SchedulerResource.Questions questions => (questions.Workspace, false),
            WorkspaceProjection.SchedulerResource.Sources sources => (sources.Workspace, true),
            WorkspaceProjection.SchedulerResource.Mappings mappings => (mappings.Key.Workspace, true),
            _ => throw new InvalidDataException("Unexpected list projection.")
        };
        if (!current() || Current().FindMembership(workspace, actor) is not { Status: MembershipStatus.Active } member ||
            admin && member.Role != WorkspaceRole.Administrator || !projection.WithinValidity(Time, TimeSpan.Zero))
            return SchedulingStatus.Denied;
        if (projection is not WorkspaceProjection.SchedulerResource selected || selected.SchedulerVersion != version)
            return SchedulingStatus.Conflict;
        await beginWrite(token);
        Last = selected;
        Handoffs++;
        return SchedulingStatus.Applied;
    }
}

sealed class ListClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
