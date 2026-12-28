using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using Confluxor.Cli;

var checks = 0;
var store = new Store();
var workspace = Guid.NewGuid();
var otherWorkspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var engineer = Guid.NewGuid();
var delegated = Guid.NewGuid();
var stranger = Guid.NewGuid();
var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
var task = await store.TransactAsync(tx =>
{
    tx.BootstrapWorkspace(workspace, admin);
    tx.BootstrapWorkspace(otherWorkspace, stranger);
    foreach (var member in new[] { engineer, delegated, stranger })
    {
        tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite);
        tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept);
    }
    tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromHours(1), [engineer, delegated, stranger])]);
    tx.ApplyWorkSourcePage(source, admin, 0, new([
        new("1", "BUG-1", "https://fixture.invalid/1", store.Now, store.Now, "v1", "Synthetic question", null,
            "open", ["owner"])]), store.Now, null);
    tx.SetSourceMapping(source, admin, "owner", engineer, tx.ReadWorkSource(source, admin)!.Version);
    var current = tx.ReadBacklog(workspace, engineer, Guid.Empty, 10)!.Value.Single();
    tx.SetTaskAssignment(workspace, admin, current.Id, current.Revision, engineer, delegated);
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 10));
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 10));
    return tx.ReadBacklogItem(workspace, engineer, current.Id)!;
});
var authority = await store.TransactAsync(tx => tx.ResolveBacklogAuthority(workspace, task.Id, engineer));
var scope = authority!.Scope;
var definition = new StepInputDefinition(1, "v1", "analyze", WorkflowMode.Analyze,
    Enum.GetValues<WorkflowBoundary>().ToImmutableArray(),
    [new("scope", "Include archived rows?", TimeSpan.FromHours(1), [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes", "no"])]);
var inputs = new ScheduledStepInputs(definition, authority, "fixture", [])
{ UsageQuote = new("fixture-v1", store.Now, store.Now.AddHours(1), 0, true) };
var scheduler = new DurableScheduling(store);
var run = Guid.NewGuid();
var pending = await scheduler.EnqueueWorkspaceAsync(new(run, "fixture", task.Id.ToString("D"), null, "fixture",
    task.Revision, ExecutionFunding.Local, [new(concurrency, 1)], store.Now), inputs);
if (pending.Status != SchedulingStatus.Deferred) throw new Exception("Fixture must await missing owner input");
var secondRun = Guid.NewGuid();
await scheduler.EnqueueWorkspaceAsync(new(secondRun, "fixture", task.Id.ToString("D"), null, "fixture",
    task.Revision, ExecutionFunding.Local, [new(concurrency, 1)], store.Now), inputs);
// Exercise the same validated snapshot and compare the point lookup with the original
// authorized collection. This part also runs on hosts without a loopback listener.
var projection = typeof(WorkspaceClientApi).GetMethod("VisibleRuns",
    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
var projectionTx = new SchedulingTransaction(await store.ReadAsync(), store.Now);
int projectionChecks = 0;
IEnumerable<ClientRun> Rows(Guid space, Guid principal, Guid taskId, Guid? exact) =>
    (IEnumerable<ClientRun>)projection.Invoke(null, [projectionTx, space, principal, taskId, exact])!;
for (var epoch = 0; epoch < 2; epoch++)
{
    if (epoch == 1) projectionTx.ChangeMembership(workspace, admin, delegated, 2, MembershipChange.Disable);
    foreach (var space in new[] { workspace, otherWorkspace })
    foreach (var principal in new[] { admin, engineer, delegated, stranger })
    foreach (var taskId in new[] { task.Id, Guid.Empty })
    foreach (var id in new[] { run, secondRun, Guid.Empty })
    {
        if (!Rows(space, principal, taskId, null).Where(r => r.Id == id)
                .SequenceEqual(Rows(space, principal, taskId, id)))
            throw new InvalidOperationException("Exact run diverged from authorized collection");
        projectionChecks++;
    }
}
if (!Rows(workspace, admin, task.Id, run).Single().Stale ||
    Rows(workspace, delegated, task.Id, run).Any())
    throw new InvalidOperationException("Revocation or stale exact-run projection changed");
projectionChecks++;
var sourceSnapshot = await store.ReadAsync();
try
{
    _ = new SchedulingTransaction(sourceSnapshot with { Jobs = sourceSnapshot.Jobs.Add(sourceSnapshot.Jobs[0]) }, store.Now);
    throw new InvalidOperationException("Duplicate run identity accepted");
}
catch (ArgumentException)
{
    projectionChecks++;
}
Console.WriteLine($"Exact-run differential checks: {projectionChecks} passed.");
if (args.SequenceEqual(new[] { "--projection-only" })) return;

var issuers = new Identities(store.Now, new() { ["admin"] = admin, ["engineer"] = engineer,
    ["delegate"] = delegated, ["stranger"] = stranger });
var identity = new ManagementIdentity(new ScopedApiIdentity(issuers,
    new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), new Clock(store.Now)),
    [issuers], "fixture-api");
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 0;
    options.Listen(IPAddress.Loopback, 0);
});
await using var app = builder.Build();
WorkspaceClientApi.Map(app, store, identity, _ => CryptoEvidence.VerifiedClassical);
WorkspaceObservabilityApi.MapViews(app, store, new EmptyEvidence(), null, identity, _ => CryptoEvidence.VerifiedClassical);
// Exercise the original internal route registration without changing its production visibility.
typeof(ManagementHost).Assembly.GetType("Confluxor.Worker.Management.WorkspaceApi")!
    .GetMethod("Map", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
    .Invoke(null, [app, store, identity, (Func<HttpContext, CryptoEvidence>)(_ => CryptoEvidence.VerifiedClassical)]);
new ClarificationApi(store, true).Map(app, _ => CryptoEvidence.VerifiedClassical, identity);
await app.StartAsync();
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{ BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()),
    Timeout = TimeSpan.FromSeconds(10) };
var root = $"/api/v1/workspaces/{workspace:D}";
var day = store.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
var until = store.Now.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
var observations = "/observability/execution?from=" + day + "&until=" + until;
var observed = await Get(observations, "admin");
Check(observed.Status == 200 && observed.Json.GetProperty("workspace").GetGuid() == workspace &&
    observed.Json.GetProperty("data").GetProperty("pendingClarification").GetInt32() == 2,
    "operational counts derive from queued clarification jobs");
Check((await Get(observations, "engineer")).Status == 404, "ordinary member with administrative token scope denied dashboard");
Check((await Get(observations, "stranger")).Status == 404, "other workspace administrator denied dashboard");
Check((await Get(observations + "&from=" + day, "admin")).Status == 400, "duplicate observability filter rejected");
Check((await Get("/observability/execution?from=2026-01-01&until=2026-03-01", "admin")).Status == 400, "query window bounded");
var financial = await Get(observations.Replace("/execution", "/financial"), "admin");
Check(financial.Status == 200 && financial.Json.GetProperty("data").GetProperty("currency").GetString() == "USD",
    "financial dashboard preserves currency");
foreach (var dimension in new[] { "repository", "repository-base" })
{
    var filtered = await Get(observations.Replace("/execution", "/financial") + "&dimension=" + dimension, "admin");
    Check(filtered.Status == 200 && filtered.Json.GetProperty("data").GetProperty("spendingEstimate").GetProperty("estimatedUsd").ValueKind == JsonValueKind.Null,
        "scoped " + dimension + " filter retains unavailable estimate on an empty cohort");
}
var quality = await Get(observations.Replace("/execution", "/quality"), "admin");
Check(quality.Status == 200 && quality.Json.GetProperty("data").GetProperty("suppressed").GetBoolean(),
    "small administrative quality cohort suppressed");
Check((await Get(observations.Replace("/execution", "/self-financial"), "engineer")).Status == 200,
    "member can inspect own financial activity");
Check((await Get(observations.Replace("/execution", "/self-financial") + "&requester=" + admin, "engineer")).Status == 400,
    "member cannot select another requester");
Check((await Get(observations.Replace("/execution", "/runs"), "engineer")).Json.GetProperty("runs").GetArrayLength() == 0,
    "generic scheduler checks cannot masquerade as engineering run investigation");
store.OverBudget = true;
Check((await Get(observations, "admin")).Status == 429, "scoped query explicitly reports preflight capacity");
Check((await Get(observations, "stranger")).Status == 404, "role denial precedes query capacity disclosure");
store.OverBudget = false;
var runRoot = $"/backlog/{task.Id:D}/runs/{run:D}";
Check((await Get("/team", "engineer", absolute: true)).Status == 404,
    "API and CLI server runs without bundled portal routes");
Check((await Get("/members", "engineer")).Status == 404, "engineer admin scope still cannot read members");
Check((await Get("/members", "admin")).Json.GetArrayLength() == 4, "admin current member list");
var firstMember = (await Get("/members?limit=1", "admin")).Json[0].GetProperty("principal").GetGuid();
Check((await Get($"/members?after={firstMember:D}&limit=100", "admin")).Json.GetArrayLength() == 3,
    "member pagination is bounded and stable");
Check((await Get("/members", "stranger")).Status == 404, "administrator of another workspace denied");
Check((await Get("/balance", "engineer")).Json.GetProperty("balance").ValueKind == JsonValueKind.Null,
    "ungranted balance is unknown rather than fake credit");
var allowance = $"/funding-allowances/{Guid.NewGuid():D}?funding=MeteredMonetary&limitUsd=10&openingConsumedUsd=0";
Check((await Send(allowance, "engineer", null, method: HttpMethod.Put)).Status == 404, "workspace funding requires current administrator");
Check((await Send(allowance, "stranger", null, method: HttpMethod.Put)).Status == 404, "separate workspace administrator denied");
Check((await Send(allowance, "admin", null, method: HttpMethod.Put)).Status == 204, "workspace allowance provisioning");
Check((await Send(allowance, "admin", null, method: HttpMethod.Put)).Status == 204, "workspace allowance replay");
Check((await Send(allowance.Replace("limitUsd=10", "limitUsd=99"), "admin", null, method: HttpMethod.Put)).Status == 409,
    "changed operation cannot raise allowance");
Check((await Send(allowance + "&limitUsd=1", "admin", null, method: HttpMethod.Put)).Status == 400,
    "ambiguous workspace allowance rejected");
var operation = Guid.NewGuid();
string Adjustment(long version, Guid id, int change = 0, int usd = 50) =>
    $$"""{"version":{{version}},"operation":"{{id:D}}","change":{{change}},"usd":{{usd}},"reason":"Synthetic fixture"}""";
var grant = await Send($"/members/{engineer:D}/credit-adjustments", "admin", Adjustment(0, operation));
Check(grant.Status == 200 && grant.Json.GetProperty("before").ValueKind == JsonValueKind.Null &&
    grant.Json.GetProperty("after").GetProperty("availableUsd").GetDecimal() == 50 && grant.Json.GetProperty("version").GetInt64() == 1,
    "zero-body-default listener accepts bounded versioned grant with before/after");
var replay = await Send($"/members/{engineer:D}/credit-adjustments", "admin", Adjustment(0, operation));
Check(replay.Status == 200 && replay.Json.GetProperty("replayed").GetBoolean() && store.Snapshot.MemberCreditEvents.Length == 1,
    "lost adjustment response retry does not add credit");
Check((await Send($"/members/{engineer:D}/credit-adjustments", "admin", Adjustment(0, Guid.NewGuid(), 1))).Status == 409,
    "stale version denies distinct topup");
Check((await Send($"/members/{engineer:D}/credit-adjustments", "engineer", Adjustment(1, Guid.NewGuid(), 1))).Status == 404,
    "engineer cannot adjust own allowance even with admin token scope");
Check((await Send($"/members/{engineer:D}/credit-adjustments", "admin", "{" )).Status == 400, "malformed body denied");
Check((await Send($"/members/{engineer:D}/credit-adjustments", "admin", new string('x', 4097))).Status == 400,
    "overlarge body denied before parse");
Check((await Send($"/members/{engineer:D}/credit-adjustments", "admin", Adjustment(1, Guid.NewGuid(), 1))).Status == 200,
    "fresh topup applied");
Check((await Get("/balance", "engineer")).Json.GetProperty("balance").GetProperty("availableUsd").GetDecimal() == 100,
    "self balance agrees with grant/topup ledger");
Check((await Get($"/members/{engineer:D}/balance", "delegate")).Status == 404, "peer balance denied");
var legacyCommand = $$"""{"Operation":"{{Guid.NewGuid():D}}","Change":0,"Usd":10,"Reason":"Synthetic legacy fixture"}""";
Check((await Send($"/members/{delegated:D}/credit", "admin", legacyCommand)).Status == 204,
    "legacy credit route accepts web JSON casing under zero-body-default listener");
Check((await Send($"/members/{delegated:D}/credit", "admin", new string('x', 4097))).Status == 400,
    "legacy credit route enforces explicit body cap");
Check((await Get("/work-sources", "admin")).Json[0].GetProperty("mappings").GetArrayLength() == 1,
    "admin sees verified source mappings");
Check((await Get("/work-sources", "engineer")).Status == 404, "engineer source configuration denied");
Check((await Get($"/work-sources?afterConnection={source.Connection:D}&afterContainer=fixture", "admin")).Json.GetArrayLength() == 0,
    "source composite cursor does not repeat entries");
Check((await Get($"/work-sources/{source.Connection:D}/mappings?container=fixture", "admin")).Json.GetArrayLength() == 1,
    "source mappings are available through bounded authorized page");
var listing = await Get("/runs", "engineer");
Check(listing.Status == 200 && listing.Json.GetArrayLength() == 2, "owner runs visible");
foreach (var listed in listing.Json.EnumerateArray())
{
    var id = listed.GetProperty("id").GetGuid();
    var detail = await Get($"/backlog/{task.Id:D}/runs/{id:D}", "engineer");
    Check(detail.Status == 200 && detail.Json.GetRawText() == listed.GetRawText(),
        "exact run equals its entry in the complete authorized collection");
}
Check((await Get($"/backlog/{Guid.Empty:D}/runs/{run:D}", "engineer")).Status == 404 &&
      (await Get($"/backlog/{task.Id:D}/runs/{Guid.Empty:D}", "engineer")).Status == 404,
    "known run under wrong task and absent run both denied");
var first = await Get("/runs?limit=1", "engineer");
var after = first.Json[0].GetProperty("id").GetGuid();
Check((await Get($"/runs?limit=1&after={after:D}", "engineer")).Json.GetArrayLength() == 1, "stable pagination");
Check((await Get("/runs?limit=101", "engineer")).Status == 400, "pagination bound enforced");
Check((await Get(runRoot, "delegate")).Json.GetProperty("mode").GetString() == "Analyze", "delegate run visibility");
Check((await Get(runRoot, "stranger")).Status == 404, "nonowner cannot read run by known ID");
Check((await Get(runRoot + "/history", "engineer")).Json.EnumerateArray().All(e => !e.TryGetProperty("inputs", out _)),
    "history redacts prerequisites and payloads");
var questions = await Get("/questions", "delegate");
Check(questions.Json.GetArrayLength() == 2 && questions.Json[0].GetProperty("gaps")[0].GetProperty("question").GetString() == "Include archived rows?",
    "delegate sees same outstanding question");
Check((await Get("/questions", "admin")).Json.GetArrayLength() == 0, "admin role alone cannot answer or see question contents");
// Only the fixture transport translates the pinned synthetic HTTPS origin to this disposable listener.
// Production client origin validation, token isolation and all server policies remain enabled.
using var cliHttp = new HttpClient(new FixtureTransport(http.BaseAddress!));
using var terminal = new StringWriter();
var ownerClient = new EngineerClient(cliHttp, new("https://client-fixture.invalid/"), terminal);
ownerClient.SignIn("engineer");
Check(await ownerClient.SelectWorkspaceAsync(workspace), "installed CLI model selects workspace through actual API");
Check(await ownerClient.ExecuteAsync(["balance"], true, true) == 0 && terminal.ToString().Contains("\"availableUsd\":100"),
    "CLI and API balance agree");
Check(await ownerClient.ExecuteAsync(["run", "show", task.Id.ToString("D"), run.ToString("D")], true, true) == 3,
    "CLI reports actual waiting run with nonzero waiting exit");
var delegateClient = new EngineerClient(cliHttp, new("https://client-fixture.invalid/"), terminal);
delegateClient.SignIn("delegate");
if (!await delegateClient.SelectWorkspaceAsync(workspace)) throw new Exception("Fixture delegate selection failed");
Check(await delegateClient.ExecuteAsync(["questions", "list"], true, true) == 0,
    "independent CLI sees current delegated questions");
var answer = $$$"""{"version":{{{pending.Job!.Version}}},"scope":{"workspace":"{{{scope.Workspace}}}","task":"{{{scope.Task}}}","revision":"{{{scope.Revision}}}"},"values":{"scope":"no"}}""";
var answerFile = Path.Combine(Path.GetTempPath(), "confluxor-t06-answer-" + Guid.NewGuid().ToString("N") + ".json");
try
{
    await File.WriteAllTextAsync(answerFile, answer);
    Check(await delegateClient.ExecuteAsync(["questions", "answer", run.ToString("D"), answerFile], true, true) == 0 &&
        (await Get(runRoot, "engineer")).Json.GetProperty("state").GetString() == "Queued",
        "independent CLI answers via shared API and owner sees resumed state");
}
finally { File.Delete(answerFile); }
Check((await Get("/questions", "engineer")).Json.GetArrayLength() == 1, "answered question leaves outstanding list");
Check((await Get($"/api/v1/workspaces/{otherWorkspace:D}{runRoot}", "stranger", absolute: true)).Status == 404,
    "cross-workspace known IDs denied");
issuers.Revoked.Add("engineer");
Check((await Get("/runs", "engineer")).Status == 401, "revoked client session denied");
Check(await ownerClient.ExecuteAsync(["balance"], true, true) == 5 && !ownerClient.IsSignedIn,
    "CLI drops revoked session after authoritative API denial");
issuers.Revoked.Clear();
await store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, delegated, 2, MembershipChange.Disable));
Check((await Get("/questions", "delegate")).Status == 404, "membership revocation invalidates prior bearer");
Check((await Get(runRoot, "delegate")).Status == 404 &&
      (await Get(runRoot + "/history", "delegate")).Status == 404,
    "revocation fences the exact run and its history");
