using System.Collections.Immutable;

namespace Orchestrix.Core.Scheduling;

/// <summary>Fenced single-job updates that change neither balances nor authority.</summary>
public interface IJobSchedulingTransitions
{
    Task<SchedulingResult> RenewAsync(LeaseIdentity lease, TimeSpan duration, CancellationToken token);
    Task<SchedulingResult> WakeAsync(Guid id, DateTimeOffset eligibleAt, CancellationToken token);
}

public enum SchedulingProbe { Eligible, Engineering, Expired }

/// <summary>A read at one consistent instant. A positive discovery hint confers no authority.</summary>
public interface ISchedulingReads
{
    Task<bool> MayHaveWorkAsync(SchedulingProbe probe, CancellationToken token);
    Task<JobCheckpoint> ReadCheckpointAsync(Guid id, long epoch, CancellationToken token);
}

/// <summary>Discovery hints from one storage snapshot. Recovery may make additional work eligible.</summary>
public interface IEngineeringPollReader
{
    Task<(bool Expired, bool Eligible)> ProbeEngineeringPollAsync(CancellationToken token);
}

public sealed record ReservedResource(CapacityScope Scope, string? ScopeId, ResourceKey Resource, decimal Held);
public sealed record JobCheckpoint(ScheduledJob? Job, ClarificationEvent? Current,
    ClarificationEvent? Registration, ImmutableArray<ReservedResource> Reservations)
{
    public void Validate()
    {
        foreach (var entry in new[] { Current, Registration })
            if (entry is not null && (Job is not { Governed: true } ||
                entry.JobId != Job.Work.Id || entry.Version < 1 || entry.Version > Job.Version ||
                !SchedulingTransaction.MatchesScope(Job.Work, entry.Inputs)))
                throw new InvalidOperationException("Inconsistent scheduling checkpoint.");
    }
}

public sealed partial class DurableScheduling
{
    internal async Task<SchedulingResult> DenyAdmissionAsync(Observability.SecurityDecision decision, SchedulingReason reason, CancellationToken token)
    {
        if (storage is Observability.IOperationalSecurityStore store)
            await store.RecordSystemDecisionAsync(decision, token);
        return new(SchedulingStatus.Denied, reason);
    }

    internal Task<bool> MayHaveWorkAsync(SchedulingProbe probe, CancellationToken token) =>
        storage is ISchedulingReads reader ? reader.MayHaveWorkAsync(probe, token) : Task.FromResult(true);

    internal async Task<JobCheckpoint> ReadCheckpointAsync(Guid id, long epoch, CancellationToken token)
    {
        if (storage is ISchedulingReads reader) return await reader.ReadCheckpointAsync(id, epoch, token);
        var snapshot = await storage.ReadAsync(token);
        var checkpoints = snapshot.Clarifications.Where(c => c.JobId == id);
        var reservations = from r in snapshot.Reservations
                           where r.JobId == id && r.Epoch == epoch
                           join a in snapshot.Accounts on r.AccountId equals a.Definition.Id
                           select new ReservedResource(a.Definition.Scope, a.Definition.ScopeId, a.Definition.Resource, r.Held);
        return new(snapshot.Jobs.SingleOrDefault(j => j.Work.Id == id), checkpoints.LastOrDefault(),
            checkpoints.FirstOrDefault(c => c.Kind == ClarificationEventKind.Registered), reservations.ToImmutableArray());
    }
}

/// <summary>Fresh publication authority and accepted evidence under the scheduler writer fence.</summary>
public interface IDraftPublicationEvidenceReader
{
    Task<string?> ReadPublicationEvidenceAsync(Guid workspace, Guid task, Guid actor, Guid run,
        string revision, string policy, CancellationToken token);
}

public interface IDraftSchedulingReader
{
    Task<DraftSchedulingHistory> ReadDraftHistoryAsync(string digest, CancellationToken token);
}

public sealed record DraftSchedulingHistory(ImmutableArray<Workflows.DraftPublicationIntent> Intents,
    ImmutableArray<Workflows.DraftPublicationEvent> Events)
{
    public ImmutableArray<Workflows.DraftContinuationEvent> Continuations { get; init; } = [];
}

public sealed partial class DurableScheduling
{
    internal async Task<DraftSchedulingHistory> ReadDraftHistoryAsync(string digest, CancellationToken token)
    {
        if (storage is IDraftSchedulingReader drafts) return await drafts.ReadDraftHistoryAsync(digest, token);
        var all = await storage.ReadAsync(token);
        return new(all.DraftIntents.Where(i => i.Digest == digest).ToImmutableArray(),
            all.DraftEvents.Where(e => e.Digest == digest).ToImmutableArray())
            { Continuations = all.DraftContinuations.Where(e => e.Digest == digest).ToImmutableArray() };
    }
}
