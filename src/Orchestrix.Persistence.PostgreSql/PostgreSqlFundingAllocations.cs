using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IFundingAllocations
{
    private static readonly JsonSerializerOptions AllocationJson = new(JsonSerializerDefaults.Web);

    public Task<FundingAllocationPage?> ReadFundingAllocationsAsync(Guid deployment, Guid actor, FundingAllocationPool pool,
        Func<bool> current, CancellationToken token) => UseAsync<FundingAllocationPage?>(async (connection, _, ct) =>
    {
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var db = new Session(connection, transaction);
        await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
        if (!pool.Valid || !current() || await FundingPoolAsync(db, pool, deployment, ct) is not { } funding) return null;
        var authorized = await FundingAdministratorsAsync(db, actor, pool.Workspaces, ct);
        var latest = await LatestAllocationAsync(db, pool.Account, ct);
        if (!current() || authorized.Count == 0 || latest is { } owned && owned.Deployment != deployment) return null;
        var balances = await AllocationBalancesAsync(db, pool.Account, ct);
        return new(pool.Account, pool.Resource, funding.Ceiling, latest?.Version ?? 0, await DirectoryClockAsync(db, ct),
            balances.Where(row => authorized.Contains(row.Workspace)).ToArray(),
            pool.Workspaces.Where(authorized.Contains).ToArray(),
            latest != null && latest.Effects.All(effect => authorized.Contains(effect.Workspace)) ? latest : null);
    }, token);

    public async Task<FundingAllocationResult> ChangeFundingAllocationsAsync(Guid deployment, Guid actor, string grantRevision,
        FundingAllocationPool pool, FundingAllocationCommand command, Func<bool> current, CancellationToken token)
    {
        var committed = await UseAsync<FundingAllocationResult?>(async (connection, commit, ct) =>
        {
            if (!pool.Valid || !command.Valid) return new FundingAllocationResult(400);
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            if (!current()) return null;

            var funding = await FundingPoolAsync(db, pool, deployment, ct);
            var now = await DirectoryClockAsync(db, ct);
            var result = new FundingAllocationResult(404);
            if (funding is { } selected)
            {
                var balances = await AllocationBalancesAsync(db, pool.Account, ct);
                var latest = await LatestAllocationAsync(db, pool.Account, ct);
                var replay = await AllocationReceiptAsync(db, "operation_id=$1", command.Operation, ct);
                var authorized = await FundingAdministratorsAsync(db, actor, pool.Workspaces, ct);
                result = FundingAllocationPolicy.Decide(deployment, actor, pool, command, selected.Ceiling, balances, latest, replay, authorized);
                if (result is { Status: 201, Receipt: { } created } && command.Action == FundingAllocationAction.Create)
                {
                    var before = await LoadSchedulingAsync(db, ct);
                    var scheduler = new SchedulingTransaction(before, now);
                    var effect = created.Effects.Single();
                    var definition = CapacityDefinition.WorkspaceFunding(effect.Account, effect.Workspace, new(pool.Resource, "USD"), selected.Declared);
                    var configured = scheduler.Configure(definition);
                    if (configured.Status != SchedulingStatus.Applied) result = new(configured.Status == SchedulingStatus.Conflict ? 409 : 422);
                    else
                    {
                        var after = scheduler.Snapshot;
                        await SaveSchedulingAsync(db, before, after, ct);
                        await AppendOperationalEventsAsync(db, SchedulingEventProjection.Changes(before, after, now), ct);
                    }
                }
                if (result is { Status: 201, Receipt: { } saved })
                {
                    await RequireOneAsync(db, """
                        INSERT INTO accounting.funding_allocation_events(pool_id,version,operation_id,deployment_id,receipt)
                        VALUES($1,$2,$3,$4,$5)
                        """, ct, Uuid(pool.Account), Big(saved.Version), Uuid(command.Operation), Uuid(deployment),
                        Json(JsonSerializer.Serialize(saved, AllocationJson)));
                    foreach (var effect in saved.Effects)
                        await RequireOneAsync(db, """
                            INSERT INTO accounting.funding_allocation_positions(account_id,pool_id,version,workspace_id,ceiling)
                            VALUES($1,$2,$3,$4,$5)
                            """, ct, Uuid(effect.Account), Uuid(pool.Account), Big(saved.Version), Uuid(effect.Workspace), Number(effect.After));
                    if (command.Action != FundingAllocationAction.Create && saved.Effects.Any(effect => effect.After > effect.Before))
                        await WakeAllocationWaitersAsync(db, saved, pool.Resource, now, ct);
                    await AdvanceSchedulingVersionAsync(db, now, ct);
                }
            }

            var outcome = result.Status switch
            {
                201 => GovernanceOutcome.Changed, 200 => GovernanceOutcome.Replayed,
                409 => GovernanceOutcome.Conflict, _ => GovernanceOutcome.Denied
            };
            await AppendOperationalEventsAsync(db, [SecurityEvent(result.Status is 200 or 201 ? SecurityDecision.AuthorityAllowed :
                SecurityDecision.AuthorizationDenied, null, null, null, null, null, now) with
                { Governance = Attribution(outcome) }], ct);
            if (!current()) return null;
            ct.ThrowIfCancellationRequested();
            commit();
            await transaction.CommitAsync(ct);
            return result;
        }, token);
        if (committed is not null) return committed;

        // A lost grant abandons the effect transaction before the denial is durably recorded.
        await RecordGovernanceDecisionAsync(Attribution(GovernanceOutcome.Denied), SecurityDecision.AuthorizationDenied, token);
        return new(403);

        GovernanceAttribution Attribution(GovernanceOutcome outcome) => new(GovernanceRule.FundingAllocationAuthority,
            outcome, command.Operation, actor,
            Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command, AllocationJson))),
            grantRevision, Deployment: deployment, Resource: pool.Resource, CapacityScope: CapacityScope.Global);
    }

    private static async Task WakeAllocationWaitersAsync(Session db, FundingAllocationReceipt receipt, ResourceKind resource,
        DateTimeOffset now, CancellationToken ct)
    {
        var increased = receipt.Effects.Where(effect => effect.After > effect.Before).Select(effect => effect.Workspace).ToHashSet();
        var before = await LoadSchedulingAsync(db, ct);
        var jobs = before.Clarifications.Where(entry => entry.Kind == ClarificationEventKind.Registered &&
            Guid.TryParse(entry.Inputs.Authority.Scope.Workspace, out var workspace) && increased.Contains(workspace))
            .Select(entry => entry.JobId).ToHashSet();
        var scheduler = new SchedulingTransaction(before, now);
        scheduler.WakeAfterCapacityIncrease(jobs,
            resource == ResourceKind.MonetarySpend ? ExecutionFunding.MeteredMonetary : ExecutionFunding.PrepaidMonetaryCredit);
        var after = scheduler.Snapshot;
        if (await SaveSchedulingAsync(db, before, after, ct))
            await AppendOperationalEventsAsync(db, SchedulingEventProjection.Changes(before, after, now), ct);
    }

    private static Task<FundingAllocationReceipt?> LatestAllocationAsync(Session db, Guid pool, CancellationToken ct) =>
        AllocationReceiptAsync(db, "pool_id=$1 ORDER BY version DESC LIMIT 1", pool, ct);

    private static async Task<FundingAllocationReceipt?> AllocationReceiptAsync(Session db, string predicate, Guid id, CancellationToken ct)
    {
        var value = await db.ScalarAsync($"SELECT receipt::text FROM accounting.funding_allocation_events WHERE {predicate}", ct, Uuid(id));
        return value is string json ? JsonSerializer.Deserialize<FundingAllocationReceipt>(json, AllocationJson) : null;
    }

    private static async Task<(decimal Ceiling, decimal Declared)?> FundingPoolAsync(Session db, FundingAllocationPool pool, Guid deployment,
        CancellationToken ct)
    {
        using var command = db.Command("""
            SELECT a.capacity, COALESCE(c.ceiling,a.capacity)
            FROM accounting.capacity_accounts a LEFT JOIN LATERAL (
                SELECT ceiling,deployment_id FROM accounting.global_funding_ceilings WHERE account_id=a.account_id
                ORDER BY version DESC LIMIT 1
            ) c ON true
            WHERE a.account_id=$1 AND a.scope=0 AND a.scope_id IS NULL AND a.task_project_id IS NULL
                AND a.resource_kind=$2 AND a.currency='USD' AND a.quota_window IS NULL
                AND a.starts_at IS NULL AND a.ends_at IS NULL AND (c.deployment_id IS NULL OR c.deployment_id=$3)
            """, Uuid(pool.Account), Small((short)pool.Resource), Uuid(deployment));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetDecimal(1), reader.GetDecimal(0)) : null;
    }

    private static async Task<HashSet<Guid>> FundingAdministratorsAsync(Session db, Guid actor, IEnumerable<Guid> workspaces, CancellationToken ct)
    {
        using var command = db.Command("""
            SELECT scope.workspace_id FROM unnest($1::uuid[]) scope(workspace_id)
            JOIN LATERAL (
                SELECT member_status,member_role FROM orchestration.workspace_membership_events
                WHERE workspace_id=scope.workspace_id AND principal_id=$2 ORDER BY revision DESC LIMIT 1
            ) authority ON true
            WHERE authority.member_status=$3 AND authority.member_role=$4
            """, Ids(workspaces.ToArray()), Uuid(actor), Small((short)MembershipStatus.Active), Small((short)WorkspaceRole.Administrator));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var confirmed = new HashSet<Guid>();
        while (await reader.ReadAsync(ct)) confirmed.Add(reader.GetGuid(0));
        return confirmed;
    }

    private static async Task<FundingAllocationBalance[]> AllocationBalancesAsync(Session db, Guid pool, CancellationToken ct)
    {
        using var command = db.Command("""
            SELECT p.workspace_id,p.account_id,p.ceiling,a.consumed,a.reserved
            FROM (SELECT DISTINCT ON (account_id) workspace_id,account_id,ceiling FROM accounting.funding_allocation_positions
                  WHERE pool_id=$1 ORDER BY account_id,version DESC) p
            JOIN accounting.capacity_accounts a ON a.account_id=p.account_id
            ORDER BY p.workspace_id LIMIT 65
            """, Uuid(pool));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var balances = new List<FundingAllocationBalance>();
        while (await reader.ReadAsync(ct))
            balances.Add(new(reader.GetGuid(0),reader.GetGuid(1),reader.GetDecimal(2),reader.GetDecimal(3),reader.GetDecimal(4)));
        return balances.Count <= 64 ? balances.ToArray() : throw new InvalidDataException("Funding allocation pool is over capacity.");
    }
}
