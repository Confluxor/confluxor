using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IOperationalSecurityStore
{
    public Task RecordSystemDecisionAsync(SecurityDecision decision, CancellationToken token)
    {
        if (!Enum.IsDefined(decision)) throw new ArgumentOutOfRangeException(nameof(decision));
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable."));
            await AppendOperationalEventsAsync(db, [SecurityEvent(decision, null, null, null, null, null, new DateTimeOffset(now))], ct);
            committing();
            await transaction.CommitAsync(ct);
            return true;
        }, token);
    }

    private static OperationalEvent SecurityEvent(SecurityDecision decision, Guid? workspace, Guid? task, Guid? job,
        long? epoch, SchedulingReason? reason, DateTimeOffset now, Guid? run = null) =>
        new(0, 1, "security-decision", workspace, task, run, job, epoch, null, null, null, (int)decision,
            (int?)reason, now, default, null, null);

    private static OperationalEvent? AuditSchedulingDecision(SchedulingMutation? operation, SchedulingResult result,
        SchedulingSnapshot stored, DateTimeOffset now)
    {
        if (operation is not SchedulingMutation.CancelEngineering cancellation)
            return DeniedTransition(operation, result, stored, now);

        // Resolve the actor and scope from the authorized run. A masked denial cannot
        // assign caller-selected identifiers to another tenant's journal.
        if (result.Job is not { } job)
            return SecurityEvent(SecurityDecision.AuthorizationDenied, null, null, null, null, SchedulingReason.PolicyDenied, now);
        return new OperationalEvent(0, 1, "job", cancellation.Workspace, cancellation.Task,
            job.Work.Id, job.Work.Id, job.Lease?.Epoch, job.DispatchId, cancellation.Principal, job.Version,
            (int)job.State, (int)SchedulingReason.Cancelled, now, default, null, null);
    }

    internal static OperationalEvent? DeniedTransition(SchedulingMutation? operation, SchedulingResult result,
        SchedulingSnapshot stored, DateTimeOffset now, ClarificationEvent? parentRegistration = null)
    {
        var decision = (operation, result.Status, result.Reason) switch
        {
            (SchedulingMutation.Settle or SchedulingMutation.Reconcile, SchedulingStatus.AlreadyApplied, _) => SecurityDecision.FinancialReplay,
            (SchedulingMutation.Settle or SchedulingMutation.Reconcile, SchedulingStatus.Conflict, SchedulingReason.Replay) => SecurityDecision.ConflictingEvidence,
            (SchedulingMutation.ApproveDraft, SchedulingStatus.AlreadyApplied, _) => SecurityDecision.RepeatedPublication,
            (SchedulingMutation.ApproveDraft or SchedulingMutation.ClaimDraft or SchedulingMutation.DraftReceipt, SchedulingStatus.Conflict, _) => SecurityDecision.PublicationConflict,
            (_, SchedulingStatus.Conflict or SchedulingStatus.Denied, SchedulingReason.StaleLease or SchedulingReason.LeaseExpired) => SecurityDecision.StaleLease,
            (_, SchedulingStatus.Denied, SchedulingReason.PolicyDenied) => SecurityDecision.AuthorityDenied,
            _ => (SecurityDecision?)null
        };
        if (!decision.HasValue) return null;
        // Scope only from the committed registration. An unchecked caller-supplied job ID cannot label a tenant.
        var id = result.Job?.Work.Id;
        var job = stored.Jobs.SingleOrDefault(j => j.Work.Id == id);
        var registration = job?.Governed == true ? SchedulingEventProjection.TeamRegistration(stored.Clarifications, id) : null;
        if (registration is not null && Guid.TryParse(registration.Inputs.Authority.Scope.Workspace, out var workspace) &&
            Guid.TryParse(registration.Inputs.Authority.Scope.Task, out var task))
        {
            var run = SchedulingEventProjection.RunFor(id, job, registration, parent => parentRegistration?.JobId == parent
                ? parentRegistration : SchedulingEventProjection.TeamRegistration(stored.Clarifications, parent));
            return SecurityEvent(decision.Value, workspace, task, id, job?.Lease?.Epoch, result.Reason, now, run);
        }
        return SecurityEvent(decision.Value, null, null, null, null, result.Reason, now);
    }
}
