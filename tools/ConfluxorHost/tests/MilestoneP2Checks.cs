#:property PublishAot=false
#:property PackAsTool=false
#:property PackageLicenseExpression=Apache-2.0
#:include ../DeploymentConfiguration.cs
#:include ../HostComposition.cs
#:include ../DatabaseCredentials.cs
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj
#:project ../../../src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj
#:project ../../../src/Confluxor.Providers.Codex/Confluxor.Providers.Codex.csproj
#:project ../../../src/Confluxor.Providers.OpenAICompatible/Confluxor.Providers.OpenAICompatible.csproj

using System.Diagnostics;
using Confluxor.Host;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using static Confluxor.Persistence.PostgreSql.PostgreSqlConnectionPurpose;
using static Confluxor.Persistence.PostgreSql.PostgreSqlMigrationLineage;
using static Confluxor.Persistence.PostgreSql.PostgreSqlTlsMode;

(string Name, Func<Task> Run)[] cases =
[
    (nameof(AlternateIdentityActivatesOnlyThroughExplicitLineage), AlternateIdentityActivatesOnlyThroughExplicitLineage),
    (nameof(PurposeAndIdentifierValidationRejectsCrossovers), PurposeAndIdentifierValidationRejectsCrossovers),
    (nameof(CatalogAndConnectionLineageMustMatchBeforeOpening), CatalogAndConnectionLineageMustMatchBeforeOpening),
    (nameof(PortablePlanRejectsUnknownLegacyAndChangedRows), PortablePlanRejectsUnknownLegacyAndChangedRows),
    (nameof(PortableBootstrapAndGrantsUseDistinctHistoryAndBoundRuntime), PortableBootstrapAndGrantsUseDistinctHistoryAndBoundRuntime),
    (nameof(PortableApplyRecordsRealResourcesInTheSameTransaction), PortableApplyRecordsRealResourcesInTheSameTransaction),
    (nameof(PortableApplyRollsBackUnrecordedMigration), PortableApplyRollsBackUnrecordedMigration),
    (nameof(PortableCommitUncertaintyIsNotReportedAsApplied), PortableCommitUncertaintyIsNotReportedAsApplied),
    (nameof(PortableApplyRejectsUnverifiedInfrastructure), PortableApplyRejectsUnverifiedInfrastructure),
    (nameof(MountedBackendRequiresExplicitPlatformAndPurposeReferences), MountedBackendRequiresExplicitPlatformAndPurposeReferences),
    (nameof(MountedBackendReadsOnlySyntheticCredentialForSelectedPurpose), MountedBackendReadsOnlySyntheticCredentialForSelectedPurpose),
    (nameof(MountedBackendRejectsSymlinkAtAnyPathComponent), MountedBackendRejectsSymlinkAtAnyPathComponent),
    (nameof(MountedBackendRejectsUnexpectedPermissionsAndFiles), MountedBackendRejectsUnexpectedPermissionsAndFiles),
    (nameof(MountedBackendRejectsMacAclGrants), MountedBackendRejectsMacAclGrants),
    (nameof(MountedBackendRejectsInvalidOrOversizedContentWithoutDisclosure), MountedBackendRejectsInvalidOrOversizedContentWithoutDisclosure)
];

var failed = 0;
var skipped = 0;
foreach (var test in cases)
{
    try
    {
        await test.Run();
        Console.WriteLine($"P2 PASS {test.Name}");
    }
    catch (PlatformNotSupportedException)
    {
        skipped++;
        Console.WriteLine($"P2 SKIP {test.Name} (platform-specific case)");
    }
    catch (Exception error)
    {
        failed++;
        Console.Error.WriteLine($"P2 FAIL {test.Name}: {error.GetType().Name}: {error.Message}");
    }
}
Console.WriteLine($"Milestone P.2 independent .NET tests: {cases.Length - failed - skipped} passed, {failed} failed, {skipped} skipped.");
return failed == 0 ? 0 : 1;

