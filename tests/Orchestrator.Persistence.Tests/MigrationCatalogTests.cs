using System.Text;
using System.Security.Cryptography;
using Orchestrator.Persistence.PostgreSql.Migrations;
using static ConfigurationTests;

static class MigrationCatalogTests
{
    internal static readonly (string Name, Action Run)[] Cases =
    [
        (nameof(EmptyCatalog), EmptyCatalog),
        (nameof(InitialEmbeddedMigrationIntegrity), InitialEmbeddedMigrationIntegrity),
        (nameof(InitialEmbeddedMigrationPlans), InitialEmbeddedMigrationPlans),
        (nameof(InitialEmbeddedMigrationRejectsDrift), InitialEmbeddedMigrationRejectsDrift),
        (nameof(NumericResourceOrdering), NumericResourceOrdering),
        (nameof(InvalidResourceNames), InvalidResourceNames),
        (nameof(DuplicateMigrationIds), DuplicateMigrationIds),
        (nameof(RejectEmptyAndInvalidSql), RejectEmptyAndInvalidSql),
        (nameof(DeterministicChecksums), DeterministicChecksums),
        (nameof(ExactByteChecksums), ExactByteChecksums),
        (nameof(UnknownAppliedMigration), UnknownAppliedMigration),
        (nameof(ChangedAppliedName), ChangedAppliedName),
        (nameof(ChangedAppliedChecksum), ChangedAppliedChecksum),
        (nameof(DuplicateAppliedRows), DuplicateAppliedRows),
        (nameof(MissingEarlierMigration), MissingEarlierMigration),
        (nameof(InconsistentHistoryOrdering), InconsistentHistoryOrdering),
        (nameof(ValidPendingPlan), ValidPendingPlan),
        (nameof(FullyAppliedPlan), FullyAppliedPlan)
    ];

    private static readonly MigrationDefinition First = Definition(2, "first");
    private static readonly MigrationDefinition Second = Definition(10, "second");
    private static readonly MigrationCatalog Catalog = new([Second, First]);

    internal const string InitialChecksum = "da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8";

    private static void EmptyCatalog()
    {
        var catalog = MigrationCatalog.LoadResources([], _ => throw new InvalidOperationException("No resources to open."));
        var plan = MigrationPlan.Create(catalog, []);
        Check(plan.Applied.IsEmpty && plan.Pending.IsEmpty, "Empty catalog should produce an empty plan.");
    }

    private static void InitialEmbeddedMigrationIntegrity()
    {
        var migration = MigrationCatalog.LoadEmbedded().Migrations.Single(item => item.Id == 1);
        Check(migration.Name == "initial_schemas" && !string.IsNullOrWhiteSpace(migration.Sql),
            "Discover migration 1 by its versioned resource name and load nonempty SQL.");
        using var resource = typeof(MigrationCatalog).Assembly.GetManifestResourceStream(
            MigrationCatalog.ResourcePrefix + "1__initial_schemas.sql") ?? throw new InvalidOperationException("Missing resource.");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        var bytes = buffer.ToArray();
        Check(bytes.SequenceEqual(Encoding.UTF8.GetBytes(migration.Sql)), "SQL round-trips the exact manifest bytes.");
        Check(Convert.ToHexStringLower(SHA256.HashData(bytes)) == InitialChecksum &&
              migration.Checksum == InitialChecksum &&
              MigrationCatalog.LoadEmbedded().Migrations.First().Checksum == InitialChecksum,
            "Match the independently recorded SHA-256 for the immutable first migration.");
    }

    private static void InitialEmbeddedMigrationPlans()
    {
        var catalog = MigrationCatalog.LoadEmbedded();
        var pending = MigrationPlan.Create(catalog, []);
        Check(pending.Applied.IsEmpty && pending.Pending.SequenceEqual(catalog.Migrations) &&
              pending.Pending.First().Id == 1, "Start an empty history with the first migration.");
        var history = catalog.Migrations.Select(Row).ToArray();
        var applied = MigrationPlan.Create(catalog, history);
        Check(applied.Pending.IsEmpty && applied.Applied.SequenceEqual(history), "Fully applied history has no pending SQL.");
    }

    private static void InitialEmbeddedMigrationRejectsDrift()
    {
        var catalog = MigrationCatalog.LoadEmbedded();
        var first = Row(catalog.Migrations.First());
        Reject(MigrationError.Drift, () => MigrationPlan.Create(catalog, [first with { Checksum = new string('0', 64) }]));
        Reject(MigrationError.Drift, () => MigrationPlan.Create(catalog, [first with { Id = catalog.Migrations.Last().Id + 1 }]));
    }

    private static void NumericResourceOrdering()
    {
        var catalog = Resources("10__tenth.sql", "2__second.sql", "9223372036854775807__last.sql");
        Check(catalog.Migrations.Select(item => item.Id).SequenceEqual([2L, 10L, long.MaxValue]), "Order numerically.");
        Check(catalog.Migrations[1].Name == "tenth" && catalog.Migrations[1].Sql == "SELECT 1;\n", "Read resource content.");
    }

