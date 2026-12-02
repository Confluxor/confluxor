using System.Text;
using EngineeringOrchestrator.DatabaseMigrator;
using Orchestrator.Persistence.PostgreSql;
using Orchestrator.Persistence.PostgreSql.Migrations;
using static ConfigurationTests;

static class MigratorCliTests
{
    internal static readonly (string Name, Func<Task> Run)[] Cases =
    [
        (nameof(InvalidCliArgumentsPrecedeCredentialAcquisition), InvalidCliArgumentsPrecedeCredentialAcquisition),
        (nameof(MigrationAuthorisationIsRequired), MigrationAuthorisationIsRequired),
        (nameof(ProductionAuthorisationIsRequired), ProductionAuthorisationIsRequired),
        (nameof(CliReadOnlyCommandsNeverRequestMutation), CliReadOnlyCommandsNeverRequestMutation),
        (nameof(CliEnvironmentsReceiveIdenticalEmbeddedCatalog), CliEnvironmentsReceiveIdenticalEmbeddedCatalog),
        (nameof(CliOutputIsCredentialAndSqlSafe), CliOutputIsCredentialAndSqlSafe),
        (nameof(InvalidCredentialPrecedesDatabaseExecution), InvalidCredentialPrecedesDatabaseExecution),
        (nameof(MixedCaseCredentialReachesDatabaseExecutionUnchanged), MixedCaseCredentialReachesDatabaseExecutionUnchanged),
        (nameof(CredentialInputIsBounded), CredentialInputIsBounded)
    ];

    private static readonly string SyntheticPassword = new('a', 64);

    private static async Task InvalidCliArgumentsPrecedeCredentialAcquisition()
    {
        foreach (var args in new string[][]
        {
            [], ["plan"], ["status", "--environment"], ["status", "--environment", "staging"],
            ["status", "--environment", "Test"], ["status", "--environment", "test", "--environment", "production"],
            ["apply", "--environment", "test", "--allow-migration", "--allow-migration"],
            ["apply", "--environment", "production", "--allow-migration", "--allow-production", "--allow-production"],
            ["apply", "--environment", "test", "--allow-migration", "--allow-production"],
            ["validate", "--environment", "production", "--allow-production"],
            ["status", "--environment", "test", "--allow-migration"],
            ["plan", "--environment", "test", "--password", SyntheticPassword],
            ["apply", "--environment", "test", "--allow-migration", "fixture.sql"],
            ["down", "--environment", "test"]
        })
            await RejectBeforeCredentials(args, MigrationError.InvalidRequest);
    }

    private static Task MigrationAuthorisationIsRequired() =>
        RejectBeforeCredentials(["apply", "--environment", "test"], MigrationError.MissingMigrationAuthorisation);

    private static async Task ProductionAuthorisationIsRequired()
    {
        await RejectBeforeCredentials(["apply", "--environment", "production", "--allow-migration"],
            MigrationError.MissingProductionAuthorisation);
        await RejectBeforeCredentials(["apply", "--environment", "production", "--allow-production"],
            MigrationError.MissingMigrationAuthorisation);
        var valid = MigratorCli.Parse(["apply", "--allow-production", "--environment", "production", "--allow-migration"],
            out var purpose, out var request);
        Check(valid == MigrationError.None && purpose == PostgreSqlConnectionPurpose.ProductionMigration &&
              request == new MigrationRequest(MigrationAction.Apply, true, true), "Both production grants are required.");
    }

