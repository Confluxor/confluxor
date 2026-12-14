using System.Reflection;
using Confluxor.Core;
using Confluxor.Core.Observability;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var start = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
var end = start.AddDays(1);
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var task = Guid.NewGuid().ToString("D");
var otherTask = Guid.NewGuid().ToString("D");
var project = Guid.NewGuid().ToString("D");
var otherProject = Guid.NewGuid().ToString("D");
var transaction = new SchedulingTransaction(SchedulingSnapshot.Empty, start.AddDays(-2));
transaction.BootstrapWorkspace(workspace, owner);
var cases = new List<(ScheduledJob Job, ClarificationEvent Registration, ClarificationEvent Dispatch, ExecutionRecord? Execution)>();
Add(WorkflowMode.Analyze, project, task, start.AddHours(-2));
Add(WorkflowMode.Analyze, project, task, start);
Add(WorkflowMode.Analyze, otherProject, task, start.AddHours(1));
Add(WorkflowMode.Assist, project, task, start.AddHours(2));
Add(WorkflowMode.Assist, project, task, start.AddHours(3));
Add(WorkflowMode.Assist, project, otherTask, start.AddHours(-1), confirmed: false);
Add(WorkflowMode.Assist, project, otherTask, start.AddHours(4));
Add(WorkflowMode.Assist, otherProject, otherTask, start.AddHours(5), confirmed: false);
Add(WorkflowMode.Analyze, project, task, end);

// Persisted records can be enumerated in either order. Dispatch time, not input order,
// determines which confirmed attempt first occupies a task/project/mode group.
var snapshot = transaction.Snapshot with
{
    Jobs = [.. cases.AsEnumerable().Reverse().Select(item => item.Job)],
    Clarifications = [.. cases.SelectMany(item => new[] { item.Registration, item.Dispatch })]
};
var executionReader = DispatchProxy.Create<IOrchestrationPersistence, ExecutionReads>();
((ExecutionReads)(object)executionReader).Executions = cases.Where(item => item.Execution is not null)
    .ToDictionary(item => item.Job.DispatchId!.Value, item => item.Execution!);
var reports = new MemberActivityReports(new SnapshotReads(snapshot), executionReader);
var report = await reports.ProjectAsync(snapshot, workspace, owner, owner, start, end)
    ?? throw new InvalidOperationException("Owner report was refused.");
var analyze = report.Report.Modes.Single(mode => mode.Mode == WorkflowMode.Analyze);
var assist = report.Report.Modes.Single(mode => mode.Mode == WorkflowMode.Assist);
Check(analyze is { DistinctRequested: 2, ConfirmedAttempts: 2, Retries: 1, KnownOutcomes: 2 },
    "Analyze retry uses the earlier UTC-period dispatch but excludes another project and the exclusive end");
Check(assist is { DistinctRequested: 3, ConfirmedAttempts: 3, Retries: 1, KnownOutcomes: 3, UnknownAttemptCount: 1 },
    "Assist retries stay in their mode and ignore unconfirmed prior attempts and other tasks");
Check(report.Executions.Length == cases.Count &&
      report.Executions.ToDictionary(item => item.Dispatch, item => item.Version).Count == cases.Count &&
      cases.All(item => report.Executions.Single(read => read.Dispatch == item.Job.DispatchId).Version == item.Execution?.Version),
    "Activity binds once per dispatch to the recorded execution version, including incomplete evidence");

void Add(WorkflowMode mode, string projectId, string taskId, DateTimeOffset enqueued, bool confirmed = true)
{
    const string provider = "deterministic-fixture";
    var run = Guid.NewGuid();
    var dispatch = Guid.NewGuid();
    var startAttempt = enqueued.AddSeconds(1);
    var finishAttempt = enqueued.AddSeconds(2);
    var input = new ScheduledStepInputs(new(1, "revision", "analyze", mode, [], []),
        new(new(workspace.ToString("D"), taskId, "revision"), owner, owner, []), "checkpoint", []);
    var work = new ScheduledWork(run, provider, taskId, projectId, "fixture", "revision", ExecutionFunding.Local, [], enqueued);
    var job = new ScheduledJob(work, confirmed ? ScheduledState.Completed : ScheduledState.Dispatching, enqueued,
        null, 1, 3, Lease: new(run, "worker", Guid.NewGuid(), 1), LeaseExpiresAt: startAttempt.AddMinutes(5),
        DispatchId: dispatch, TerminalConfirmed: confirmed, Governed: true);
    var execution = new ExecutionRecord(dispatch, taskId, projectId, provider, ExecutionMode.PureInference, enqueued)
        .Start(1, Guid.NewGuid(), startAttempt);
    if (confirmed)
        execution = execution.Finish(2, finishAttempt, ExecutionCompletion.FromResult(
            new(CoordinatedExecutionOutcome.Succeeded, CoordinationReason.Completed, [], TimeSpan.Zero, new() { Attempts = 1 })
            { ProviderStatus = ExecutionStatus.Succeeded }, false));
    cases.Add((job, new(Guid.NewGuid(), run, 1, ClarificationEventKind.Registered, enqueued, owner, input, []),
        new(Guid.NewGuid(), run, 3, ClarificationEventKind.Dispatched, startAttempt, owner, input, []), execution));
}

static void Check(bool passing, string description)
{
    if (!passing) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
}

sealed class SnapshotReads(SchedulingSnapshot snapshot) : IAtomicSchedulingStorage
{
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
        throw new NotSupportedException();
}

public class ExecutionReads : DispatchProxy
{
    public IReadOnlyDictionary<Guid, ExecutionRecord> Executions { get; set; } = new Dictionary<Guid, ExecutionRecord>();

    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        method?.Name == nameof(IOrchestrationPersistence.GetExecutionAsync) && args is [Guid dispatch, CancellationToken]
            ? Task.FromResult(Executions.GetValueOrDefault(dispatch))
            : throw new NotSupportedException(method?.Name);
}
