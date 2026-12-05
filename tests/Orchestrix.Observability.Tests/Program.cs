using System.Collections.Immutable;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;

var cases = new (string Name, Action Check)[]
{
    ("V04 dispatch-cutoff USD estimate, paired variance and scoped repository attribution", OperationalEstimateCases.Run),
    ("V04 financial attribution, scoped quality and incomplete coverage", OperationalIntelligenceCases.Funding),
    ("V04 durable incident state transitions and replay", OperationalIntelligenceCases.IncidentLifecycle),
    ("V04 versioned controlled quality, cost, latency and routing changes", OperationalIntelligenceCases.Drift),
    ("accounting replay, late settlement and scope", Accounting),
    ("projected trace omits synthetic secrets", Correlation),
    ("versioned fixed-fixture drift and review reversal", Drift),
    ("alert deduplication, missing data and recovery", Alerts),
    ("retention boundary, loss and clock reversal", Retention)
};

var failures = 0;
foreach (var test in cases)
{
    try { test.Check(); Console.WriteLine($"PASS {test.Name}"); }
    catch (Exception error) { failures++; Console.WriteLine($"FAIL {test.Name}: {error.Message}"); }
}
Console.WriteLine($"{cases.Length - failures} passed, {failures} failed, 0 skipped.");
return failures == 0 ? 0 : 1;

static void Accounting()
{
    var (clock, journal, correlation) = Setup();
    var money = new ResourceDimension(ResourceKind.MonetarySpend, Currency: 1);
    var credits = new ResourceDimension(ResourceKind.UsageCredits);
    var source = Guid.NewGuid();
    var original = EvidenceProjection.Accounting(correlation, source, 0, 1, clock.Now.AddMinutes(-3),
        money, 12.40m, 13m, null).ToArray();
    var settled = original.Select(item => item with
    {
        Revision = 2,
        OccurredAt = clock.Now.AddMinutes(-1),
        Value = item.Signal == Signal.Actual ? 12.80m : item.Value
    }).ToArray();
    // Later observation arrives first.
    foreach (var item in settled.Concat(original)) Check(journal.Record(item) == RecordResult.Recorded);
    Check(journal.Record(settled[2]) == RecordResult.Replay);
    Check(journal.Record(settled[2] with { Value = 15 }) == RecordResult.Conflict);
    foreach (var item in EvidenceProjection.Accounting(correlation, source, 1, 1, clock.Now,
                 credits, 3m, 4m, null))
        Check(journal.Record(item) == RecordResult.Recorded);
    var view = journal.Read(correlation.Task, correlation.Task)!;
    var summary = TelemetryEvaluation.Accounting(view);
    var monetary = summary.Single(row => row.Resource == money);
    Check(monetary.KnownActual == 12.80m && monetary.ReconciliationDifference == -0.20m &&
          monetary.UnknownActual == 0 && monetary.ComparableCount == 1);
    var quota = summary.Single(row => row.Resource == credits);
    Check(quota.UnknownActual == 1 && quota.ReconciliationDifference is null);
    Check(journal.Read(null, correlation.Task) is null);
    Check(journal.Read(correlation.Task with { Scope = Guid.NewGuid() }, correlation.Task) is null);
    Check(journal.Read(correlation.Task, correlation.Task with { Task = Guid.NewGuid() }) is null);
}

static void Correlation()
{
    const string marker = "SYNTHETIC_SECRET_MARKER";
    var (clock, journal, correlation) = Setup();
    var work = new ScheduledWork(Guid.NewGuid(), marker + "-provider", marker + "-task", marker + "-project",
        marker + "-work", marker + "-version", default, [], clock.Now.AddMinutes(-3));
    var execution = new ExecutionRecord(Guid.NewGuid(), work.TaskId, work.ProjectId, work.ProviderId,
        default, clock.Now.AddMinutes(-2)).Start(1, Guid.NewGuid(), clock.Now.AddMinutes(-1));
    var result = new CoordinatedExecutionResult(CoordinatedExecutionOutcome.Succeeded, default, [],
        TimeSpan.FromSeconds(3), new()) { ProviderStatus = ExecutionStatus.Succeeded, FinalResponse = marker };
    execution = execution.Finish(2, clock.Now, ExecutionCompletion.FromResult(result, false));
    var job = new ScheduledJob(work, ScheduledState.Completed, work.EligibleAt, null, 2, 5,
        DispatchId: execution.ExecutionId);
    correlation = correlation with { Job = work.Id, Execution = execution.ExecutionId, Attempt = execution.Attempt!.AttemptId,
        ModelVersion = null };
    var stage = new PersistedStageEvidence(execution.ExecutionId, 1, new(default, default, clock.Now));
    foreach (var item in EvidenceProjection.Execution(correlation, job, execution, [stage]))
        Check(journal.Record(item) == RecordResult.Recorded);
    var view = journal.Read(correlation.Task, correlation.Task)!;
    Check(view.Events.Length == 7 && view.Events.All(item => item.Correlation == correlation));
    Check(view.Events.Single(item => item.Signal == Signal.ProviderSucceeded).Value == 1);
    Check(TelemetryEvaluation.Latency(view, Signal.ExecutionDurationTicks).P95Ticks == TimeSpan.FromSeconds(3).Ticks);
    Check(!JsonSerializer.Serialize(view).Contains(marker, StringComparison.Ordinal));
}