store.ReverseMembershipReads = true;
var listedDelegate = (await Get("/members", "admin")).Json.EnumerateArray()
    .Single(m => m.GetProperty("principal").GetGuid() == delegated);
Check(listedDelegate.GetProperty("revision").GetInt64() == 3 && listedDelegate.GetProperty("status").GetInt32() == 2,
    "member display selects latest revision regardless of event timestamp ordering");
store.ReverseMembershipReads = false;
Check((await Get(runRoot, "admin")).Json.GetProperty("stale").GetBoolean() &&
    (await Get(runRoot + "/history", "admin")).Status == 404,
    "invalid delegated ownership marks run stale and denies history even without a task revision change");
await store.TransactAsync(tx =>
{
    tx.SetSourceMapping(source, admin, "owner", stranger, tx.ReadWorkSource(source, admin)!.Version);
    return tx.SetTaskAssignment(workspace, admin, task.Id,
        tx.ReadBacklogItem(workspace, admin, task.Id)!.Revision, stranger, null);
});
Check((await Get(runRoot + "/history", "engineer")).Status == 404, "former owner loses history immediately");
Check((await Get(runRoot, "stranger")).Json.GetProperty("stale").GetBoolean(), "new owner sees stale revision clearly");
Check((await Get(runRoot + "/history", "stranger")).Status == 404, "changed revision cannot expose old history");
await app.StopAsync();
Console.WriteLine($"T06 server checks: {checks} passed, 0 failed, 0 skipped.");

