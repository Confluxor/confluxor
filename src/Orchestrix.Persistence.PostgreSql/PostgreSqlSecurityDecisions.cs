using System.Security.Cryptography;
using System.Text;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IOperationalSecurityStore
{
    public Task RecordSystemDecisionAsync(SecurityDecision decision, CancellationToken token)
        => RecordSecurityDecisionAsync(decision, null, token);

    private Task RecordSecurityDecisionAsync(SecurityDecision decision, GovernanceAttribution? attribution,
        CancellationToken token)
    {
        if (!Enum.IsDefined(decision)) throw new ArgumentOutOfRangeException(nameof(decision));
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable."));
            await AppendOperationalEventsAsync(db, [SecurityEvent(decision, null, null, null, null, null, new DateTimeOffset(now))
                with { Governance = attribution }], ct);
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
        var outcome = result.Status switch
        {
            SchedulingStatus.Applied => GovernanceOutcome.Allowed,
            SchedulingStatus.AlreadyApplied => GovernanceOutcome.Replayed,
            SchedulingStatus.Conflict => GovernanceOutcome.Conflict,
            _ => GovernanceOutcome.Denied
        };
        if (operation is SchedulingMutation.Acquire acquire && result.Job is { Governed: true } limitJob &&
            result.Reason is SchedulingReason.MissingCapacity or SchedulingReason.MissingEstimate or
                SchedulingReason.CapacityExhausted or SchedulingReason.AttemptLimit &&
            SchedulingEventProjection.TeamRegistration(stored.Clarifications, acquire.Job) is { } registration)
        {
            var scope = registration.Inputs.Authority.Scope;
            var run = SchedulingEventProjection.RunFor(acquire.Job, limitJob, registration,
                parent => SchedulingEventProjection.TeamRegistration(stored.Clarifications, parent));
            var rule = result.RefusedResource?.Kind is ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit or
                ResourceKind.MemberAllowanceUsd or ResourceKind.UsageCredits
                ? GovernanceRule.FinancialAuthority : GovernanceRule.DispatchAuthority;
            return SecurityEvent(SecurityDecision.AuthorityDenied,
                Guid.TryParse(scope.Workspace, out var workspace) ? workspace : null,
                Guid.TryParse(scope.Task, out var task) ? task : null, acquire.Job, null, result.Reason, now, run) with
            {
                Governance = new(rule, GovernanceOutcome.Denied, Guid.NewGuid(), registration.Inputs.Authority.Requester,
                    PolicyDigest: registration.Inputs.EngineeringPolicyDigest, After: (int)result.Reason,
                    Resource: result.RefusedResource?.Kind, CapacityScope: result.RefusalScope)
            };
        }
        if (operation is SchedulingMutation.Prerequisites prerequisites)
        {
            var registered = SchedulingEventProjection.TeamRegistration(stored.Clarifications, prerequisites.Job.Work.Id);
            var scope = registered?.Inputs.Authority.Scope;
            var id = scope is null ? (Guid?)null : prerequisites.Job.Work.Id;
            return new OperationalEvent(0, 1, "job",
                Guid.TryParse(scope?.Workspace, out var workspace) ? workspace : null,
                Guid.TryParse(scope?.Task, out var task) ? task : null, id, id,
                result.Job?.Lease?.Epoch, result.Job?.DispatchId, null, result.Job?.Version,
                (int?)result.Job?.State, (int)result.Reason, now, default, null, null)
            {
                Governance = new(GovernanceRule.PrerequisiteAuthority,
                    result.Status == SchedulingStatus.Deferred ? GovernanceOutcome.Unconfirmed : outcome,
                    Guid.NewGuid(), registered?.Inputs.Authority.Requester, PolicyDigest: registered?.Inputs.EngineeringPolicyDigest,
                    Before: (int)prerequisites.Boundary, After: (int)result.Status)
            };
        }
        if (operation is SchedulingMutation.CancelEngineering cancellation)
        {
            // A masked denial cannot assign caller-selected identifiers to a tenant's archive.
            var actor = cancellation.Principal == Guid.Empty ? (Guid?)null : cancellation.Principal;
            var prior = stored.Jobs.SingleOrDefault(j => j.Work.Id == result.Job?.Work.Id);
            var attribution = new GovernanceAttribution(GovernanceRule.Cancellation, outcome, Guid.NewGuid(),
                actor, Before: (int?)prior?.State, After: (int?)result.Job?.State);
            if (result.Job is not { } job)
                return SecurityEvent(SecurityDecision.AuthorizationDenied, null, null, null, null, SchedulingReason.PolicyDenied, now)
                    with { Governance = attribution };
            return new OperationalEvent(0, 1, "job", cancellation.Workspace, cancellation.Task,
                job.Work.Id, job.Work.Id, job.Lease?.Epoch, job.DispatchId, cancellation.Principal, job.Version,
                (int)job.State, (int)SchedulingReason.Cancelled, now, default, null, null) { Governance = attribution };
        }

        if (operation is SchedulingMutation.ConfigureWorkspaceFunding funding)
        {
            var actor = funding.Actor == Guid.Empty ? (Guid?)null : funding.Actor;
            var authorized = result.Status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied or SchedulingStatus.Conflict;
            // This is normalized public policy material, not a provider price claim or secret.
            var seal = authorized ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                FormattableString.Invariant($"orchestrix-workspace-funding-v1\n{funding.Workspace:D}\n{funding.Definition.Id:D}\n{funding.Definition.Resource.Kind}\n{funding.Definition.Limit:G29}\n{funding.Definition.InitialConsumed:G29}")))) : null;
            return new OperationalEvent(0, 1, "capacity", authorized ? funding.Workspace : null, null,
                null, null, null, null, authorized ? funding.Definition.Id : null, null,
                null, (int)result.Reason, now, default, null, null)
            {
                Governance = new(GovernanceRule.FinancialAuthority, outcome, Guid.NewGuid(), actor,
                    PolicyDigest: seal, After: (int)result.Status)
            };
        }

        if (operation is SchedulingMutation.ApproveDraft approval)
            return Draft(approval.Manifest, approval.Request, GovernanceRule.DraftApproval, outcome, "draft-approval");

        if (operation is SchedulingMutation.ClaimDraft claim &&
            stored.DraftIntents.SingleOrDefault(i => i.Digest == claim.Digest && i.Manifest.Run == claim.Run) is { } claimIntent)
            return Draft(claimIntent.Manifest, claim.Request, GovernanceRule.DraftPublication, outcome, "draft-publication");

        if (operation is SchedulingMutation.DraftReceipt receipt &&
            stored.DraftIntents.SingleOrDefault(i => i.Digest == receipt.Digest && i.Manifest.Run == receipt.Run) is { } receiptIntent)
        {
            // An exact receipt replay also returns Applied. Only the winning transaction completed the reconciliation.
            var completed = receipt.IsReconciliation && result.Status == SchedulingStatus.Applied &&
                !stored.DraftEvents.Any(entry => entry.Digest == receipt.Digest && entry.Receipt is not null);
            return Draft(receiptIntent.Manifest, receipt.Request,
                receipt.IsReconciliation ? GovernanceRule.DraftReconciliation : GovernanceRule.DraftPublication,
                result.Status == SchedulingStatus.Applied ? GovernanceOutcome.Resolved : outcome, "draft-publication",
                completed ? DraftGovernanceStage.ReconciliationCompleted : null);
        }

        return DeniedTransition(operation, result, stored, now);

        OperationalEvent Draft(DraftReviewManifest manifest, Guid request, GovernanceRule rule, GovernanceOutcome outcome,
            string kind, DraftGovernanceStage? stage = null) =>
            new OperationalEvent(0, 1, kind, manifest.Workspace, manifest.Task, manifest.Run, manifest.Run, null, null, manifest.Reviewer,
                null, (int?)stage, (int)result.Reason, now, default, null, null)
            {
                Governance = new(rule, outcome, request == Guid.Empty ? Guid.NewGuid() : request, manifest.Reviewer,
                    manifest.Seal(), manifest.PolicyDigest)
            };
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