    private static void InvalidResourceNames()
    {
        foreach (var filename in new[]
        {
            "0__name.sql", "01__name.sql", "9223372036854775808__name.sql", "-1__name.sql",
            "+1__name.sql", "١__name.sql", "1__Name.sql", "1__a-b.sql", "1__9name.sql", "1__.sql",
            "1__name.SQL", "1__name.txt", "nested/1__name.sql", "nested.1__name.sql",
            "1_name.sql", "1__name.sql\n", $"1__{new string('a', 64)}.sql"
        })
            Reject(MigrationError.InvalidCatalog, () => Resources(filename));
    }

    private static void DuplicateMigrationIds() =>
        Reject(MigrationError.InvalidCatalog, () => Resources("2__second.sql", "2__other.sql"));

    private static void RejectEmptyAndInvalidSql()
    {
        foreach (var sql in new byte[][] { [], [32, 9, 10], [0], [0xff], [0xef, 0xbb, 0xbf, 0x61], [97, 13, 10] })
            Reject(MigrationError.InvalidCatalog, () => MigrationDefinition.FromSql(1, "a", sql));
    }

    private static void DeterministicChecksums()
    {
        const string checksum = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        var first = MigrationDefinition.FromSql(1, "fixture", "abc"u8, checksum);
        var second = MigrationDefinition.FromSql(2, "other", "abc"u8);
        Check(first.Checksum == checksum && second.Checksum == checksum, "Match known SHA-256 vector.");
        Reject(MigrationError.InvalidCatalog, () => MigrationDefinition.FromSql(1, "fixture", "abc"u8, "invalid"));
        Reject(MigrationError.InvalidCatalog, () => MigrationDefinition.FromSql(1, "fixture", "abc"u8, new string('0', 64)));
    }

    private static void ExactByteChecksums()
    {
        var sql = MigrationDefinition.FromSql(1, "a", "SELECT 'é';\n"u8);
        var decomposed = MigrationDefinition.FromSql(1, "a", "SELECT 'e\u0301';\n"u8);
        var noFinalNewline = MigrationDefinition.FromSql(1, "a", "SELECT 'é';"u8);
        Check(sql.Checksum != decomposed.Checksum && sql.Checksum != noFinalNewline.Checksum &&
              sql.Sql.EndsWith('\n'), "Preserve Unicode and newline bytes.");
    }

    private static void UnknownAppliedMigration() => Drift(Row(Definition(3, "unknown")));
    private static void ChangedAppliedName() => Drift(Row(First) with { Name = "old_name" });
    private static void ChangedAppliedChecksum()
    {
        Drift(Row(First) with { Checksum = new string('0', 64) });
        Drift(Row(First) with { Checksum = "invalid" });
    }

    private static void DuplicateAppliedRows() => Drift(Row(First), Row(First));
    private static void MissingEarlierMigration() => Drift(Row(Second));

    private static void InconsistentHistoryOrdering()
    {
        Drift(Row(Second), Row(First));
        Drift(Row(First), Row(Second) with { AppliedAt = DateTimeOffset.UnixEpoch.AddTicks(-1) });
    }

    private static void ValidPendingPlan()
    {
        var plan = MigrationPlan.Create(Catalog, [Row(First)]);
        Check(plan.Applied.SequenceEqual([Row(First)]) && plan.Pending.SequenceEqual([Second]), "Return both parts of a valid prefix.");
        Check(MigrationPlan.Create(Catalog, []).Pending.SequenceEqual([First, Second]), "Empty history retains the entire plan.");
    }

    private static void FullyAppliedPlan()
    {
        var plan = MigrationPlan.Create(Catalog, [Row(First), Row(Second)]);
        Check(plan.Pending.IsEmpty && plan.Applied.Length == 2, "Gapped IDs can be fully applied.");
    }

    internal static MigrationDefinition Definition(long id, string name) =>
        MigrationDefinition.FromSql(id, name, "SELECT 1;\n"u8);

    internal static AppliedMigration Row(MigrationDefinition definition) =>
        new(definition.Id, definition.Name, definition.Checksum, DateTimeOffset.UnixEpoch, 0);

    private static MigrationCatalog Resources(params string[] filenames) =>
        MigrationCatalog.LoadResources(filenames.Select(filename => MigrationCatalog.ResourcePrefix + filename),
            _ => new MemoryStream(Encoding.UTF8.GetBytes("SELECT 1;\n")));

    private static void Drift(params AppliedMigration[] rows) =>
        Reject(MigrationError.Drift, () => MigrationPlan.Create(Catalog, rows));

    private static void Reject(MigrationError error, Action run)
    {
        try { run(); }
        catch (MigrationValidationException failure) when (failure.Error == error) { return; }
        throw new InvalidOperationException("Expected migration validation error.");
    }
}
