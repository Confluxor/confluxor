using Npgsql;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

internal static class NativeWorkspaceFunding
{
    internal static async Task Run(PostgreSqlOrchestrationPersistence store, PostgreSqlConnectionSource source,
        Action<bool, string> check)
    {
        var workspace = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var definition = CapacityDefinition.WorkspaceFunding(operation, workspace, new(ResourceKind.MonetarySpend, "USD"), 100, 5);
        var scheduler = new DurableScheduling(store);
        await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, actor));

        async Task<SchedulingStatus> Configure(CapacityDefinition proposal, Func<bool> current) =>
            (await scheduler.ConfigureWorkspaceFundingAsync(workspace, actor, proposal, current, default)).Status;

        var checks = 0;
        bool WithdrawBeforeCommit() => ++checks == 1;
        check(await Configure(definition, WithdrawBeforeCommit) == SchedulingStatus.NotFound && checks == 2,
            "late identity withdrawal denies the proposed allocation at commit");
        check((await store.ReadAsync()).Accounts.All(a => a.Definition.Id != operation),
            "withdrawn allocation and opening balance rolled back");
        check(await Configure(definition, () => true) == SchedulingStatus.Applied,
            "current workspace administrator can retry the rolled-back operation");
        checks = 0;
        check(await Configure(definition, WithdrawBeforeCommit) == SchedulingStatus.NotFound && checks == 2,
            "late withdrawal hides an exact allocation replay");
        checks = 0;
        check(await Configure(definition with { Limit = 99 }, WithdrawBeforeCommit) == SchedulingStatus.NotFound && checks == 2,
            "late withdrawal hides a conflicted allocation");
        var account = (await store.ReadAsync()).Accounts.Single(a => a.Definition.Id == operation);
        check(account.Consumed == 5 && account.Reserved == 0 && account.Definition == definition,
            "one retry preserves immutable opening consumption and limit");

        await using var reader = await source.OpenConnectionAsync();
        await using var audit = new NpgsqlCommand("""
            SELECT COUNT(*) FILTER (WHERE workspace_id=$6 AND governance->>'workspace' IS NULL AND governance->>'outcome'=$2),
                   COUNT(*) FILTER (WHERE workspace_id=$3 AND governance->>'outcome'=$4),
                   COUNT(*)
            FROM observability.operational_events
            WHERE governance->>'actor'=$1 AND governance->>'rule'=$5
            """, reader);
        audit.Parameters.AddWithValue(actor.ToString("D"));
        audit.Parameters.AddWithValue(((int)GovernanceOutcome.Denied).ToString());
        audit.Parameters.AddWithValue(workspace);
        audit.Parameters.AddWithValue(((int)GovernanceOutcome.Allowed).ToString());
        audit.Parameters.AddWithValue(((int)GovernanceRule.FinancialAuthority).ToString());
        audit.Parameters.AddWithValue(Guid.Empty);
        await using var rows = await audit.ExecuteReaderAsync();
        check(await rows.ReadAsync() && rows.GetInt64(0) == 3 && rows.GetInt64(1) == 1 && rows.GetInt64(2) == 4,
            "independent journal reader sees three private denials and only one committed allowance");
    }
}
