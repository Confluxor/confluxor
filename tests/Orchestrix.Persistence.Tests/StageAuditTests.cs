using System.Text.Json.Nodes;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

internal static class StageAuditTests
{
    internal static Task GeneratedStageReplayKeepsItsParentRun()
    {
        _ = Evidence();
        return Task.CompletedTask;
    }

    internal static JsonObject Evidence()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        var parent = Guid.NewGuid();
        var child = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        var task = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var checkpoint = Guid.NewGuid();
        var lease = new LeaseIdentity(child, "fixture", Guid.NewGuid(), 1);
        var parentWork = new ScheduledWork(parent, "fixture", task.ToString("D"), null, "root", "v1",
            ExecutionFunding.Local, [new(new(ResourceKind.Attempts), 1)], now);
        var root = new ScheduledJob(parentWork, ScheduledState.Queued, now, now, 0, 1, Governed: true);
        var childWork = parentWork with { Id = child, WorkReference = $"v02-stage:{parent:N}:{checkpoint:N}:author:{new string('a',64)}" };
        var stage = new ScheduledJob(childWork, ScheduledState.Completed, now, null, 1, 4, lease, now.AddMinutes(1),
            Guid.NewGuid(), true, Governed: true);
        var inputs = new ScheduledStepInputs(null, new(new(workspace.ToString("D"), task.ToString("D"), "v1"), actor, actor, []),
            "fixture", []) { MembershipRevision = 1 };
        var rootRegistration = new ClarificationEvent(checkpoint, parent, 1, ClarificationEventKind.Registered, now, actor, inputs, []);
        var childRegistration = rootRegistration with { Id = Guid.NewGuid(), JobId = child };
        var settled = new SettlementEvidence(Guid.NewGuid(), child, true, [], "fixture");
        var ledger = SchedulingSnapshot.Empty with
        {
            Jobs = [root,stage], Clarifications = [rootRegistration,childRegistration], Settlements = [new(settled, now)]
        };
        var replay = new SchedulingTransaction(ledger, now.AddHours(1)).Settle(lease, settled);
        var command = new SchedulingMutation.Settle(lease, settled);
        if (replay.Status != SchedulingStatus.AlreadyApplied) throw new Exception("The settled attempt did not replay.");

        var evidence = Decision(ledger);
        RequireRun(evidence, parent);
        // Job-row renewal has a bounded child snapshot and passes the separately read parent registration.
        var single = ledger with { Jobs = [stage], Clarifications = [childRegistration] };
        RequireRun(Decision(single, rootRegistration), parent);
        RequireRun(Decision(single), child);
        var foreign = rootRegistration with { Inputs = inputs with { Authority = inputs.Authority with
            { Scope = inputs.Authority.Scope with { Workspace = Guid.NewGuid().ToString("D") } } } };
        var foreignLedger = ledger with { Clarifications = [foreign,childRegistration] };
        RequireRun(Decision(foreignLedger), child);
        RequireRun(Decision(single, foreign), child);
        RequireRun(Decision(single, rootRegistration with { Inputs = inputs with { MembershipRevision = null } }), child);
        return new JsonObject
        {
            ["workspace"] = workspace.ToString(), ["task"] = task.ToString(), ["parent"] = parent.ToString(),
            ["child"] = child.ToString(), ["eventRun"] = evidence.Run.ToString(), ["eventJob"] = evidence.Job.ToString(),
            ["recorded"] = evidence.ObservedAt.ToString("O"), ["kind"] = evidence.Kind, ["state"] = evidence.State
        };

        OperationalEvent Decision(SchedulingSnapshot snapshot, ClarificationEvent? bound = null) =>
            PostgreSqlOrchestrationPersistence.DeniedTransition(command, replay, snapshot, now, bound)
            ?? throw new Exception("Financial replay was absent from the audit.");
        void RequireRun(OperationalEvent row, Guid run)
        {
            if (row.Run != run || row.Job != child || row.TaskId != task || row.Workspace != workspace ||
                row.State != (int)SecurityDecision.FinancialReplay || row.LeaseEpoch != lease.Epoch)
                throw new Exception("Financial replay has the wrong stage, run, tenant or epoch.");
        }
    }
}
