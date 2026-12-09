using System.Collections.Immutable;
using Microsoft.AspNetCore.Routing;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

var workspace = Guid.NewGuid();
var actor = Guid.NewGuid();
var principal = new Principal(actor);
var identity = new ManagementIdentity(new ScopedApiIdentity(principal,
    new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System), [principal], "fixture-api");
var store = new ReportStore();
await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, actor));
var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
builder.WebHost.UseKestrel();
builder.Services.AddRouting();
await using var app = builder.Build();
var legacy = new RetryableStore(store);
WorkspaceObservabilityApi.MapViews(app, args is ["--legacy-dashboard"] ? legacy : store, store, null, identity, _ => CryptoEvidence.VerifiedClassical);
var checks = 0;
if (args is ["--legacy-dashboard"])
{
    var response = await Get("execution");
    Check(response is { Status: 503, Length: 0 }, "A retryable-only dashboard store refuses disclosure");
    Check(legacy.Transitions == 0, "The HTTP handoff never enters a replayable callback");
    Console.WriteLine($"Legacy dashboard checks: {checks} passed, 0 failed, 0 skipped.");
    return;
}
foreach (var view in new[] { "runs", "execution", "self-financial" })
{
    principal.Current = true;
    Check((await Get(view)).Status == 200, "Current authorized view " + view);
    store.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
    store.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var pending = Get(view);
    await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
    principal.Current = false;
    store.Pause.SetResult();
    var denied = await pending;
    Check(denied is { Status: 404, Length: 0 }, "Suppress complete response following identity withdrawal " + view);
    store.Pause = null;
}
var grant = new OperationalDisclosure(workspace, actor, "run", "?after=0", [new(Guid.NewGuid(), Guid.NewGuid(), "v1")]);
Check(grant.Valid && grant.ResourceDigest() != (grant with { Runs = [grant.Runs[0] with { Revision = "v2" }] }).ResourceDigest(), "Exact returned revision sealed");
Check(!(grant with { View = "financial" }).Valid, "Aggregate cannot acquire authority through a personal run target");
if (args is ["--incident-scopes"])
{
    var digests = new HashSet<string>();
    foreach (var view in new[] {"incident-notifications","incident-policies","incident-policy-versions","incidents","incident-history"})
    {
        var claim = grant with { View = view, Query = "", Runs = [] };
        Check(claim.Valid && claim.RequiresAdministrator && !(claim with { Runs=grant.Runs }).Valid &&
            digests.Add(claim.ResourceDigest()), $"Distinct active administrator boundary for {view}");
    }
    var wireType = typeof(ManagementHost).Assembly.GetType("Orchestrix.Worker.Management.OperationalPolicyWire",throwOnError:true)!;
    var wire = (System.Text.Json.Serialization.JsonSerializerContext)wireType.GetProperty("Default")!.GetValue(null)!;
    var sample = new OperationalIncident(Guid.NewGuid(), 4, 2, DateTimeOffset.UnixEpoch, null, "Open", 1, null, 0, "InsufficientEvidence");
    var payload = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(ImmutableArray.Create(sample),
        typeof(ImmutableArray<OperationalIncident>), wire);
    using var parsed = System.Text.Json.JsonDocument.Parse(payload);
    var emitted = parsed.RootElement[0];
    Check(emitted.GetProperty("rule").GetGuid() == sample.Rule && emitted.GetProperty("revision").GetInt64()==4 &&
        emitted.GetProperty("observedValue").ValueKind==System.Text.Json.JsonValueKind.Null, "Actual incident wire preserves missing observations and exact revision");
    var cursor = grant with { View="incident-policy-versions", Runs=[], Query="rule/4" };
    Check(cursor.ResourceDigest() != (cursor with { Query="rule/5" }).ResourceDigest(), "Incident history cursor is part of the sealed resource");
}
var phaseLog = new List<GovernanceOutcome>();
var flush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var underGrant = false;
var deny = false;
var handoffs = 0;
var completed = 0;
async Task<bool> Mediate(GovernanceOutcome stage, Func<CancellationToken,Task>? handoff)
{
    phaseLog.Add(stage);
    if (stage == GovernanceOutcome.Allowed && deny) return false;
    underGrant = true;
    try { if (handoff != null) await handoff(default); } finally { underGrant = false; }
    return true;
}
Task Write(CancellationToken token)
{
    if (!underGrant || !phaseLog.SequenceEqual([GovernanceOutcome.Unconfirmed,GovernanceOutcome.Allowed]))
        throw new InvalidOperationException("Missing current grant or committed intent.");
    handoffs++; began.TrySetResult(); return flush.Task;
}
Task Complete() { completed++; return Task.CompletedTask; }
var send = OperationalResponseDelivery.RunAsync(Mediate,Write,Complete);
await began.Task.WaitAsync(TimeSpan.FromSeconds(3));
Check(!send.IsCompleted && underGrant && completed==0,"Pending local handoff keeps the grant and retains uncertainty");
flush.SetResult();
Check(await send && completed==1,"Local write completion recorded only after successful flush");
phaseLog.Clear(); deny=true;
Check(!await OperationalResponseDelivery.RunAsync(Mediate,Write,Complete) && handoffs==1 && completed==1,
    "Withdrawal after intent suppresses the write and completion");