static void Drift()
{
    var (clock, journal, correlation) = Setup();
    var evaluation = new EvaluationCohort(1, 2, 3);
    var cohort = new ModelCohort(1, 2, 3, 4, evaluation);
    var fixture = Guid.NewGuid();
    var second = Guid.NewGuid();
    var baseline = new DriftBaseline(Guid.NewGuid(), cohort,
        ImmutableDictionary<Guid, bool>.Empty.Add(fixture, true).Add(second, true), 2, 0.25m);
    var valid = new TelemetryEvent(correlation, Signal.ReviewedFixture, fixture, 0, 1,
        clock.Now.AddMinutes(-1), 0, Cohort: evaluation);
    Check(journal.Record(valid) == RecordResult.Recorded);
    Check(journal.Record(valid with { Source = Guid.NewGuid(), Value = 1 }) == RecordResult.Recorded);
    Check(TelemetryEvaluation.Drift(journal.Read(correlation.Task, correlation.Task)!, baseline).Status ==
        DriftStatus.InsufficientData);
    Check(journal.Record(valid with { Source = second, Value = 1 }) == RecordResult.Recorded);
    Check(TelemetryEvaluation.Drift(journal.Read(correlation.Task, correlation.Task)!, baseline) is
        { Status: DriftStatus.Regression, Drop: 0.5m, Samples: 2 });
    Check(journal.Record(valid with { Revision = 2, OccurredAt = clock.Now, Value = 1 }) == RecordResult.Recorded);
    Check(TelemetryEvaluation.Drift(journal.Read(correlation.Task, correlation.Task)!, baseline) is
        { Status: DriftStatus.WithinThreshold, Drop: 0m, Samples: 2 });
    var decision = Guid.NewGuid();
    Check(journal.Record(EvidenceProjection.QualityDecision(correlation, evaluation, decision, 1,
        clock.Now.AddMinutes(-1), true)) == RecordResult.Recorded);
    Check(journal.Record(EvidenceProjection.QualityDecision(correlation, evaluation, decision, 2,
        clock.Now, false)) == RecordResult.Recorded);
    Check(TelemetryEvaluation.Quality(journal.Read(correlation.Task, correlation.Task)!, cohort) == new QualitySummary(0, 1, 0));
}

static void Alerts()
{
    var (clock, journal, correlation) = Setup();
    var task = correlation.Task;
    var rule = new AlertRule(Guid.NewGuid(), Signal.QueueDepth, TimeSpan.FromMinutes(1), 5);
    var entry = new TelemetryEvent(correlation, Signal.QueueDepth, Guid.NewGuid(), 0, 1, clock.Now, 7);
    Check(journal.Record(entry) == RecordResult.Recorded);
    var opened = TelemetryEvaluation.Alert(journal.Read(task, task)!, task, rule, clock.Now);
    Check(opened.Transition == AlertTransition.Opened);
    Check(TelemetryEvaluation.Alert(journal.Read(task, task)!, task, rule, clock.Now, opened.State).Transition ==
        AlertTransition.Active);
    clock.Now += TimeSpan.FromMinutes(1);
    var missing = TelemetryEvaluation.Alert(journal.Read(task, task)!, task, rule, clock.Now, opened.State);
    Check(missing is { Transition: AlertTransition.InsufficientData, State.Active: true });
    Check(journal.Record(entry with { Revision = 2, OccurredAt = clock.Now, Value = 2 }) == RecordResult.Recorded);
    Check(TelemetryEvaluation.Alert(journal.Read(task, task)!, task, rule, clock.Now, missing.State).Transition ==
        AlertTransition.Recovered);
    Check(!JsonSerializer.Serialize(opened).Contains("SYNTHETIC_SECRET_MARKER", StringComparison.Ordinal));
}

static void Retention()
{
    var (clock, journal, correlation) = Setup(capacity: 1);
    var entry = new TelemetryEvent(correlation, Signal.Ready, Guid.NewGuid(), 0, 1, clock.Now, 1);
    Check(journal.Record(entry) == RecordResult.Recorded);
    Check(journal.Record(entry with { Source = Guid.NewGuid() }) == RecordResult.Full);
    Check(journal.RejectedAtCapacity == 1);
    clock.Now += TimeSpan.FromMinutes(5);
    Check(journal.Read(correlation.Task, correlation.Task)!.Events.IsEmpty);
    clock.Now -= TimeSpan.FromMinutes(1);
    Check(journal.Record(entry) == RecordResult.OutsideRetention);
    Check(journal.Record(entry with { Source = Guid.NewGuid(), OccurredAt = clock.Now }) == RecordResult.Recorded);
}

static (ManualClock, TelemetryJournal, TelemetryCorrelation) Setup(int capacity = 100)
{
    var clock = new ManualClock();
    return (clock, new(clock, TimeSpan.FromMinutes(5), capacity),
        new(new(Guid.NewGuid(), Guid.NewGuid()), Provider: 1, Model: 2, ModelVersion: 3, TaskClass: 4));
}

static void Check(bool condition)
{
    if (!condition) throw new InvalidOperationException("Unexpected synthetic result.");
}

sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}
