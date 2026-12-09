using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core;
using System.Security.Cryptography;
using System.Text;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IGlobalFundingCeilings
{
    private const string CeilingColumns = "operation_id,account_id,actor_id,deployment_id,version,ceiling";

    public Task<FundingCeilingChange> SetCeilingAsync(Guid deployment, Guid actor, string grantRevision,
        FundingCeilingCommand command, Func<bool> current, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(current);
        return UseAsync(async (connection,markCommitting,ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted,ct);
            var db = new Session(connection,transaction);
            await CheckSchedulingFormatAsync(db,true,ct);
            if (!current()) return new FundingCeilingChange(403);
            async Task<FundingCeilingReceipt?> Lookup(string predicate, Guid id)
            {
                using var lookup = db.Command($"SELECT {CeilingColumns} FROM accounting.global_funding_ceilings WHERE {predicate}",Uuid(id));
                await using var reader = await lookup.ExecuteReaderAsync(ct);
                return await reader.ReadAsync(ct) ? new(reader.GetGuid(0),reader.GetGuid(1),reader.GetGuid(2),
                    reader.GetGuid(3),reader.GetInt64(4),reader.GetDecimal(5)) : null;
            }
            var previous = await Lookup("account_id=$1 ORDER BY version DESC LIMIT 1",command.Account);
            var replay = await Lookup("operation_id=$1",command.Operation);
            GlobalFundingAccount? account = null;
            using (var read = db.Command("""
                SELECT resource_kind,currency,capacity,consumed,reserved,starts_at,ends_at FROM accounting.capacity_accounts
                WHERE account_id=$1 AND scope=0 AND scope_id IS NULL AND task_project_id IS NULL AND resource_kind IN (0,1)
                    AND currency='USD' AND quota_window IS NULL
                """,Uuid(command.Account)))
            await using (var rows = await read.ExecuteReaderAsync(ct))
                if (await rows.ReadAsync(ct)) account = new(command.Account,(ResourceKind)rows.GetInt16(0),rows.GetString(1),null,
                    previous?.Ceiling ?? rows.GetDecimal(2),rows.GetDecimal(3),rows.GetDecimal(4),OptionalTime(rows,5),OptionalTime(rows,6))
                    { DeclaredCeiling=rows.GetDecimal(2), Version=previous?.Version ?? 0 };

            var change = GlobalFundingCeilings.Decide(deployment,actor,command,account,previous,replay);
            var time = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()",ct) ?? throw new InvalidOperationException()));
            if (change is { Status:201, Receipt:{} receipt })
            {
                await RequireOneAsync(db,"""
                    INSERT INTO accounting.global_funding_ceilings(account_id,version,deployment_id,actor_id,operation_id,ceiling)
                    VALUES ($1,$2,$3,$4,$5,$6)
                    """,ct,Uuid(command.Account),Big(receipt.Version),Uuid(deployment),Uuid(actor),Uuid(command.Operation),Number(command.Ceiling));
                if (receipt.Ceiling > account!.Ceiling) await WakeFinancialWaiters(db,time,ct);
                await AdvanceSchedulingVersionAsync(db,time,ct);
            }
            var allowed = change.Status is 200 or 201;
            var outcome = change.Status switch { 201=>GovernanceOutcome.Changed,200=>GovernanceOutcome.Replayed,
                409=>GovernanceOutcome.Conflict,_=>GovernanceOutcome.Denied };
            var material = FormattableString.Invariant($"orchestrix-funding-ceiling-v1\n{deployment:D}\n{command.Account:D}\n{command.ExpectedVersion}\n{command.Ceiling:G29}");
            var seal = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
            await AppendOperationalEventsAsync(db,[SecurityEvent(allowed ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied,
                null,null,null,null,null,time) with {Governance=new(GovernanceRule.FinancialAuthority,outcome,command.Operation,actor,
                seal,grantRevision,Deployment:deployment,Resource:account?.Resource,CapacityScope:CapacityScope.Global)}],ct);
            ct.ThrowIfCancellationRequested();
            if (!current()) return new FundingCeilingChange(403);
            markCommitting();
            await transaction.CommitAsync(ct);
            return change;
        },token);
    }

    private static async Task WakeFinancialWaiters(Session db,DateTimeOffset now,CancellationToken token)
    {
        // Use the canonical scheduling transition and event projection. Load only actual capacity waiters and their backing rows.
        using var select = db.Command("""
            SELECT job_id,work_reference FROM orchestration.scheduled_jobs WHERE state=$1 AND reason=$2
            """,Small((short)ScheduledState.Deferred),Small((short)SchedulingReason.CapacityExhausted));
        var ids = await ReadJobIdsWithParentsAsync(select,token);
        if (ids.Length == 0) return;
        var before = await LoadSchedulingAsync(db,token,ids,null,now);
        var outside = await ReadOutsideTotalsAsync(db,ids,before.Accounts.Select(x=>x.Definition.Id).ToArray(),token);
        var tx = new SchedulingTransaction(before,now,outside);
        tx.WakeAfterCapacityIncrease();
        var after = tx.Snapshot;
        _ = new SchedulingTransaction(after,now,outside);
        await SaveSchedulingAsync(db,before,after,token);
        await AppendOperationalEventsAsync(db,SchedulingEventProjection.Changes(before,after,now),token);
    }
}
