using System.Reflection;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Observability;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Workflows;

if (args is [var profile, var ownerPath, var intentPath])
{
    AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
    using var owner = JsonDocument.Parse(File.ReadAllBytes(ownerPath));
    using var intentReceipt = JsonDocument.Parse(File.ReadAllBytes(intentPath));
    var data = owner.RootElement.GetProperty("data");
    var workspace = data.GetProperty("personalWorkspace").GetGuid();
    var member = data.GetProperty("owner").GetGuid();
    var run = intentReceipt.RootElement.GetProperty("data").GetProperty("run").GetGuid();
    var deployment = PostgreSqlDeploymentIdentity.Orchestrix;
    await using var source = new PostgreSqlConnectionSource(new(PostgreSqlConnectionPurpose.TestRuntime,
        PostgreSqlTlsMode.VerifyFull, deployment, PostgreSqlMigrationLineage.PortableV1)
    {
        Host = "127.0.0.1", Port = int.Parse(Console.ReadLine()!), RootCertificateFile = Path.Combine(profile, "postgres-ca.pem"),
        Database = deployment.Test.Database, Username = deployment.Test.Runtime
    }, Console.ReadLine() ?? throw new InvalidOperationException());
    var store = new PostgreSqlOrchestrationPersistence(source);
    var productionSnapshot = await store.ReadAsync(default);
    var job = productionSnapshot.Jobs.Single(job => job.Work.Id == run);
    using var policy = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(profile, "engineering/build.json")));
    var checks = policy.RootElement.GetProperty("verification").GetProperty("checks").EnumerateObject().Select(check => check.Name).ToArray();
    var artifacts = new FileEngineeringCandidateStore(Path.Combine(profile, "engineering/output"), workspace);
    async Task<EngineeringCandidate?> ReadReview(EngineeringIntentExecution binding, Guid dispatch, CancellationToken token) =>
        (await artifacts.ReadActivityReviewAsync(binding.Intent.Run, dispatch, false, checks, token))?.Candidate;
    var reports = new MemberActivityReports(store, store, ReadReview);
    var from = new DateTimeOffset(job.EnqueuedAt.UtcDateTime.Date, TimeSpan.Zero);
    var until = from.AddDays(1);
    var activity = await reports.ProjectAsync(productionSnapshot, workspace, member, member, from, until);
    Check(activity?.Report.Modes.Single() is { DistinctProduced: 1, DistinctCompleted: 1, ConfirmedAttempts: 1,
        KnownOutcomes: 1, UnknownAttemptCount: 0 } && activity.Report.ProviderSettledUsd == 0,
        "VerifyFull production snapshot and immutable protected receipt give one completed Build and one attempt at zero USD");
    Check(activity!.Executions.Single().Dispatch == job.DispatchId && activity.Executions.Single().Version is > 0,
        "production disclosure binds the exact execution version");
    var aggregate = await reports.ProjectAsync(productionSnapshot, workspace, member, null, from, until);
    Check(aggregate?.Report.Modes.Single().DistinctCompleted == 1,
        "authorized production workspace aggregate includes the same Build once");
    var operational = await OperationalIntelligence.ProjectAsync(productionSnapshot, store, workspace, from, until,
        Guid.Parse(job.Work.TaskId), member, default, ReadReview);
    Check(operational.Effects.Single().ProviderOutcome == "Succeeded" && operational.Effects.Single().InputTokens == 590 &&
        operational.Effects.Single().OutputTokens == 379, "project-scoped operational history attributes the exact execution and tokens");
    var missing = await new MemberActivityReports(store, store).ProjectAsync(productionSnapshot, workspace, member, member, from, until);
    Check(missing?.Report.Modes.Single() is { DistinctCompleted: 0, ConfirmedAttempts: 1 },
        "production terminal settlement alone proves one author attempt without protected verification");
    Check(await reports.ProjectAsync(productionSnapshot, Guid.NewGuid(), member, member, from, until) is null &&
        await reports.ProjectAsync(productionSnapshot, workspace, Guid.NewGuid(), member, from, until) is null,
        "production workspace and requester denials remain in force");
    return;
}
if (args.Length != 0) throw new ArgumentException("Use no arguments for deterministic checks.");

