using System.Collections.Immutable;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

public sealed record EligibleSchedulingCandidate(ScheduledJob Job, ClarificationEvent? Checkpoint);

/// <summary>Returns due, currently authorized jobs in domain priority order at a single storage instant.</summary>
public interface IEligibleSchedulingReader
{
    Task<ImmutableArray<EligibleSchedulingCandidate>> ReadEligibleCandidatesAsync(bool engineering, int? limit,
        CancellationToken token);
}

/// <summary>Current authority relevant to one job. A source read is global by task identity, including foreign matches.</summary>
public sealed record JobAuthorityEvidence(ScheduledJob Job, ClarificationEvent? Latest, ScheduledJob? Parent,
    ClarificationEvent? ParentCheckpoint, bool WorkspaceExists, ImmutableArray<WorkspaceMembership> Members,
    WorkSourceState? TaskSource)
{
    public WorkspaceProviderPolicy? ProviderPolicy { get; init; }
}

public sealed partial class DurableScheduling
{
    internal Task<ImmutableArray<EligibleSchedulingCandidate>> ReadEligibleCandidatesAsync(bool engineering, int? limit,
        CancellationToken token)
    {
        if (storage is IEligibleSchedulingReader reader) return reader.ReadEligibleCandidatesAsync(engineering, limit, token);
        return storage.TransactAsync(tx =>
        {
            var checkpoints = tx.Snapshot.Clarifications.ToLookup(c => c.JobId);
            var eligible = engineering ? tx.EligibleEngineering() : tx.Eligible(limit!.Value);
            return eligible.Select(j => new EligibleSchedulingCandidate(j, checkpoints[j.Work.Id].LastOrDefault())).ToImmutableArray();
        }, token);
    }
}

public sealed partial class SchedulingTransaction
{
    public static bool IsDueAndAuthorized(JobAuthorityEvidence evidence, DateTimeOffset now) =>
        evidence.Job.State is ScheduledState.Queued or ScheduledState.Deferred &&
        evidence.Job.EligibleAt <= now && CurrentJobAuthority(evidence, now);

    /// <summary>The author has settled and only the checks are outstanding. They need the same current authority as a new claim.</summary>
    public static bool MayResumeBuildVerification(JobAuthorityEvidence evidence, DateTimeOffset now) =>
        evidence.Job is { State: ScheduledState.Completed, TerminalConfirmed: true, DispatchId: not null } &&
        evidence.Latest is { Kind: ClarificationEventKind.Dispatched, Inputs.EngineeringIntent.Intent:
            { Mode: WorkflowMode.Build, Policy.SourceKind: "remote-git" or "local-directory" or "local-git" } intent } &&
        intent.Run == evidence.Job.Work.Id && CurrentJobAuthority(evidence, now);

    private static bool CurrentJobAuthority(JobAuthorityEvidence evidence, DateTimeOffset now) =>
        MembershipAllows(evidence, now) &&
        (evidence.ProviderPolicy is null || evidence.ProviderPolicy.Valid && evidence.Latest is { } latest &&
            TryWorkspace(latest.Inputs.Authority.Scope.Workspace, out var workspace) &&
            evidence.ProviderPolicy.Workspace == workspace &&
            evidence.ProviderPolicy.Allows(evidence.Job.Work, latest.Inputs));

    private static bool ValidCheckpoint(ScheduledJob job, ClarificationEvent checkpoint) =>
        job.Governed && checkpoint.JobId == job.Work.Id && checkpoint.Id != Guid.Empty && checkpoint.Version >= 1 &&
        checkpoint.Version <= job.Version && Enum.IsDefined(checkpoint.Kind) && MatchesScope(job.Work, checkpoint.Inputs);

    private static bool MembershipAllows(JobAuthorityEvidence evidence, DateTimeOffset now, bool committedDispatch = false)
    {
        var job = evidence.Job;
        if (!job.Governed) return evidence.TaskSource is null;
        if (evidence.Latest is not { } latest || !ValidCheckpoint(job, latest) || !CurrentMember(latest.Inputs)) return false;
        return GeneratedParentAllows(job, id => evidence.Parent?.Work.Id == id ? evidence.Parent : null,
            id => id == job.Work.Id ? latest : evidence.ParentCheckpoint?.JobId == id ? evidence.ParentCheckpoint : null,
            inputs => evidence.Parent is { } parent && evidence.ParentCheckpoint is { } checkpoint &&
                ValidCheckpoint(parent, checkpoint) && CurrentMember(inputs), now);

        bool CurrentMember(ScheduledStepInputs inputs)
        {
            var authority = inputs.Authority;
            if (!TryWorkspace(authority.Scope.Workspace, out var workspace) || !evidence.WorkspaceExists)
                return inputs.MembershipRevision is null && evidence.TaskSource is null;
            if (!CurrentMembershipAllows(inputs, evidence.Members.SingleOrDefault(m =>
                m.Workspace == workspace && m.Principal == authority.Requester))) return false;
            if (evidence.TaskSource is not { } source) return true;
            var intent = inputs.EngineeringIntent?.Intent ?? evidence.ParentCheckpoint?.Inputs.EngineeringIntent?.Intent;
            if (!Guid.TryParse(authority.Scope.Task, out var taskId) ||
                source.Registration.Key.Workspace != workspace || source.Tasks is not [var task] ||
                task.Id != taskId || task.Source != source.Registration.Key) return false;
            var item = Project(source, task, now, id => source.Enabled && source.Registration.Readers.Contains(id) &&
                evidence.Members.Any(m => m.Workspace == workspace && m.Principal == id && m.Status == MembershipStatus.Active),
                requireFresh: !committedDispatch || intent is not { Imported: true, Policy.BuildPolicy: not null, TaskContentRevision: not null });
            return MatchesImportedAuthority(authority, item, intent);
        }
    }
}
