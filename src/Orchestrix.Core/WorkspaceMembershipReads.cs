using System.Collections.Immutable;

namespace Orchestrix.Core.Scheduling;

/// <summary>Current membership and authorized tenant history. History authority and rows share one snapshot.</summary>
public interface IWorkspaceMembershipReader
{
    Task<WorkspaceMembership?> ReadMembershipAsync(Guid workspace, Guid principal, CancellationToken token);
    Task<ImmutableArray<MembershipEvent>?> ReadMembershipHistoryAsync(Guid workspace, Guid actor, CancellationToken token);
}

public interface IWorkspaceDirectoryReader
{
    Task<ImmutableArray<WorkspaceMembership>> ReadDirectoryAsync(Guid principal, Guid after,
        int maximumRows, CancellationToken token);
}

public sealed record NamedMembership(WorkspaceMembership Membership, string? DisplayName);
public sealed record WorkspaceDirectoryDisclosure(SchedulingStatus Status, ImmutableArray<NamedMembership> Entries,
    Guid? PersonalDefault, DateTimeOffset AsOfUtc);
public sealed record WorkspaceSettingsView(Guid Workspace, long Revision, string Ownership, string? DisplayName)
{
    public string? PolicyRevision { get; init; }
}
public interface IWorkspaceDirectoryDisclosure
{
    Task<WorkspaceDirectoryDisclosure> DiscloseDirectoryAsync(Guid actor, Guid after, int maximumRows, Func<bool> currentIdentity, CancellationToken token);
    Task<WorkspaceSettingsView?> DiscloseSettingsAsync(Guid actor, Guid workspace, Func<bool> currentIdentity, CancellationToken token);
}

public sealed class WorkspaceMembershipReads(IAtomicSchedulingStorage storage)
{
    public async Task<WorkspaceMembership?> ReadMembershipAsync(Guid workspace, Guid principal, CancellationToken token)
    {
        if (storage is IWorkspaceMembershipReader scoped)
            return await scoped.ReadMembershipAsync(workspace, principal, token).ConfigureAwait(false);
        return (await Current(token)).FindMembership(workspace, principal);
    }

    public async Task<ImmutableArray<MembershipEvent>?> ReadMembershipHistoryAsync(Guid workspace, Guid actor, CancellationToken token)
    {
        if (storage is IWorkspaceMembershipReader scoped)
            return await scoped.ReadMembershipHistoryAsync(workspace, actor, token).ConfigureAwait(false);
        return (await Current(token)).ReadMembershipHistory(workspace, actor);
    }

    public async Task<ImmutableArray<WorkspaceMembership>> ReadDirectoryAsync(Guid principal, Guid after,
        int maximumRows, CancellationToken token)
    {
        if (principal == Guid.Empty || maximumRows is < 1 or > 101)
            throw new ArgumentOutOfRangeException(nameof(maximumRows));
        if (storage is IWorkspaceDirectoryReader scoped)
            return await scoped.ReadDirectoryAsync(principal, after, maximumRows, token).ConfigureAwait(false);
        return (await Current(token)).ReadWorkspaceDirectory(principal, after, maximumRows);
    }

    // Membership has revision semantics and does not expire against a wall clock.
    private async Task<SchedulingTransaction> Current(CancellationToken token) =>
        new(await storage.ReadAsync(token).ConfigureAwait(false), DateTimeOffset.UnixEpoch);
}
