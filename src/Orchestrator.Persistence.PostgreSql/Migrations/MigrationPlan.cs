using System.Collections.Immutable;

namespace Orchestrator.Persistence.PostgreSql.Migrations;

public sealed record AppliedMigration(long Id, string Name, string Checksum, DateTimeOffset AppliedAt, long ExecutionDurationMs);

public sealed record MigrationPlan(ImmutableArray<AppliedMigration> Applied, ImmutableArray<MigrationDefinition> Pending)
{
    public static MigrationPlan Create(MigrationCatalog catalog, IEnumerable<AppliedMigration> history)
    {
        var applied = history.ToImmutableArray();
        var known = catalog.Migrations.ToDictionary(migration => migration.Id);
        var seen = new HashSet<long>();
        AppliedMigration? previous = null;

        for (var index = 0; index < applied.Length; index++)
        {
            var row = applied[index];
            if (!seen.Add(row.Id))
                throw Drift("Duplicate applied migration.");
            if (previous is not null && (row.Id < previous.Id || row.AppliedAt < previous.AppliedAt))
                throw Drift("Applied migration order is inconsistent.");
            if (!known.TryGetValue(row.Id, out var definition))
                throw Drift("Unknown applied migration.");
            if (!MigrationCatalog.IsChecksum(row.Checksum) || row.Checksum != definition.Checksum)
                throw Drift("Applied migration checksum differs from the catalog.");
            if (row.Name != definition.Name)
                throw Drift("Applied migration name differs from the catalog.");
            if (row.ExecutionDurationMs < 0)
                throw Drift("Applied migration duration is invalid.");
            if (catalog.Migrations[index].Id != row.Id)
                throw Drift("An earlier catalog migration is missing from history.");
            previous = row;
        }

        return new(applied, catalog.Migrations[applied.Length..]);
    }

    private static MigrationValidationException Drift(string message) => new(MigrationError.Drift, message);
}

public sealed class MigrationValidationException : Exception
{
    internal MigrationValidationException(MigrationError error, string safeMessage) : base(safeMessage) => Error = error;

    public MigrationError Error { get; }
}
