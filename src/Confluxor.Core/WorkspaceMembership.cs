using System.Collections.Immutable;
using Confluxor.Core.Workflows;


namespace Confluxor.Core.Scheduling;

public enum WorkspaceRole { Engineer, Administrator }
public enum MembershipStatus { Invited, Active, Disabled }
public enum MembershipChange { Invite, Accept, Disable, ChangeRole }

public sealed record WorkspaceMembership(Guid Workspace, Guid Principal, long Revision,
    WorkspaceRole Role, MembershipStatus Status);

// The previous state is the preceding revision for this workspace and principal.
// A null actor denotes initial provisioning by the trusted operator.
public sealed record MembershipEvent(WorkspaceMembership Membership, Guid? Actor, DateTimeOffset RecordedAt);

public sealed partial class SchedulingTransaction
{
    private readonly List<MembershipEvent> membershipEvents;
    private readonly Dictionary<(Guid Workspace, Guid Principal), WorkspaceMembership> memberships;
    private readonly HashSet<Guid> workspaces;

    public WorkspaceMembership? FindMembership(Guid workspace, Guid principal) =>
        memberships.GetValueOrDefault((workspace, principal));

    internal ImmutableArray<WorkspaceMembership> ReadWorkspaceDirectory(Guid principal, Guid after, int maximumRows) =>
        memberships.Values.Where(member => member.Principal == principal && member.Workspace.CompareTo(after) > 0 &&
                member.Status is MembershipStatus.Active or MembershipStatus.Invited)
            .OrderBy(member => member.Workspace).Take(maximumRows).ToImmutableArray();

    public bool IsActiveMember(Guid workspace, Guid principal) =>
        FindMembership(workspace, principal)?.Status == MembershipStatus.Active;

