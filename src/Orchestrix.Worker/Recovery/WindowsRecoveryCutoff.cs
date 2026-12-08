using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using Orchestrix.Worker.Management;

namespace Orchestrix.Worker.Recovery;

/// <summary>Binds the separately encrypted database and runtime state to an exact rollback artifact.
/// A verified package is an input to an isolated restore and current-authority reconciliation.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsRecoveryCutoff
{
    private sealed record Descriptor(int Version, string Revision, DateTimeOffset CutoffUtc, string Lineage,
        long LatestMigration, string MigrationSha256, string ReleaseSha256);

    private sealed record Artifact(long Bytes, string Sha256);
    private sealed record Manifest(Descriptor Cutoff, Artifact Database, Artifact RuntimeState, Artifact Release);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };

    internal static async Task<int> RunAsync(string[] arguments)
    {
        if (arguments is not
            (["seal", "--directory", _, "--descriptor", _] or
             ["verify", "--directory", _, "--approved-sha256", _] or
             ["capture-state", "--queue-directory", _, "--candidate-directory", _, "--output", _] or
             ["restore-state", "--input", _, "--approved-sha256", _, "--destination", _]))
        {
            Console.Error.WriteLine("Invalid Windows recovery cutoff arguments.");
            return 2;
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; deadline.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            var token = deadline.Token;
            var digest = arguments switch
            {
                ["seal", _, var directory, _, var descriptor] => await SealAsync(directory, descriptor, token),
                ["verify", _, var directory, _, var approved] when Hex(approved, 64) => await VerifyAsync(directory, approved, token),
                ["capture-state", _, var queue, _, var candidates, _, var output] =>
                    await WindowsRecoveryState.CaptureAsync(queue, candidates, output, token),
                ["restore-state", _, var input, _, var approved, _, var destination] when Hex(approved, 64) =>
                    await WindowsRecoveryState.RestoreAsync(input, approved, destination, token),
                _ => throw new InvalidDataException("A valid independent digest is required.")
            };
            Console.WriteLine(digest);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or JsonException or OperationCanceledException or MigrationValidationException)
        {
            Console.Error.WriteLine("Windows recovery cutoff was refused or could not be confirmed.");
            return 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static async Task<string> SealAsync(string directory, string descriptorFile, CancellationToken token)
    {
        using var ancestry = WindowsManagementStorage.HoldPrivateDirectory(directory);
        var descriptor = Read<Descriptor>(await ReadBoundedAsync(descriptorFile, token));
        Validate(descriptor);
        var manifest = await MeasureAsync(directory, descriptor, token);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
        await PublishAsync(Path.Combine(directory, "cutoff.json"), bytes, token);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static async Task<string> VerifyAsync(string directory, string approved, CancellationToken token)
    {
        using var ancestry = WindowsManagementStorage.HoldPrivateDirectory(directory);
        var bytes = await ReadBoundedAsync(Path.Combine(directory, "cutoff.json"), token);
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (digest != approved)
            throw new InvalidDataException("The independent cutoff approval does not match.");
        var manifest = Read<Manifest>(bytes);
        Validate(manifest.Cutoff);
        if (manifest != await MeasureAsync(directory, manifest.Cutoff, token))
            throw new InvalidDataException("An artifact differs from the verified cutoff.");
        return digest;
    }

    private static async Task<Manifest> MeasureAsync(string directory, Descriptor descriptor, CancellationToken token)
    {
        var database = await MeasureAsync(Path.Combine(directory, "database.cms"), token);
        var state = await MeasureAsync(Path.Combine(directory, "runtime-state.cms"), token);
        var release = await MeasureAsync(Path.Combine(directory, "release.zip"), token);
        if (database.Sha256 == state.Sha256 || descriptor.ReleaseSha256 != release.Sha256)
            throw new InvalidDataException("The recovery payload purposes or release artifact differ.");
        return new(descriptor, database, state, release);
    }

    private static T Read<T>(byte[] bytes) where T : class =>
        JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("Missing cutoff metadata.");

    private static void Validate(Descriptor? descriptor)
    {
        if (descriptor is not { Version: 1, Lineage: "portableV1" } || !Hex(descriptor.Revision, 40) ||
            descriptor.CutoffUtc.Offset != TimeSpan.Zero || descriptor.CutoffUtc <= DateTimeOffset.UnixEpoch ||
            descriptor.CutoffUtc > DateTimeOffset.UtcNow || !Hex(descriptor.ReleaseSha256, 64) ||
            !MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1).Migrations.Any(
                m => m.Id == descriptor.LatestMigration && m.Checksum == descriptor.MigrationSha256))
            throw new InvalidDataException("The exact cutoff revision and portable migration lineage are required.");
    }

    private static bool Hex(string? digest, int length) => digest?.Length == length &&
        digest.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static async Task<Artifact> MeasureAsync(string path, CancellationToken token)
    {
        await using var stream = WindowsManagementStorage.OpenPrivateFile(path);
        if (stream.Length == 0) throw new InvalidDataException("A cutoff artifact is empty.");
        return new(stream.Length, Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token)));
    }

    private static async Task<byte[]> ReadBoundedAsync(string path, CancellationToken token)
    {
        await using var stream = WindowsManagementStorage.OpenPrivateFile(path);
        if (stream.Length is <= 0 or > 8192)
            throw new InvalidDataException("Invalid cutoff metadata size.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token);
        return bytes;
    }

    private static async Task PublishAsync(string target, byte[] bytes, CancellationToken token)
    {
        var stage = Path.Combine(Path.GetDirectoryName(target)!, Guid.NewGuid().ToString("N") + ".cutoff-stage");
        var created = false;
        try
        {
            await using (var file = WindowsManagementStorage.CreatePrivateFile(stage))
            {
                created = true;
                await file.WriteAsync(bytes, token);
                file.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            WindowsManagementStorage.PublishPrivateFile(stage, target);
            created = false;
        }
        finally
        {
            if (created) File.Delete(stage);
        }
    }
}
