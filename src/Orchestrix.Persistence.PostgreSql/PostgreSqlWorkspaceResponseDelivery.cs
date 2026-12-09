using System.Data;
using System.Security.Cryptography;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceResponseDelivery
{
    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken,Task> beginWrite, CancellationToken token)
    {
        if (actor == Guid.Empty || payload.Length is 0 or > 1024 * 1024) throw new ArgumentException("Invalid workspace response.");
        var request = Guid.NewGuid();
        var digest = Convert.ToHexStringLower(SHA256.HashData(payload.Span));
        var scope = projection switch
        {
            WorkspaceProjection.Directory d => FormattableString.Invariant($"workspace:read/directory/{d.After:N}/{d.MaximumRows}"),
            WorkspaceProjection.Membership m => $"workspace:read/membership/{m.View.Workspace:N}",
            WorkspaceProjection.Members m => FormattableString.Invariant($"workspace:admin/members/{m.Workspace:N}/{m.After:N}/{m.Limit}"),
            WorkspaceProjection.Settings s => $"workspace:read/settings/{s.View.Workspace:N}",
            WorkspaceProjection.BootstrapStatus => "installation:bootstrap/status",
            WorkspaceProjection.BootstrapClaim c => $"installation:bootstrap/claim/{c.Claim.Operation:N}",
            _ => throw new ArgumentException("Unknown workspace response.")
        };
        var attribution = new GovernanceAttribution(GovernanceRule.MembershipAuthority, GovernanceOutcome.Unconfirmed, request, actor, digest,
            HashPersonal(scope+"/v1")) { Recipient=actor };
        await RecordGovernanceDecisionAsync(attribution, SecurityDecision.AuthorityAllowed, token);
        var sent = false;
        try
        {
            var result = await UseAsync(async (connection, committing, ct) =>
            {
                await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                var db = new Session(connection, transaction);
                await CheckSchedulingFormatAsync(db, true, ct);
                var status = currentIdentity() ? await ValidateAsync(db, actor, projection, ct) : SchedulingStatus.Denied;
                if (!currentIdentity()) status = SchedulingStatus.Denied;
                var outcome = status switch { SchedulingStatus.Applied => GovernanceOutcome.Allowed,
                    SchedulingStatus.Conflict => GovernanceOutcome.Conflict, _ => GovernanceOutcome.Denied };
                var classification = status == SchedulingStatus.Applied ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied;
                var now = await DirectoryClockAsync(db, ct);
                await AppendOperationalEventsAsync(db, [SecurityEvent(classification, null, null, null, null, null, now) with
                    { Governance = attribution with { Outcome = outcome } }], ct);
                if (status == SchedulingStatus.Applied)
                {
                    if (!currentIdentity()) throw new WorkspaceDeliveryWithdrawn();
                    ct.ThrowIfCancellationRequested();
                    await beginWrite(ct);
                    sent = true;
                }
                committing();
                await transaction.CommitAsync(ct);
                return status;
            }, token);
            if (result != SchedulingStatus.Applied) return result;
        }
        catch (WorkspaceDeliveryWithdrawn)
        {
            await RecordGovernanceDecisionAsync(attribution with { Outcome = GovernanceOutcome.Denied },
                SecurityDecision.AuthorizationDenied, token);
            return SchedulingStatus.Denied;
        }
        if (!sent) throw new InvalidOperationException("Missing workspace response handoff.");
        await RecordGovernanceDecisionAsync(attribution with { Outcome = GovernanceOutcome.Resolved }, SecurityDecision.AuthorityAllowed, token);
        return SchedulingStatus.Applied;
    }

    private static async Task<SchedulingStatus> ValidateAsync(Session db, Guid actor, WorkspaceProjection scope, CancellationToken ct)
    {
        switch (scope)
        {
            case WorkspaceProjection.Directory d when d.MaximumRows is > 0 and <= 101:
                var rows = await ReadDirectoryPageAsync(db, actor, d.After, d.MaximumRows, ct);
                if (!rows.SequenceEqual(d.Page.Entries.Select(e => e.Membership))) return SchedulingStatus.Conflict;
                var label = await ReadVisiblePersonalAsync(db, actor, rows.Select(r => r.Workspace).ToArray(), ct);
                if (d.Page.PersonalDefault != (label?.Owner == actor ? label.Value.Workspace : (Guid?)null)) return SchedulingStatus.Conflict;
                return d.Page.Entries.All(e => e.DisplayName == (e.Membership.Workspace == label?.Workspace ? label.Value.Name : null))
                    ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.Membership m:
                if (m.View.Principal != actor || await CurrentMembershipAsync(db, m.View.Workspace, actor, ct) is not
                    { Status: MembershipStatus.Active or MembershipStatus.Invited } membership) return SchedulingStatus.Denied;
                return membership == m.View ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.Members m when m.Limit is > 0 and <= 100:
                var page = await CurrentMembersPageAsync(db, m.Workspace, actor, m.After, m.Limit, ct);
                if (page is null) return SchedulingStatus.Denied;
                return page.Value.SequenceEqual(m.Rows) ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.Settings s:
                if (await CurrentMembershipAsync(db, s.View.Workspace, actor, ct) is not { Status: MembershipStatus.Active })
                    return SchedulingStatus.Denied;
                var personal = await ReadVisiblePersonalAsync(db, actor, [s.View.Workspace], ct);
                var expected = personal?.Workspace == s.View.Workspace ? new WorkspaceSettingsView(s.View.Workspace,1,"bootstrap",personal.Value.Name)
                    : new(s.View.Workspace,0,"declarative",null);
                return expected == s.View ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.BootstrapStatus s:
                if (!await OwnerFenceCurrentAsync(db,actor,s.AuthorityReceipt,ct)) return SchedulingStatus.Denied;
                var facts = await ReadPersonalFactsAsync(db, actor, ct);
                return PersonalWorkspaceAuthority.Describe(facts.Prior,facts.Existing,actor,facts.Member) == s.Status
                    ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.BootstrapClaim c:
                if (!await OwnerFenceCurrentAsync(db,actor,c.AuthorityReceipt,ct)) return SchedulingStatus.Denied;
                var current = await ReadPersonalFactsAsync(db, actor, ct);
                return c.Claim.Owner == actor && c.Claim == current.Prior &&
                    current.Member is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator }
                    ? SchedulingStatus.Applied : SchedulingStatus.Denied;
            default: return SchedulingStatus.Denied;
        }
    }

    private sealed class WorkspaceDeliveryWithdrawn : Exception;
}
