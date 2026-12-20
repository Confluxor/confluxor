using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Workflows;

/// <summary>Immutable, content-addressed metadata in an engine-owned directory outside workload access.</summary>
public sealed class FileEngineeringCandidateStore : IEngineeringReviewStore, IEngineeringOutputStore
{
    private static readonly System.Text.UTF8Encoding StrictUtf8 = new(false, true);
    private const string Prefix = "t04-candidate:";
    private readonly string directory;
    private readonly Guid workspace;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public FileEngineeringCandidateStore(string directory, Guid workspace = default)
    {
        if (!(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsWindows()) ||
            !Path.IsPathFullyQualified(directory))
            throw new ArgumentException("A private absolute candidate directory is required.");

        this.directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        this.workspace = workspace;
        if (!PrivateDirectory())
            throw new ArgumentException("A stable private candidate directory is required.");
    }

    internal Inference.ExclusiveProviderDispatch? ProviderDispatch(TimeProvider clock) =>
        OperatingSystem.IsWindows() ? null : new(directory, clock);

    internal Inference.DedicatedMeteredOutcomeJournal CreateDedicatedMeteredOutcomeJournal(
        Inference.DedicatedMeteredOutcomeJournal.Policy policy, byte[] reconciliationPublicKey,
        byte[] permitAuthorityPublicKey) =>
        new(directory, this, policy, reconciliationPublicKey, permitAuthorityPublicKey);

    internal async Task VerifyRemoteCommitMarkerAsync(DraftReviewManifest manifest, bool materializing,
        CancellationToken token)
    {
        var seal = manifest.Seal().ToLowerInvariant();
        var path = Path.Combine(directory, $"{manifest.Run:N}-{seal}.remote-head");
        var expected = System.Text.Encoding.ASCII.GetBytes(manifest.Git.CandidateCommit);
        if (materializing)
            await WriteImmutableAsync(path, expected, manifest.Run, "stage-remote-candidate-head", token);
        if (await ReadArtifactAsync(path, expected.Length, expected.Length, token) is not { } actual ||
            !actual.AsSpan().SequenceEqual(expected))
            throw new InvalidDataException("The recorded candidate commit marker is unavailable or has changed.");
    }