static async Task AlternateIdentityActivatesOnlyThroughExplicitLineage()
{
    var example = DeploymentConfiguration.Load("docs/deployment/examples/portable-postgresql-test.json", _ => null);
    var database = example.Database!;
    Check(database.OptionsFor(database.Connections[0]).Lineage == PortableV1);
    var custom = new PostgreSqlDeploymentIdentity(
        new("customer_main", "customer_owner", "customer_migrate", "customer_runtime"),
        new("customer_trial", "trial_owner", "trial_migrate", "trial_runtime"));
    foreach (var purpose in Enum.GetValues<PostgreSqlConnectionPurpose>())
    {
        var options = Options(purpose, custom, PortableV1);
        options.ValidateSettings();
    }
    await Throws<ArgumentException>(() => Task.FromResult(Options(TestMigration, custom, Legacy)));
    await Throws<ArgumentException>(() => Task.FromResult(Options(TestMigration, PostgreSqlDeploymentIdentity.Legacy, PortableV1)));
    await Throws<ArgumentException>(() => Task.FromResult(Options(TestMigration, custom, (PostgreSqlMigrationLineage)99)));
}

static async Task PurposeAndIdentifierValidationRejectsCrossovers()
{
    var map = PostgreSqlDeploymentIdentity.Orchestrix;
    var options = Options(TestRuntime, map, PortableV1);
    await Throws<ArgumentException>(() => Validate(options with { Username = map.Production.Runtime }));
    await Throws<ArgumentException>(() => Validate(options with { Database = map.Production.Database }));
    await Throws<ArgumentException>(() => Task.FromResult(Options(TestRuntime,
        map with { Test = map.Test with { Owner = "unsafe\"name" } }, PortableV1)));
    await Throws<ArgumentException>(() => Task.FromResult(Options(TestRuntime,
        map with { Test = map.Test with { Owner = map.Production.Migrator } }, PortableV1)));
    await Throws<ArgumentException>(() => Task.FromResult(Options(TestRuntime,
        map with { Test = map.Test with { Database = PostgreSqlDeploymentIdentity.Legacy.Test.Database } }, PortableV1)));
    var remote = new PostgreSqlConnectionOptions(TestRuntime, DisableOnLoopback, map, PortableV1)
        { Host = "database.invalid", Database = map.Test.Database, Username = map.Test.Runtime };
    await Throws<ArgumentException>(() => Validate(remote));

    static Task Validate(PostgreSqlConnectionOptions settings)
    {
        settings.ValidateSettings();
        return Task.CompletedTask;
    }
}

static async Task CatalogAndConnectionLineageMustMatchBeforeOpening()
{
    await using var source = new PostgreSqlConnectionSource(Options(TestMigration, PostgreSqlDeploymentIdentity.Orchestrix, PortableV1), "test-fixture");
    var runner = new MigrationRunner(MigrationCatalog.LoadEmbedded());
    var result = await runner.RunAsync(source, new(MigrationAction.Plan));
    Check(result.Error == MigrationError.InvalidCatalog);
    var forbidden = await runner.RunAsync(source, new(MigrationAction.Apply));
    Check(forbidden.Error == MigrationError.MissingMigrationAuthorisation);
    await Throws<InvalidOperationException>(() => source.OpenConnectionAsync().AsTask());
}

static async Task PortablePlanRejectsUnknownLegacyAndChangedRows()
{
    var catalog = MigrationCatalog.LoadEmbedded(PortableV1);
    var first = Row(catalog.Migrations[0]);
    Check(MigrationPlan.Create(catalog, []).Pending.Select(migration => migration.Id).SequenceEqual([1001L, 1002L, 1003L, 1004L, 1005L, 1006L, 1007L, 1008L, 1009L, 1010L, 1011L, 1012L, 1013L, 1014L, 1015L, 1016L, 1017L, 1018L, 1019L, 1020L, 1021L, 1022L, 1023L, 1024L, 1025L, 1026L, 1027L, 1028L, 1029L, 1030L, 1031L, 1032L, 1033L, 1034L, 1035L, 1036L, 1037L, 1038L, 1039L, 1040L, 1041L, 1042L, 1043L, 1044L, 1045L, 1046L, 1047L, 1048L, 1049L, 1050L, 1051L, 1052L, 1053L, 1054L, 1055L, 1056L, 1057L, 1058L, 1059L, 1060L, 1061L]));
    Check(MigrationPlan.Create(catalog, [first]).Pending.Select(migration => migration.Id).SequenceEqual([1002L, 1003L, 1004L, 1005L, 1006L, 1007L, 1008L, 1009L, 1010L, 1011L, 1012L, 1013L, 1014L, 1015L, 1016L, 1017L, 1018L, 1019L, 1020L, 1021L, 1022L, 1023L, 1024L, 1025L, 1026L, 1027L, 1028L, 1029L, 1030L, 1031L, 1032L, 1033L, 1034L, 1035L, 1036L, 1037L, 1038L, 1039L, 1040L, 1041L, 1042L, 1043L, 1044L, 1045L, 1046L, 1047L, 1048L, 1049L, 1050L, 1051L, 1052L, 1053L, 1054L, 1055L, 1056L, 1057L, 1058L, 1059L, 1060L, 1061L]));
    foreach (var row in new[]
    {
        Row(MigrationCatalog.LoadEmbedded().Migrations[0]),
        first with { Checksum = new string('0', 64) },
        first with { Name = "unrelated" },
        Row(catalog.Migrations[1])
    })
    {
        var failure = await Throws<MigrationValidationException>(() => Task.FromResult(MigrationPlan.Create(catalog, [row])));
        Check(failure.Error == MigrationError.Drift);
    }
}

