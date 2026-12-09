using Npgsql;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

internal static class NativeTeamWorkspaceCreation
{
    internal static async Task RunAsync(string chain, int port)
    {
        if (port is < 1024 or > 65535 || !Console.IsInputRedirected)
            throw new ArgumentException("Disposable loopback database port and synthetic password required.");
        var lineage = chain switch
        {
            "legacy" => PostgreSqlMigrationLineage.Legacy,
            "portable" => PostgreSqlMigrationLineage.PortableV1,
            _ => throw new ArgumentException("Unrecognized migration lineage.")
        };
        var identity = lineage == PostgreSqlMigrationLineage.Legacy
            ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
        var password = Console.ReadLine() ?? throw new InvalidDataException("Missing synthetic test password.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;

        PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new PostgreSqlConnectionOptions(purpose,
            PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
        {
            Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
            Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime
        }, password);

        await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
        {
            var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage))
                .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            Check(result.Error == MigrationError.None, "migrate the disposable canonical database");
        }
        await using var runtime = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        var store = new PostgreSqlOrchestrationPersistence(runtime);
        var deployment = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var other = Guid.NewGuid();
        var grant = new string('a', 64);
        var personalFence = Guid.NewGuid();
        Check(await store.AdvanceOwnerFenceAsync(new(actor, personalFence, null, grant, grant), token),
            "enroll a synthetic personal owner");
        var personal = await store.ClaimPersonalWorkspaceAsync(actor, personalFence,
            new(Guid.NewGuid(), 0, "Personal reference"), () => true, token);
        Check(personal.Status == SchedulingStatus.Applied && personal.Claim is not null,
            "initialize the separate personal workspace");

        var create = new TeamWorkspaceCommand(Guid.NewGuid(), 0, grant, "Team reference");
        var race = await Task.WhenAll(Create(create), Create(create));
        var receipt = race.Single(outcome => outcome.Status == 201).Receipt!;
        Check(race.Single(outcome => outcome.Status == 200).Receipt == receipt, "simultaneous exact commands create once");
        Check((await Create(create with { DisplayName = "Different" })).Status == 409 &&
            (await Create(create with { ExpectedRevision = 1 })).Status == 409 &&
            (await Create(create with { ExpectedGrantRevision = new string('b', 64) })).Status == 409,
            "actual database serializes exact replay and rejects stale or changed commands");

        var checkCount = 0;
        var withdrawn = new TeamWorkspaceCommand(Guid.NewGuid(), 0, grant, "Withdrawn team");
        Check((await Create(withdrawn, () => ++checkCount == 1)).Status == 403,
            "withdrawal after staging rolls back owner, name, receipt and effect evidence");
        var directory = await store.DiscloseDirectoryAsync(actor, Guid.Empty, 50, () => true, token);
        Check(directory.PersonalDefault == personal.Claim!.Workspace && directory.Entries.Length == 2 &&
            directory.Entries.Single(item => item.Membership.Workspace == receipt.Workspace) is
                { DisplayName: "Team reference", Membership: { Role: WorkspaceRole.Administrator, Status: MembershipStatus.Active, Revision: 1 } },
            "canonical directory exposes both names and keeps the original personal default");

        Check(await store.DiscloseSettingsAsync(other, receipt.Workspace, () => true, token) is null &&
            (await store.DiscloseDirectoryAsync(other, Guid.Empty, 50, () => true, token)).Entries.IsEmpty,
            "neighbor principal lacks access to team name and membership");
        await store.TransactAsync(tx => tx.ChangeMembership(receipt.Workspace, actor, other, 0, MembershipChange.Invite), token);
        Check((await store.DiscloseDirectoryAsync(other, Guid.Empty, 50, () => true, token)).Entries.Single().DisplayName is null,
            "an invitation uses canonical membership and hides the name until accepted");
        await store.TransactAsync(tx => tx.ChangeMembership(receipt.Workspace, other, other, 1, MembershipChange.Accept), token);
        Check(await store.DiscloseSettingsAsync(other, receipt.Workspace, () => true, token) is { DisplayName: "Team reference", Revision: 1 },
            "accepted membership authorizes named settings");

        var fresh = new PostgreSqlOrchestrationPersistence(runtime);
        Check((await fresh.CreateTeamWorkspaceAsync(deployment, actor, grant, create, () => true, token)).Receipt == receipt,
            "a new persistence instance replays the original committed receipt");
        var audit = await fresh.ReadInstallationAuditAsync(deployment, 100, token);
        Check(audit.Count(row => row.Request == create.Operation && row.Outcome == GovernanceOutcome.Changed) == 1 &&
            audit.Any(row => row.Request == create.Operation && row.Outcome == GovernanceOutcome.Replayed) &&
            audit.Any(row => row.Request == withdrawn.Operation && row.Outcome == GovernanceOutcome.Denied) &&
            audit.All(row => row.Request != withdrawn.Operation || row.Outcome != GovernanceOutcome.Changed),
            "retained journal shows one atomic effect, exact replay and separately attributed denial");

        await using var auditConnection = await runtime.OpenConnectionAsync(token);
        await using var attribution = new NpgsqlCommand("""
            SELECT EXISTS(SELECT FROM observability.operational_events
                WHERE workspace_id='00000000-0000-0000-0000-000000000000'::uuid AND kind='security-decision'
                AND governance->>'deployment'=$1 AND governance->>'request'=$2
                AND governance->>'actor'=$3 AND (governance->>'outcome')::int=$4
                AND governance->>'policyDigest'=$5 AND governance->>'workspace' IS NULL)
            """, auditConnection);
        attribution.Parameters.AddWithValue(deployment.ToString("D"));
        attribution.Parameters.AddWithValue(create.Operation.ToString("D"));
        attribution.Parameters.AddWithValue(actor.ToString("D"));
        attribution.Parameters.AddWithValue((int)GovernanceOutcome.Changed);
        attribution.Parameters.AddWithValue(grant);
        Check(await attribution.ExecuteScalarAsync(token) is true,
            "durable installation effect attributes the verified actor and seals the resource without publishing its UUID");

        Task<TeamWorkspaceOutcome> Create(TeamWorkspaceCommand input, Func<bool>? current = null) =>
            store.CreateTeamWorkspaceAsync(deployment, actor, grant, input, current ?? (() => true), token);
    }

    private static void Check(bool condition, string title)
    {
        if (!condition) throw new InvalidDataException(title);
        Console.WriteLine("PASS " + title);
    }
}