phaseLog.Clear(); deny=false;
try
{
    await OperationalResponseDelivery.RunAsync(Mediate,_=>Task.FromException(new IOException("fixture transport interrupted")),Complete);
    throw new InvalidOperationException("Transport failure was accepted.");
}
catch(IOException) { Check(completed==1,"Uncertain partial transport cannot become successful disclosure"); }
phaseLog.Clear();
try
{
    await OperationalResponseDelivery.RunAsync((stage,action)=>Task.FromException<bool>(new IOException("journal unavailable")),Write,Complete);
    throw new InvalidOperationException("Unavailable intent was accepted.");
}
catch(IOException) { Check(handoffs==1 && completed==1,"Unavailable journal prevents every handoff"); }
Console.WriteLine($"Passed {checks} operational disclosure checks.");
void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); checks++; if(args is ["--incident-scopes"]) Console.WriteLine("PASS "+label); }
async Task<(int Status, long Length)> Get(string view)
{
    var template = "/api/v1/workspaces/{workspace:guid}/observability/" + (view == "runs" ? "runs" : "{view}");
    var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Single(e => e.RoutePattern.RawText == template);
    var context = new DefaultHttpContext { RequestServices = app.Services };
    context.Request.Method = "GET";
    context.Request.QueryString = new("?from=2026-01-01&until=2026-01-02");
    context.Request.RouteValues["workspace"] = workspace.ToString("D");
    context.Request.RouteValues["view"] = view;
    context.Request.Headers.Authorization = "Bearer fixture";
    using var response = new MemoryStream();
    context.Response.Body = response;
    await endpoint.RequestDelegate!(context);
    return (context.Response.StatusCode, response.Length);
}

sealed class RetryableStore(ReportStore source) : IAtomicSchedulingStorage
{
    public int Transitions { get; private set; }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => source.ReadAsync(token);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        Transitions++;
        throw new InvalidOperationException("A response write cannot enter a retryable transition.");
    }
}

sealed class ReportStore : IAtomicSchedulingStorage, IOperationalSnapshotReader, IOperationalEvidenceStore, IOperationalResponseDelivery
{
    private readonly SemaphoreSlim authority = new(1);
    private readonly List<(Guid Request, Guid Actor, string Digest, GovernanceOutcome Outcome)> disclosures = [];
    public async Task<bool> DeliverWithCurrentAuthorityAsync(OperationalDisclosure scope, ReadOnlyMemory<byte> payload,
        Func<bool> identity, Func<Func<bool>, CancellationToken, Task> write, CancellationToken token)
    {
        if (!scope.Valid || payload.IsEmpty) throw new InvalidDataException("Invalid fixture disclosure.");
        await authority.WaitAsync(token);
        try
        {
            var request = Guid.NewGuid();
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload.Span));
            void Record(GovernanceOutcome outcome) => disclosures.Add((request, scope.Actor, digest, outcome));
            var clock = TimeProvider.System;
            var started = clock.GetTimestamp();
            var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, clock);
            var member = tx.FindMembership(scope.Workspace, scope.Actor);
            DateTimeOffset? expires = null;
            var granted = member is { Status: MembershipStatus.Active } &&
                (!scope.RequiresAdministrator || member.Role == WorkspaceRole.Administrator);
            foreach (var run in scope.Runs)
            {
                if (tx.ResolveBacklogAuthority(scope.Workspace, run.Task, scope.Actor)?.Scope.Revision != run.Revision ||
                    tx.BacklogSourceFreshUntil(scope.Workspace, run.Task) is not { } until)
                {
                    granted = false;
                    break;
                }
                if (expires is null || until < expires) expires = until;
            }
            var window = new OperationalDisclosureWindow(expires, tx.TransactionTime, started, clock);
            bool Current() => identity() && granted && window.Open;
            if (!Current()) { Record(GovernanceOutcome.Denied); return false; }
            Record(GovernanceOutcome.Unconfirmed);
            Record(GovernanceOutcome.Allowed);
            await write(Current, token);
            Record(GovernanceOutcome.Resolved);
            return true;
        }
        finally { authority.Release(); }
    }

    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    public TaskCompletionSource? Pause { get; set; }
    public TaskCompletionSource? Entered { get; set; }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);
    public async Task<SchedulingSnapshot> ReadOperationalSnapshotAsync(int maxRows, int maxBytes, CancellationToken token)
    {
        var captured = snapshot;
        if (Pause != null) { Entered!.TrySetResult(); await Pause.Task.WaitAsync(token); }
        return captured;
    }
    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> transition, CancellationToken token = default)
    {
        await authority.WaitAsync(token);
        try
        {
            var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
            var result = transition(tx);
            snapshot = tx.Snapshot;
            return result;
        }
        finally { authority.Release(); }
    }
    public Task<ImmutableArray<OperationalEvent>> ReadEventsAsync(Guid w, Guid? task, long after, int limit, DateTimeOffset since, CancellationToken ct) => Task.FromResult(ImmutableArray<OperationalEvent>.Empty);
    public Task<ImmutableArray<OperationalEvent>> ReadRunEventsAsync(Guid w, Guid task, Guid run, long after, int limit, DateTimeOffset since, CancellationToken ct) => Task.FromResult(ImmutableArray<OperationalEvent>.Empty);
}
sealed class Principal(Guid actor) : IApiIdentityLinks, IApiIssuerAdapter
{
    private readonly DateTimeOffset issued = DateTimeOffset.UtcNow.AddSeconds(-1);
    public bool Current { get; set; } = true;
    public string Issuer => "fixture-issuer";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => Current && issuer == Issuer && subject == "fixture" ? new(actor, ApiIdentityKind.User) : null;
    public bool IsVerifiedUser(Guid principal) => Current && actor == principal;
    public VerifiedApiToken? VerifyAccessToken(string bearer) => Current && bearer == "fixture"
        ? new(Issuer, bearer, "fixture-api", ["workflow:run", "workspace:read", "workspace:admin"], issued, issued, issued.AddMinutes(2), CryptoEvidence.VerifiedClassical) : null;
}
