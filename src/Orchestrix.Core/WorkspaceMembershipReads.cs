using System.Collections.Immutable;

namespace Orchestrix.Core.Scheduling;

/// <summary>Current membership and authorized tenant history. History authority and rows share one snapshot.</summary>
public interface IWorkspaceMembershipReader
{
    Task<WorkspaceMembership?> ReadMembershipAsync(Guid workspace, Guid principal, CancellationToken token);
    Task<ImmutableArray<MembershipEvent>?> ReadMembershipHistoryAsync(Guid workspace, Guid actor, CancellationToken token);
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

    // Membership has revision semantics and does not expire against a wall clock.
    private async Task<SchedulingTransaction> Current(CancellationToken token) =>
        new(await storage.ReadAsync(token).ConfigureAwait(false), DateTimeOffset.UnixEpoch);
}