static Task PortableBootstrapAndGrantsUseDistinctHistoryAndBoundRuntime()
{
    Check(MigrationHistorySql.PortableBootstrap.Contains(MigrationHistorySql.PortableMarker) &&
          MigrationHistorySql.PortableBootstrap.Contains(MigrationHistorySql.PortableTableMarker));
    Check(!MigrationHistorySql.Inspect.Contains(MigrationHistorySql.PortableMarker) &&
          !MigrationHistorySql.PortableInspect.Contains("engineering-orchestrator"));
    foreach (var migration in MigrationCatalog.LoadEmbedded(PortableV1).Migrations)
    {
        Check(!migration.Sql.Contains("engineering_orchestrator"));
        if (migration.Id is 1021 or 1028)
        {
            var checksum = migration.Id == 1021
                ? "f17b98dffc744bfec8b957bd6de11dad286fb455b98300524d70b1422915c2d4"
                : "81ffbbd5bc17d24bb644686213974beecd654b9894e117cb36c79cf5b8ffdcda";
            var indexes = migration.Sql.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Check(migration.Checksum == checksum && indexes.Length == (migration.Id == 1021 ? 1 : 2) &&
                indexes.All(sql => sql.StartsWith("CREATE INDEX ", StringComparison.Ordinal)));
            continue;
        }
        if (migration.Id == 1035)
        {
            // This constraint-only change updates both copies of the security decision.
            Check(migration.Checksum == "4313ffeefb7d3eda4d4b27d06617f366280f5dbb122aa11a78d9226e0db07f18");
            Check(!migration.Sql.Contains("GRANT ", StringComparison.OrdinalIgnoreCase));
            continue;
        }
        if (migration.Id is 1017 or 1018)
        {
            Check(migration.Checksum == (migration.Id == 1017
                ? "1ae76fd1bbd25883db7f428e6d4214c86875ab24e3352290f534c350c0b4f3fe"
                : "57cf926d5b917c46fcad2b209a8719dd4b639d39f36f78d784a43912b6bce29b"));
            Check(!migration.Sql.Contains("GRANT ", StringComparison.OrdinalIgnoreCase));
            continue;
        }
        if (migration.Id == 1042)
        {
            // Installing a disabled boundary grants no login, direct table access, or function invocation.
            Check(migration.Checksum == "bc97d1519fa8544e45c31ac96164dda42ebc65613d6dda5fa0bacf8d4a34d29e" &&
                migration.Sql.Contains("SECURITY DEFINER SET search_path = pg_catalog, pg_temp", StringComparison.Ordinal) &&
                migration.Sql.Contains("REVOKE ALL ON FUNCTION orchestration.read_subscription_sender_dispatch", StringComparison.Ordinal) &&
                !migration.Sql.Contains("GRANT ", StringComparison.OrdinalIgnoreCase));
            continue;
        }
        if (migration.Id == 1043)
        {
            // This scope-only update retains the existing exact definer grants.
            Check(migration.Checksum == "37723387c488ab1430d35399aeb2bc89d379dffb854876d4dda06d1084771622" &&
                migration.Sql.StartsWith("CREATE OR REPLACE FUNCTION orchestration.read_subscription_sender_dispatch(", StringComparison.Ordinal) &&
                !migration.Sql.Contains("GRANT ", StringComparison.OrdinalIgnoreCase));
            continue;
        }
        if (migration.Id == 1044)
        {
            // Checkpoint scalar parity only replaces the existing definer without granting anything.
            Check(migration.Checksum == "dc7f9f9c7900f64afcadd26885533389f298caa26535c866972c37abed0d6925" &&
                migration.Sql.StartsWith("CREATE OR REPLACE FUNCTION orchestration.read_subscription_sender_dispatch(", StringComparison.Ordinal) &&
                !migration.Sql.Contains("GRANT ", StringComparison.OrdinalIgnoreCase));
            continue;
        }
        if (migration.Id == 1045)
        {
            Check(migration.Checksum == "09b275535734dcf7e2af5ee14e7174a91b8123b295466148c73a054bcffa1221" &&
                migration.Sql.Contains("SECURITY DEFINER SET search_path = pg_catalog, pg_temp", StringComparison.Ordinal) &&
                migration.Sql.Contains("enabled boolean NOT NULL DEFAULT false", StringComparison.Ordinal) &&
                migration.Sql.Contains("REVOKE ALL ON orchestration.metered_sender_authority FROM PUBLIC", StringComparison.Ordinal) &&
                migration.Sql.Contains("REVOKE ALL ON FUNCTION orchestration.read_metered_sender_dispatch", StringComparison.Ordinal) &&
                !migration.Sql.Contains("GRANT ", StringComparison.OrdinalIgnoreCase) &&
                !migration.Sql.Contains("CREATE ROLE ", StringComparison.OrdinalIgnoreCase));
            continue;
        }
        if (migration.Id is >= 1046 and <= 1050)
        {
            var checksum = migration.Id switch
            {
                1046 => "f795815db3d586ce31e63f7dc3243cb458675b5ac9015a8ed76f50a828419939",
                1047 => "04b661b9a247b87729508a679304c5b7dc79079d8ebb83646e46df227223d541",
                1048 => "ae3e86acbdf5611e7ce422fa415a25ac89fffc91dd5b9b8a63b8e31dbab3ed7c",
                1049 => "fb341cd057520ff57bb0ea0b488d68247cce074a24a6a4df63626ec505ea5042",
                1050 => "cc553cbcdfd7c4cee15b5af8fa214c8f2a5990e1986babae8a0726c8b3221645",
                _ => throw new InvalidOperationException()
            };
            Check(migration.Checksum == checksum &&
                migration.Sql.Contains("CREATE OR REPLACE FUNCTION orchestration.read_subscription_sender_dispatch(", StringComparison.Ordinal) &&
                migration.Sql.Contains("SECURITY DEFINER SET search_path = pg_catalog, pg_temp", StringComparison.Ordinal) &&
                !migration.Sql.Contains("GRANT ", StringComparison.OrdinalIgnoreCase) &&
                !migration.Sql.Contains("CREATE ROLE ", StringComparison.OrdinalIgnoreCase));
            continue;
        }
        if (migration.Id == 1051)
        {
            Check(migration.Checksum == "e596a2bf8cc78eefcf37d26739eddef1d6ae882f108ed8c1dc9225c15754377c" &&
                migration.Sql.Contains("CREATE TABLE orchestration.engineering_task_heads", StringComparison.Ordinal) &&
                migration.Sql.Contains("CREATE TABLE orchestration.engineering_run_supersessions", StringComparison.Ordinal) &&
                migration.Sql.Contains("GRANT UPDATE (run_id, version)", StringComparison.Ordinal) &&
                !migration.Sql.Contains("SECURITY DEFINER", StringComparison.OrdinalIgnoreCase) &&
                !migration.Sql.Contains("CREATE ROLE ", StringComparison.OrdinalIgnoreCase));
            continue;
        }
        if (migration.Id is 1053 or >= 1055 and <= 1059)
        {
            // Forward sender and Build lifecycle corrections. None grants anything or creates a role.
            var checksum = migration.Id switch
            {
                1053 => "f9afbc7d8fd8c5100a928f62d456a63122fabe026f11735f64eb83b83f9eb318",
                1055 => "5367a936b0a61596ace3ec8ff32de31c4559caad79715185d50d110fcb74eaa3",
                1056 => "2d814f1563ae2d8d9a38064c33c9cef4cf7e8a8153eff7b6ecf6397d03024618",
                1057 => "f1936890fb589e1ec2e317fa4e3b9af3973316309d9af79b225fea62ed8c4e33",
                1058 => "93e29666028680040407e92afad873591c67693ef697d9ca49a66b822efc09c5",
                1059 => "53374578e0b8149c1557820e4a1b09e5c70808a8caf2b0643c2e1ad61e741d1c",
                _ => throw new InvalidOperationException()
            };
            Check(migration.Checksum == checksum &&
                (migration.Id is 1055 or 1058 ||
                    migration.Sql.Contains("SECURITY DEFINER SET search_path = pg_catalog, pg_temp", StringComparison.Ordinal)) &&
                !migration.Sql.Contains("GRANT ", StringComparison.OrdinalIgnoreCase) &&
                !migration.Sql.Contains("CREATE ROLE ", StringComparison.OrdinalIgnoreCase));
            continue;
        }
        if (migration.Id is not (1013 or 1014))
        {
            Check(migration.Sql.Contains("current_setting('orchestrix.runtime_role')") && migration.Sql.Contains("%I"));
            continue;
        }
        // Pin the entire accepted SQL, including constraint predicates and index definitions.
        // Grant-bearing migrations must continue to name the deployment-bound runtime role.
        var statements = string.Join('\n', migration.Sql.Split('\n').Where(line => !line.StartsWith("--")))
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (migration.Id == 1013)
        {
            Check(migration.Checksum == "2a733ed6d7d17df460340a3659bd851507d44fa56dbc50d69bdfc7d17602897f" &&
                statements.Length == 5 && statements[0].StartsWith("ALTER TABLE observability.operational_events DROP CONSTRAINT operational_events_kind_check,") &&
                statements[1].StartsWith("CREATE INDEX work_sources_task_identity ON orchestration.work_sources ") &&
                statements[2].StartsWith("CREATE INDEX member_credit_workspace_principal ON accounting.member_credit_events") &&
                statements[3].StartsWith("CREATE INDEX resource_reservations_by_account ON accounting.resource_reservations ") &&
                statements[4].StartsWith("CREATE INDEX scheduled_jobs_expiring_lease ON orchestration.scheduled_jobs "));
        }
        else
        {
            Check(statements.SequenceEqual([
                "CREATE INDEX scheduled_jobs_work_reference ON orchestration.scheduled_jobs USING btree (work_reference COLLATE \"C\")",
                "CREATE INDEX clarification_fallback_from ON orchestration.clarification_events ((payload #>> '{Inputs,FallbackFrom}'))\n" +
                "    WHERE (payload #>> '{Inputs,FallbackFrom}') IS NOT NULL"
            ]));
        }
    }
    var map = PostgreSqlDeploymentIdentity.Orchestrix;
    var keyword = map with { Test = map.Test with { Owner = "select" } };
    Check(new PortableDatabaseBoundary(Options(TestMigration, keyword, PortableV1)).AssumeRole == "SET LOCAL ROLE \"select\"");
    return Task.CompletedTask;
}

