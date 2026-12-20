using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IBuildMaintenanceStore
{
    // Only the Worker binds a live epoch. Explicit operator commands keep their own audited path.
    private long liveBuildEpoch = -1;

    public async Task<BuildMaintenanceState?> BindBuildRuntimeAsync(CancellationToken token)
    {
        var state = await ReadBuildMaintenanceAsync(token);
        if (state is not null && Interlocked.CompareExchange(ref liveBuildEpoch, state.Epoch, -1) != -1)
            throw new InvalidOperationException("The runtime Build custody epoch is already bound.");
        return state;
    }

    public Task<BuildMaintenanceState?> ReadBuildMaintenanceAsync(CancellationToken token) =>
        ReadEngineeringAsync(ReadBuildMaintenanceAsync, token);

    public Task<BuildMaintenanceResult> ChangeBuildMaintenanceAsync(Guid deployment, Guid actor, Guid operation,
        long expectedEpoch, bool enabled, Func<bool> currentAuthority, CancellationToken token)
    {
        if (deployment == Guid.Empty || actor == Guid.Empty || operation == Guid.Empty || expectedEpoch < 0)
            return Task.FromResult(new BuildMaintenanceResult(SchedulingStatus.Denied, null));
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            if (!currentAuthority() || await ReadBuildMaintenanceAsync(db, ct) is not { } current)
                return new BuildMaintenanceResult(SchedulingStatus.Denied, null);
            if (current.Epoch != expectedEpoch)
                return new BuildMaintenanceResult(SchedulingStatus.Conflict, current);
            if (current.Enabled == enabled)
                return new BuildMaintenanceResult(SchedulingStatus.AlreadyApplied, current);
            if (enabled && current.ActiveLeases != 0)
                return new BuildMaintenanceResult(SchedulingStatus.Deferred, current, BuildReasonCode.ResourceBusy);

            var next = current with { Enabled = enabled, Epoch = checked(current.Epoch + 1) };
            await RequireOneAsync(db, """
                UPDATE orchestration.scheduler_state SET maintenance_mode=$1,maintenance_epoch=$2
                WHERE singleton AND maintenance_epoch=$3
                """, ct, Bool(enabled), Big(next.Epoch), Big(expectedEpoch));
            var now = await DirectoryClockAsync(db, ct);
            await AppendOperationalEventsAsync(db, [SecurityEvent(SecurityDecision.AuthorityAllowed,
                null, null, null, null, null, now) with
                {
                    Governance = new(GovernanceRule.DeploymentControls, GovernanceOutcome.Changed,
                        operation, actor, After: enabled ? (int)BuildReasonCode.CustodyMaintenance : (int)BuildReasonCode.None,
                        Deployment: deployment)
                }], ct);
            if (!currentAuthority()) return new BuildMaintenanceResult(SchedulingStatus.Denied, null);
            committing();
            await transaction.CommitAsync(ct);
            return new BuildMaintenanceResult(SchedulingStatus.Applied, next);
        }, token);
    }

    private static async Task<BuildMaintenanceState?> ReadBuildMaintenanceAsync(Session db, CancellationToken token)
    {
        if (!await BuildLifecycleSchemaAvailableAsync(db, token)) return null;
        using var command = db.Command("""
            SELECT maintenance_mode,maintenance_epoch,
                (SELECT count(*)::int FROM orchestration.scheduled_jobs WHERE state IN ($1,$2)),
                (SELECT count(*)::int FROM orchestration.scheduled_jobs WHERE state=$3)
            FROM orchestration.scheduler_state WHERE singleton
            """, Small((short)ScheduledState.Leased), Small((short)ScheduledState.Dispatching),
            Small((short)ScheduledState.ReconciliationRequired));
        await using var row = await command.ExecuteReaderAsync(token);
        return await row.ReadAsync(token) ? new(row.GetBoolean(0), row.GetInt64(1), row.GetInt32(2), row.GetInt32(3))
            : throw new InvalidOperationException("The Build maintenance fence is missing.");
    }

    // Call with the scheduler writer lock before effectful state acquisition. A stale
    // Worker cannot acquire new authority even after maintenance has ended.
    private async Task<BuildReasonCode> CheckBuildRuntimeFenceAsync(Session db, bool requireLive, CancellationToken token)
    {
        var epoch = Interlocked.Read(ref liveBuildEpoch);
        if (!requireLive && epoch < 0) return BuildReasonCode.None;
        if (epoch < 0 && !await BuildLifecycleSchemaAvailableAsync(db, token)) return BuildReasonCode.None;
        using var command = db.Command("SELECT maintenance_mode,maintenance_epoch FROM orchestration.scheduler_state WHERE singleton");
        await using var row = await command.ExecuteReaderAsync(token);
        if (!await row.ReadAsync(token) || epoch >= 0 && row.GetInt64(1) != epoch) return BuildReasonCode.CustodyLost;
        return requireLive && row.GetBoolean(0) ? BuildReasonCode.CustodyMaintenance : BuildReasonCode.None;
    }
}
