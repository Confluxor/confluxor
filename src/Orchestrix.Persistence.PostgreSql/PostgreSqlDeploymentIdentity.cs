namespace Orchestrix.Persistence.PostgreSql;

public enum PostgreSqlMigrationLineage { Legacy, PortableV1 }

public sealed record PostgreSqlRoleSet(string Database, string Owner, string Migrator, string Runtime)
{
    public override string ToString() => nameof(PostgreSqlRoleSet);
}

/// <summary>Names for an isolated production and test deployment. Activation depends on the migration lineage.</summary>
public sealed record PostgreSqlDeploymentIdentity(PostgreSqlRoleSet Production, PostgreSqlRoleSet Test)
{
    public static PostgreSqlDeploymentIdentity Legacy { get; } = new(
        new("engineering_orchestrator", "orchestrator_owner", "orchestrator_migrator", "orchestrator_app"),
        new("engineering_orchestrator_test", "orchestrator_test_owner", "orchestrator_test_migrator", "orchestrator_test"));

    public static PostgreSqlDeploymentIdentity Orchestrix { get; } = new(
        new("orchestrix", "orchestrix_owner", "orchestrix_migrator", "orchestrix_app"),
        new("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test"));

    public bool SupportsCurrentLineage => this == Legacy;

    public void Validate()
    {
        if (Production is null || Test is null)
            throw new ArgumentException("Separate PostgreSQL production and test role sets are required.");

        string[] roles = [Production.Owner, Production.Migrator, Production.Runtime, Test.Owner, Test.Migrator, Test.Runtime];
        if (!ValidName(Production.Database) || !ValidName(Test.Database) || Production.Database == Test.Database ||
            !roles.All(ValidName) || roles.Distinct(StringComparer.Ordinal).Count() != roles.Length)
            throw new ArgumentException("PostgreSQL identities must use distinct, supported database and role names.");
    }

    internal void ValidateLineage(PostgreSqlMigrationLineage lineage)
    {
        Validate();
        if (lineage == PostgreSqlMigrationLineage.Legacy && SupportsCurrentLineage)
            return;
        if (lineage == PostgreSqlMigrationLineage.PortableV1 &&
            !new[] { Production.Database, Test.Database }.Intersect(
                [Legacy.Production.Database, Legacy.Test.Database], StringComparer.Ordinal).Any() &&
            !Roles(Production).Concat(Roles(Test)).Intersect(
                Roles(Legacy.Production).Concat(Roles(Legacy.Test)), StringComparer.Ordinal).Any())
            return;
        throw new ArgumentException("The configured PostgreSQL identity has no supported migration lineage.", nameof(lineage));

        static string[] Roles(PostgreSqlRoleSet set) => [set.Owner, set.Migrator, set.Runtime];
    }

    internal (PostgreSqlRoleSet Active, PostgreSqlRoleSet Other) GetRoleSets(PostgreSqlConnectionPurpose purpose) =>
        purpose switch
        {
            PostgreSqlConnectionPurpose.ProductionRuntime or PostgreSqlConnectionPurpose.ProductionMigration => (Production, Test),
            PostgreSqlConnectionPurpose.TestRuntime or PostgreSqlConnectionPurpose.TestMigration => (Test, Production),
            _ => throw new ArgumentException("A supported PostgreSQL connection purpose is required.", nameof(purpose))
        };

    public (string Database, string Login) GetConnectionIdentity(PostgreSqlConnectionPurpose purpose) => purpose switch
    {
        PostgreSqlConnectionPurpose.ProductionRuntime => (Production.Database, Production.Runtime),
        PostgreSqlConnectionPurpose.ProductionMigration => (Production.Database, Production.Migrator),
        PostgreSqlConnectionPurpose.TestRuntime => (Test.Database, Test.Runtime),
        PostgreSqlConnectionPurpose.TestMigration => (Test.Database, Test.Migrator),
        _ => throw new ArgumentException("A supported PostgreSQL connection purpose is required.", nameof(purpose))
    };

    private static bool ValidName(string? value) =>
        value is { Length: >= 1 and <= 63 } && char.IsAsciiLetterLower(value[0]) &&
        value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_') &&
        value is not ("postgres" or "public" or "current_user" or "session_user" or "current_role" or "user") &&
        !value.StartsWith("pg_", StringComparison.Ordinal) && !value.StartsWith("template", StringComparison.Ordinal);

    public override string ToString() => nameof(PostgreSqlDeploymentIdentity);
}
