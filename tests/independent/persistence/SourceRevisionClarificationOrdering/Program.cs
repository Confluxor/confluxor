using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) || !File.Exists(ca))
    throw new ArgumentException("Expected disposable PostgreSQL port and exact fixture CA.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Expected the fixture password on standard input.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = deadline.Token;
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);

const string importsName = "confluxor-v03-source-import-fixture";
const string answersName = "confluxor-v03-source-answer-fixture";
const string provider = "deterministic-fixture";
const string binding = "fixture-source";
var output = new ResourceKey(ResourceKind.OutputTokens);
var identity = PostgreSqlDeploymentIdentity.Orchestrix;

PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string name) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = name,
}, password);

await using (var migrator = Connect(PostgreSqlConnectionPurpose.TestMigration, "confluxor-v03-source-migrate-fixture"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog).RunAsync(migrator, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(result.Error == MigrationError.None &&
        result.Committed.Select(row => (row.Id, row.Checksum)).SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))),
        "Apply exact ordered migrations over VerifyFull.");
}
await using var importSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, importsName);
await using var answerSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, answersName);
await using var observation = Connect(PostgreSqlConnectionPurpose.TestRuntime, "confluxor-v03-source-observe-fixture");
var importStore = new PostgreSqlOrchestrationPersistence(importSource);
var answerStore = new PostgreSqlOrchestrationPersistence(answerSource);
var observerStore = new PostgreSqlOrchestrationPersistence(observation);
var scheduler = new DurableScheduling(answerStore);
await using var observer = await observation.OpenConnectionAsync(token);

foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
foreach (var limit in new[] { output, new ResourceKey(ResourceKind.ConcurrentExecutions) })
    Need((await scheduler.ConfigureAsync(new(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? provider : null,
        limit, 100), token)).Status == SchedulingStatus.Applied, "Configure bounded fixture capacity.");

var sourceWins = await SetupAsync();
var first = await OrderAsync(importsName, answersName, hold => ImportAsync(sourceWins, hold), () => AnswerAsync(sourceWins));
Need(first == (SchedulingStatus.Applied, SchedulingStatus.Denied),
    "The actual imported source revision must fence the already-started answer operation.");
await CheckCurrentScopeAsync(sourceWins);
await CheckOldRunAsync(sourceWins, expectedAnswer: false);
Console.WriteLine("PASS committed source revision denies the otherwise valid blocked answer without recording it");

var answerWins = await SetupAsync();
var second = await OrderAsync(answersName, importsName, hold => AnswerAsync(answerWins, hold), () => ImportAsync(answerWins));
Need(second == (SchedulingStatus.Applied, SchedulingStatus.Applied),
    "The original authorized answer may be recorded before the source import takes effect.");
var current = await CheckCurrentScopeAsync(answerWins);
await CheckOldRunAsync(answerWins, expectedAnswer: true);

var fresh = await OpenAsync(answerWins.Source, answerWins.Admin, answerWins.Owner, answerWins.Task, current);
Need(await AnswerAsync(fresh) == SchedulingStatus.Applied,
    "An answer under independently read current source authority must still resume its own fresh intent.");
var freshJob = (await observerStore.ReadAsync(token)).Jobs.Single(job => job.Work.Id == fresh.Run);
Need(freshJob is { State: ScheduledState.Queued, Claims: 0, Lease: null, DispatchId: null },
    "The new run is queued on its own authority without inheriting any acquisition.");
Console.WriteLine("PASS an earlier committed answer preserves history but cannot acquire after source replacement");
Console.WriteLine("PASS V03 PostgreSQL source revision clarification ordering (2 checks)");

