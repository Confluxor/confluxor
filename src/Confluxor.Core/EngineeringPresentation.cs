using System.Collections.Immutable;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public enum EngineeringPresentationKind { Graph, Candidate, Review, PublicationManifest }

public sealed record EngineeringPresentationBinding(Guid Workspace, Guid TaskId, Guid Run, Guid Actor,
    string Revision, string Policy, long ObservationVersion, EngineeringPresentationKind Kind, string? CandidateReference)
{
    public DateTimeOffset? ExpiresAt { get; init; }
    public long? BuildVersion { get; init; }

    public static EngineeringPresentationBinding? Authorize(Guid workspace, Guid task, Guid actor, Guid run,
        EngineeringPresentationKind kind, long version, StepInputAuthority? authority, ScheduledJob? job, ClarificationEvent? checkpoint,
        WorkspaceMembership? member, string? reference, DateTimeOffset time, DateTimeOffset? sourceExpiry=null)
    {
        if (sourceExpiry<=time || workspace==Guid.Empty || task==Guid.Empty || actor==Guid.Empty || run==Guid.Empty || !Enum.IsDefined(kind) ||
            authority?.Requester!=actor || job is not {Governed:true} || job.Work.Id!=run || checkpoint?.JobId!=run ||
            job.Work.WorkReference.StartsWith("v02-stage:",StringComparison.Ordinal) || checkpoint?.Inputs is not { } inputs ||
            inputs.EngineeringPolicyDigest is not { } policy || inputs.Definition==null || inputs.Authority.Scope!=authority.Scope ||
            inputs.Authority.Requester!=actor || job.Work.WorkVersion!=authority.Scope.Revision ||
            !Guid.TryParse(authority.Scope.Workspace,out var registered) || registered!=workspace ||
            !Guid.TryParse(authority.Scope.Task,out var registeredTask) || registeredTask!=task) return null;
        if (kind!=EngineeringPresentationKind.Graph)
        {
            const string prefix="t04-candidate:";
            if (job.State!=ScheduledState.Completed || inputs.Definition.Mode!=WorkflowMode.Build ||
                member is not {Status:MembershipStatus.Active} || member.Workspace!=workspace || member.Principal!=actor ||
                member.Revision!=inputs.MembershipRevision || reference?.StartsWith(prefix,StringComparison.Ordinal)!=true ||
                reference.Length!=prefix.Length+64 || !reference[prefix.Length..].All(char.IsAsciiHexDigit)) return null;
        }
        var cutoff=sourceExpiry;
        if (kind==EngineeringPresentationKind.PublicationManifest)
        {
            if (checkpoint.Kind!=ClarificationEventKind.Dispatched || inputs.Authority.Owner != authority.Owner ||
                inputs.Authority.Delegates.IsDefault || !inputs.Authority.Delegates.SequenceEqual(authority.Delegates)) return null;
            var evaluated=inputs.Evaluate(WorkflowBoundary.PreparePublication,time);
            if (!evaluated.Covered) return null;
            var ages=inputs.Definition.Requirements.ToDictionary(rule=>rule.Key,rule=>rule.MaximumAge,StringComparer.Ordinal);
            foreach (var item in evaluated.Citations)
            {
                var remaining=ages[item.Key]-(time-item.Provenance.ObservedAt);
                var expiry=remaining>=DateTimeOffset.MaxValue-time ? DateTimeOffset.MaxValue : time+remaining;
                if (cutoff==null || expiry<cutoff) cutoff=expiry;
            }
            // A future observation can introduce a contradiction before current evidence expires.
            foreach (var item in inputs.Evidence)
                if (item.Scope==authority.Scope && ages.ContainsKey(item.Key) && item.Provenance.ObservedAt>time &&
                    (cutoff==null || item.Provenance.ObservedAt<cutoff)) cutoff=item.Provenance.ObservedAt;
        }
        return new EngineeringPresentationBinding(workspace,task,run,actor,authority.Scope.Revision,policy,
            kind==EngineeringPresentationKind.Graph ? version : job.Version,kind,kind==EngineeringPresentationKind.Graph ? null : reference)
            { ExpiresAt=cutoff };
    }
}

public sealed record EngineeringPresentationRows(EngineeringPresentationBinding Binding, StepInputAuthority Authority,
    SchedulingSnapshot Snapshot)
{
    public EngineeringRunLineage? Lineage { get; init; }
    public BuildRunProgress? Lifecycle { get; init; }
    public ImmutableArray<BuildAttemptProgress> Attempts { get; init; } = [];
}

public sealed record EngineeringRunLineage(Guid Head, Guid? Predecessor, Guid? Successor);

public interface IEngineeringPresentationReader
{
    Task<EngineeringPresentationRows?> ReadPresentationRowsAsync(Guid workspace, Guid task, Guid actor, Guid run,
        EngineeringPresentationKind kind, CancellationToken token);
}

public sealed record PresentedEngineering<T>(EngineeringPresentationBinding Binding, T Value) where T : class
{
    public RemoteDraftSource? RemoteSource { get; init; }
}
