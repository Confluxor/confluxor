using System.Globalization;
using System.Text;

namespace Orchestrix.Core.Scheduling;

public sealed record PersonalWorkspaceCommand(Guid Operation, long ExpectedRevision, string DisplayName)
{
    public bool Valid => Operation != Guid.Empty && ExpectedRevision >= 0 && ValidName(DisplayName);
    public static bool ValidName(string? name) => name is { Length: > 0 and <= 128 } &&
        name.Trim() == name && name.IsNormalized() && name.EnumerateRunes().All(r =>
            Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));
}
public sealed record PersonalWorkspaceClaim(Guid Workspace, Guid Owner, Guid Operation, Guid Receipt, string DisplayName);
public sealed record PersonalWorkspaceStatus(string State, int Revision, Guid? PersonalWorkspace = null, Guid? ReadinessReceipt = null);
public sealed record PersonalWorkspaceDecision(SchedulingStatus Status, PersonalWorkspaceClaim? Claim = null);

public static class PersonalWorkspaceAuthority
{
    public static PersonalWorkspaceStatus Describe(PersonalWorkspaceClaim? prior, bool existing, Guid actor, WorkspaceMembership? membership) =>
        prior != null && prior.Owner == actor && membership is { Status: MembershipStatus.Active } &&
        membership.Principal == actor && membership.Workspace == prior.Workspace
            ? new("claimed", 1, prior.Workspace, prior.Receipt) : prior != null || existing ? new("existing", 1) : new("unclaimed", 0);

    public static PersonalWorkspaceDecision Admit(PersonalWorkspaceClaim? prior, bool existing, Guid actor,
        WorkspaceMembership? membership, PersonalWorkspaceCommand command)
    {
        if (actor == Guid.Empty || !command.Valid) return new(SchedulingStatus.Denied);
        if (prior != null && prior.Owner == actor && membership is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator } &&
            membership.Principal == actor && membership.Workspace == prior.Workspace && prior.Operation == command.Operation &&
            prior.DisplayName == command.DisplayName && command.ExpectedRevision == 0) return new(SchedulingStatus.AlreadyApplied, prior);
        if (prior != null || existing || command.ExpectedRevision != 0) return new(SchedulingStatus.Conflict);
        return new(SchedulingStatus.Applied, new(Guid.NewGuid(), actor, command.Operation, Guid.NewGuid(), command.DisplayName));
    }
}

public interface IPersonalWorkspaceStore
{
    Task<PersonalWorkspaceStatus?> ReadPersonalWorkspaceAsync(Guid actor, Guid authorityReceipt, Func<bool> currentOwner, CancellationToken token);
    Task<PersonalWorkspaceDecision> ClaimPersonalWorkspaceAsync(Guid actor, Guid authorityReceipt, PersonalWorkspaceCommand command, Func<bool> currentOwner, CancellationToken token);
}


public sealed record OwnerBootstrapFence(Guid Owner, Guid Receipt, Guid? Previous, string Revision, string OperatorDigest);
public interface IOwnerBootstrapFenceStore
{
    Task<Guid?> CurrentOwnerFenceAsync(Guid owner, CancellationToken token);
    Task<bool> AdvanceOwnerFenceAsync(OwnerBootstrapFence fence, CancellationToken token);
}
