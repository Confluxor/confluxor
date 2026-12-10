using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

internal static class NativeGovernanceChecks
{
    internal static async Task RunAsync(PostgreSqlOrchestrationPersistence store, PostgreSqlRoleSet roles, int port,
        string password, Guid workspace, Guid owner, Guid actor, Guid deployment, string revision, string grant,
        Guid refusedProviderOperation, Action<bool, string> check)
    {
        using var duration = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = duration.Token;
        var route = new WorkspaceModelRevision("primary", "fixture-model", "synthetic-revision", new('d', 64), "Local");
        var refusedRoutingOperation = Guid.NewGuid();
        var routing = new WorkspaceProviderChange(refusedRoutingOperation, 2, revision, ["primary"])
        {
            RoutingLimit = new([route.Reference], 0, ["Local"]),
            InstallationModels = [route]
        };
        var authorityChecks = 0;
        var denied = await store.SetWorkspaceProviderPolicyAsync(workspace, actor, deployment, grant, revision,
            ["primary", "alternate"], routing, () => ++authorityChecks == 1, token);
        var current = await store.ReadWorkspaceProviderPolicyAsync(workspace, actor, () => true, token);

        // Keep archive custody with a distinct disposable observer, never grant the runtime extra access.
        await using var observer = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = port, Database = roles.Database, Username = roles.Migrator,
            Password = password, SslMode = SslMode.Disable, Pooling = false
        }.ConnectionString);
        await observer.OpenAsync(token);
        await using var read = await observer.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        using var identifiers = new NpgsqlCommandBuilder();
        await using var setRole = new NpgsqlCommand("SET TRANSACTION READ ONLY; SET LOCAL ROLE " +
            identifiers.QuoteIdentifier(roles.Owner), observer, read);
        await setRole.ExecuteNonQueryAsync(token);
        var routingSuffix = $"\nmodel-revisions-v1\n0\nLocal\n{route.Reference}";
        check(denied is { Status: 404, Policy: null } && current.Policy?.Revision == 2 &&
            await ExactDenial(refusedProviderOperation, "") && await ExactDenial(refusedRoutingOperation, routingSuffix),
            "late provider and routing refusals retain only their exact masked durable decisions");

        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var baseline = new OperationalBaseline(1, "VerificationPassRate/1", Guid.NewGuid(), new('e', 64),
            route.Provider, route.Model, route.Revision, now.AddHours(-2), now.AddHours(-1), now.AddHours(2), 5,
            .8m, .05m, .1m, 32, "Local", new('f', 64));
        var rule = new OperationalRule(Guid.NewGuid(), 1, OperationalMetric.VerificationPassRate, true, 60, 5,
            .8m, false, 1, 120, baseline);
        var activated = await store.AddIncidentPolicyAsync(workspace, actor, rule, token);
        var policy = await store.ReadGovernanceDelegationAsync(workspace, actor, owner, rule.Rule, () => true, token);
        check(activated && policy is { Grant: null } && policy.Binding.BaselineUntil == baseline.ValidUntil,
            "real workspace policy projects the persisted baseline deadline");
        var operation = new WorkspaceProviderDelegationRequest(Guid.NewGuid(), 0, grant, true, now.AddHours(1));
        var change = new WorkspaceGovernanceChange(operation, policy!.Binding.PolicyVersion, policy.Binding.PolicyDigest);
        var activation = Guid.NewGuid();
        Task<WorkspaceGovernanceChangeResult> Submit() => store.ChangeGovernanceDelegationAsync(deployment,
            workspace, actor, owner, rule.Rule, activation, grant, now.AddHours(3), change, () => true, token);
        var installed = await Submit();
        var replay = await Submit();
        var received = 0;
        var handed = replay.Grant is { } exact && await store.DeliverCheckedResponseAsync(actor,
            new WorkspaceProjection.GovernanceDelegation(workspace, owner, exact.Binding, exact, true), "{}"u8.ToArray(),
            () => true, (currentAuthority, _) =>
            {
                if (currentAuthority()) received++;
                return Task.CompletedTask;
            }, token) == SchedulingStatus.Applied;
        check(installed.Status == 201 && replay.Status == 200 && replay.Grant == installed.Grant &&
              replay.Grant?.Binding.BaselineUntil == baseline.ValidUntil && handed && received == 1,
              "real exact governance replay delivers the same receipt under a non-null policy deadline");

        async Task<bool> ExactDenial(Guid request, string suffix)
        {
            var bytes = Encoding.UTF8.GetBytes(FormattableString.Invariant(
                $"workspace-provider-policy-v1\n{workspace:D}\n{request:D}\n2\n{revision}\nprimary{suffix}"));
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            await using var command = new NpgsqlCommand("""
                SELECT state, governance::text FROM observability.governance_archive
                WHERE governance->>'request' = $1
                """, observer, read);
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = request.ToString("D") });
            await using var rows = await command.ExecuteReaderAsync(token);
            if (!await rows.ReadAsync(token) || rows.GetInt32(0) != (int)SecurityDecision.AuthorizationDenied) return false;
            using var document = JsonDocument.Parse(rows.GetString(1));
            var entry = document.RootElement;
            return entry.GetProperty("rule").GetInt32() == (int)GovernanceRule.RouteScope &&
                entry.GetProperty("outcome").GetInt32() == (int)GovernanceOutcome.Denied &&
                entry.GetProperty("actor").GetGuid() == actor && entry.GetProperty("deployment").GetGuid() == deployment &&
                entry.GetProperty("artifactDigest").GetString() == digest && entry.GetProperty("policyDigest").GetString() == grant &&
                !entry.TryGetProperty("workspace", out _) && !await rows.ReadAsync(token);
        }
    }
}