static async Task PortableApplyRecordsRealResourcesInTheSameTransaction()
{
    var session = new FixtureSession(MigrationInfrastructure.Uninitialised);
    var result = await Run(session);
    Check(result.Error == MigrationError.None && result.Committed.Select(row => row.Id).SequenceEqual([1001L, 1002L, 1003L, 1004L, 1005L, 1006L, 1007L, 1008L, 1009L, 1010L, 1011L, 1012L, 1013L, 1014L, 1015L, 1016L, 1017L, 1018L, 1019L, 1020L, 1021L, 1022L, 1023L, 1024L, 1025L, 1026L, 1027L, 1028L, 1029L, 1030L, 1031L, 1032L, 1033L, 1034L, 1035L, 1036L, 1037L, 1038L, 1039L, 1040L, 1041L, 1042L, 1043L, 1044L, 1045L, 1046L, 1047L, 1048L, 1049L, 1050L, 1051L, 1052L, 1053L, 1054L, 1055L, 1056L, 1057L, 1058L, 1059L, 1060L, 1061L]));
    Check(session.Events.SequenceEqual(["lock", "read", "rollback", "write", "bootstrap", "commit",
        "write", "sql:1001", "record:1001", "commit", "write", "sql:1002", "record:1002", "commit",
        "write", "sql:1003", "record:1003", "commit", "write", "sql:1004", "record:1004", "commit",
        "write", "sql:1005", "record:1005", "commit",
        "write", "sql:1006", "record:1006", "commit",
        "write", "sql:1007", "record:1007", "commit",
        "write", "sql:1008", "record:1008", "commit",
        "write", "sql:1009", "record:1009", "commit",
        "write", "sql:1010", "record:1010", "commit",
        "write", "sql:1011", "record:1011", "commit", "write", "sql:1012", "record:1012", "commit", "write", "sql:1013", "record:1013", "commit", "write", "sql:1014", "record:1014", "commit", "write", "sql:1015", "record:1015", "commit", "write", "sql:1016", "record:1016", "commit",
        "write", "sql:1017", "record:1017", "commit", "write", "sql:1018", "record:1018", "commit", "write", "sql:1019", "record:1019", "commit", "write", "sql:1020", "record:1020", "commit", "write", "sql:1021", "record:1021", "commit", "write", "sql:1022", "record:1022", "commit", "write", "sql:1023", "record:1023", "commit", "write", "sql:1024", "record:1024", "commit", "write", "sql:1025", "record:1025", "commit", "write", "sql:1026", "record:1026", "commit", "write", "sql:1027", "record:1027", "commit", "write", "sql:1028", "record:1028", "commit", "write", "sql:1029", "record:1029", "commit", "write", "sql:1030", "record:1030", "commit", "write", "sql:1031", "record:1031", "commit", "write", "sql:1032", "record:1032", "commit", "write", "sql:1033", "record:1033", "commit", "write", "sql:1034", "record:1034", "commit", "write", "sql:1035", "record:1035", "commit", "write", "sql:1036", "record:1036", "commit", "write", "sql:1037", "record:1037", "commit", "write", "sql:1038", "record:1038", "commit", "write", "sql:1039", "record:1039", "commit", "write", "sql:1040", "record:1040", "commit", "write", "sql:1041", "record:1041", "commit", "write", "sql:1042", "record:1042", "commit", "write", "sql:1043", "record:1043", "commit", "write", "sql:1044", "record:1044", "commit", "write", "sql:1045", "record:1045", "commit",
        "write", "sql:1046", "record:1046", "commit",
        "write", "sql:1047", "record:1047", "commit",
        "write", "sql:1048", "record:1048", "commit",
        "write", "sql:1049", "record:1049", "commit",
        "write", "sql:1050", "record:1050", "commit", "write", "sql:1051", "record:1051", "commit", "write", "sql:1052", "record:1052", "commit",
        "write", "sql:1053", "record:1053", "commit",
        "write", "sql:1054", "record:1054", "commit",
        "write", "sql:1055", "record:1055", "commit",
        "write", "sql:1056", "record:1056", "commit",
        "write", "sql:1057", "record:1057", "commit",
        "write", "sql:1058", "record:1058", "commit",
        "write", "sql:1059", "record:1059", "commit",
        "write", "sql:1060", "record:1060", "commit",
        "write", "sql:1061", "record:1061", "commit",
        "unlock"]));
}

