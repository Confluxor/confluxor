using System.Globalization;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

// These checksums come from the Git blobs at the V01 audit revision
// 31a1983e0129cfbbc1eea22dd165a013da769104, independently of the current catalog.
var historicalRows = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "v01-history.tsv"))
    .Select(line => line.Split('\t'))
    .Select(fields => new AppliedMigration(long.Parse(fields[0], CultureInfo.InvariantCulture),
        fields[1], fields[2], DateTimeOffset.UnixEpoch, 0))
    .ToArray();
var legacy = historicalRows.Where(row => row.Id < 1000).ToArray();
var portable = historicalRows.Where(row => row.Id >= 1000).ToArray();
var legacyCatalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.Legacy);
var portableCatalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);

AssertUpgrade(legacyCatalog, legacy, 1, 11, "legacy");
AssertUpgrade(portableCatalog, portable, 1001, 1011, "portable");
AssertForeignHistoryDenied(legacyCatalog, portable, "portable history on legacy");
AssertForeignHistoryDenied(portableCatalog, legacy, "legacy history on portable");
Console.WriteLine("V01 migration history: 4 passed, 0 failed, 0 skipped.");

static void AssertUpgrade(MigrationCatalog catalog, AppliedMigration[] history, int first, int next, string label)
{
    Require(history.Select(row => row.Id).SequenceEqual(Enumerable.Range(first, 10).Select(id => (long)id)),
        "The fixture must represent the ten exact migrations present at V01.");
    var plan = MigrationPlan.Create(catalog, history);
    Require(plan.Applied.SequenceEqual(history), "The original applied checksums and names must be preserved.");
    Require(plan.Pending.Length > 0 && plan.Pending[0].Id == next && plan.Pending.All(row => row.Id >= next),
        "The next migration must follow the historical prefix, with no replay of an old SQL script.");
    Require(plan.Pending.SequenceEqual(catalog.Migrations.Skip(history.Length)),
        "The migration plan must retain the entire ordered upgrade tail.");
    Console.WriteLine($"PASS V01 {label} upgrade suffix");
}

static void AssertForeignHistoryDenied(MigrationCatalog catalog, AppliedMigration[] history, string label)
{
    try { _ = MigrationPlan.Create(catalog, history); }
    catch (MigrationValidationException error) when (error.Error == MigrationError.Drift)
    {
        Console.WriteLine($"PASS V01 denied {label}");
        return;
    }
    throw new InvalidOperationException("A history from the other lineage did not fail closed.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
