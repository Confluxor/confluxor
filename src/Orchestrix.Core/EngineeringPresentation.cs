using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Workflows;

public enum EngineeringPresentationKind { Graph, Candidate, Review, PublicationManifest }

public sealed record EngineeringPresentationBinding(Guid Workspace, Guid TaskId, Guid Run, Guid Actor,
    string Revision, string Policy, long ObservationVersion, EngineeringPresentationKind Kind, string? CandidateReference)
{
    public static EngineeringPresentationBinding? Authorize(Guid workspace, Guid task, Guid actor, Guid run,
        EngineeringPresentationKind kind, long version, StepInputAuthority? authority, ScheduledJob? job, ClarificationEvent? checkpoint,
        WorkspaceMembership? member, string? reference, DateTimeOffset time)
    {
        if (workspace==Guid.Empty || task==Guid.Empty || actor==Guid.Empty || run==Guid.Empty || !Enum.IsDefined(kind) ||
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
        if (kind==EngineeringPresentationKind.PublicationManifest && (checkpoint.Kind!=ClarificationEventKind.Dispatched ||
            !inputs.Evaluate(WorkflowBoundary.PreparePublication,time).Covered)) return null;
        return new(workspace,task,run,actor,authority.Scope.Revision,policy,kind==EngineeringPresentationKind.Graph ? version : job.Version,kind,
            kind==EngineeringPresentationKind.Graph ? null : reference);
    }
}

public sealed record EngineeringPresentationRows(EngineeringPresentationBinding Binding, StepInputAuthority Authority,
    SchedulingSnapshot Snapshot);

public interface IEngineeringPresentationReader
{
    Task<EngineeringPresentationRows?> ReadPresentationRowsAsync(Guid workspace, Guid task, Guid actor, Guid run,
        EngineeringPresentationKind kind, CancellationToken token);
}

public sealed record PresentedEngineering<T>(EngineeringPresentationBinding Binding, T Value) where T : class;
