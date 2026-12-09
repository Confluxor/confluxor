using System.Collections.Immutable;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceNameAdministration
{
    public bool CurrentNameAuthority() => workspaceNames?.Current() ?? true;

    private async Task<Dictionary<Guid, WorkspaceSettingsView>> ReadNameViewsAsync(Session db, IEnumerable<Guid> visible,
        (Guid Workspace, Guid Owner, string Name)? personal, CancellationToken ct)
    {
        var views = visible.Distinct().ToDictionary(id => id, id =>
        {
            var own = personal?.Workspace == id;
            var entry = workspaceNames?.Find(id, own);
            return new WorkspaceSettingsView(id, own ? 1 : 0, entry?.Ownership ?? (own ? "bootstrap" : "declarative"),
                entry?.DisplayName ?? (own ? personal!.Value.Name : null))
            { PolicyRevision = entry == null ? null : workspaceNames!.Digest };
        });
        if (views.Count != 0 && await db.ScalarAsync("SELECT to_regclass('orchestration.team_workspace_creation') IS NOT NULL", ct) is true)
        {
            using var created = db.Command("""
                SELECT c.workspace_id,n.display_name FROM orchestration.team_workspace_creation c
                LEFT JOIN orchestration.workspace_name_events n ON n.workspace_id=c.workspace_id AND n.revision=1
                     AND n.deployment_id=c.deployment_id AND n.actor_id=c.actor_id AND n.operation_id=c.operation_id
                WHERE c.workspace_id=ANY($1)
                """, Ids(views.Keys.ToArray()));
            await using var initialNames = await created.ExecuteReaderAsync(ct);
            while (await initialNames.ReadAsync(ct))
            {
                var id = initialNames.GetGuid(0);
                var name = initialNames.IsDBNull(1) ? null : initialNames.GetString(1);
                if (!PersonalWorkspaceCommand.ValidName(name)) throw new InvalidOperationException("Missing team workspace name.");
                if (workspaceNames?.Find(id, false) is null)
                    views[id] = views[id] with { Revision = 1, Ownership = "bootstrap", DisplayName = name };
            }
        }
        if (workspaceNames == null) return views;
        if (!workspaceNames.Current()) throw new InvalidOperationException("Workspace naming policy was withdrawn.");
        var managed = views.Values.Where(e => e.Ownership == "managed").Select(e => e.Workspace).ToArray();
        if (managed.Length == 0) return views;
        using var query = db.Command("""
            SELECT candidates.workspace_id,e.revision,e.display_name,e.deployment_id FROM unnest($1::uuid[]) candidates(workspace_id)
            JOIN LATERAL (
                SELECT revision,display_name,deployment_id FROM orchestration.workspace_name_events
                WHERE workspace_id=candidates.workspace_id ORDER BY revision DESC LIMIT 1
            ) e ON true
            """, Ids(managed));
        await using var reader = await query.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetGuid(0); var name = reader.GetString(2);
            if (reader.GetGuid(3) != workspaceNames.Deployment || !PersonalWorkspaceCommand.ValidName(name)) throw new InvalidOperationException("Invalid stored workspace name.");
            views[id] = views[id] with { Revision = reader.GetInt64(1), DisplayName = name };
        }
        return views;
    }

    private async Task<ImmutableArray<NamedMembership>> IncludeNamesAsync(Session db, ImmutableArray<WorkspaceMembership> rows,
        (Guid Workspace, Guid Owner, string Name)? personal, CancellationToken ct)
    {
        var names = await ReadNameViewsAsync(db, rows.Where(m => m.Status == MembershipStatus.Active).Select(m => m.Workspace), personal, ct);
        return rows.Select(row => new NamedMembership(row, names.GetValueOrDefault(row.Workspace)?.DisplayName)).ToImmutableArray();
    }

    public Task<WorkspaceNameOutcome> RenameWorkspaceAsync(Guid workspace, Guid actor, WorkspaceNameCommand command, Func<bool> currentIdentity, CancellationToken token)
    {
        if (workspace == Guid.Empty || actor == Guid.Empty || command.Operation == Guid.Empty || command.ExpectedRevision is < 0 or long.MaxValue ||
            !WorkspaceNamePolicy.IsDigest(command.ExpectedPolicy) || !PersonalWorkspaceCommand.ValidName(command.DisplayName))
            return Task.FromResult(new WorkspaceNameOutcome(400));
        return UseAsync(async (connection, committing, ct) =>
        {
            using var naming = workspaceNames?.Hold();
            await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, tx);
            var now = await DirectoryClockAsync(db, ct);
            if (workspaceNames != null && naming == null)
            {
                await AppendOperationalEventsAsync(db, [SecurityEvent(SecurityDecision.AuthorizationDenied,null,null,null,null,null,now) with
                {
                    Governance = new(GovernanceRule.MembershipAuthority, GovernanceOutcome.Unavailable, command.Operation, actor,
                        HashPersonal($"workspace-name/unavailable/{workspace:N}"), command.ExpectedPolicy)
                }], ct);
                committing();
                await tx.CommitAsync(ct);
                return new WorkspaceNameOutcome(503);
            }
            await CheckSchedulingFormatAsync(db, true, ct);
            var member = currentIdentity() ? await CurrentMembershipAsync(db, workspace, actor, ct) : null;
            var admin = member is { Role: WorkspaceRole.Administrator, Status: MembershipStatus.Active };
            var status = 404; WorkspaceNameReceipt? receipt = null;
            if (admin)
            {
                var personal = await ReadVisiblePersonalAsync(db, actor, [workspace], ct);
                var view = (await ReadNameViewsAsync(db, [workspace], personal, ct))[workspace];
                status = 409;
                if (view.Ownership == "managed" && workspaceNames?.Digest == command.ExpectedPolicy)
                {
                    using var lookup = db.Command("""
                        SELECT actor_id,revision,display_name,policy_digest FROM orchestration.workspace_name_events
                        WHERE workspace_id=$1 AND operation_id=$2 AND deployment_id=$3
                        """, Uuid(workspace), Uuid(command.Operation), Uuid(workspaceNames.Deployment));
                    RecordedWorkspaceName? prior;
                    await using (var reader = await lookup.ExecuteReaderAsync(ct))
                        prior = await reader.ReadAsync(ct) ? new(reader.GetGuid(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3)) : null;
                    var result = WorkspaceNames.Admit(view, actor, command, prior);
                    status = result.Status;
                    receipt = result.Receipt;
                    if (status == 201)
                    {
                        await RequireOneAsync(db, """
                            INSERT INTO orchestration.workspace_name_events(workspace_id,revision,deployment_id,actor_id,operation_id,policy_digest,display_name)
                            VALUES($1,$2,$3,$4,$5,$6,$7)
                            """, ct, Uuid(workspace), Big(view.Revision + 1), Uuid(workspaceNames.Deployment), Uuid(actor),
                            Uuid(command.Operation), Text(command.ExpectedPolicy), Text(command.DisplayName));
                        await AdvanceSchedulingVersionAsync(db, now, ct);
                    }
                }
            }
            var allowed = status is 200 or 201;
            var outcome = status switch { 201 => GovernanceOutcome.Changed, 200 => GovernanceOutcome.Replayed, 409 => GovernanceOutcome.Conflict, _ => GovernanceOutcome.Denied };
            await AppendOperationalEventsAsync(db, [SecurityEvent(allowed?SecurityDecision.AuthorityAllowed:SecurityDecision.AuthorizationDenied,
                null,null,null,null,null,now) with {Governance=new(GovernanceRule.MembershipAuthority,outcome,command.Operation,actor,
                HashPersonal(FormattableString.Invariant($"workspace-name/v1/{workspace:N}/{command.ExpectedRevision}/{command.DisplayName}")),
                command.ExpectedPolicy){Workspace=admin?workspace:null}}], ct);
            if (!currentIdentity() || allowed && workspaceNames?.Current() != true)
            {
                await tx.RollbackAsync(ct);
                await using var denial = await connection.BeginTransactionAsync(ct);
                var denied = new Session(connection, denial);
                await AppendOperationalEventsAsync(denied, [SecurityEvent(SecurityDecision.AuthorizationDenied,null,null,null,null,null,now) with
                {
                    Governance=new(GovernanceRule.MembershipAuthority,GovernanceOutcome.Denied,command.Operation,actor,
                        HashPersonal($"workspace-name/withdrawn/{workspace:N}"),command.ExpectedPolicy)
                }], ct);
                committing();
                await denial.CommitAsync(ct);
                return new WorkspaceNameOutcome(404);
            }
            committing(); await tx.CommitAsync(ct);
            return new WorkspaceNameOutcome(status, receipt);
        }, token);
    }
}