    private static async Task CliReadOnlyCommandsNeverRequestMutation()
    {
        foreach (var (verb, action) in new[] { ("status", MigrationAction.Status), ("plan", MigrationAction.Plan), ("validate", MigrationAction.Validate) })
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var called = false;
            var code = await MigratorCli.RunAsync([verb, "--environment", "test"], _ => Task.FromResult<string?>(SyntheticPassword),
                (purpose, request, _, _, _) =>
                {
                    Check(purpose == PostgreSqlConnectionPurpose.TestMigration && request == new MigrationRequest(action),
                        "Read-only commands still use the migrator login and carry no mutation grants.");
                    called = true;
                    return Task.FromResult(new MigrationResult(MigrationError.None, MigrationInfrastructure.Uninitialised));
                }, output, error, default);
            Check(called && code == 0 && error.ToString().Length == 0, "Valid request reached the read-only execution seam.");
        }
    }

    private static async Task CliOutputIsCredentialAndSqlSafe()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var sql = MigrationDefinition.FromSql(1, "fixture", "SELECT 'synthetic sql marker';"u8);
        var plan = MigrationPlan.Create(new([sql]), []);
        var args = new[] { "plan", "--environment", "test" };
        var success = await MigratorCli.RunAsync(args, _ => Task.FromResult<string?>(SyntheticPassword),
            (_, _, _, _, _) => Task.FromResult(new MigrationResult(MigrationError.None, MigrationInfrastructure.Empty, plan)),
            output, error, default);
        var failure = await MigratorCli.RunAsync(args, _ => Task.FromResult<string?>(SyntheticPassword),
            (_, _, _, password, _) => throw new InvalidOperationException($"Host=private;Password={password}; {sql.Sql} SCRAM-SHA-256$marker"),
            output, error, default);
        var reports = output.ToString() + error;
        Check(success == 0 && failure == 1 && reports.Contains("fixture") && reports.Contains("ExecutionFailure") &&
              !reports.Contains(SyntheticPassword) && !reports.Contains("synthetic sql marker") &&
              !reports.Contains("Host=") && !reports.Contains("SCRAM"), "Reports expose only allowlisted metadata and codes.");
    }

    private static async Task CliEnvironmentsReceiveIdenticalEmbeddedCatalog()
    {
        var test = await LoadCatalog("test", PostgreSqlConnectionPurpose.TestMigration);
        var production = await LoadCatalog("production", PostgreSqlConnectionPurpose.ProductionMigration);
        Check(test.Select(Contents).SequenceEqual(production.Select(Contents)) &&
              test.First().Checksum == MigrationCatalogTests.InitialChecksum, "Both CLI environments load the same SQL and digests.");

        static (long, string, string, string) Contents(MigrationDefinition migration) =>
            (migration.Id, migration.Name, migration.Sql, migration.Checksum);

        static async Task<MigrationDefinition[]> LoadCatalog(string environment, PostgreSqlConnectionPurpose expectedPurpose)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            MigrationDefinition[] migrations = [];
            var code = await MigratorCli.RunAsync(["plan", "--environment", environment],
                _ => Task.FromResult<string?>(SyntheticPassword),
                (purpose, request, catalog, _, _) =>
                {
                    Check(purpose == expectedPurpose && request == new MigrationRequest(MigrationAction.Plan),
                        "Each environment reaches the CLI seam with its own migration purpose and no mutation grant.");
                    migrations = catalog.Migrations.ToArray();
                    return Task.FromResult(new MigrationResult(MigrationError.None));
                }, output, error, default);
            Check(code == 0 && migrations.Length > 0, "Read-only CLI planning loads the embedded catalog.");
            return migrations;
        }
    }

    private static async Task InvalidCredentialPrecedesDatabaseExecution()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var called = false;
        var code = await MigratorCli.RunAsync(["validate", "--environment", "test"], _ => Task.FromResult<string?>(new string('G', 64)),
            (_, _, _, _, _) =>
            {
                called = true;
                return Task.FromResult(new MigrationResult(MigrationError.None));
            }, output, error, default);
        Check(code == 3 && !called && error.ToString().Contains("InvalidCredentialInput"), "Invalid input must prevent database acquisition.");
    }

    private static async Task MixedCaseCredentialReachesDatabaseExecutionUnchanged()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var expected = new string('A', 32) + new string('f', 32);
        using var input = new MemoryStream(Encoding.ASCII.GetBytes(expected + "\n"));
        var called = false;
        var code = await MigratorCli.RunAsync(["validate", "--environment", "test"],
            token => MigratorCli.ReadCredentialAsync(input, token),
            (_, _, _, password, _) =>
            {
                called = true;
                Check(password == expected, "The database seam must receive the original ASCII bytes.");
                return Task.FromResult(new MigrationResult(MigrationError.None));
            }, output, error, default);
        Check(code == 0 && called && error.ToString().Length == 0, "Accept a mixed-case hexadecimal credential.");
    }

    private static async Task CredentialInputIsBounded()
    {
        foreach (var ending in new[] { "", "\n", "\r\n" })
        {
            using var input = new MemoryStream(Encoding.ASCII.GetBytes(SyntheticPassword + ending));
            Check(await MigratorCli.ReadCredentialAsync(input, default) == SyntheticPassword, "Read one bare or newline-terminated credential.");
        }
        using var tooLong = new MemoryStream(Encoding.ASCII.GetBytes(new string('a', 400)));
        Check(await MigratorCli.ReadCredentialAsync(tooLong, default) is null && tooLong.Position == 66, "Reject without buffering arbitrary input.");
    }

    private static async Task RejectBeforeCredentials(string[] args, MigrationError expected)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var calls = 0;
        var code = await MigratorCli.RunAsync(args, _ =>
        {
            calls++;
            return Task.FromResult<string?>(SyntheticPassword);
        }, (_, _, _, _, _) =>
        {
            calls++;
            return Task.FromResult(new MigrationResult(MigrationError.None));
        }, output, error, default);
        Check(code == 2 && calls == 0 && error.ToString().Contains(expected.ToString()) &&
              !error.ToString().Contains(SyntheticPassword), "Reject arguments without exposing input or contacting dependencies.");
    }
}
