using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) || !File.Exists(ca))
    throw new ArgumentException("Expected the disposable PostgreSQL port and fixture CA.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Expected the fixture password on standard input.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = deadline.Token;
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);

const string cancelName = "confluxor-v02-cancel-fixture";
const string contenderName = "confluxor-v02-contender-fixture";
const string provider = "deterministic-fixture";
var tokens = new ResourceKey(ResourceKind.OutputTokens);
var identity = PostgreSqlDeploymentIdentity.Orchestrix;

PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string name) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = name,
}, password);

await using (var migrator = Connect(PostgreSqlConnectionPurpose.TestMigration, "confluxor-v02-cancel-migrate"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog).RunAsync(migrator, new(MigrationAction.Apply, AllowMigration: true), token);
    Require(result.Error == MigrationError.None && result.Committed.Length == catalog.Migrations.Length &&
        result.Committed.Select(row => (row.Id, row.Checksum)).SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))),
        "Exact ordered migrations must run over VerifyFull.");
}
await using var cancelSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, cancelName);
await using var contenderSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, contenderName);
await using var observerSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, "confluxor-v02-cancel-observe");
var cancellationStore = new PostgreSqlOrchestrationPersistence(cancelSource);
var contenderStore = new PostgreSqlOrchestrationPersistence(contenderSource);
var observerStore = new PostgreSqlOrchestrationPersistence(observerSource);
var scheduler = new DurableScheduling(contenderStore);
await using var registry = new ProviderRegistry();
var unusedPlans = new NoExecutionPlans();
var workflow = new EngineeringWorkflowService(cancellationStore, cancellationStore, registry, unusedPlans, unusedPlans,
    TimeProvider.System);
await using var observer = await observerSource.OpenConnectionAsync(token);

foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
foreach (var resource in new[] { tokens, new ResourceKey(ResourceKind.ConcurrentExecutions) })
    Require((await scheduler.ConfigureAsync(new(Guid.NewGuid(), scope,
        scope == CapacityScope.Provider ? provider : null, resource, 10), token)).Status == SchedulingStatus.Applied,
        "All fixture capacity accounts must be bounded.");

var cancelledFirst = await OpenAsync();
var rejectedAnswer = await OrderAsync(cancelName, contenderName,
    gate => CancelAsync(cancelledFirst, gate), () => AnswerAsync(cancelledFirst));
Require(rejectedAnswer.First.Status == SchedulingStatus.Applied && rejectedAnswer.Second.Status == SchedulingStatus.Denied,
    "Committed cancellation must deny the exact outstanding answer.");
await VerifyTerminalAsync(cancelledFirst, "Registered,Opened,Cancelled");
Console.WriteLine("PASS cancellation committed before an exact in-flight answer prevents reopening");

var answeredFirst = await OpenAsync();
var acceptedAnswer = await OrderAsync(contenderName, cancelName,
    gate => AnswerAsync(answeredFirst, gate), () => CancelAsync(answeredFirst));
Require(acceptedAnswer.First is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Queued } &&
    acceptedAnswer.Second.Status == SchedulingStatus.Applied,
    "A valid answer may become ready first, but waiting cancellation is terminal.");
await VerifyTerminalAsync(answeredFirst, "Registered,Opened,Answered");
Console.WriteLine("PASS answer committed first stays recorded once and cannot revive the cancelled job");

var leasedFirst = await OpenAsync();
Require((await AnswerAsync(leasedFirst)).Status == SchedulingStatus.Applied, "Valid answer must make this run eligible.");
var acquired = await scheduler.AcquireAsync(leasedFirst.Run, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30), token);
Require(acquired is { Status: SchedulingStatus.Applied, Job.Lease: not null }, "Expected an exact confirmed lease.");
var checkpoint = (await observerStore.ReadCheckpointAsync(leasedFirst.Run, acquired.Job!.Lease!.Epoch, token)).Current!;
var before = await observerStore.ReadAsync(token);
var held = before.Reservations.Where(row => row.JobId == leasedFirst.Run).ToArray();
Require(held.Length == 4 && held.All(row => row.Held > 0 && row.Actual is null), "Acquisition must really hold all four accounts.");
var dispatch = Guid.NewGuid();
var rejectedDispatch = await OrderAsync(cancelName, contenderName, gate => CancelAsync(leasedFirst, gate),
    () => scheduler.DispatchGovernedAsync(acquired.Job, dispatch, checkpoint.Inputs, token));
