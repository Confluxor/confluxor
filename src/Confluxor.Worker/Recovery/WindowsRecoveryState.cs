using System.Formats.Tar;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Recovery;

/// <summary>Snapshot and restore only durable queue and candidate leaves. No tool,
/// credential, host path, Git config or filesystem permission is imported from the archive.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsRecoveryState
{
    private const int MaximumEntries = 100_000;
    private const long MaximumArchive = 16L * 1024 * 1024 * 1024;
    private const string FormatEntry = "orchestrix-state-v1";

    internal static async Task<string> CaptureAsync(string queue, string candidates, string output, CancellationToken token)
    {
        using var queueAuthority = WindowsManagementStorage.HoldPrivateDirectory(queue);
        using var candidatesAuthority = WindowsManagementStorage.HoldPrivateDirectory(candidates);
        // An open Worker holds this file exclusively. Keep this checked read handle until
        // capture finishes so a competing Worker cannot open the private queue mid-snapshot.
        using var stopped = WindowsManagementStorage.OpenPrivateFile(Path.Combine(queue, "management.lock"));
        var outputDirectory = Path.GetDirectoryName(output) ?? throw new InvalidDataException();
        using var outputAuthority = WindowsManagementStorage.HoldPrivateDirectory(outputDirectory);
        if (Inside(queue, output) || Inside(candidates, output) || Inside(queue, candidates) || Inside(candidates, queue))
            throw new InvalidDataException("The cutoff roots must be separate.");
        var temporary = Path.Combine(outputDirectory, Guid.NewGuid().ToString("N") + ".state-stage");
        var created = false;
        try
        {
            await using (var stream = WindowsManagementStorage.CreatePrivateFile(temporary))
            {
                created = true;
                await using (var archive = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true))
                {
                    using var format = new MemoryStream([1], writable: false);
                    await archive.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, FormatEntry)
                        { DataStream = format }, token);
                    var queueFile = Directory.EnumerateFileSystemEntries(queue, "tasks-v1.json").SingleOrDefault();
                    int entries = 0;
                    if (queueFile is not null)
                        await AddAsync(queueFile, "queue/tasks-v1.json");

                    foreach (var item in Directory.EnumerateFileSystemEntries(candidates).Order(StringComparer.Ordinal))
                    {
                        var name = Path.GetFileName(item);
                        if (name == "git-objects")
                        {
                            using var objects = WindowsManagementStorage.HoldPrivateDirectory(item);
                            foreach (var fanout in Directory.EnumerateFileSystemEntries(item).Order(StringComparer.Ordinal))
                            {
                                var prefix = Path.GetFileName(fanout);
                                if (!Hex(prefix, 2)) throw new InvalidDataException("An unsupported Git object entry exists.");
                                using var tree = WindowsManagementStorage.HoldPrivateDirectory(fanout);
                                foreach (var leaf in Directory.EnumerateFileSystemEntries(fanout).Order(StringComparer.Ordinal))
                                    await AddAsync(leaf, "candidates/git-objects/" + prefix + "/" + Path.GetFileName(leaf));
                            }
                        }
                        else await AddAsync(item, "candidates/" + name);
                    }

                    async Task AddAsync(string path, string name)
                    {
                        await using var input = WindowsManagementStorage.OpenPrivateFile(path);
                        if (Limit(name) < input.Length || input.Length == 0 || ++entries > MaximumEntries ||
                            stream.Position + input.Length + 8192 > MaximumArchive)
                            throw new InvalidDataException("An unsupported or oversized recovery file exists.");
                        await archive.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name)
                            { DataStream = input }, token);
                    }
                }
                stream.Flush(flushToDisk: true);
            }
            var digest = await DigestAsync(temporary, token);
            token.ThrowIfCancellationRequested();
            WindowsManagementStorage.PublishPrivateFile(temporary, output);
            created = false;
            return digest;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    internal static async Task<string> RestoreAsync(string input, string approved, string destination, CancellationToken token)
    {
        using var staging = WindowsManagementStorage.HoldPrivateDirectory(destination);
        if (Directory.EnumerateFileSystemEntries(destination).Any())
            throw new InvalidDataException("Restore requires a fresh empty private staging directory.");
        await using var source = WindowsManagementStorage.OpenPrivateFile(input);
        if (source.Length is < 1024 or > MaximumArchive)
            throw new InvalidDataException("Invalid recovery state archive size.");
        var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(source, token));
        if (digest != approved) throw new InvalidDataException("The recovered plaintext digest differs.");
        source.Position = 0;
        await using var archive = new TarReader(source, leaveOpen: true);
        if (await archive.GetNextEntryAsync(copyData: false, token) is not
            { EntryType: TarEntryType.RegularFile, Name: FormatEntry, Length: 1, DataStream: { } format } ||
            format.ReadByte() != 1)
            throw new InvalidDataException("Unsupported recovery state format.");

        await using var ownership = WindowsManagementStorage.CreatePrivateFile(Path.Combine(destination, "restore.lock"));
        WindowsManagementStorage.EnsurePrivateChildDirectory(destination, "queue");
        var candidates = WindowsManagementStorage.EnsurePrivateChildDirectory(destination, "candidates");
        WindowsManagementStorage.EnsurePrivateChildDirectory(candidates, "git-objects");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await archive.GetNextEntryAsync(copyData: false, token) is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                entry.DataStream is null || entry.Length <= 0 || entry.Length > Limit(entry.Name) ||
                !seen.Add(entry.Name) || seen.Count > MaximumEntries)
                throw new InvalidDataException("An invalid recovery archive entry was refused.");
            var segments = entry.Name.Split('/');
            var parent = destination;
            foreach (var segment in segments[..^1])
                parent = WindowsManagementStorage.EnsurePrivateChildDirectory(parent, segment);
            using var ancestry = WindowsManagementStorage.HoldPrivateDirectory(parent);
            await using var output = WindowsManagementStorage.CreatePrivateFile(Path.Combine(parent, segments[^1]));
            await entry.DataStream.CopyToAsync(output, token);
            output.Flush(flushToDisk: true);
        }
        await using var receipt = WindowsManagementStorage.CreatePrivateFile(Path.Combine(destination, "restored.sha256"));
        await receipt.WriteAsync(System.Text.Encoding.ASCII.GetBytes(digest + "\n"), token);
        receipt.Flush(flushToDisk: true);
        return digest;
    }

    private static bool Inside(string parent, string path)
    {
        var relative = Path.GetRelativePath(parent, path);
        return !Path.IsPathFullyQualified(relative) && relative != ".." &&
            !relative.StartsWith("..\\", StringComparison.Ordinal);
    }

    private static long Limit(string name) => name.Split('/') switch
    {
        ["queue", "tasks-v1.json"] => 1024 * 1024,
        ["candidates", "git-objects", var fanout, var leaf]
            when Hex(fanout, 2) && (Hex(leaf, 38) || Hex(leaf, 62)) => ReviewedBuild.MaximumDiffBytes,
        ["candidates", var leaf] => CandidateLimit(leaf),
        _ => 0
    };

    private static long CandidateLimit(string leaf) => leaf.Split('.') switch
    {
        [var hash, "json"] when Hex(hash, 64) => 1024 * 1024,
        [var hash, "response"] when Hex(hash, 64) => Confluxor.Core.PersonalBuildTechnicalBounds.ArtifactBytes,
        [var run, "response-ref"] when Hex(run, 32) => 64,
        [var candidate, "diff" or "head"] when candidate.Split('-') is [var run, var hash] &&
            Hex(run, 32) && Hex(hash, 64) => leaf.EndsWith(".head", StringComparison.Ordinal) ? 64 : ReviewedBuild.MaximumDiffBytes,
        _ => 0
    };

    private static bool Hex(string value, int length) => value.Length == length && value.All(char.IsAsciiHexDigit);

    private static async Task<string> DigestAsync(string file, CancellationToken token)
    {
        await using var stream = WindowsManagementStorage.OpenPrivateFile(file);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
    }
}
