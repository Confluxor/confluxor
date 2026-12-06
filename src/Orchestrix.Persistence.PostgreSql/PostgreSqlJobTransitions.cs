using System.Collections.Immutable;
using System.Data;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IJobSchedulingTransitions
{
    public Task<SchedulingResult> RenewAsync(LeaseIdentity lease, TimeSpan duration, CancellationToken token) =>
        ChangeOneJobAsync(lease.JobId, tx => tx.Renew(lease, duration), token);

    public Task<SchedulingResult> WakeAsync(Guid id, DateTimeOffset eligibleAt, CancellationToken token) =>
        ChangeOneJobAsync(id, tx => tx.Wake(id, eligibleAt), token);

    // Only transitions independent of reservations and authority may use this private path.
    // Legacy writers lock the format row FOR UPDATE. KEY SHARE excludes them while allowing
    // distinct-job writers to overlap until they advance the transition sequence at commit.
    private Task<SchedulingResult> ChangeOneJobAsync(Guid id, Func<SchedulingTransaction, SchedulingResult> transition,
        CancellationToken token) => UseAsync(async (connection, markCommitting, ct) =>
    {
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var db = new Session(connection, transaction);
        if (await db.ScalarAsync("SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR KEY SHARE", ct)
            is not short version || version != SchedulingTransaction.FormatVersion)
            throw new InvalidOperationException("Unsupported scheduling storage format.");

        ScheduledJob? current;
        using (var command = db.Command(JobSelect + " WHERE j.job_id=$1 FOR UPDATE OF j", Uuid(id)))
        await using (var reader = await command.ExecuteReaderAsync(ct))
            current = await reader.ReadAsync(ct) ? ReadJob(reader) : null;
        var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
            ?? throw new InvalidOperationException("The database clock is unavailable.")));
        var checkpoints = ImmutableArray.CreateBuilder<ClarificationEvent>();
        if (current?.Governed == true)
        {
            var registration = await ReadCheckpointEventAsync(db, id, true, ct);
            var latest = await ReadCheckpointEventAsync(db, id, false, ct);
            if (registration is not null) checkpoints.Add(registration);
            if (latest is not null && latest.Id != registration?.Id) checkpoints.Add(latest);
        }
        var before = SchedulingSnapshot.Empty with { Jobs = current is null ? [] : [current], Clarifications = checkpoints.ToImmutable() };
        var tx = new SchedulingTransaction(before, now);
        var result = transition(tx);
        var parentRegistration = current is { Governed: true } && (result.Status == SchedulingStatus.Applied || result.Job is not null) &&
            DispatchAuthorityEvidence.ReferencedParent(current.Work) is { } parent
            ? await ReadCheckpointEventAsync(db, parent, true, ct) : null;
        if (result.Status != SchedulingStatus.Applied)
        {
            if (DeniedTransition(null, result, before, now, parentRegistration) is { } denied)
            {
                await AppendOperationalEventsAsync(db, [denied], ct);
                markCommitting();
                await transaction.CommitAsync(ct);
            }
            else await transaction.RollbackAsync(ct);
            return result;
        }
        var after = tx.Snapshot;
        _ = new SchedulingTransaction(after, now);
        await SaveSchedulingAsync(db, before, after, ct);
        await AppendOperationalEventsAsync(db, SchedulingEventProjection.Changes(before, after, now, parentRegistration), ct);
        await AdvanceSchedulingVersionAsync(db, now, ct);
        ct.ThrowIfCancellationRequested();
        markCommitting();
        await transaction.CommitAsync(ct);
        return result;
    }, token);
}