void Check(bool passed, string name)
{
    if (!passed) throw new Exception("T06 server contract failed: " + name);
    checks++;
}
Task<(int Status, JsonElement Json)> Get(string path, string actor, bool absolute = false) => Send(path, actor, null, absolute);
async Task<(int Status, JsonElement Json)> Send(string path, string actor, string? data, bool absolute = false, HttpMethod? method = null)
{
    using var request = new HttpRequestMessage(method ?? (data is null ? HttpMethod.Get : HttpMethod.Post), absolute ? path : root + path);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", actor);
    if (data is not null) request.Content = new StringContent(data, Encoding.UTF8, "application/json");
    using var response = await http.SendAsync(request);
    var body = await response.Content.ReadAsStringAsync();
    return ((int)response.StatusCode, body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone());
}
sealed class EmptyEvidence : IOperationalEvidenceStore
{
    public Task<ImmutableArray<OperationalEvent>> ReadEventsAsync(Guid workspace, Guid? task, long after, int limit,
        DateTimeOffset since, CancellationToken token) => throw new InvalidOperationException("Aggregate query must use authoritative records.");
    public Task<ImmutableArray<OperationalEvent>> ReadRunEventsAsync(Guid workspace, Guid task, Guid run, long after, int limit,
        DateTimeOffset since, CancellationToken token) => throw new InvalidOperationException("Unauthorized history access.");
}
sealed class Store : IAtomicSchedulingStorage, IOperationalSnapshotReader, IWorkspaceRunPresentationReader, IWorkspaceResponseDelivery, IOperationalResponseDelivery, IWorkspaceResourceObservations
{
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
            var tx = new SchedulingTransaction(Snapshot, Now);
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