    public ImmutableArray<MembershipEvent>? ReadMembershipHistory(Guid workspace, Guid actor) =>
        FindMembership(workspace, actor) is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator }
            ? membershipEvents.Where(e => e.Membership.Workspace == workspace).ToImmutableArray()
            : null;

    /// <summary>Trusted startup composition only. The first workspace event permanently closes bootstrap.</summary>
    public SchedulingStatus BootstrapWorkspace(Guid workspace, Guid administrator)
    {
        if (workspace == Guid.Empty || administrator == Guid.Empty) return SchedulingStatus.Denied;
        if (workspaces.Contains(workspace))
            return membershipEvents.Any(e => e.Membership.Workspace == workspace &&
                e.Membership.Principal == administrator && e.Actor is null)
                ? SchedulingStatus.AlreadyApplied : SchedulingStatus.Conflict;
        RecordMembership(new(workspace, administrator, 1, WorkspaceRole.Administrator, MembershipStatus.Active), null);
        return SchedulingStatus.Applied;
    }

    public SchedulingStatus ChangeMembership(Guid workspace, Guid actor, Guid principal, long expectedRevision,
        MembershipChange change, WorkspaceRole? role = null) =>
        ChangeMembership(workspace, actor, principal, expectedRevision, change, role, now);

    private SchedulingStatus ChangeMembership(Guid workspace, Guid actor, Guid principal, long expectedRevision,
        MembershipChange change, WorkspaceRole? role, DateTimeOffset recordedAt)
    {
        if (workspace == Guid.Empty || actor == Guid.Empty || principal == Guid.Empty || expectedRevision < 0 ||
            !Enum.IsDefined(change) || (change == MembershipChange.ChangeRole) != role.HasValue ||
            (role.HasValue && !Enum.IsDefined(role.Value)))
            return SchedulingStatus.Denied;
        var current = FindMembership(workspace, principal);
        if (change == MembershipChange.Accept)
        {
            if (principal != actor || current?.Status != MembershipStatus.Invited) return SchedulingStatus.Denied;
        }
        else if (FindMembership(workspace, actor) is not { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator })
            return SchedulingStatus.Denied;
        if ((current?.Revision ?? 0) != expectedRevision) return SchedulingStatus.Conflict;

        WorkspaceMembership? updated = (change, current) switch
        {
            (MembershipChange.Invite, null) => new(workspace, principal, 1, WorkspaceRole.Engineer, MembershipStatus.Invited),
            (MembershipChange.Invite, { Status: MembershipStatus.Disabled } disabled) =>
                disabled with { Role = WorkspaceRole.Engineer, Status = MembershipStatus.Invited },
            (MembershipChange.Accept, { Status: MembershipStatus.Invited } invited) => invited with { Status = MembershipStatus.Active },
            (MembershipChange.Disable, { Status: MembershipStatus.Invited or MembershipStatus.Active } enabled) =>
                enabled with { Status = MembershipStatus.Disabled },
            (MembershipChange.ChangeRole, { Status: MembershipStatus.Active } active) when active.Role != role =>
                active with { Role = role!.Value },
            _ => null
        };
        if (updated is null) return SchedulingStatus.Conflict;
        if (current is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator } &&
            updated is not { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator } &&
            !memberships.Values.Any(member => member.Workspace == workspace && member.Principal != principal &&
                member is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator }))
            return SchedulingStatus.Denied;

        RecordMembership(updated with { Revision = checked(expectedRevision + 1) }, actor, recordedAt);
        return SchedulingStatus.Applied;
    }

    internal static bool TryWorkspace(string value, out Guid workspace) =>
        Guid.TryParse(value, out workspace) && workspace != Guid.Empty;

    private EngineeringIntentExecution? GeneratedStageIntentFor(ScheduledStepInputs inputs) =>
        Guid.TryParseExact(inputs.Checkpoint, "N", out var id) && jobs.TryGetValue(id, out var job)
            ? GeneratedStageIntent(job.Work.WorkReference) : null;

    internal bool BindMembership(ScheduledWork work, ScheduledStepInputs inputs, bool requireWorkspace, out ScheduledStepInputs bound)
    {
        bound = inputs with { MembershipRevision = null };
        if (!BacklogAllows(inputs.Authority, inputs.EngineeringIntent?.Intent ?? GeneratedStageIntent(work.WorkReference)?.Intent)) return false;
        if (!TryWorkspace(inputs.Authority.Scope.Workspace, out var workspace) || !workspaces.Contains(workspace))
            return !requireWorkspace;
        if (FindMembership(workspace, inputs.Authority.Requester) is not { Status: MembershipStatus.Active } member)
            return false;
        bound = bound with { MembershipRevision = member.Revision };
        return true;
    }

    internal bool MembershipAllows(ScheduledStepInputs inputs) => MembershipAllows(inputs, admittedSource: false);

    private bool MembershipAllows(ScheduledStepInputs inputs, bool admittedSource)
    {
        var intent = inputs.EngineeringIntent?.Intent ?? GeneratedStageIntentFor(inputs)?.Intent;
        if (!(admittedSource && intent is { Imported: true, Policy.BuildPolicy: not null }
            ? AdmittedBuildBacklogAllows(inputs.Authority, intent) : BacklogAllows(inputs.Authority, intent))) return false;
        if (!TryWorkspace(inputs.Authority.Scope.Workspace, out var workspace) || !workspaces.Contains(workspace))
            return inputs.MembershipRevision is null;
        return CurrentMembershipAllows(inputs, FindMembership(workspace, inputs.Authority.Requester));
    }

    private static bool CurrentMembershipAllows(ScheduledStepInputs inputs, WorkspaceMembership? member) =>
        inputs.MembershipRevision is { } revision && member is { Status: MembershipStatus.Active } &&
        member.Revision == revision;

    internal bool MayReplayGovernedWork(Guid workId, ScheduledStepInputs inputs)
    {
        if (!jobs.TryGetValue(workId, out var job)) return true;
        var checkpoint = clarifications.LastOrDefault(e => e.JobId == workId);
        if (inputs.MembershipRevision is null && (checkpoint is null ||
            !TryWorkspace(checkpoint.Inputs.Authority.Scope.Workspace, out var existingWorkspace) ||
            !workspaces.Contains(existingWorkspace)))
            return true;
        return job.Governed && checkpoint?.Inputs is { } registered &&
            registered.Authority.Scope == inputs.Authority.Scope &&
            registered.Authority.Requester == inputs.Authority.Requester &&
            registered.MembershipRevision == inputs.MembershipRevision && registered.UsageQuote == inputs.UsageQuote;
    }

    internal bool MayInvokeDispatched(Guid jobId, Guid dispatchId) =>
        jobs.TryGetValue(jobId, out var job) && job.State == ScheduledState.Dispatching &&
        job.DispatchId == dispatchId && job.LeaseExpiresAt > now && MembershipAllows(job) &&
        ProviderPolicyAllows(job) && CreditAllowsDispatch(job) && GeneratedStagePrerequisitesSettled(job.Work.WorkReference);

    private bool MembershipAllows(ScheduledJob job) => MembershipAllows(job, admittedSource: false);

    private bool MembershipAllows(ScheduledJob job, bool admittedSource) =>
        job.Governed ? clarifications.LastOrDefault(e => e.JobId == job.Work.Id) is { } checkpoint &&
            MembershipAllows(checkpoint.Inputs, admittedSource) && GeneratedParentAllows(job) : !IsImportedTask(job.Work.TaskId);

    private bool MayActInWorkspace(string scope, Guid actor) =>
        !TryWorkspace(scope, out var workspace) || !workspaces.Contains(workspace) || IsActiveMember(workspace, actor);

    private void ValidateMembershipHistory()
    {
        foreach (var history in membershipEvents.GroupBy(e => (e.Membership.Workspace, e.Membership.Principal)))
        {
            long revision = 0;
            foreach (var entry in history.OrderBy(e => e.Membership.Revision))
            {
                var member = entry.Membership;
                if (member.Workspace == Guid.Empty || member.Principal == Guid.Empty ||
                    member.Revision != ++revision || !Enum.IsDefined(member.Role) || !Enum.IsDefined(member.Status) ||
                    entry.Actor == Guid.Empty || (entry.Actor is null && member is not
                        { Revision: 1, Role: WorkspaceRole.Administrator, Status: MembershipStatus.Active }))
                    throw new InvalidOperationException("Invalid workspace membership history.");
            }
        }

        foreach (var history in membershipEvents.GroupBy(e => e.Membership.Workspace))
            if (history.Count(entry => entry.Actor is null) != 1 ||
                !memberships.Values.Any(member => member.Workspace == history.Key &&
                    member is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator }))
                throw new InvalidOperationException("Workspace administrator history is unavailable.");
    }

    private void RecordMembership(WorkspaceMembership membership, Guid? actor, DateTimeOffset? recordedAt = null)
    {
        memberships[(membership.Workspace, membership.Principal)] = membership;
        workspaces.Add(membership.Workspace);
        membershipEvents.Add(new(membership, actor, recordedAt ?? now));
    }
}