static async Task PortableApplyRollsBackUnrecordedMigration()
{
    var session = new FixtureSession(MigrationInfrastructure.Empty) { FailRecord = true };
    var result = await Run(session);
    Check(result.Error == MigrationError.ExecutionFailure && result.FailedMigrationId == 1001 && result.Committed.IsEmpty);
    Check(session.Events.SequenceEqual(["lock", "read", "rollback", "write", "sql:1001", "record:1001", "rollback", "unlock"]));
}

static async Task PortableCommitUncertaintyIsNotReportedAsApplied()
{
    var session = new FixtureSession(MigrationInfrastructure.Empty) { FailCommit = true };
    var result = await Run(session);
    Check(result.Error == MigrationError.UncertainCommit && result.FailedMigrationId == 1001 && result.Committed.IsEmpty);
    Check(session.Events.SequenceEqual(["lock", "read", "rollback", "write", "sql:1001", "record:1001", "commit", "discard"]));
}

static async Task PortableApplyRejectsUnverifiedInfrastructure()
{
    var session = new FixtureSession(MigrationInfrastructure.Unexpected);
    var result = await Run(session);
    Check(result.Error == MigrationError.UnexpectedInfrastructure && session.Events.SequenceEqual(["lock", "read", "rollback", "unlock"]));
}

