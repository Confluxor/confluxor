using System.Collections.Immutable;

namespace Orchestrix.Core.Scheduling;

public sealed partial class SchedulingTransaction
{
    /// <summary>Reconcile a trusted, complete access history against the restored scheduler under its write lock.</summary>
    public int ReconcileRecoveredMembership(ImmutableArray<MembershipEvent> authoritative, DateTimeOffset cutoff,
        DateTimeOffset observedAt)
    {
        if (authoritative.IsDefaultOrEmpty || cutoff >= observedAt || observedAt > now)
            throw new InvalidOperationException("Invalid recovered membership observation.");

        var expected = new Dictionary<(Guid, Guid, long), MembershipEvent>();
        if (!workspaces.SetEquals(authoritative.Select(row => row.Membership.Workspace)))
            throw new InvalidOperationException("Recovered membership workspace scope does not match.");
        var recordedAt = new Dictionary<Guid, DateTimeOffset>();
        foreach (var row in authoritative)
        {
            var member = row.Membership;
            if (row.RecordedAt < recordedAt.GetValueOrDefault(member.Workspace) || row.RecordedAt > observedAt || row.RecordedAt.UtcTicks % TimeSpan.TicksPerMicrosecond != 0 ||
                !expected.TryAdd((member.Workspace, member.Principal, member.Revision), row))
                throw new InvalidOperationException("Invalid authoritative membership history.");
            recordedAt[member.Workspace] = row.RecordedAt;
        }

        foreach (var existing in membershipEvents)
        {
            var member = existing.Membership;
            if (!expected.Remove((member.Workspace, member.Principal, member.Revision), out var current) ||
                current != existing)
                throw new InvalidOperationException("Recovered membership conflicts with current authority.");
        }

        var added = expected.Count;
        // The database must be a prefix of each workspace stream. An inserted event before
        // already recorded authority could change the authorization of a historical action.
        var newWorkspaces = new HashSet<Guid>();
        foreach (var row in authoritative)
        {
            var member = row.Membership;
            if (!expected.ContainsKey((member.Workspace, member.Principal, member.Revision)))
            {
                if (newWorkspaces.Contains(member.Workspace))
                    throw new InvalidOperationException("Recovered membership is not a prefix of current authority.");
                continue;
            }
            newWorkspaces.Add(member.Workspace);
            var prior = FindMembership(member.Workspace, member.Principal);
            var change = member.Status switch
            {
                MembershipStatus.Invited => MembershipChange.Invite,
                MembershipStatus.Disabled => MembershipChange.Disable,
                MembershipStatus.Active when prior is { Status: MembershipStatus.Invited } => MembershipChange.Accept,
                MembershipStatus.Active => MembershipChange.ChangeRole,
                _ => throw new InvalidOperationException("Invalid authoritative membership status.")
            };
            if (row.RecordedAt <= cutoff || row.Actor is not { } actor ||
                ChangeMembership(member.Workspace, actor, member.Principal, member.Revision - 1,
                    change, change == MembershipChange.ChangeRole ? member.Role : null, row.RecordedAt) != SchedulingStatus.Applied ||
                FindMembership(member.Workspace, member.Principal) != member)
                throw new InvalidOperationException("Authoritative membership transition cannot be reconciled.");
        }
        return added;
    }
}
