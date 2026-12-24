using Npgsql;

namespace Confluxor.Persistence.PostgreSql.Migrations;

internal sealed class PortableDatabaseBoundary(PostgreSqlConnectionOptions options)
{
    private readonly (PostgreSqlRoleSet Active, PostgreSqlRoleSet Other) _roles = options.Identity.GetRoleSets(options.Purpose);

    internal string Runtime => _roles.Active.Runtime;
    internal string Owner => _roles.Active.Owner;

    internal string AssumeRole
    {
        get
        {
            using var builder = new NpgsqlCommandBuilder();
            return "SET LOCAL ROLE " + builder.QuoteIdentifier(Owner);
        }
    }

    internal async Task<bool> VerifySessionAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken token)
    {
        // The privilege model and history deparse in this lineage are verified against PostgreSQL 17.
        if (connection.PostgreSqlVersion.Major != 17)
            return false;

        using var command = PostgreSqlMigrationSession.Command(connection, transaction, PortableBoundarySql.Session);
        AddText(command, _roles.Active.Database, _roles.Active.Owner, _roles.Active.Migrator, Runtime,
            _roles.Other.Database, options.Username);
        command.Parameters.Add(new NpgsqlParameter<int>
        {
            TypedValue = options.Purpose is PostgreSqlConnectionPurpose.TestMigration or PostgreSqlConnectionPurpose.TestRuntime ? 10 : 20
        });
        return await command.ExecuteScalarAsync(token) is true;
    }

    internal async Task<bool> VerifyMigrationSchemaAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        bool metadataExists, long lastMigration, CancellationToken token)
    {
        using var stage = new NpgsqlCommand("""
            SELECT (to_regclass('orchestration.personal_workspace') IS NOT NULL) = $1
               AND (to_regclass('orchestration.membership_directory_by_principal') IS NOT NULL) = $2
               AND (to_regclass('orchestration.installation_stop_policy') IS NOT NULL) = $3
               AND (to_regclass('orchestration.bootstrap_owner_fence') IS NOT NULL) = $4
               AND (to_regclass('orchestration.engineering_generation') IS NOT NULL) = $5
               AND (to_regclass('accounting.global_funding_ceilings') IS NOT NULL) = $6
               AND (to_regclass('accounting.funding_wake_progress') IS NOT NULL) = $7
               AND (to_regclass('orchestration.workspace_name_events') IS NOT NULL) = $8
               AND (to_regclass('orchestration.workspace_provider_policy_events') IS NOT NULL) = $9
               AND (to_regclass('orchestration.team_workspace_creation') IS NOT NULL) = $10
               AND (to_regclass('orchestration.workspace_provider_read_delegations') IS NOT NULL) = $11
               AND (to_regclass('orchestration.telemetry_profiles') IS NOT NULL) = $12
               AND (to_regclass('orchestration.workspace_routing_policy_limits') IS NOT NULL) = $13
               AND (to_regclass('orchestration.workspace_governance_delegations') IS NOT NULL) = $13
               AND (to_regclass('orchestration.engineering_projects') IS NOT NULL) = $14
               AND (to_regclass('orchestration.engineering_project_membership_events') IS NOT NULL) = $14
               AND (to_regclass('orchestration.engineering_code_profiles') IS NOT NULL) = $15
               AND (to_regclass('orchestration.engineering_run_intents') IS NOT NULL) = $16
               AND (to_regclass('orchestration.engineering_source_baselines') IS NOT NULL) = $17
               AND (to_regclass('orchestration.remote_build_verification') IS NOT NULL) = $18
               AND (to_regclass('orchestration.subscription_input_ceiling_events') IS NOT NULL) = $19
               AND (to_regclass('orchestration.subscription_sender_authority') IS NOT NULL) = $20
               AND (SELECT encode(sha256(convert_to(p.prosrc,'UTF8')),'hex')
                    FROM pg_proc p JOIN pg_namespace n ON p.pronamespace=n.oid
                    WHERE n.nspname='orchestration' AND p.proname='read_subscription_sender_dispatch')
                    IS NOT DISTINCT FROM $21
               AND (to_regclass('orchestration.metered_sender_authority') IS NOT NULL) = $22
               AND (SELECT encode(sha256(convert_to(p.prosrc,'UTF8')),'hex')
                    FROM pg_proc p JOIN pg_namespace n ON p.pronamespace=n.oid
                    WHERE n.nspname='orchestration' AND p.proname='read_metered_sender_dispatch')
                    IS NOT DISTINCT FROM $23
               AND (to_regclass('orchestration.engineering_task_heads') IS NOT NULL) = $24
               AND (to_regclass('orchestration.engineering_run_supersessions') IS NOT NULL) = $24
               AND EXISTS (SELECT FROM pg_attribute
                   WHERE attrelid=to_regclass('orchestration.engineering_run_intents')
                     AND attname='supersedes_run' AND atttypid='uuid'::regtype AND NOT attisdropped) = $24
            """, connection, transaction);
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1020 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1021 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1022 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1023 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1024 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1025 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1026 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1027 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1029 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1030 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1031 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1032 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1033 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1036 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1037 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1038 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1039 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1040 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1041 });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1042 });
        stage.Parameters.Add(new NpgsqlParameter<string?>
        {
            TypedValue = lastMigration switch
            {
                >= 1059 => PortableBoundarySql.SenderAuthorityRevisionRoundsBody,
                >= 1057 => PortableBoundarySql.SenderAuthorityExecutionWindowBody,
                >= 1056 => PortableBoundarySql.SenderAuthorityRefusalReasonBody,
                >= 1053 => PortableBoundarySql.SenderAuthorityBuildLifecycleBody,
                >= 1050 => PortableBoundarySql.SenderAuthorityCheckpointFlagBody,
                >= 1049 => PortableBoundarySql.SenderAuthorityStoredInputBody,
                >= 1048 => PortableBoundarySql.SenderAuthorityExecutionBudgetBody,
                >= 1047 => PortableBoundarySql.SenderAuthorityRecoveryContinuityBody,
                >= 1046 => PortableBoundarySql.SenderAuthorityRecoveryBody,
                >= 1044 => PortableBoundarySql.SenderAuthorityScalarBody,
                1043 => PortableBoundarySql.SenderAuthorityEngineeringBody,
                1042 => PortableBoundarySql.SenderAuthorityStandaloneBody,
                _ => null
            }
        });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1045 });
        stage.Parameters.Add(new NpgsqlParameter<string?>
        {
            TypedValue = lastMigration >= 1045 ? PortableBoundarySql.MeteredSenderAuthorityBody : null
        });
        stage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1051 });
        if (await stage.ExecuteScalarAsync(token) is not true) return false;
        using var personalIndexes = new NpgsqlCommand("""
            SELECT (to_regclass('observability.personal_governance_actor_seek') IS NOT NULL)=$1
               AND (to_regclass('observability.personal_governance_request_head') IS NOT NULL)=$1
            """, connection, transaction);
        personalIndexes.Parameters.Add(new NpgsqlParameter<bool> {TypedValue=lastMigration >= 1028});
        if (await personalIndexes.ExecuteScalarAsync(token) is not true) return false;
        using var allocationStage = new NpgsqlCommand("""
            SELECT (to_regclass('accounting.funding_allocation_events') IS NOT NULL) = $1
               AND (to_regclass('accounting.funding_allocation_positions') IS NOT NULL) = $1
            """, connection, transaction);
        allocationStage.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = lastMigration >= 1034 });
        if (await allocationStage.ExecuteScalarAsync(token) is not true) return false;
        if (!await VerifySecurityDecisionStageAsync(connection, transaction, lastMigration >= 1035, lastMigration >= 1052, token) ||
            !await VerifyBuildLifecycleStageAsync(connection, transaction, lastMigration >= 1052, token)) return false;
        return await VerifySchemaAsync(connection, transaction, metadataExists,
            lastMigration >= 1001, lastMigration >= 1002, lastMigration >= 1003, lastMigration >= 1004,
            lastMigration >= 1005, lastMigration >= 1006, lastMigration >= 1007, lastMigration >= 1008,
            lastMigration >= 1009, lastMigration >= 1010, lastMigration >= 1011, lastMigration >= 1012,
            lastMigration >= 1013, lastMigration >= 1014, lastMigration >= 1015, lastMigration >= 1016, lastMigration >= 1017, lastMigration >= 1018, lastMigration >= 1019, token);
    }

    internal async Task<bool> VerifySchemaAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        bool metadataExists, bool schemasExist, bool tablesExist, bool schedulingExists, bool clarificationExists,
        bool membershipExists, bool workSourcesExist, bool memberCreditsExist, bool draftIntentsExist,
        bool draftEventsExist, bool reportingExists, bool operationalEventsExist, bool incidentsExist,
        bool? securityDecisionsExist, bool? stageReferenceIndexExists, bool? decisionRetentionExists, bool? guardrailJournalExists, bool? governanceArchiveExists, bool? governanceAttributionExists, bool? draftContinuationsExist, CancellationToken token)
    {
        using var command = PostgreSqlMigrationSession.Command(connection, transaction, PortableBoundarySql.Schema);
        AddText(command, Owner, Runtime);
        foreach (var expected in new[] { metadataExists, schemasExist, tablesExist, schedulingExists,
            clarificationExists, membershipExists, workSourcesExist, memberCreditsExist, draftIntentsExist,
            draftEventsExist, reportingExists, operationalEventsExist, incidentsExist })
            command.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = expected });
        // The migrator supplies an exact stage from the protected history. A runtime login
        // cannot read that history and checks the supported V05 catalog signature instead.
        // An effect-producing host cannot infer an older valid stage when every retention
        // policy is absent. Read-only compatibility tooling may still inspect earlier catalogs.
        if (decisionRetentionExists is null && options.RequireDecisionRetention)
            decisionRetentionExists = true;
        if (governanceArchiveExists is null && options.RequireGovernanceArchive)
        {
            using var lifecycle = PostgreSqlMigrationSession.Command(connection, transaction,
                "SELECT to_regclass('orchestration.engineering_runs') IS NOT NULL");
            var buildLifecycle = await lifecycle.ExecuteScalarAsync(token) is true;
            if (!await VerifySecurityDecisionStageAsync(connection, transaction, true, buildLifecycle, token) ||
                !await VerifyBuildLifecycleStageAsync(connection, transaction, buildLifecycle, token)) return false;
            governanceArchiveExists = true;
        }
        if (governanceAttributionExists is null && options.RequireGovernanceArchive)
            governanceAttributionExists = true;
        foreach (var stage in new[] { securityDecisionsExist, stageReferenceIndexExists, decisionRetentionExists,
            guardrailJournalExists, governanceArchiveExists, governanceAttributionExists, draftContinuationsExist })
            command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Boolean, Value = (object?)stage ?? DBNull.Value });
        return await command.ExecuteScalarAsync(token) is true;
    }

    private static async Task<bool> VerifySecurityDecisionStageAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        bool authorityAllowed, bool buildLifecycle, CancellationToken token)
    {
        using var command = PostgreSqlMigrationSession.Command(connection, transaction, PortableBoundarySql.SecurityDecisionStage);
        command.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = authorityAllowed });
        command.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = buildLifecycle });
        return await command.ExecuteScalarAsync(token) is true;
    }

    private static async Task<bool> VerifyBuildLifecycleStageAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        bool expected, CancellationToken token)
    {
        using var command = PostgreSqlMigrationSession.Command(connection, transaction, PortableBoundarySql.BuildLifecycleStage);
        command.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = expected });
        return await command.ExecuteScalarAsync(token) is true;
    }

    private static void AddText(NpgsqlCommand command, params string[] values)
    {
        foreach (var value in values)
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = value });
    }
}