    private readonly SemaphoreSlim authority = new(1);
    private long schedulerVersion;
    private readonly List<(Guid Request, Guid Actor, string Digest, GovernanceOutcome Outcome)> disclosures=[];

    private WorkspaceRunPresentation? ReadClientRun(Guid workspace, Guid task, Guid actor, Guid run, bool history)
    {
        var tx = new SchedulingTransaction(Snapshot, Now);
        if (!tx.IsActiveMember(workspace,actor) || tx.ReadBacklogItem(workspace,actor,task) is not {Issue:not null} item)
            return null;
        var job = Snapshot.Jobs.SingleOrDefault(j => j.Work.Id==run);
        var source = Snapshot.WorkSources.Single(s=>s.Registration.Key==item.Source);
        if (job is not {Governed:true} || job.Work.WorkReference.StartsWith("v02-stage:",StringComparison.Ordinal)) return null;
        var events = Snapshot.Clarifications.Where(e=>e.JobId==run).OrderBy(e=>e.Version).ToArray();
        if (events.Length==0) return null;
        var settlements = Snapshot.Settlements.Where(s=>s.Evidence.JobId==run).Select(s=>s.Evidence.EvidenceReference).ToArray();
        var status = new WorkspaceRunEvidence(job,events[0].Inputs,item,
            job.State==ScheduledState.Completed && settlements.Any(s=>s.StartsWith("v02-invalid-output:",StringComparison.Ordinal)),
            job.State==ScheduledState.Completed && job.Reason==SchedulingReason.WorkUnavailable &&
            settlements.Any(s=>s.StartsWith("v02-verification-failed:",StringComparison.Ordinal))) {FreshUntil=source.Checkpoint.FreshUntil};
        var grant = WorkspaceRunObservation.Bind(workspace,task,actor,run,status,history ? events[^1].Version : null);
        return grant==null ? null : new(grant,status,history ?
            [.. events.Select(e=>new WorkspaceRunHistoryEvent(e.Id,e.Version,e.Kind,e.RecordedAt,e.Actor,e.Inputs.Authority.Scope.Revision))] : []);
    }