static async Task MountedBackendRequiresExplicitPlatformAndPurposeReferences()
{
    var database = new DatabaseConfiguration
    {
        Identity = DatabaseIdentityName.Orchestrix, Lineage = PortableV1, Credentials = CredentialBackend.MountedSecret,
        MountedSecretDirectory = "/run/confluxor-secrets",
        Connections = [new(TestRuntime, "database.invalid", 5432, VerifyFull, "test-runtime")]
    };
    await Throws<ConfigurationException>(() => Validate(database, HostPlatform.Windows));
    await Throws<ConfigurationException>(() => Validate(database with { MountedSecretDirectory = "/run/../secrets" }, HostPlatform.Linux));
    await Throws<ConfigurationException>(() => Validate(database with
    {
        Connections = database.Connections.Add(new(ProductionRuntime, "database.invalid", 5432, VerifyFull, "test-runtime"))
    }, HostPlatform.Linux));
    await Throws<ConfigurationException>(() => Validate(database with
    {
        Connections = [database.Connections[0] with { CredentialReference = "../unsafe" }]
    }, HostPlatform.Linux));
    await Validate(database, HostPlatform.Linux);

    static Task Validate(DatabaseConfiguration configuration, HostPlatform host)
    {
        configuration.Validate(host, DeploymentKind.Container);
        return Task.CompletedTask;
    }
}

