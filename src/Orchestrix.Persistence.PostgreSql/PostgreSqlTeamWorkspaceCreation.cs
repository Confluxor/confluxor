using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : ITeamWorkspaceCreation
{
    public Task<TeamWorkspaceOutcome> CreateTeamWorkspaceAsync(Guid deployment, Guid actor, string grantRevision, TeamWorkspaceCommand command,
        Func<bool> currentAuthority, CancellationToken token)
    {
        if (deployment == Guid.Empty || actor == Guid.Empty || !WorkspaceNamePolicy.IsDigest(grantRevision) || !command.Valid)
            return Task.FromResult(new TeamWorkspaceOutcome(400));

        var seal = HashPersonal(FormattableString.Invariant(
            $"team-workspace-create-v1/{deployment:N}/{actor:N}/{command.Operation:N}/{command.ExpectedRevision}/{command.ExpectedGrantRevision}/{command.DisplayName}"));
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var status = 403;
            TeamWorkspaceReceipt? receipt = null;
            var allowed = currentAuthority();
            if (allowed && (command.ExpectedRevision != 0 || command.ExpectedGrantRevision != grantRevision))
                status = 409;
            else if (allowed)
            {
                var prior = await FindCreationAsync(db, deployment, actor, command.Operation, ct);
                if (prior is { } recorded)
                {
                    var member = await CurrentMembershipAsync(db, recorded.Workspace, actor, ct);
                    if (member is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator })
                    {
                        status = recorded.Digest == seal ? 200 : 409;
                        if (status == 200) receipt = new(command.Operation, recorded.Workspace, 1);
                    }
                }
                else
                {
                    var workspace = Guid.NewGuid();
                    var exists = await db.ScalarAsync("SELECT EXISTS(SELECT FROM orchestration.workspace_membership_events WHERE workspace_id=$1)",
                        ct, Uuid(workspace)) is true;
                    if (exists) throw new InvalidOperationException("Workspace allocation collided with existing authority.");
                    var before = SchedulingSnapshot.Empty;
                    var change = new SchedulingTransaction(before, now);
                    if (change.BootstrapWorkspace(workspace, actor) != SchedulingStatus.Applied ||
                        !await SaveSchedulingAsync(db, before, change.Snapshot, ct))
                        throw new InvalidOperationException("Missing initial team workspace administrator.");
                    await AppendOperationalEventsAsync(db, SchedulingEventProjection.Changes(before, change.Snapshot, now), ct);
                    await RequireOneAsync(db, """
                        INSERT INTO orchestration.workspace_name_events
                            (workspace_id,revision,deployment_id,actor_id,operation_id,policy_digest,display_name)
                        VALUES($1,1,$2,$3,$4,$5,$6)
                        """, ct, Uuid(workspace), Uuid(deployment), Uuid(actor), Uuid(command.Operation),
                        Text(command.ExpectedGrantRevision), Text(command.DisplayName));
                    await RequireOneAsync(db, """
                        INSERT INTO orchestration.team_workspace_creation (deployment_id,actor_id,operation_id,workspace_id,command_digest)
                        VALUES($1,$2,$3,$4,$5)
                        """, ct, Uuid(deployment), Uuid(actor), Uuid(command.Operation), Uuid(workspace), Text(seal));
                    await AdvanceSchedulingVersionAsync(db, now, ct);
                    status = 201;
                    receipt = new(command.Operation, workspace, 1);
                }
            }

            var outcome = status switch
            {
                201 => GovernanceOutcome.Changed,
                200 => GovernanceOutcome.Replayed,
                409 => GovernanceOutcome.Conflict,
                _ => GovernanceOutcome.Denied
            };
            // Installation audit exposes a digest of the exact created resource. Receipt disclosure
            // separately proves current access to that workspace before returning its identifier.
            var effectDigest = receipt is null ? seal : HashPersonal($"team-workspace-effect-v1/{receipt.Workspace:N}/{seal}");
            var evidence = new GovernanceAttribution(GovernanceRule.WorkspaceAuthorization, outcome, command.Operation, actor,
                effectDigest, grantRevision, Before: 0, After: receipt is null ? null : 1, Deployment: deployment);
            await AppendOperationalEventsAsync(db, [SecurityEvent(receipt is null ? SecurityDecision.AuthorizationDenied : SecurityDecision.AuthorityAllowed,
                null, null, null, null, null, now) with { Governance = evidence }], ct);
            if (receipt is not null && !currentAuthority())
            {
                await transaction.RollbackAsync(ct);
                await using var denialTransaction = await connection.BeginTransactionAsync(ct);
                var denial = new Session(connection, denialTransaction);
                await AppendOperationalEventsAsync(denial, [SecurityEvent(SecurityDecision.AuthorizationDenied, null, null, null, null,
                    null, now) with { Governance = evidence with { Outcome = GovernanceOutcome.Denied, ArtifactDigest = seal, After = null } }], ct);
                committing();
                await denialTransaction.CommitAsync(ct);
                return new TeamWorkspaceOutcome(403);
            }
            committing();
            await transaction.CommitAsync(ct);
            return new TeamWorkspaceOutcome(status, receipt);
        }, token);
    }

    private static async Task<(Guid Workspace, string Digest)?> FindCreationAsync(Session db, Guid deployment, Guid actor,
        Guid operation, CancellationToken ct)
    {
        using var command = db.Command("""
            SELECT workspace_id,command_digest FROM orchestration.team_workspace_creation
            WHERE deployment_id=$1 AND actor_id=$2 AND operation_id=$3
            """, Uuid(deployment), Uuid(actor), Uuid(operation));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetGuid(0), reader.GetString(1)) : null;
    }
}