    public async Task<WorkspaceRunPresentation?> ReadWorkspaceRunPresentationAsync(Guid workspace, Guid task, Guid actor, Guid run,
        bool history, CancellationToken token)
    {
        await authority.WaitAsync(token);
        try { return ReadClientRun(workspace,task,actor,run,history); }
        finally { authority.Release(); }
    }

    public async Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(
        Func<SchedulingTransaction, WorkspaceResourceValue<T>?> project, CancellationToken token)
    {
        await authority.WaitAsync(token);
        try { return new(schedulerVersion, project(new SchedulingTransaction(Snapshot, Now))); }
        finally { authority.Release(); }
    }

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection,
        ReadOnlyMemory<byte> bytes, Func<bool> currentIdentity, Func<CancellationToken, Task> write, CancellationToken token)
    {
        var request = Guid.NewGuid();
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.Span));
        await authority.WaitAsync(token);
        try
        {
            void Record(GovernanceOutcome outcome) => disclosures.Add((request,actor,digest,outcome));
            Record(GovernanceOutcome.Unconfirmed);
            var transaction = new SchedulingTransaction(Snapshot, Now);
            var status = SchedulingStatus.Denied;
            switch (projection)
            {
                case WorkspaceProjection.SchedulerResource or WorkspaceProjection.Finance:
                    status = T06WorkspaceProjection.Validate(transaction, actor, projection, schedulerVersion);
                    break;
                case WorkspaceProjection.RegisteredRun registered:
                    var view=registered.View;
                    var currentRun=ReadClientRun(view.Workspace,view.TaskId,actor,view.Run,view.HistoryVersion.HasValue);
                    if (currentRun!=null) status=currentRun.Grant==view ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
                    break;
                case WorkspaceProjection.Membership self:
                    var membership = transaction.FindMembership(self.View.Workspace,actor);
                    if (self.View.Principal == actor && membership is {Status:MembershipStatus.Active or MembershipStatus.Invited})
                        status = membership == self.View ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
                    break;
            }
            if (!currentIdentity()) status = SchedulingStatus.Denied;
            if (status != SchedulingStatus.Applied)
            {
                Record(status == SchedulingStatus.Conflict ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied);
                return status;
            }
            Record(GovernanceOutcome.Allowed);
            await write(token);
            Record(GovernanceOutcome.Resolved);
            return SchedulingStatus.Applied;
        }
        finally { authority.Release(); }
    }


    public DateTimeOffset Now { get; } = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
    public SchedulingSnapshot Snapshot { get; private set; } = SchedulingSnapshot.Empty;
    public bool ReverseMembershipReads { get; set; }
    public bool OverBudget { get; set; }
    public Task<SchedulingSnapshot> ReadOperationalSnapshotAsync(int maximumRows, int maximumBytes, CancellationToken token)
    {
        if(OverBudget) throw new OperationalQueryCapacityException();
        return ReadAsync(token);
    }
    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> change, CancellationToken cancellationToken = default)
    {
        await authority.WaitAsync(cancellationToken);
        try
        {
            var tx = new SchedulingTransaction(Snapshot, Now);
            var result = change(tx);
            if (Snapshot != tx.Snapshot) schedulerVersion++;
            Snapshot = tx.Snapshot;
            return result;
        }
        finally { authority.Release(); }
    }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(
        ReverseMembershipReads ? Snapshot with { MembershipEvents = Snapshot.MembershipEvents.Reverse().ToImmutableArray() } : Snapshot);
}
sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
sealed class FixtureTransport(Uri origin) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.Host != "client-fixture.invalid") throw new InvalidOperationException("Unexpected fixture destination");
        request.RequestUri = new Uri(origin, request.RequestUri.PathAndQuery);
        return base.SendAsync(request, cancellationToken);
    }
}
sealed class Identities(DateTimeOffset now, Dictionary<string, Guid> principals) : IApiIdentityLinks, IApiIssuerAdapter
{
    public HashSet<string> Revoked { get; } = [];
    public string Issuer => "fixture-issuer";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer && !Revoked.Contains(subject) &&
        principals.TryGetValue(subject, out var id) ? new(id, ApiIdentityKind.User) : null;
    public bool IsVerifiedUser(Guid principal) => principals.Values.Contains(principal);
    public VerifiedApiToken? VerifyAccessToken(string bearer) => principals.ContainsKey(bearer)
        ? new(Issuer, bearer, "fixture-api", ["workspace:read", "workspace:admin", "workflow:run", "question:read", "question:answer"],
            now, now, now.AddMinutes(2), CryptoEvidence.VerifiedClassical) : null;
}
