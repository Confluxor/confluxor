using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Workflows;

/// <summary>Immutable, content-addressed metadata in an engine-owned directory outside workload access.</summary>
public sealed class FileEngineeringCandidateStore : IEngineeringReviewStore, IEngineeringOutputStore
{
    private const string Prefix = "t04-candidate:";
    private readonly string directory;

    public FileEngineeringCandidateStore(string directory)
    {
        if (!(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) ||
            !Path.IsPathFullyQualified(directory))
            throw new ArgumentException("A private absolute candidate directory is required.");

        this.directory = Path.GetFullPath(directory);
        for (var ancestor = new DirectoryInfo(this.directory); ancestor is not null; ancestor = ancestor.Parent)
        {
            if (!ancestor.Exists || ancestor.LinkTarget is not null)
                throw new ArgumentException("A stable candidate directory is required.");
        }
        if (File.GetUnixFileMode(this.directory) !=
            (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute))
            throw new ArgumentException("A private candidate directory is required.");
    }

    // Two 16 MiB trees and the length-framed paths for up to 4096 changed entries.
    private const int MaxDiffBytes = 34 * 1024 * 1024;

    public async Task<string> StageReviewAsync(ReviewedBuild build, CancellationToken token)
    {
        var bytes = build.Diff;
        if (bytes.Length < 8 || bytes.Length > MaxDiffBytes ||
            Convert.ToHexString(SHA256.HashData(bytes.Span)) != build.Candidate.DiffDigest)
            throw new InvalidDataException("Diff does not match the candidate evidence.");
        await WriteImmutableAsync(DiffPath(build.Candidate), bytes, token);
        return await StageAsync(build.Candidate, token);
    }

    public async Task<ReviewedBuild?> ReadReviewAsync(EngineeringCandidate accepted, CancellationToken token)
    {
        if (accepted.DiffDigest is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit)) return null;
        try
        {
            await using var file = File.OpenRead(DiffPath(accepted));
            if (file.Length is < 8 or > MaxDiffBytes) return null;
            var bytes = new byte[checked((int)file.Length)];
            await file.ReadExactlyAsync(bytes, token);
            return Convert.ToHexString(SHA256.HashData(bytes)) == digest ? new(accepted, bytes) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    async Task IEngineeringOutputStore.StageAsync(Guid dispatch, string response, CancellationToken token)
    {
        if (dispatch == Guid.Empty || response.Length is 0 or > 32768)
            throw new InvalidDataException("Invalid engineering output.");
        var bytes = System.Text.Encoding.UTF8.GetBytes(response);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        await WriteImmutableAsync(Path.Combine(directory, digest + ".response"), bytes, token);
        await WriteImmutableAsync(Path.Combine(directory, $"{dispatch:N}.response-ref"),
            System.Text.Encoding.ASCII.GetBytes(digest), token);
    }

    async Task<string?> IEngineeringOutputStore.ReadAsync(Guid dispatch, CancellationToken token)
    {
        if (dispatch == Guid.Empty) return null;
        var reference = new FileInfo(Path.Combine(directory, $"{dispatch:N}.response-ref"));
        if (!reference.Exists || reference.LinkTarget is not null || reference.Length != 64) return null;
        var digest = await File.ReadAllTextAsync(reference.FullName, token);
        if (digest.Length != 64 || !digest.All(char.IsAsciiHexDigit)) return null;
        var info = new FileInfo(Path.Combine(directory, digest + ".response"));
        if (!info.Exists || info.LinkTarget is not null || info.Length is 0 or > 131072) return null;
        var bytes = await File.ReadAllBytesAsync(info.FullName, token);
        return Convert.ToHexString(SHA256.HashData(bytes)) == digest ? System.Text.Encoding.UTF8.GetString(bytes) : null;
    }

    private string DiffPath(EngineeringCandidate candidate) =>
        Path.Combine(directory, $"{candidate.Run:N}-{candidate.DiffDigest}.diff");

    public async Task<string> StageAsync(EngineeringCandidate candidate, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(candidate, CandidateJsonContext.Default.EngineeringCandidate);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        await WriteImmutableAsync(Path.Combine(directory, digest + ".json"), bytes, token);
        return Prefix + digest;
    }

    internal async Task WriteImmutableAsync(string target, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var file = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            }))
            {
                await file.WriteAsync(bytes, token);
                file.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            try { File.Move(temporary, target); }
            catch (IOException) when (File.Exists(target))
            {
                var existing = await File.ReadAllBytesAsync(target, token);
                if (!existing.AsSpan().SequenceEqual(bytes.Span)) throw;
            }
        }
        finally { File.Delete(temporary); }
    }

    public async Task<EngineeringCandidate?> ReadAcceptedAsync(SchedulingSnapshot snapshot, Guid run, CancellationToken token)
    {
        if (!snapshot.Jobs.Any(job => job.Work.Id == run && job.State == ScheduledState.Completed))
            return null;
        var reference = snapshot.Settlements.LastOrDefault(row => row.Evidence.JobId == run &&
            row.Evidence.TerminalConfirmed && row.Evidence.EvidenceReference.StartsWith(Prefix, StringComparison.Ordinal))
            ?.Evidence.EvidenceReference;
        if (reference is null) return null;
        var digest = reference[Prefix.Length..];
        if (digest.Length != 64 || !digest.All(char.IsAsciiHexDigit)) return null;
        try
        {
            var path = Path.Combine(directory, digest + ".json");
            if (new FileInfo(path).Length > 1024 * 1024) return null;
            var bytes = await File.ReadAllBytesAsync(path, token);
            if (Convert.ToHexString(SHA256.HashData(bytes)) != digest) return null;
            var candidate = JsonSerializer.Deserialize(bytes, CandidateJsonContext.Default.EngineeringCandidate);
            return candidate?.Run == run ? candidate : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringCandidate))]
internal partial class CandidateJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
