using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Orchestrator.Persistence.PostgreSql.Migrations;

public sealed class MigrationDefinition
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private MigrationDefinition(long id, string name, string sql, string checksum)
    {
        Id = id;
        Name = name;
        Sql = sql;
        Checksum = checksum;
    }

    public long Id { get; }
    public string Name { get; }
    public string Sql { get; }
    public string Checksum { get; }

    public static MigrationDefinition FromSql(long id, string name, ReadOnlySpan<byte> bytes, string? expectedChecksum = null)
    {
        if (id <= 0 || !MigrationCatalog.IsName(name))
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "Invalid migration identifier or name.");

        string sql;
        try
        {
            sql = Utf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "Migration SQL must be valid UTF-8.");
        }

        if (string.IsNullOrWhiteSpace(sql) || sql[0] == '\uFEFF' || sql.Contains('\r') || sql.Contains('\0'))
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "Migration SQL must be nonempty UTF-8 without a BOM, NUL or CR.");

        var checksum = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (expectedChecksum is not null && checksum != expectedChecksum)
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "Invalid migration checksum.");

        return new(id, name, sql, checksum);
    }
}

public sealed partial class MigrationCatalog
{
    internal const string ResourcePrefix = "Orchestrator.Persistence.PostgreSql.Migrations.Sql.";
    public ImmutableArray<MigrationDefinition> Migrations { get; }

    public MigrationCatalog(IEnumerable<MigrationDefinition> migrations)
    {
        Migrations = migrations.OrderBy(migration => migration.Id).ToImmutableArray();
        if (Migrations.Select(migration => migration.Id).Distinct().Count() != Migrations.Length)
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "Duplicate migration identifier.");
    }

    public static MigrationCatalog LoadEmbedded()
    {
        var assembly = typeof(MigrationCatalog).Assembly;
        return LoadResources(assembly.GetManifestResourceNames(), assembly.GetManifestResourceStream);
    }

    internal static MigrationCatalog LoadResources(IEnumerable<string> resourceNames, Func<string, Stream?> open)
    {
        var definitions = new List<MigrationDefinition>();
        foreach (var resource in resourceNames)
        {
            if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal))
                continue;

            var filename = Filename().Match(resource[ResourcePrefix.Length..]);
            if (!filename.Success || !long.TryParse(filename.Groups["id"].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var id))
                throw new MigrationValidationException(MigrationError.InvalidCatalog, "Unexpected embedded migration resource format.");

            using var stream = open(resource)
                ?? throw new MigrationValidationException(MigrationError.InvalidCatalog, "Embedded migration resource is unavailable.");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            definitions.Add(MigrationDefinition.FromSql(id, filename.Groups["name"].Value,
                buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length))));
        }

        return new(definitions);
    }

    internal static bool IsName(string? name) => name is not null && Name().IsMatch(name);
    internal static bool IsChecksum(string? checksum) => checksum is not null && Checksum().IsMatch(checksum);

    [GeneratedRegex(@"\A(?<id>[1-9][0-9]{0,18})__(?<name>[a-z][a-z0-9_]{0,62})\.sql\z")]
    private static partial Regex Filename();

    [GeneratedRegex(@"\A[a-z][a-z0-9_]{0,62}\z")]
    private static partial Regex Name();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z")]
    private static partial Regex Checksum();
}
