using Orchestrix.Core.Workflows;

namespace Orchestrix.Core.Scheduling;

public readonly record struct ReservationTotals(decimal Held, decimal Actual);

/// <summary>Closed set of transitions with known storage dependencies. Arbitrary callbacks use the complete ledger.</summary>
public abstract record SchedulingMutation
{
    private SchedulingMutation() { }
    public sealed record ApproveDraft(DraftReviewManifest Manifest, string Digest, Func<bool> HasCurrentIdentity) : SchedulingMutation;
    public sealed record ClaimDraft(Guid Run, string Digest, Func<bool> HasCurrentIdentity) : SchedulingMutation;
    public sealed record DraftReceipt(Guid Run, string Digest, PublishedDraft Receipt) : SchedulingMutation;
    public sealed record Acquire(Guid Job, string Worker, Guid Token, TimeSpan Duration) : SchedulingMutation;
    public sealed record Dispatch(LeaseIdentity Lease, Guid Identity) : SchedulingMutation;
    public sealed record GovernedDispatch(ScheduledJob Job, Guid Identity, ScheduledStepInputs Inputs) : SchedulingMutation;
    public sealed record Prerequisites(ScheduledJob Job, ScheduledStepInputs Inputs, WorkflowBoundary Boundary) : SchedulingMutation;
    public sealed record Defer(LeaseIdentity Lease, DateTimeOffset? Until) : SchedulingMutation;
    public sealed record Cancel(Guid Job) : SchedulingMutation;
    public sealed record Settle(LeaseIdentity Lease, SettlementEvidence Evidence) : SchedulingMutation;
    public sealed record Reconcile(SettlementEvidence Evidence) : SchedulingMutation;

    public SchedulingResult Apply(SchedulingTransaction tx) => this switch
    {
        ApproveDraft a => a.HasCurrentIdentity() ? tx.RecordDraftIntent(a.Manifest, a.Digest) : new(SchedulingStatus.Denied),
        ClaimDraft c => new(c.HasCurrentIdentity() && tx.ClaimDraftCreate(c.Digest) ? SchedulingStatus.Applied : SchedulingStatus.Conflict),
        DraftReceipt r => new(tx.RecordDraftReceipt(r.Digest, r.Receipt) ? SchedulingStatus.Applied : SchedulingStatus.Conflict),
        Acquire a => tx.Acquire(a.Job, a.Worker, a.Token, a.Duration),
        Dispatch d => tx.Dispatch(d.Lease, d.Identity),
        GovernedDispatch g => tx.DispatchGoverned(g.Job, g.Identity, g.Inputs),
        Prerequisites p => tx.CheckPrerequisites(p.Job.Work.Id, p.Job.Version, p.Inputs, p.Boundary),
        Defer d => tx.Defer(d.Lease, d.Until),
        Cancel c => tx.Cancel(c.Job),
        Settle s => tx.Settle(s.Lease, s.Evidence),
        Reconcile r => tx.Reconcile(r.Evidence),
        _ => throw new InvalidOperationException("Unsupported scheduling operation.")
    };
}

public interface ISchedulingMutations
{
    Task<SchedulingResult> ApplyAsync(SchedulingMutation mutation, CancellationToken token);
    Task<int> RecoverExpiredAsync(CancellationToken token);
}

public sealed partial class DurableScheduling
{
    internal Task<SchedulingResult> ApplyAsync(SchedulingMutation mutation, CancellationToken token) =>
        storage is ISchedulingMutations operations ? operations.ApplyAsync(mutation, token) :
            storage.TransactAsync(mutation.Apply, token);
}