static async Task MountedBackendReadsOnlySyntheticCredentialForSelectedPurpose()
{
    using var fixture = new SecretFixture();
    fixture.Write("test-runtime", "synthetic-credential\r\n"u8);
    var reader = fixture.Reader;
    Check(await reader.ReadAsync(TestRuntime, default) == "synthetic-credential");
    await Throws<ConfigurationException>(() => reader.ReadAsync(ProductionRuntime, default).AsTask());
    await Throws<ConfigurationException>(() => reader.ReadAsync(TestMigration, default).AsTask());
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    await Throws<OperationCanceledException>(() => reader.ReadAsync(TestRuntime, cancelled.Token).AsTask());
}

static async Task MountedBackendRejectsSymlinkAtAnyPathComponent()
{
    using var fixture = new SecretFixture();
    fixture.Write("safe-target", "synthetic"u8);
    File.CreateSymbolicLink(Path.Combine(fixture.Root, "test-runtime"), "safe-target");
    await Throws<ConfigurationException>(() => fixture.Reader.ReadAsync(TestRuntime, default).AsTask());
    var alias = Path.Combine(fixture.Root, "alias");
    Directory.CreateSymbolicLink(alias, fixture.Root);
    await Throws<ConfigurationException>(() => SecretFixture.CreateReader(alias).ReadAsync(TestRuntime, default).AsTask());
}

static async Task MountedBackendRejectsUnexpectedPermissionsAndFiles()
{
    using var fixture = new SecretFixture();
    if (OperatingSystem.IsWindows())
        throw new PlatformNotSupportedException();
    fixture.Write("test-runtime", "synthetic"u8, UnixFileMode.UserRead | UnixFileMode.GroupRead);
    await Throws<ConfigurationException>(() => fixture.Reader.ReadAsync(TestRuntime, default).AsTask());
    File.Delete(Path.Combine(fixture.Root, "test-runtime"));
    Directory.CreateDirectory(Path.Combine(fixture.Root, "test-runtime"));
    await Throws<ConfigurationException>(() => fixture.Reader.ReadAsync(TestRuntime, default).AsTask());
    Directory.Delete(Path.Combine(fixture.Root, "test-runtime"));
    fixture.Write("test-runtime", "synthetic"u8);
    File.SetUnixFileMode(fixture.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherWrite);
    await Throws<ConfigurationException>(() => fixture.Reader.ReadAsync(TestRuntime, default).AsTask());
}

static async Task MountedBackendRejectsMacAclGrants()
{
    if (!OperatingSystem.IsMacOS())
        throw new PlatformNotSupportedException();
    using var fixture = new SecretFixture();
    fixture.Write("test-runtime", "synthetic"u8);
    var reader = fixture.Reader;
    Check(await reader.ReadAsync(TestRuntime, default) == "synthetic");
    var chmod = new ProcessStartInfo("/bin/chmod")
    {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
    };
    foreach (var argument in new[] { "+a", "everyone allow read", Path.Combine(fixture.Root, "test-runtime") })
        chmod.ArgumentList.Add(argument);
    using var process = Process.Start(chmod) ?? throw new InvalidOperationException("Could not create a synthetic ACL.");
    await process.WaitForExitAsync();
    Check(process.ExitCode == 0);
    await Throws<ConfigurationException>(() => reader.ReadAsync(TestRuntime, default).AsTask());
}

static async Task MountedBackendRejectsInvalidOrOversizedContentWithoutDisclosure()
{
    using var fixture = new SecretFixture();
    foreach (var invalid in new byte[][] { "sensitive-marker\nextra"u8.ToArray(), [0xff], new byte[4097], [] })
    {
        fixture.Write("test-runtime", invalid);
        var error = await Throws<ConfigurationException>(() => fixture.Reader.ReadAsync(TestRuntime, default).AsTask());
        Check(error.InnerException is null && !error.Message.Contains("sensitive-marker") && !error.Message.Contains(fixture.Root));
    }
}