    internal bool PrivateDirectory()
    {
        try
        {
            using IDisposable ancestry = OperatingSystem.IsWindows()
                ? WindowsManagementStorage.HoldPrivateDirectory(directory)
                : PosixPrivateStorage.OpenDirectory(directory);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    // All artifacts are direct children of the trusted directory. Read through one bounded
    // open handle so a change in the path or in the reported length cannot enlarge the read.
    internal async Task<byte[]?> ReadArtifactAsync(string path, int min, int max, CancellationToken token)
    {
        try
        {
            if (Path.GetDirectoryName(path) != directory) return null;
            await using var file = OperatingSystem.IsWindows()
                ? WindowsManagementStorage.OpenPrivateFile(path) : OpenUnixArtifact(path);
            if (file is null) return null;
            var length = file.Length;
            if (length < min || length > max) return null;
            var bytes = new byte[(int)length];
            await file.ReadExactlyAsync(bytes, token);
            if (file.ReadByte() != -1) return null;
            return bytes;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private FileStream? OpenUnixArtifact(string path)
    {
        using var parent = PosixPrivateStorage.OpenDirectory(directory);
        var file = PosixPrivateStorage.OpenReceipt(parent, Path.GetFileName(path));
        if (file is null) return null;
        try
        {
            return new FileStream(file, FileAccess.Read);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public async Task<string> StageReviewAsync(ReviewedBuild build, CancellationToken token)
    {
        if (!build.HasBoundDiff())
            throw new InvalidDataException("Diff does not match the candidate evidence.");
        await WriteImmutableAsync(DiffPath(build.Candidate), build.Diff, build.Candidate.Run, "stage-candidate-diff", token);
        return await StageAsync(build.Candidate, token);
    }

    internal IDisposable? TryHoldLocalVerification(Guid run)
    {
        if (OperatingSystem.IsWindows() || run == Guid.Empty) return null;
        var handle = PosixPrivateStorage.OpenLockFile(directory, $"local-verify-{run:N}.lock");
        try
        {
            if (PosixPrivateStorage.TryLock(handle)) return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
        handle.Dispose();
        return null;
    }

    internal async Task<string> StageLocalReviewAsync(ReviewedBuild review, Guid dispatch, bool remote, CancellationToken token)
    {
        var accepted = review with { Candidate = review.Candidate with { AuthorDispatch = dispatch } };
        var reference = await StageReviewAsync(accepted, token);
        await WriteImmutableAsync(LocalReviewPath(accepted.Candidate.Run, dispatch, remote),
            System.Text.Encoding.ASCII.GetBytes(reference[Prefix.Length..]), dispatch, "stage-local-review", token);
        return reference;
    }

    internal async Task<(ReviewedBuild Review, string Reference)?> ReadLocalReviewReceiptAsync(Guid run, Guid dispatch,
        bool remote, CancellationToken token)
    {
        var reference = await ReadArtifactAsync(LocalReviewPath(run, dispatch, remote), 64, 64, token);
        // Older private versions could retain an incomplete remote check under the local
        // reference. Preserve it while allowing a later authoritative check to complete.
        if (reference is null && remote)
            reference = await ReadArtifactAsync(LocalReviewPath(run, dispatch, remote: false), 64, 64, token);
        if (reference is null) return null;
        var digest = System.Text.Encoding.ASCII.GetString(reference);
        if (!digest.All(char.IsAsciiHexDigit)) return null;
        var bytes = await ReadArtifactAsync(Path.Combine(directory, digest + ".json"), 1, 1024 * 1024, token);
        if (bytes is null || Convert.ToHexString(SHA256.HashData(bytes)) != digest) return null;
        try
        {
            var candidate = JsonSerializer.Deserialize(bytes, CandidateJsonContext.Default.EngineeringCandidate);
            return candidate?.Run == run && candidate.AuthorDispatch == dispatch &&
                await ReadReviewAsync(candidate, token) is { } review ? (review, Prefix + digest) : null;
        }
        catch (JsonException) { return null; }
    }

    internal async Task<(EngineeringCandidate Candidate, string Reference)?> ReadActivityReviewAsync(
        Guid run, Guid dispatch, bool remote, IEnumerable<string> required, CancellationToken token)
    {
        if (await ReadLocalReviewReceiptAsync(run, dispatch, remote, token) is not { } receipt ||
            !receipt.Review.HasBoundDiff() ||
            !required.All(name => receipt.Review.Candidate.Checks.Any(check => check.Name == name)))
            return null;
        return (receipt.Review.Candidate, receipt.Reference);
    }

    private string LocalReviewPath(Guid run, Guid dispatch, bool remote) =>
        Path.Combine(directory, $"{run:N}-{dispatch:N}.{(remote ? "remote-review" : "local-review")}");

    public async Task<ReviewedBuild?> ReadReviewAsync(EngineeringCandidate accepted, CancellationToken token)
    {
        if (accepted.DiffDigest is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit)) return null;
        var bytes = await ReadArtifactAsync(DiffPath(accepted), 8, ReviewedBuild.MaximumDiffBytes, token);
        return bytes is not null && Convert.ToHexString(SHA256.HashData(bytes)) == digest ? new(accepted, bytes) : null;
    }

    internal async Task<ReviewedBuild> ReadVerifiedReviewAsync(Guid run, string reference, CancellationToken token)
    {
        if (await ReadCandidateAsync(run, reference, token) is not { } candidate)
            throw new InvalidDataException("The verified Build candidate is missing or changed.");
        if (await ReadReviewAsync(candidate, token) is not { } review || !review.HasBoundDiff())
            throw new InvalidDataException("The verified Build diff is missing or changed.");
        return review;
    }

    async Task IEngineeringOutputStore.StageAsync(Guid dispatch, string response, CancellationToken token)
    {
        if (dispatch == Guid.Empty || !GeneratedBuildPolicy.ResponseFits(response, GeneratedBuildPolicy.MaximumSupportedResponseBytes))
            throw new InvalidDataException("Invalid engineering output.");
        var bytes = StrictUtf8.GetBytes(response);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        await WriteImmutableAsync(Path.Combine(directory, digest + ".response"), bytes, dispatch, "stage-dispatch-response", token);
        await WriteImmutableAsync(Path.Combine(directory, $"{dispatch:N}.response-ref"),
            System.Text.Encoding.ASCII.GetBytes(digest), dispatch, "stage-dispatch-reference", token);
    }

    async Task<string?> IEngineeringOutputStore.ReadAsync(Guid dispatch, CancellationToken token)
    {
        if (dispatch == Guid.Empty) return null;
        var reference = await ReadArtifactAsync(Path.Combine(directory, $"{dispatch:N}.response-ref"), 64, 64, token);
        if (reference is null) return null;
        var digest = System.Text.Encoding.ASCII.GetString(reference);
        if (!digest.All(char.IsAsciiHexDigit)) return null;
        var bytes = await ReadArtifactAsync(Path.Combine(directory, digest + ".response"), 1, GeneratedBuildPolicy.MaximumSupportedResponseBytes, token);
        if (bytes is null || Convert.ToHexString(SHA256.HashData(bytes)) != digest) return null;
        try { return StrictUtf8.GetString(bytes); }
        catch (System.Text.DecoderFallbackException) { return null; }
    }

    internal async Task StageNativeOutcomeAsync(Guid dispatch, ReadOnlyMemory<byte> evidence, CancellationToken token)
    {
        var digest = Convert.ToHexString(SHA256.HashData(evidence.Span));
        await WriteImmutableAsync(Path.Combine(directory, digest + ".native-outcome"), evidence,
            dispatch, "stage-native-outcome", token);
        await WriteImmutableAsync(NativeOutcomeReference(dispatch), System.Text.Encoding.ASCII.GetBytes(digest),
            dispatch, "stage-native-outcome-reference", token);
    }

    internal async Task<byte[]?> ReadNativeOutcomeAsync(Guid dispatch, CancellationToken token)
    {
        var reference = await ReadArtifactAsync(NativeOutcomeReference(dispatch), 64, 64, token);
        if (reference is null) return null;
        var digest = System.Text.Encoding.ASCII.GetString(reference);
        if (!digest.All(char.IsAsciiHexDigitUpper)) return null;
        var evidence = await ReadArtifactAsync(Path.Combine(directory, digest + ".native-outcome"), 1, 65536, token);
        return evidence is not null && Convert.ToHexString(SHA256.HashData(evidence)) == digest ? evidence : null;
    }

    private string NativeOutcomeReference(Guid dispatch) => Path.Combine(directory, $"{dispatch:N}.native-outcome-ref");

    private string DiffPath(EngineeringCandidate candidate) =>
        Path.Combine(directory, $"{candidate.Run:N}-{candidate.DiffDigest}.diff");

    public async Task<string> StageAsync(EngineeringCandidate candidate, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(candidate, CandidateJsonContext.Default.EngineeringCandidate);
        if (bytes.Length > 1024 * 1024) throw new InvalidDataException("Candidate metadata exceeds its read limit.");
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        await WriteImmutableAsync(Path.Combine(directory, digest + ".json"), bytes, candidate.Run, "stage-candidate-metadata", token);
        return Prefix + digest;
    }

    internal async Task WriteImmutableAsync(string target, ReadOnlyMemory<byte> bytes, Guid execution, string purpose, CancellationToken token)
    {
        if (Path.GetDirectoryName(target) != directory || !OperatingSystem.IsWindows() && !PrivateDirectory())
            throw new InvalidDataException("Candidate storage boundary changed.");
        // Keep all Windows ancestors pinned across creation, flush, publication and cleanup.
        using var ancestry = OperatingSystem.IsWindows() ? WindowsManagementStorage.HoldPrivateDirectory(directory) : null;
        if (File.Exists(target))
        {
            await RequireMatchingArtifactAsync();
            return;
        }
        var process = Environment.ProcessPath ?? throw new IOException("The staging process identity is unavailable.");
        using var staging = GitScratchScope.Create(directory,
            new(workspace, execution, purpose, Convert.ToHexString(SHA256.HashData(bytes.Span))), process, target);
        var temporary = Path.Combine(staging.Metadata, "artifact");
        await using (var file = OperatingSystem.IsWindows() ? WindowsManagementStorage.CreatePrivateFile(temporary) :
            new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = PrivateFile
            }))
        {
            await file.WriteAsync(bytes, token);
            file.Flush(flushToDisk: true);
        }
        token.ThrowIfCancellationRequested();
        try
        {
            if (OperatingSystem.IsWindows()) WindowsManagementStorage.PublishPrivateFile(temporary, target, allowPrivateMove: true);
            else
            {
                File.Move(temporary, target);
                using var parent = PosixPrivateStorage.OpenDirectory(directory);
                PosixPrivateStorage.Sync(parent);
            }
        }
        catch (IOException) when (File.Exists(target)) { await RequireMatchingArtifactAsync(); }

        async Task RequireMatchingArtifactAsync()
        {
            var existing = await ReadArtifactAsync(target, bytes.Length, bytes.Length, token);
            if (existing is null || !existing.AsSpan().SequenceEqual(bytes.Span))
                throw new InvalidDataException("Conflicting immutable candidate artifact.");
            if (!OperatingSystem.IsWindows())
            {
                using var parent = PosixPrivateStorage.OpenDirectory(directory);
                PosixPrivateStorage.Sync(parent);
            }
        }
    }

    public async Task<EngineeringCandidate?> ReadAcceptedAsync(SchedulingSnapshot snapshot, Guid run, CancellationToken token)
    {
        if (!snapshot.Jobs.Any(job => job.Work.Id == run && job.State == ScheduledState.Completed))
            return null;
        var reference = snapshot.Settlements.LastOrDefault(row => row.Evidence.JobId == run &&
            row.Evidence.TerminalConfirmed && row.Evidence.EvidenceReference.StartsWith(Prefix, StringComparison.Ordinal))
            ?.Evidence.EvidenceReference;
        return reference is null ? null : await ReadCandidateAsync(run, reference, token);
    }

    internal async Task<EngineeringCandidate?> ReadCandidateAsync(Guid run, string reference, CancellationToken token)
    {
        if (!reference.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var digest = reference[Prefix.Length..];
        if (digest.Length != 64 || !digest.All(char.IsAsciiHexDigit)) return null;
        try
        {
            var path = Path.Combine(directory, digest + ".json");
            var bytes = await ReadArtifactAsync(path, 1, 1024 * 1024, token);
            if (bytes is null || Convert.ToHexString(SHA256.HashData(bytes)) != digest) return null;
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
