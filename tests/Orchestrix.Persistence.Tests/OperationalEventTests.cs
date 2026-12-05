using System.Diagnostics;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;
using static ConfigurationTests;

internal static class OperationalEventTests
{
    internal static Task ProjectScopedParallelChanges()
    {
        var workspace = Guid.NewGuid();
        var task = Guid.NewGuid();
        var parent = Guid.NewGuid();
        var checkpoint = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var before = SchedulingSnapshot.Empty;
        var inputs = new ScheduledStepInputs(null, new(new(workspace.ToString(), task.ToString(), "raw-secret-fixture"),
            Guid.NewGuid(), null, []), "raw-secret-fixture", []) { MembershipRevision = 1 };
        var ids = new[] { parent, Guid.NewGuid(), Guid.NewGuid() };
        var roles = new[] { "", "author", "coauthor" };
        var jobs = ids.Select((id, i) => new ScheduledJob(new(id, "synthetic-secret-attribute", task.ToString(), null,
            i == 0 ? "raw-secret-fixture" : $"v02-stage:{parent:N}:{checkpoint:N}:{roles[i]}:{new string('a',64)}",
            "raw-secret-fixture", ExecutionFunding.Local, [], now), ScheduledState.Queued, now, now, 0, 1,
            Governed: true)).ToArray();
        var after = before with
        {
            Jobs = [..jobs], Clarifications = [..jobs.Select(job => new ClarificationEvent(Guid.NewGuid(),
                job.Work.Id, 1, ClarificationEventKind.Registered, now, null, inputs, []))]
        };
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == EngineTrace.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData
        };
        ActivitySource.AddActivityListener(listener);
        using var activity = EngineTrace.Start(EngineOperation.Admission);
        var records = SchedulingEventProjection.Changes(before, after, now).ToArray();
        Check(records.Length == 6 && records.All(e => e.Run == parent && e.Workspace == workspace &&
            e.TaskId == task && e.SchemaVersion == 1 && e.ObservedAt == now && e.TraceId == activity!.TraceId.ToHexString() &&
            e.SpanId == activity.SpanId.ToHexString()), "Genuine activity, scoped graph and observed time are retained.");
        Check(records.Where(e => e.Kind == "job").Select(e => e.Job).SequenceEqual(ids.Select(id => (Guid?)id)),
            "Parent, author and coauthor share their run and retain distinct jobs.");
        Check(records.All(e => !e.ToString().Contains("secret", StringComparison.OrdinalIgnoreCase)),
            "Unchecked provider, task revision and checkpoint strings cannot enter the DTO.");
        Check(!SchedulingEventProjection.Changes(after, after, now).Any(), "A replay emits no additional events.");
        var unbound = after with { Clarifications = [..after.Clarifications.Select(c =>
            c with { Inputs = c.Inputs with { MembershipRevision = null } })] };
        Check(SchedulingEventProjection.Changes(before, unbound, now).All(e => e.Workspace is null && e.TaskId is null),
            "Unbound historical task scopes remain inaccessible to tenant queries.");
        return Task.CompletedTask;
    }

    internal static Task ProjectReservationUnknownsAndCorrections()
    {
        var job = Guid.NewGuid();
        var account = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var unknown = SchedulingSnapshot.Empty with { Reservations = [new(job, 1, account, 5, 5, null)] };
        var settled = unknown with { Reservations = [new(job, 1, account, 5, 0, 2)],
            Settlements = [new(new(Guid.NewGuid(), job, true, [], "raw-secret-fixture"), now.AddMinutes(-4))] };
        var reserve = SchedulingEventProjection.Changes(SchedulingSnapshot.Empty, unknown, now).Single();
        var events = SchedulingEventProjection.Changes(unknown, settled, now).ToArray();
        Check(reserve is { Kind: "reservation", Held: 5, Reserved: 5, Actual: null, LeaseEpoch: 1 } &&
            reserve.SourceId == account, "Unknown hold carries account and attempt.");
        Check(events.Single(e => e.Kind == "reservation") is { Held: 0, Reserved: 5, Actual: 2 },
            "Capture the replacement reservation snapshot.");
        var settlement = events.Single(e => e.Kind == "settlement");
        Check(settlement.SourceId == settled.Settlements[0].Evidence.Id && settlement.ObservedAt == now.AddMinutes(-4) &&
            settlement.Actual is null, "Late settlement keeps its own immutable evidence identity and observation time.");
        Check(!SchedulingEventProjection.Changes(settled, settled, now).Any(), "Idempotent accounting replay.");
        return Task.CompletedTask;
    }
}
