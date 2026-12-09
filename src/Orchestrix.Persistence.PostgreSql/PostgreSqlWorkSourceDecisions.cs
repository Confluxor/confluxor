using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkSourceDecisionStore
{
    public Task<WorkSourceCheckpoint?> ReadWorkSourceCheckpointAsync(WorkSourceKey key, Guid actor, string binding, CancellationToken token) =>
        ReadAsync((db, ct) => ReadWorkSourceCheckpointAsync(db, key, actor, binding, ct), token);

    private static async Task<WorkSourceCheckpoint?> ReadWorkSourceCheckpointAsync(Session db, WorkSourceKey key,
        Guid actor, string binding, CancellationToken token)
    {
        var payload = await db.ScalarAsync("""
            SELECT (s.payload->'Checkpoint')::text FROM orchestration.work_sources s
            JOIN LATERAL (SELECT member_role,member_status FROM orchestration.workspace_membership_events
                WHERE workspace_id=s.workspace_id AND principal_id=$4 ORDER BY revision DESC LIMIT 1) m ON true
            WHERE s.workspace_id=$1 AND s.connection_id=$2 AND s.container_id=$3 AND m.member_role=$5 AND m.member_status=$6
              AND COALESCE((s.payload->>'Enabled')::boolean,true) AND s.payload #>> '{Registration,Binding}'=$7
            """, token, Uuid(key.Workspace), Uuid(key.Connection), Text(key.Container), Uuid(actor),
            Small((short)WorkspaceRole.Administrator), Small((short)MembershipStatus.Active), Text(binding));
        return payload is string json ? JsonSerializer.Deserialize(json, SchedulingTypes.WorkSourceCheckpoint) : null;
    }

    public async Task<SchedulingStatus> DecideWorkSourceAsync(WorkSourceDecision decision, WorkSourcePage? page,
        Func<bool> authorized, CancellationToken token)
    {
        try
        {
            if (page == null) return await AdmitWorkSourceReadAsync(decision, authorized, token);
            return await TransactAsync(tx => decision.Import(tx, authorized(), page), null, token, acknowledged: (status, time) =>
                    decision.Evidence(status switch
                    {
                        SchedulingStatus.Applied => GovernanceOutcome.Resolved,
                        SchedulingStatus.Denied => GovernanceOutcome.Denied,
                        _ => GovernanceOutcome.Conflict
                    }, status, time), beforeCommit: status =>
                    {
                        if (status == SchedulingStatus.Applied && !authorized()) throw new SourceAuthorityWithdrawn();
                    });
        }
        catch (SourceAuthorityWithdrawn)
        {
            await AppendGovernanceAsync(decision.Evidence(GovernanceOutcome.Denied, SchedulingStatus.Denied, default), token);
            return SchedulingStatus.Denied;
        }
    }

    private Task<SchedulingStatus> AdmitWorkSourceReadAsync(WorkSourceDecision decision, Func<bool> authorized,
        CancellationToken token) => UseAsync(async (connection, committing, ct) =>
    {
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        var db = new Session(connection, transaction);
        await CheckSchedulingFormatAsync(db, true, ct);
        var checkpoint = await ReadWorkSourceCheckpointAsync(db, decision.Key, decision.Actor, decision.Binding, ct);
        var status = !authorized() || checkpoint == null ? SchedulingStatus.Denied :
            checkpoint.Version != decision.Version ? SchedulingStatus.Conflict : SchedulingStatus.Applied;
        var outcome = status switch { SchedulingStatus.Applied => GovernanceOutcome.Allowed,
            SchedulingStatus.Conflict => GovernanceOutcome.Conflict, _ => GovernanceOutcome.Denied };
        var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
            ?? throw new InvalidOperationException("The database clock is unavailable."));
        await AppendOperationalEventsAsync(db, [decision.Evidence(outcome, status, new DateTimeOffset(now))], ct);
        if (status == SchedulingStatus.Applied && !authorized()) throw new SourceAuthorityWithdrawn();
        committing();
        await transaction.CommitAsync(ct);
        return status;
    }, token);

    private sealed class SourceAuthorityWithdrawn : Exception;
}
