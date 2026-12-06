using System.Collections.Immutable;
using Npgsql;
using NpgsqlTypes;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : ISchedulingMutations
{
    public Task<SchedulingResult> ApplyAsync(SchedulingMutation mutation, CancellationToken token) =>
        TransactAsync(mutation.Apply, MutationDependencies.For(mutation), token, mutation);

    public Task<int> RecoverExpiredAsync(CancellationToken token) =>
        TransactAsync(tx => tx.Recover(), new MutationDependencies(Expired: true, WakeWaiters: true), token);

    private sealed record MutationDependencies(Guid? Target = null, Guid? Lease = null, Guid? Dispatch = null,
        Guid? Settlement = null, bool Acquire = false, bool Expired = false, bool WakeWaiters = false, string? Digest = null)
    {
        internal static MutationDependencies For(SchedulingMutation command) => command switch
        {
            SchedulingMutation.ApproveDraft a => new(a.Manifest.Run, Digest: a.Digest),
            SchedulingMutation.ClaimDraft c => new(c.Run, Digest: c.Digest),
            SchedulingMutation.DraftReceipt r => new(r.Run, Digest: r.Digest),
            SchedulingMutation.Acquire a => new(a.Job, Lease: a.Token, Acquire: true),
            SchedulingMutation.Dispatch d => new(d.Lease.JobId, Dispatch: d.Identity, WakeWaiters: true),
            SchedulingMutation.GovernedDispatch g => new(g.Job.Work.Id, Dispatch: g.Identity, WakeWaiters: true),
            SchedulingMutation.Prerequisites p => new(p.Job.Work.Id, WakeWaiters: true),
            SchedulingMutation.Defer d => new(d.Lease.JobId, WakeWaiters: true),
            SchedulingMutation.Cancel c => new(c.Job, WakeWaiters: true),
            SchedulingMutation.Settle s => new(s.Evidence.JobId, Settlement: s.Evidence.Id, WakeWaiters: true),
            SchedulingMutation.Reconcile r => new(r.Evidence.JobId, Settlement: r.Evidence.Id, WakeWaiters: true),
            _ => throw new InvalidOperationException("Unknown scheduling dependencies.")
        };

        internal async Task<Guid[]> ReadIdsAsync(Session db, DateTimeOffset now, CancellationToken ct)
        {
            // Each branch matches a domain dependency. Explicit identities retain replay protection
            // even for terminal work. Rate policy counts all recent starts on the requested provider.
            using var command = db.Command("""
                WITH relevant AS (
                    SELECT job_id FROM orchestration.scheduled_jobs WHERE job_id=$1 OR lease_token=$2 OR dispatch_id=$3
                    UNION SELECT job_id FROM accounting.settlement_events WHERE event_id=$4
                    UNION SELECT job_id FROM orchestration.scheduled_jobs WHERE $5 AND state IN (2,3,4)
                    UNION SELECT job_id FROM orchestration.scheduled_jobs WHERE $6 AND state IN (2,3) AND lease_expires_at <= $8
                    UNION SELECT job_id FROM orchestration.scheduled_jobs WHERE $7 AND state=1 AND reason=$9
                    UNION SELECT c.job_id FROM orchestration.clarification_events c
                        JOIN orchestration.scheduled_jobs recent ON recent.job_id=c.job_id
                        JOIN orchestration.scheduled_jobs target ON target.job_id=$1 AND target.provider_id=recent.provider_id
                        WHERE $5 AND c.event_kind=7 AND (c.payload->>'RecordedAt')::timestamptz > $8 - interval '1 minute'
                        AND EXISTS (SELECT FROM orchestration.clarification_events registration
                            WHERE registration.job_id=$1 AND registration.event_kind=5
                            AND registration.payload->'Inputs'->'Capacity'->>'StartsPerMinute' IS NOT NULL)
                )
                SELECT j.job_id,j.work_reference FROM relevant r JOIN orchestration.scheduled_jobs j USING(job_id)
                """, Uuid(Target), Uuid(Lease), Uuid(Dispatch), Uuid(Settlement), Bool(Acquire), Bool(Expired), Bool(WakeWaiters), Time(now), Small((short)SchedulingReason.CapacityExhausted));
            await using var reader = await command.ExecuteReaderAsync(ct);
            var ids = new HashSet<Guid>();
            while (await reader.ReadAsync(ct))
            {
                ids.Add(reader.GetGuid(0));
                if (reader.GetString(1).Split(':') is ["v02-stage", var parent, _, _, _] &&
                    Guid.TryParseExact(parent, "N", out var id)) ids.Add(id);
            }
            return ids.ToArray();
        }
    }

    private static NpgsqlParameter Ids(Guid[] ids) => Param(NpgsqlDbType.Array | NpgsqlDbType.Uuid, ids);

    private static async Task<ImmutableDictionary<Guid, ReservationTotals>> ReadOutsideTotalsAsync(Session db,
        Guid[] selected, Guid[] accounts, CancellationToken ct)
    {
        using var command = db.Command("""
            SELECT account_id,sum(held_amount),sum(coalesce(actual_amount,0))
            FROM accounting.resource_reservations WHERE account_id=ANY($2) AND NOT (job_id=ANY($1)) GROUP BY account_id
            """, Ids(selected), Ids(accounts));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var totals = ImmutableDictionary.CreateBuilder<Guid, ReservationTotals>();
        while (await reader.ReadAsync(ct))
            totals.Add(reader.GetGuid(0), new(reader.GetDecimal(1), reader.GetDecimal(2)));
        return totals.ToImmutable();
    }
}