var w = Guid.NewGuid();
var ownerId = Guid.NewGuid();
var peer = Guid.NewGuid();
var task = Guid.NewGuid();
var project = Guid.NewGuid();
var repository = Guid.NewGuid();
var runId = Guid.NewGuid();
var dispatchId = Guid.NewGuid();
var pin = new string('a', 64);
var start = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).AddDays(-1);
var enqueued = start.AddMinutes(1);
var transaction = new SchedulingTransaction(SchedulingSnapshot.Empty, start.AddMinutes(-1));
transaction.BootstrapWorkspace(w, ownerId);
transaction.ChangeMembership(w, ownerId, peer, 0, MembershipChange.Invite);
transaction.ChangeMembership(w, peer, peer, 1, MembershipChange.Accept);
var intent = new EngineeringRunIntent(w, ownerId, Guid.NewGuid(), project, Guid.NewGuid(), 1, task, "v1",
    false, runId, WorkflowMode.Build, new(new(Guid.NewGuid(), pin), repository, "local-directory", pin, pin, null), pin);
var input = new ScheduledStepInputs(new(1, pin, "local-author", WorkflowMode.Build, [], []), intent.DirectAuthority(), "checkpoint", [])
{
    MembershipRevision = 1, EngineeringPolicyDigest = pin,
    EngineeringIntent = new(intent, new(w, runId, repository, pin, pin), new("local", "fixture"), pin, pin, 0)
};
var work = new ScheduledWork(runId, "local", task.ToString("D"), project.ToString("D"), "local-build", "v1",
    ExecutionFunding.Local, [], enqueued);
var completed = new ScheduledJob(work, ScheduledState.Completed, enqueued, null, 1, 3,
    Lease: new(runId, "worker", Guid.NewGuid(), 1), LeaseExpiresAt: enqueued.AddMinutes(10),
    DispatchId: dispatchId, TerminalConfirmed: true, Governed: true);
var settlement = new RecordedSettlement(new(Guid.NewGuid(), runId, true, [], $"execution:{dispatchId:N}"), enqueued.AddSeconds(5));
var snapshot = transaction.Snapshot with
{
    Jobs = [completed],
    Clarifications =
    [
        new(Guid.NewGuid(), runId, 1, ClarificationEventKind.Registered, enqueued, ownerId, input, []),
        new(Guid.NewGuid(), runId, 3, ClarificationEventKind.Dispatched, enqueued.AddSeconds(1), ownerId, input, [])
    ],
    Settlements = [settlement]
};
var begun = new ExecutionRecord(dispatchId, work.TaskId, work.ProjectId, work.ProviderId, ExecutionMode.PureInference, enqueued)
    .Start(1, Guid.NewGuid(), enqueued.AddSeconds(1));
var done = begun.Finish(2, enqueued.AddSeconds(5), ExecutionCompletion.FromResult(
    new(CoordinatedExecutionOutcome.Succeeded, CoordinationReason.Completed, [], TimeSpan.Zero, new() { Attempts = 1 })
    { ProviderStatus = ExecutionStatus.Succeeded }, false));
var reviewed = new EngineeringCandidate(runId, "v1",
    System.Collections.Immutable.ImmutableDictionary<string, string>.Empty.Add(repository.ToString("D"), pin),
    ["file.py"], pin, [new("protected", 0)], []) { AuthorDispatch = dispatchId };

async Task<MemberModeActivity> Report(SchedulingSnapshot state, EngineeringCandidate? evidence, ExecutionRecord? execution)
{
    var history = DispatchProxy.Create<IOrchestrationPersistence, ActivityExecutionFixture>();
    ((ActivityExecutionFixture)(object)history).Execution = execution;
    var report = new MemberActivityReports(new SnapshotFixture(state), history, (_, _, _) => Task.FromResult(evidence));
    return (await report.ProjectAsync(state, w, ownerId, ownerId, start, start.AddDays(1)))!.Report.Modes.Single();
}

Check(await Report(snapshot, reviewed, done) is { DistinctProduced: 1, DistinctCompleted: 1, ConfirmedAttempts: 1,
    UnknownAttemptCount: 0, MeanSecondsToOutcome: null }, "verified canonical Build counts once without substituting author latency");
var legacy = snapshot with { Clarifications = [.. snapshot.Clarifications.Select(row => row with
    { Inputs = input with { EngineeringIntent = null } })],
    Settlements = [settlement with { Evidence = settlement.Evidence with { EvidenceReference = "t04-candidate:" + pin } }] };
