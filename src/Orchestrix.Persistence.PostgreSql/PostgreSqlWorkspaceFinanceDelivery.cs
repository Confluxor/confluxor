using Npgsql;
using NpgsqlTypes;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    private const int ActivityExecutionLock = 50913;

    // Execution creation is independent of the scheduler writer. This key protects a historical
    // activity observation that did not see an execution row for a selected dispatch.
    private static Task HoldExecutionInsertionAsync(Session db, Guid execution, CancellationToken token) =>
        db.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended($1::uuid::text, $2))",
            token, Uuid(execution), Big(ActivityExecutionLock));

    private static string FinanceDisclosureScope(WorkspaceProjection.Finance finance) => finance switch
    {
        WorkspaceProjection.Finance.Balance balance => FormattableString.Invariant(
            $"finance:balance/{balance.Workspace:N}/{balance.Principal:N}/{balance.Named}/{balance.Revision}"),
        WorkspaceProjection.Finance.CreditReceipt receipt => FormattableString.Invariant(
            $"finance:credit-receipt/{receipt.Workspace:N}/{receipt.Entry.Member:N}/{receipt.Entry.Command.Operation:N}/{receipt.PreviousVersion}/{receipt.Version}/{receipt.Replayed}/{receipt.Revision}"),
        WorkspaceProjection.Finance.Activity activity => FormattableString.Invariant(
            $"finance:activity/{activity.Workspace:N}/{activity.Principal:N}/{activity.NamedOrAggregate}/{activity.FromUtc:O}/{activity.ToUtc:O}/{activity.Revision}"),
        _ => throw new ArgumentException("Unknown financial response.", nameof(finance))
    };

    private static async Task<SchedulingStatus> ValidateFinanceDisclosureAsync(Session db, Guid actor,
        WorkspaceProjection.Finance finance, CancellationToken token)
    {
        var self = finance is WorkspaceProjection.Finance.Balance { Named: false } or
            WorkspaceProjection.Finance.Activity { NamedOrAggregate: false };
        if (await CurrentMembershipAsync(db, finance.Workspace, actor, token) is not { Status: MembershipStatus.Active } member ||
            (self ? finance.Member != actor : member.Role != WorkspaceRole.Administrator))
            return SchedulingStatus.Denied;

        if (finance is WorkspaceProjection.Finance.Balance balance &&
            await CurrentMembershipAsync(db, finance.Workspace, balance.Principal, token) is null)
            return SchedulingStatus.Denied;
        if (finance is WorkspaceProjection.Finance.CreditReceipt credit &&
            (actor != credit.Entry.Actor ||
             await CurrentMembershipAsync(db, finance.Workspace, credit.Entry.Member, token) is not { Status: MembershipStatus.Active }))
            return SchedulingStatus.Denied;

        if (await SchedulingRevisionAsync(db, token) != finance.SchedulerVersion)
            return SchedulingStatus.Conflict;

        return finance switch
        {
            WorkspaceProjection.Finance.Balance => SchedulingStatus.Applied,
            WorkspaceProjection.Finance.CreditReceipt receipt => await ValidateCreditLedgerEntryAsync(db, receipt, token),
            WorkspaceProjection.Finance.Activity activity => await ValidateActivityExecutionsAsync(db, activity.Executions, token),
            _ => SchedulingStatus.Denied
        };
    }

    private static async Task<SchedulingStatus> ValidateCreditLedgerEntryAsync(Session db,
        WorkspaceProjection.Finance.CreditReceipt receipt, CancellationToken token)
    {
        if (receipt.PreviousVersion < 0 || receipt.PreviousVersion >= receipt.Version ||
            !receipt.Replayed && receipt.PreviousVersion != receipt.Version - 1)
            return SchedulingStatus.Denied;
        var entry = receipt.Entry;
        var payload = System.Text.Json.JsonSerializer.Serialize(entry, SchedulingTypes.MemberCreditEvent);
        return await db.ScalarAsync("""
            SELECT EXISTS (
                SELECT FROM (
                    SELECT payload, row_number() OVER (ORDER BY event_order) AS revision, count(*) OVER () AS version
                    FROM accounting.member_credit_events
                    WHERE payload->>'Workspace'=$1::uuid::text AND payload->>'Member'=$2::uuid::text
                ) ledger
                WHERE ledger.revision=$3 AND ledger.version=$4 AND ledger.payload=$5::jsonb)
            """, token, Uuid(entry.Workspace), Uuid(entry.Member), Big(receipt.PreviousVersion + 1), Big(receipt.Version), Text(payload)) is true
            ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }

    private static async Task<SchedulingStatus> ValidateActivityExecutionsAsync(Session db,
        System.Collections.Immutable.ImmutableArray<MemberActivityExecutionVersion> observations, CancellationToken token)
    {
        if (observations.IsEmpty) return SchedulingStatus.Applied;
        var expected = observations.ToDictionary(row => row.Dispatch, row => row.Version);
        var absent = observations.Where(row => row.Version is null).Select(row => row.Dispatch).ToArray();
        if (absent.Length != 0 && await db.ScalarAsync("""
                SELECT bool_and(pg_try_advisory_xact_lock_shared(hashtextextended(id::text, $2)))
                FROM unnest($1::uuid[]) AS ids(id)
                """, token, new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid, Value = absent },
                Big(ActivityExecutionLock)) is not true)
            return SchedulingStatus.Deferred;

        // SHARE orders existing rows against changes to completion and consumption. The execution
        // writer advances these versions atomically with the dependent rows.
        try
        {
            using var query = db.Command("""
                SELECT execution_id, version FROM orchestration.executions
                WHERE execution_id = ANY($1) ORDER BY execution_id FOR SHARE NOWAIT
                """, new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid, Value = expected.Keys.ToArray() });
            await using var reader = await query.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                if (!expected.Remove(reader.GetGuid(0), out var version) || version != reader.GetInt64(1))
                    return SchedulingStatus.Conflict;
            return expected.Values.All(version => version is null) ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return SchedulingStatus.Deferred;
        }
    }
}
