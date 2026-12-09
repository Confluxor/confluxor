using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Observability;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    // The writer owns the scheduler singleton lock whenever it appends.
    private const string AppendWake = """
        INSERT INTO accounting.funding_wake_progress(sequence,kind,request_sequence,operation_id,after_id)
        SELECT n,$1,coalesce($2,n),$3,$4 FROM (
            SELECT coalesce(max(sequence),0)+1 AS n FROM accounting.funding_wake_progress
        ) sequence_number
        """;
    private static Task QueueFundingWakeAsync(Session db, Guid operation, CancellationToken token) =>
        RequireOneAsync(db, AppendWake, token, Small(0), Big(null), Uuid(operation), Uuid(Guid.Empty));

    // A single FIFO cursor covers every request. Both index probes cost at most one row.
    private const string NextWake = """
        WITH cursor AS (
            SELECT kind,request_sequence,after_id FROM accounting.funding_wake_progress
            WHERE kind IN (1,2) ORDER BY sequence DESC LIMIT 1
        ), request AS (
            SELECT sequence,operation_id FROM accounting.funding_wake_progress
            WHERE kind=0 AND sequence >= coalesce((SELECT request_sequence+CASE WHEN kind=2 THEN 1 ELSE 0 END FROM cursor),1)
            ORDER BY sequence LIMIT 1
        )
        SELECT r.sequence,r.operation_id,
            coalesce((SELECT after_id FROM cursor WHERE kind=1 AND request_sequence=r.sequence),'00000000-0000-0000-0000-000000000000'::uuid),
            a.resource_kind FROM request r JOIN accounting.global_funding_ceilings c ON c.operation_id=r.operation_id
            JOIN accounting.capacity_accounts a ON a.account_id=c.account_id
        """;

    public async Task<bool> AdvanceFundingWaitersAsync(CancellationToken token)
    {
        // In the usual idle case the read probe avoids taking the scheduler writer lock.
        if (!await ReadAsync(async (db, ct) => await db.ScalarAsync(NextWake, ct) != null, token)) return false;
        return await UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            long request;
            Guid operation, afterId;
            ExecutionFunding funding;
            using (var next = db.Command(NextWake))
            await using (var row = await next.ExecuteReaderAsync(ct))
            {
                if (!await row.ReadAsync(ct)) return false;
                request = row.GetInt64(0); operation = row.GetGuid(1); afterId = row.GetGuid(2);
                funding = (ResourceKind)row.GetInt16(3) switch
                {
                    ResourceKind.MonetarySpend => ExecutionFunding.MeteredMonetary,
                    ResourceKind.PrepaidDebit => ExecutionFunding.PrepaidMonetaryCredit,
                    _ => throw new InvalidDataException("Unknown financial wake resource.")
                };
            }
            var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct) ?? throw new InvalidDataException()));
            using var page = db.Command("""
                SELECT job_id FROM orchestration.scheduled_jobs
                WHERE state=1 AND reason=4 AND funding=$1 AND (eligible_at IS NULL OR eligible_at>$2)
                    AND job_id>$3 ORDER BY job_id LIMIT 64
                """, Small((short)funding), Time(now), Uuid(afterId));
            var waiters = new HashSet<Guid>();
            await using (var rows = await page.ExecuteReaderAsync(ct))
                while (await rows.ReadAsync(ct)) { afterId = rows.GetGuid(0); waiters.Add(afterId); }
            if (waiters.Count > 0)
            {
                using var related = db.Command("SELECT job_id,work_reference FROM orchestration.scheduled_jobs WHERE job_id=ANY($1)", Ids(waiters.ToArray()));
                var ids = await ReadJobIdsWithParentsAsync(related, ct);
                var before = await LoadSchedulingAsync(db, ct, ids, null, now);
                var outside = await ReadOutsideTotalsAsync(db, ids, before.Accounts.Select(x => x.Definition.Id).ToArray(), ct);
                var transition = new SchedulingTransaction(before, now, outside);
                transition.WakeAfterCapacityIncrease(waiters, funding);
                var after = transition.Snapshot;
                _ = new SchedulingTransaction(after, now, outside);
                if (await SaveSchedulingAsync(db, before, after, ct))
                {
                    await AppendOperationalEventsAsync(db, SchedulingEventProjection.Changes(before, after, now), ct);
                    await AdvanceSchedulingVersionAsync(db, now, ct);
                }
            }
            await RequireOneAsync(db, AppendWake, ct, Small((short)(waiters.Count == 64 ? 1 : 2)), Big(request), Uuid(operation), Uuid(afterId));
            committing();
            await transaction.CommitAsync(ct);
            return true;
        }, token);
    }
}