Check(await Report(legacy, null, null) is { DistinctProduced: 1, DistinctCompleted: 1, ConfirmedAttempts: 0 }, "legacy verification receipt remains compatible");
Check(await Report(snapshot, null, done) is { DistinctProduced: 0, DistinctCompleted: 0, ConfirmedAttempts: 1, KnownOutcomes: 0 }, "completed author without review is not a completed Build");
Check(await Report(snapshot, reviewed with { AuthorDispatch = Guid.NewGuid() }, done) is { DistinctCompleted: 0, KnownOutcomes: 0 },
    "review from another dispatch is rejected");
Check(await Report(snapshot, reviewed with { TaskRevision = "other" }, done) is { DistinctCompleted: 0, KnownOutcomes: 0 },
    "review with different frozen revision is rejected");
Check(await Report(snapshot, reviewed, begun) is { DistinctCompleted: 0, ConfirmedAttempts: 0, UnknownAttemptCount: 1 }, "incomplete execution stays unknown");
Check(await Report(snapshot, reviewed, null) is { DistinctCompleted: 0, ConfirmedAttempts: 0, UnknownAttemptCount: 1 }, "missing execution stays unknown");
Check(await Report(snapshot, reviewed with { Checks = [new("protected", 1)] }, done) is
    { DistinctProduced: 0, DistinctCompleted: 0, FailedOutcomes: 1, KnownOutcomes: 1, ConfirmedAttempts: 1 }, "failed protected check is attributed");
Check(await Report(snapshot, reviewed with { Checks = [new("protected", null)] }, done) is { DistinctCompleted: 0, KnownOutcomes: 0 }, "incomplete check stays unknown");
Check(await Report(snapshot with { Settlements = [settlement, settlement with { Evidence = settlement.Evidence with { Id = Guid.NewGuid() } }] }, reviewed, done) is
    { DistinctCompleted: 1, ConfirmedAttempts: 1 }, "duplicate exact settlement does not double-count");
Check(await Report(snapshot with { Settlements = [settlement, settlement with
    { Evidence = settlement.Evidence with { Id = Guid.NewGuid(), EvidenceReference = $"execution:{Guid.NewGuid():N}" } }] }, reviewed, done)
    is { DistinctCompleted: 0, ConfirmedAttempts: 1 }, "conflicting terminal settlement blocks Build completion");
var duplicateRun = Guid.NewGuid();
var duplicateDispatch = completed with { Work = work with { Id = duplicateRun }, Lease = completed.Lease! with { JobId = duplicateRun },
    Governed = false };
Check(await Report(snapshot with { Jobs = [completed, duplicateDispatch] }, reviewed, done) is
    { DistinctCompleted: 0, ConfirmedAttempts: 0 }, "duplicate execution lineage does not attribute two attempts");
var scoped = new MemberActivityReports(new SnapshotFixture(snapshot));
Check(await scoped.ProjectAsync(snapshot, Guid.NewGuid(), ownerId, ownerId, start, start.AddDays(1)) is null, "foreign workspace denied");
Check(await scoped.ProjectAsync(snapshot, w, peer, ownerId, start, start.AddDays(1)) is null, "peer cannot read another requester");
Check((await scoped.ProjectAsync(snapshot, w, peer, peer, start, start.AddDays(1)))?.Report.Modes.IsEmpty == true,
    "peer self report excludes the foreign requester");
Check((await scoped.ProjectAsync(snapshot, w, ownerId, ownerId, start.AddDays(-1), start))?.Report.Modes.IsEmpty == true,
    "UTC admission cutoff remains exclusive");

static void Check(bool valid, string name)
{
    if (!valid) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
}

sealed class SnapshotFixture(SchedulingSnapshot snapshot) : IAtomicSchedulingStorage
{
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
        throw new NotSupportedException();
}

public class ActivityExecutionFixture : DispatchProxy
{
    public ExecutionRecord? Execution { get; set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        method?.Name == nameof(IOrchestrationPersistence.GetExecutionAsync) && args is [Guid dispatch, CancellationToken]
            ? Task.FromResult(Execution?.ExecutionId == dispatch ? Execution : null)
            : throw new NotSupportedException(method?.Name);
}