static Task<MigrationResult> Run(FixtureSession session) =>
    new MigrationRunner(MigrationCatalog.LoadEmbedded(PortableV1)).RunAsync(TestMigration,
        new(MigrationAction.Apply, AllowMigration: true), _ => ValueTask.FromResult<IMigrationSession>(session), default);

static AppliedMigration Row(MigrationDefinition migration) =>
    new(migration.Id, migration.Name, migration.Checksum, DateTimeOffset.UnixEpoch, 0);

static PostgreSqlConnectionOptions Options(PostgreSqlConnectionPurpose purpose, PostgreSqlDeploymentIdentity map,
    PostgreSqlMigrationLineage lineage)
{
    var (database, login) = map.GetConnectionIdentity(purpose);
    return new(purpose, VerifyFull, map, lineage) { Database = database, Username = login, Host = "database.invalid" };
}

static void Check(bool condition)
{
    if (!condition)
        throw new InvalidOperationException("Expected condition failed.");
}

static async Task<T> Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T expected) { return expected; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

internal sealed class SecretFixture : IDisposable
{
    internal string Root { get; }
    internal MountedSecretCredentials Reader => CreateReader(Root);

    internal SecretFixture()
    {
        if (!MountedSecretCredentials.Supports(HostPlatformDetection.Current) || OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        var temporary = OperatingSystem.IsMacOS()
            ? Path.GetTempPath()
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS() && temporary.StartsWith("/var/folders/", StringComparison.Ordinal))
            temporary = "/private" + temporary;
        Root = Path.Combine(temporary, "confluxor-p2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    internal static MountedSecretCredentials CreateReader(string path) => new(path,
        [new(TestRuntime, "database.invalid", 5432, VerifyFull, "test-runtime")]);

    internal void Write(string name, ReadOnlySpan<byte> bytes, UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        var path = Path.Combine(Root, name);
        File.Delete(path);
        using var stream = new FileStream(path, new FileStreamOptions()
            { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = mode });
        stream.Write(bytes);
        File.SetUnixFileMode(path, mode);
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

internal sealed class FixtureSession(MigrationInfrastructure infrastructure) : IMigrationSession
{
    internal List<string> Events { get; } = [];
    internal bool FailRecord { get; init; }
    internal bool FailCommit { get; init; }

    public Task<bool> VerifyIdentityAsync(CancellationToken token) => Task.FromResult(true);
    public Task<bool> TryLockAsync(CancellationToken token) { Events.Add("lock"); return Task.FromResult(true); }
    public Task<bool> UnlockAsync(CancellationToken token) { Events.Add("unlock"); return Task.FromResult(true); }
    public Task<IMigrationTransaction> BeginAsync(CancellationToken token) => Task.FromResult<IMigrationTransaction>(new Transaction(this, infrastructure));
    public void Discard() => Events.Add("discard");
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class Transaction(FixtureSession session, MigrationInfrastructure state) : IMigrationTransaction
    {
        private MigrationDefinition? statement;

        public Task ConfigureAsync(bool readOnly, CancellationToken token) => Event(readOnly ? "read" : "write");
        public Task<MigrationHistory> ReadHistoryAsync(CancellationToken token) => Task.FromResult(new MigrationHistory(state, []));
        public Task BootstrapAsync(CancellationToken token) { state = MigrationInfrastructure.Empty; return Event("bootstrap"); }
        public Task ExecuteSqlAsync(MigrationDefinition migration, CancellationToken token)
        {
            statement = migration;
            return Event($"sql:{migration.Id}");
        }

        public async Task<AppliedMigration> RecordAsync(MigrationDefinition migration, long durationMs, CancellationToken token)
        {
            if (statement != migration)
                throw new InvalidOperationException("The migration was not executed in this transaction.");
            await Event($"record:{migration.Id}");
            if (session.FailRecord)
                throw new IOException("Synthetic trace.");
            return new(migration.Id, migration.Name, migration.Checksum, DateTimeOffset.UnixEpoch, durationMs);
        }

        public async Task CommitAsync(CancellationToken token)
        {
            await Event("commit");
            if (session.FailCommit)
                throw new IOException("Synthetic trace.");
        }

        public Task RollbackAsync(CancellationToken token) => Event("rollback");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        private Task Event(string name) { session.Events.Add(name); return Task.CompletedTask; }
    }
}
