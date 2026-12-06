using System.Collections.Immutable;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Core.Scheduling;

/// <summary>One consistent read of the records needed to fence an acknowledged team dispatch.</summary>
public interface IDispatchAuthorityReader
{
    Task<DispatchAuthorityEvidence?> ReadDispatchAuthorityAsync(LeaseIdentity lease, Guid dispatch,
        CancellationToken token);
}

public sealed record DispatchAuthorityEvidence(ScheduledJob Job, ClarificationEvent Registered, ClarificationEvent Latest,
    ScheduledJob? Parent, ClarificationEvent? ParentCheckpoint, ImmutableArray<WorkspaceMembership> Members,
    WorkSourceState? TaskSource, bool WorkspaceUsesCredit, MemberCreditEvent? Enrollment, CapacityDefinition? Allowance, ResourceReservation? AllowanceHold)
{
    // Only this referenced parent can affect a generated stage. Domain validation checks the entire reference.
    public static Guid? ReferencedParent(ScheduledWork work) =>
        work.WorkReference.Split(':') is ["v02-stage", var id, _, _, _] && Guid.TryParseExact(id, "N", out var parent)
            ? parent : null;
}

public sealed partial class DurableScheduling
{
    public async Task<bool> MayInvokeTeamDispatchAsync(LeaseIdentity lease, Guid dispatch, TimeProvider clock,
        CancellationToken token = default)
    {
        if (storage is IDispatchAuthorityReader reader)
        {
            var evidence = await reader.ReadDispatchAuthorityAsync(lease, dispatch, token).ConfigureAwait(false);
            return evidence is not null && SchedulingTransaction.MayInvokeTeamDispatch(evidence, lease, dispatch, clock.GetUtcNow());
        }
        // A store without scoped reads retains the original full integrity and authority checks.
        var snapshot = await storage.ReadAsync(token).ConfigureAwait(false);
        var utc = clock.GetUtcNow();
        var tx = new SchedulingTransaction(snapshot, utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond)));
        return snapshot.Jobs.SingleOrDefault(j => j.Work.Id == lease.JobId)?.Lease == lease &&
            tx.MayInvokeDispatched(lease.JobId, dispatch);
    }
}

public sealed partial class SchedulingTransaction
{
    internal static bool MayInvokeTeamDispatch(DispatchAuthorityEvidence evidence, LeaseIdentity lease, Guid dispatch, DateTimeOffset now)
    {
        var job = evidence.Job;
        if (job.State != ScheduledState.Dispatching || !job.Governed || job.Work.Id != lease.JobId ||
            lease.Token == Guid.Empty || lease.Epoch != job.Claims || job.Lease != lease ||
            dispatch == Guid.Empty || job.DispatchId != dispatch || job.LeaseExpiresAt is not { } until || until <= now)
            return false;
        Validate(job.Work);
        var registered = evidence.Registered;
        var latest = evidence.Latest;
        if (!Matches(job, latest) || !Matches(job, registered) || registered.Kind != ClarificationEventKind.Registered ||
            latest.Kind != ClarificationEventKind.Dispatched || registered.Version > latest.Version ||
            latest.Inputs.Authority.Requester != registered.Inputs.Authority.Requester ||
            latest.Inputs.Authority.Scope != registered.Inputs.Authority.Scope || !CurrentMember(latest.Inputs))
            return false;

        if (!GeneratedParentAllows(job, id => evidence.Parent?.Work.Id == id ? evidence.Parent : null,
                id => id == job.Work.Id ? latest : evidence.ParentCheckpoint?.JobId == id ? evidence.ParentCheckpoint : null,
                inputs => evidence.Parent is { } parent && evidence.ParentCheckpoint is { } checkpoint &&
                    Matches(parent, checkpoint) && CurrentMember(inputs), now))
            return false;

        if (!evidence.WorkspaceUsesCredit) return evidence.Enrollment is null && evidence.Allowance is null && evidence.AllowanceHold is null;
        var grant = evidence.Enrollment;
        var hold = evidence.AllowanceHold;
        var quote = registered.Inputs.UsageQuote;
        return grant?.Command.Change == MemberCreditChange.EnrolPilot &&
            TryWorkspace(registered.Inputs.Authority.Scope.Workspace, out var workspace) && grant.Workspace == workspace &&
            grant.Member == registered.Inputs.Authority.Requester && evidence.Allowance is { } account &&
            account.Id == grant.Command.Operation && MatchesEnrollment(account, grant) && hold is not null &&
            hold.JobId == lease.JobId && hold.Epoch == lease.Epoch && hold.AccountId == grant.Command.Operation &&
            CurrentQuote(job, quote, now) && hold.Reserved == quote!.MaximumUsd &&
            hold.Held == hold.Reserved && hold.Actual is null;

        static bool Matches(ScheduledJob job, ClarificationEvent checkpoint) =>
            job.Governed && checkpoint.JobId == job.Work.Id && checkpoint.Id != Guid.Empty && checkpoint.Version >= 1 &&
            checkpoint.Version <= job.Version && Enum.IsDefined(checkpoint.Kind) && MatchesScope(job.Work, checkpoint.Inputs);

        bool CurrentMember(ScheduledStepInputs inputs)
        {
            var authority = inputs.Authority;
            if (!TryWorkspace(authority.Scope.Workspace, out var workspace) ||
                !CurrentMembershipAllows(inputs, evidence.Members.SingleOrDefault(m =>
                    m.Workspace == workspace && m.Principal == authority.Requester))) return false;
            if (evidence.TaskSource is not { } source) return true;
            if (!Guid.TryParse(authority.Scope.Task, out var taskId) ||
                source.Registration.Key.Workspace != workspace || source.Tasks is not [var task] ||
                task.Id != taskId || task.Source != source.Registration.Key) return false;

            var item = Project(source, task, now, id => source.Enabled && source.Registration.Readers.Contains(id) &&
                evidence.Members.Any(m => m.Workspace == workspace && m.Principal == id && m.Status == MembershipStatus.Active));
            return MatchesImportedAuthority(authority, item);
        }
    }
}