Require(rejectedDispatch.First.Status == SchedulingStatus.Applied &&
    rejectedDispatch.Second is { Status: SchedulingStatus.Conflict, Reason: SchedulingReason.StaleLease },
    "A waiting exact leased dispatch must fail after committed cancellation.");
var launches = 0;
Require(await contenderStore.BeginDispatchHandoffAsync(acquired.Job.Lease, dispatch,
    _ => Task.FromResult(Interlocked.Increment(ref launches)), token) is null && launches == 0,
    "The cancelled lease cannot start even the fixture callback.");
await VerifyTerminalAsync(leasedFirst, "Registered,Opened,Answered", expectedReservations: held.Length, expectedClaims: 1);
Console.WriteLine("PASS cancellation fences an acquired lease and releases every hold once without settlement");
Console.WriteLine("PASS V02 PostgreSQL cancellation ordering (3 checks)");

async Task<Question> OpenAsync()
{
    var workspace = Guid.NewGuid();
    var administrator = Guid.NewGuid();
    var owner = Guid.NewGuid();
    var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
    var authority = await contenderStore.TransactAsync(tx =>
    {
        Require(tx.BootstrapWorkspace(workspace, administrator) == SchedulingStatus.Applied &&
            tx.ChangeMembership(workspace, administrator, owner, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
            tx.ChangeMembership(workspace, owner, owner, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
            "Bind the administrator and exact requesting member.");
        tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromMinutes(10), [owner])]);
        var now = tx.TransactionTime;
        Require(tx.ApplyWorkSourcePage(source, administrator, 0, new([
            new("1", "TEST-1", "https://fixture.invalid/issues/1", now, now, "v1", "Synthetic issue", null, "open", ["requester"])
        ]), now, null) == SchedulingStatus.Applied &&
            tx.SetSourceMapping(source, administrator, "requester", owner, 1) == SchedulingStatus.Applied,
            "Import a fresh synthetic ticket with exact verified ownership.");
        var item = tx.ReadBacklog(workspace, owner, Guid.Empty, 10)!.Value.Single();
        return tx.ResolveBacklogAuthority(workspace, item.Id, owner)!;
    }, token);
    var run = Guid.NewGuid();
    var work = new ScheduledWork(run, provider, authority.Scope.Task, null, "fixture", authority.Scope.Revision,
        ExecutionFunding.Local, [new(tokens, 4)], DateTimeOffset.UtcNow);
    var definition = new StepInputDefinition(1, "v1", "analyze", WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume, WorkflowBoundary.Dispatch],
        [new("confirm", "Confirm?", TimeSpan.FromMinutes(10), [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes"])]);
    var inputs = new ScheduledStepInputs(definition, authority, "fixture", []) { EngineeringPolicyDigest = new string('a', 64) };
    var result = await scheduler.EnqueueWorkspaceAsync(work, inputs, token);
    Require(result is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.AwaitingClarification },
        "The governed run must pause with an actual unanswered question.");
    return new(workspace, Guid.Parse(authority.Scope.Task), owner, run, result.Job!.Version, authority.Scope);
}

Task<SchedulingResult> CancelAsync(Question question, Func<bool>? gate = null) =>
    workflow.CancelAsync(question.Workspace, question.Task, question.Owner, question.Run, gate, token);

Task<SchedulingResult> AnswerAsync(Question question, Func<bool>? gate = null) =>
    contenderStore.DecideClarificationAsync(new(Guid.NewGuid(), question.Run, question.Owner, question.Version,
        question.Scope, new string('b', 64), true, new ClarificationChange.Answer(new Dictionary<string, string> { ["confirm"] = "yes" })),
        gate ?? (() => true), user => user == question.Owner, token);

async Task<(SchedulingResult First, SchedulingResult Second)> OrderAsync(string holder, string waiter,
    Func<Func<bool>, Task<SchedulingResult>> first, Func<Task<SchedulingResult>> second)
{
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var leading = first(() =>
    {
        entered.TrySetResult();
        release.Task.WaitAsync(token).GetAwaiter().GetResult();
        return true;
    });
    Task<SchedulingResult> waiting;
    try
    {
        await entered.Task.WaitAsync(token);
        waiting = second();
        using var probeDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        probeDeadline.CancelAfter(TimeSpan.FromMilliseconds(1500));
        using var query = new NpgsqlCommand("""
            SELECT EXISTS(SELECT 1 FROM pg_stat_activity waiter JOIN pg_stat_activity holder
               ON holder.pid=ANY(pg_blocking_pids(waiter.pid))
               WHERE waiter.datname=current_database() AND holder.datname=current_database()
                 AND waiter.application_name=$1 AND holder.application_name=$2)
            """, observer);
        query.Parameters.Add(new NpgsqlParameter<string> { TypedValue = waiter });
        query.Parameters.Add(new NpgsqlParameter<string> { TypedValue = holder });
        while (await query.ExecuteScalarAsync(probeDeadline.Token) is not true)
            await Task.Delay(15, probeDeadline.Token);
    }
    finally { release.TrySetResult(); }
    return (await leading, await waiting);
}

async Task VerifyTerminalAsync(Question question, string events, int expectedReservations = 0, int expectedClaims = 0)
{
    var snapshot = await observerStore.ReadAsync(token);
    var job = snapshot.Jobs.Single(job => job.Work.Id == question.Run);
    Require(job is { State: ScheduledState.Cancelled, TerminalConfirmed: true, Lease: null, DispatchId: null } &&
        job.Claims == expectedClaims, "Terminal cancellation must retain only the expected claims, with no dispatch.");
    Require(string.Join(',', snapshot.Clarifications.Where(item => item.JobId == question.Run)
            .OrderBy(item => item.Version).Select(item => item.Kind)) == events,
        "Exact append-only clarification history must match the committed ordering.");
    var reservations = snapshot.Reservations.Where(row => row.JobId == question.Run).ToArray();
    Require(reservations.Length == expectedReservations && reservations.All(row => row is { Held: 0, Actual: 0 }) &&
        snapshot.Settlements.IsEmpty && snapshot.Accounts.All(row => row is { Reserved: 0, Consumed: 0 }),
        "Cancellation must leave no held, consumed or settled resources.");
    Require((await CancelAsync(question)).Status == SchedulingStatus.AlreadyApplied &&
        (await AnswerAsync(question)).Status == SchedulingStatus.Denied &&
        (await scheduler.AcquireAsync(question.Run, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30), token)).Status != SchedulingStatus.Applied,
        "Identical cancellation, late answer and new claimant must never revive terminal work.");
    var reread = await observerStore.ReadAsync(token);
    Require(reread.Jobs.Single(row => row.Work.Id == question.Run).Version == job.Version &&
        reread.Reservations.Where(row => row.JobId == question.Run).ToHashSet().SetEquals(reservations) &&
        reread.Settlements.IsEmpty && reread.Accounts.All(row => row is { Reserved: 0, Consumed: 0 }),
        "Replays must preserve the exact durable outcome and accounting.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record Question(Guid Workspace, Guid Task, Guid Owner, Guid Run, long Version, StepInputScope Scope);

sealed class NoExecutionPlans : IEngineeringWorkflowPlans, IEngineeringWorkflowEstimate
{
    public Task<EngineeringSubmissionPlan?> PrepareAsync(StepInputAuthority requester, WorkflowMode mode, Guid run,
        CancellationToken token) => throw new InvalidOperationException("This fixture does not prepare execution.");

    public Task<EngineeringInferencePlan?> ResolveAsync(ScheduledWork work, ScheduledStepInputs current,
        CancellationToken token) => throw new InvalidOperationException("This fixture does not resolve inference.");

    public MemberUsageQuote? Find(ScheduledWork work) =>
        throw new InvalidOperationException("This fixture does not request monetary pricing.");
}
