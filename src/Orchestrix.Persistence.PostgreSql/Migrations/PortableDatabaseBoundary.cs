using Npgsql;

namespace Orchestrix.Persistence.PostgreSql.Migrations;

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

    internal async Task<bool> VerifySchemaAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        bool metadataExists, bool schemasExist, bool tablesExist, CancellationToken token, bool schedulingExists = false, bool clarificationExists = false, bool membershipExists = false, bool workSourcesExist = false, bool memberCreditsExist = false, bool draftIntentsExist = false, bool draftEventsExist = false, bool reportingExists = false, bool operationalEventsExist = false, bool incidentsExist = false, bool securityDecisionsExist = false, bool stageReferenceIndexExists = false)
    {
        using var command = PostgreSqlMigrationSession.Command(connection, transaction, PortableBoundarySql.Schema);
        AddText(command, Owner, Runtime);
        foreach (var expected in new[] { metadataExists, schemasExist, tablesExist, schedulingExists, clarificationExists, membershipExists, workSourcesExist, memberCreditsExist, draftIntentsExist, draftEventsExist, reportingExists, operationalEventsExist, incidentsExist, securityDecisionsExist, stageReferenceIndexExists })
            command.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = expected });
        return await command.ExecuteScalarAsync(token) is true;
    }

    private static void AddText(NpgsqlCommand command, params string[] values)
    {
        foreach (var value in values)
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = value });
    }
}