async Task<PausedRun> SetupAsync()
{
    var workspace = Guid.NewGuid();
    var administrator = Guid.NewGuid();
    var owner = Guid.NewGuid();
    var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
    var task = await importStore.TransactAsync(tx =>
    {
        Need(tx.BootstrapWorkspace(workspace, administrator) == SchedulingStatus.Applied &&
            tx.ChangeMembership(workspace, administrator, owner, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
            tx.ChangeMembership(workspace, owner, owner, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
            "Bind distinct source operator and requester.");
        tx.ConfigureWorkSources([..tx.Snapshot.WorkSources.Select(item => item.Registration),
            new(source, binding, TimeSpan.FromMinutes(10), [owner])]);
        var observed = tx.TransactionTime.AddMinutes(-2);
        Need(tx.ApplyWorkSourcePage(source, administrator, 0, new([
            new("1", "TEST-1", "https://fixture.invalid/issues/1", observed, observed, "v1", "Original fixture", null, "open", ["owner"])
        ]), tx.TransactionTime, null) == SchedulingStatus.Applied &&
            tx.SetSourceMapping(source, administrator, "owner", owner, 1) == SchedulingStatus.Applied,
            "Import the original issue and bind exact verified owner mapping.");
        return tx.ReadBacklog(workspace, owner, Guid.Empty, 1)!.Value.Single().Id;
    }, token);
    var authority = await observerStore.ReadBacklogAuthorityAsync(workspace, task, owner, token);
    Need(authority is not null && authority.Owner == owner, "Read effectively authorized original source.");
    return await OpenAsync(source, administrator, owner, task, authority!);
}

async Task<PausedRun> OpenAsync(WorkSourceKey source, Guid admin, Guid owner, Guid task, StepInputAuthority authority)
{
    var run = Guid.NewGuid();
    var work = new ScheduledWork(run, provider, authority.Scope.Task, null, "fixture", authority.Scope.Revision,
        ExecutionFunding.Local, [new(output, 4)], DateTimeOffset.UtcNow);
    var definition = new StepInputDefinition(1, "policy-v1", "analyze", WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume, WorkflowBoundary.Dispatch],
        [new("confirm", "Confirm?", TimeSpan.FromMinutes(10), [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes"])]);
    var inputs = new ScheduledStepInputs(definition, authority, "fixture", []) { EngineeringPolicyDigest = new string('a', 64) };
    var opened = await scheduler.EnqueueWorkspaceAsync(work, inputs, token);
    Need(opened is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.AwaitingClarification },
        "A real governed work item pauses before any claim.");
    return new(source, admin, owner, task, run, opened.Job!.Version, authority.Scope);
}

async Task<SchedulingStatus> ImportAsync(PausedRun paused, Func<bool>? gated = null)
{
    var checkpoint = await importStore.ReadWorkSourceCheckpointAsync(paused.Source, paused.Admin, binding, token);
    var source = (await observerStore.ReadAsync(token)).WorkSources.Single(item => item.Registration.Key == paused.Source);
    var prior = source.Tasks.Single(task => task.Id == paused.Task).Issue;
    Need(checkpoint?.Version == source.Checkpoint.Version && prior.Revision == "v1",
        "The incoming revision is captured against the actual current source cursor.");
    return await importStore.DecideWorkSourceAsync(new(paused.Source, paused.Admin, checkpoint!.Version,
        Guid.NewGuid(), binding, false, DateTimeOffset.UtcNow, null),
        new([prior with { UpdatedAt = prior.UpdatedAt.AddMinutes(1), Revision = "v2", Title = "Updated fixture" }]),
        gated ?? (() => true), token);
}

async Task<SchedulingStatus> AnswerAsync(PausedRun paused, Func<bool>? gated = null) =>
    (await answerStore.DecideClarificationAsync(new(Guid.NewGuid(), paused.Run, paused.Owner, paused.Version,
        paused.Scope, new string('b', 64), true, new ClarificationChange.Answer(new Dictionary<string, string> { ["confirm"] = "yes" })),
        gated ?? (() => true), candidate => candidate == paused.Owner, token)).Status;

async Task<StepInputAuthority> CheckCurrentScopeAsync(PausedRun paused)
{
    var source = (await observerStore.ReadAsync(token)).WorkSources.Single(item => item.Registration.Key == paused.Source);
    var authority = await observerStore.ReadBacklogAuthorityAsync(paused.Source.Workspace, paused.Task, paused.Owner, token);
    Need(source.Tasks.Single(task => task.Id == paused.Task).Issue.Revision == "v2" &&
        authority is not null && authority.Scope.Revision != paused.Scope.Revision && authority.Owner == paused.Owner,
        "Source replacement keeps the same task and verified owner while changing the exact source revision.");
    return authority!;
}

async Task CheckOldRunAsync(PausedRun paused, bool expectedAnswer)
{
    var snapshot = await observerStore.ReadAsync(token);
    var events = snapshot.Clarifications.Where(item => item.JobId == paused.Run).OrderBy(item => item.Version).ToArray();
    var job = snapshot.Jobs.Single(item => item.Work.Id == paused.Run);
    Need(events.Select(item => item.Kind).SequenceEqual(expectedAnswer
            ? new[] { ClarificationEventKind.Registered, ClarificationEventKind.Opened, ClarificationEventKind.Answered }
            : new[] { ClarificationEventKind.Registered, ClarificationEventKind.Opened }) &&
        events.All(item => item.Inputs.Authority.Scope == paused.Scope) &&
        job.State == (expectedAnswer ? ScheduledState.Queued : ScheduledState.AwaitingClarification),
        "The historical state matches the exact commit order without replacing the bound source scope.");
    Need(await AnswerAsync(paused) == SchedulingStatus.Denied &&
        (await scheduler.AcquireAsync(paused.Run, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30), token)).Status ==
        SchedulingStatus.Denied, "The superseded source revision cannot be answered again or acquire any work.");
    var after = await observerStore.ReadAsync(token);
    Need(after.Jobs.Single(item => item.Work.Id == paused.Run) is { Claims: 0, Lease: null, DispatchId: null } observed &&
        observed.Version == job.Version && after.Reservations.IsEmpty && after.Settlements.IsEmpty &&
        after.Accounts.All(item => item is { Reserved: 0, Consumed: 0 }),
        "No stale attempt, reservation, dispatch or settlement can follow the old source.");
}

async Task<(SchedulingStatus First, SchedulingStatus Second)> OrderAsync(string holder, string waiter,
    Func<Func<bool>, Task<SchedulingStatus>> first, Func<Task<SchedulingStatus>> second)
{
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var leading = first(() =>
    {
        entered.TrySetResult();
        release.Task.WaitAsync(token).GetAwaiter().GetResult();
        return true;
    });
    Task<SchedulingStatus> waiting;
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

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record PausedRun(WorkSourceKey Source, Guid Admin, Guid Owner, Guid Task, Guid Run, long Version, StepInputScope Scope);
