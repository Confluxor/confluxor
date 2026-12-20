using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Workflows;

internal sealed partial class LocalDirectorySourceCapture : IEngineeringSourceEquivalence
{
    private const int MaxFiles = 128;
    private const int MaxFileBytes = 1024 * 1024;
    private const int MaxSourceBytes = 8 * 1024 * 1024;
    private const int MaxArtifactBytes = 12 * 1024 * 1024;

    private sealed record Policy([property: JsonRequired] int Version, [property: JsonRequired] Guid Repository,
        [property: JsonRequired] string Directory, [property: JsonRequired] string[] Files,
        bool AllowGuardedDelivery = false, string[]? Untracked = null, string? GitExecutable = null,
        string[]? AbsentPaths = null);
    internal sealed record Entry(string Path, bool Executable, string Digest, byte[] Content);
    internal sealed record Snapshot(int Version, Guid Workspace, Guid Run, Guid Repository, string Policy,
        string RootIdentity, DateTimeOffset CapturedAt, Entry[] Files,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GitSource? Git = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? AbsentPaths = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RemoteSource? Remote = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BuildSourceInstruction? Instruction = null);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Policy))]
    [JsonSerializable(typeof(Snapshot))]
    private sealed partial class SourceWire : JsonSerializerContext;

    private readonly string policyDirectory;
    private readonly string artifactDirectory;
    private readonly FileEngineeringCandidateStore artifacts;
    private readonly long? minimumFreeBytes;

    internal LocalDirectorySourceCapture(string policyDirectory, string artifactDirectory, long? minimumFreeBytes = null)
    {
        if (OperatingSystem.IsWindows() || !(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
            throw new PlatformNotSupportedException("Local directory capture requires descriptor-checked POSIX storage.");
        if (minimumFreeBytes is <= 0)
            throw new ArgumentOutOfRangeException(nameof(minimumFreeBytes));
        using var policies = PosixPrivateStorage.OpenDirectory(policyDirectory, requirePrivate: false);
        using var destination = PosixPrivateStorage.OpenDirectory(artifactDirectory);
        if (Overlaps(policyDirectory, artifactDirectory))
            throw new ArgumentException("Source policy files and custody need separate roots.");
        this.policyDirectory = policyDirectory;
        this.artifactDirectory = artifactDirectory;
        this.minimumFreeBytes = minimumFreeBytes;
        artifacts = new(artifactDirectory);
    }

    internal static bool Supports(string kind) => kind is "local-directory" or "local-git";

    internal async Task<EngineeringSourceBaseline?> CaptureAsync(EngineeringRunIntent intent,
        Func<CancellationToken, Task<bool>> currentAuthority, CancellationToken token)
    {
        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) ||
            !Supports(intent.Policy.SourceKind) || !EngineeringGenerationInventory.Digest(intent.Policy.SourcePolicy))
            return null;
        try
        {
            if (!HasCaptureCapacity()) return null;
            var descriptor = ReadPolicy(intent.Policy.SourcePolicy);
            if (descriptor.Repository != intent.Policy.Repository || !await currentAuthority(token)) return null;
            using var root = PosixPrivateStorage.OpenDirectory(descriptor.Directory, requirePrivate: false);
            var rootIdentity = PosixPrivateStorage.Identity(root);
            if (!ConfirmAbsentPaths(root, descriptor.AbsentPaths)) return null;
            if (intent.Policy.SourceKind == "local-git")
                return await CaptureGitAsync(intent, descriptor, root, rootIdentity, currentAuthority, token);
            if (descriptor.Untracked is not null || descriptor.GitExecutable is not null || HasGitMetadata(descriptor.Directory)) return null;

            var files = new List<Entry>(descriptor.Files.Length);
            var total = 0;
            foreach (var path in descriptor.Files.Order(StringComparer.Ordinal))
            {
                if (!await currentAuthority(token)) return null;
                var entry = await ReadEntryAsync(root, path, token);
                total += entry.Content.Length;
                if (total > MaxSourceBytes) return null;
                files.Add(entry);
            }
            // Re-open and re-read the entire selection so a moving directory
            // cannot silently produce a mixed bundle. Never modify the original directory.
            foreach (var entry in files)
            {
                if (!await currentAuthority(token)) return null;
                var current = await ReadEntryAsync(root, entry.Path, token);
                if (current.Digest != entry.Digest || current.Executable != entry.Executable) return null;
            }
            using var checkRoot = PosixPrivateStorage.OpenDirectory(descriptor.Directory, requirePrivate: false);
            if (PosixPrivateStorage.Identity(checkRoot) != rootIdentity || HasGitMetadata(descriptor.Directory) ||
                !ConfirmAbsentPaths(checkRoot, descriptor.AbsentPaths) || !await currentAuthority(token)) return null;

            return await SealSnapshotAsync(intent, descriptor, rootIdentity, files.ToArray(), null, currentAuthority, token);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or JsonException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal async Task<Snapshot?> ReadAsync(EngineeringSourceBaseline baseline, CancellationToken token)
    {
        if (!baseline.Valid) return null;
        var bytes = await artifacts.ReadArtifactAsync(ArtifactPath(baseline.Digest), 1, MaxArtifactBytes, token);
        if (bytes is null || Digest(bytes) != baseline.Digest) return null;
        try
        {
            var value = JsonSerializer.Deserialize(bytes, SourceWire.Default.Snapshot);
            if (value is not { Version: 1, Files.Length: > 0 and <= MaxFiles } || value.Workspace != baseline.Workspace ||
                value.Run != baseline.Run || value.Repository != baseline.Repository || value.Policy != baseline.SourcePolicy ||
                !EngineeringGenerationInventory.Digest(value.RootIdentity) || value.CapturedAt.Offset != TimeSpan.Zero ||
                value.Files.Any(file => file is null || !AllowedPath(file.Path) ||
                    file.Content is not { Length: <= MaxFileBytes } || Digest(file.Content) != file.Digest) ||
                value.Files.Sum(file => file.Content.Length) > MaxSourceBytes ||
                !ValidSelection(value.Files.Select(file => file.Path).Concat(value.AbsentPaths ?? [])) ||
                value.Instruction is { } instruction && (value.Remote is null || !instruction.Valid) ||
                value.Git is { } git && !GitSnapshotValid(git, value.Files) ||
                value.Remote is { } remote && (value.Git is not null || !RemoteSnapshotValid(remote, value.Files)))
                return null;
            return value;
        }
        catch (JsonException) { return null; }
    }

    public async Task<bool> SameContentAsync(EngineeringSourceBaseline predecessor,
        EngineeringSourceBaseline successor, string? successorInstructionRevision, CancellationToken token)
    {
        if (predecessor.Run == successor.Run || predecessor.Workspace != successor.Workspace ||
            predecessor.Repository != successor.Repository || predecessor.SourcePolicy != successor.SourcePolicy)
            return false;
        var oldSource = await ReadAsync(predecessor, token);
        var newSource = await ReadAsync(successor, token);
        if (oldSource is null || newSource is null) return false;
        return SameExecutionContent(oldSource, newSource, successorInstructionRevision);
    }

    internal static bool SameExecutionContent(Snapshot oldSource, Snapshot newSource,
        string? successorInstructionRevision)
    {
        // A typed successor may add an instruction pinned to its imported issue revision
        // when the legacy artifact predates instruction sealing. Both complete artifacts
        // are authenticated above; files, Git identity and source policy must still match.
        if (oldSource.Instruction is null && newSource.Instruction is { } instruction &&
            (successorInstructionRevision is null || !instruction.Valid ||
             instruction.ContentRevision != successorInstructionRevision)) return false;
        var comparableNew = oldSource.Instruction is null ? newSource with { Instruction = null } : newSource;
        var canonicalOld = JsonSerializer.SerializeToUtf8Bytes(oldSource with
        {
            Run = Guid.Empty, CapturedAt = DateTimeOffset.UnixEpoch
        }, SourceWire.Default.Snapshot);
        var canonicalNew = JsonSerializer.SerializeToUtf8Bytes(comparableNew with
        {
            Run = Guid.Empty, CapturedAt = DateTimeOffset.UnixEpoch
        }, SourceWire.Default.Snapshot);
        return canonicalOld.AsSpan().SequenceEqual(canonicalNew);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private Task<EngineeringSourceBaseline?> SealSnapshotAsync(EngineeringRunIntent intent, Policy descriptor,
        string rootIdentity, Entry[] files, GitSource? git, Func<CancellationToken, Task<bool>> currentAuthority, CancellationToken token)
    {
        if (files.Length == 0) return Task.FromResult<EngineeringSourceBaseline?>(null);
        var origin = Digest(System.Text.Encoding.UTF8.GetBytes(descriptor.Directory + "\n" + rootIdentity));
        var snapshot = new Snapshot(1, intent.Workspace, intent.Run, descriptor.Repository,
            intent.Policy.SourcePolicy, origin, DateTimeOffset.UtcNow, files, git,
            descriptor.AbsentPaths is { Length: > 0 } paths ? paths.Order(StringComparer.Ordinal).ToArray() : null);
        return WriteSnapshotAsync(snapshot, "stage-source-baseline", currentAuthority, token);
    }

    private bool HasCaptureCapacity(int payloadBytes = 0) => minimumFreeBytes is not { } reserve ||
        new DriveInfo(artifactDirectory).AvailableFreeSpace - payloadBytes >= reserve;

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private async Task<EngineeringSourceBaseline?> WriteSnapshotAsync(Snapshot snapshot, string purpose,
        Func<CancellationToken, Task<bool>> currentAuthority, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, SourceWire.Default.Snapshot);
        if (bytes.Length > MaxArtifactBytes) return null;

        // Serialize the free-space check and staging across capture processes sharing this custody.
        using var gate = minimumFreeBytes.HasValue ? PosixPrivateStorage.OpenLockFile(artifactDirectory, ".source-capacity.lock") : null;
        if (gate is not null)
        {
            for (var attempt = 0; !PosixPrivateStorage.TryLock(gate); attempt++)
            {
                if (attempt == 99) return null;
                await Task.Delay(10, token);
            }
            if (!await currentAuthority(token) || !HasCaptureCapacity(bytes.Length)) return null;
        }

        var digest = Digest(bytes);
        await artifacts.WriteImmutableAsync(ArtifactPath(digest), bytes, snapshot.Run, purpose, token);
        return new(snapshot.Workspace, snapshot.Run, snapshot.Repository, snapshot.Policy, digest);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private Policy ReadPolicy(string pin)
    {
        const int maxBytes = 65536;
        using var file = PosixPrivateStorage.OpenDeploymentFile(Path.Combine(policyDirectory, pin + ".json"));
        if (file.Length is < 1 or > maxBytes) throw new InvalidDataException("Invalid local directory policy size.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1 || Digest(bytes) != pin)
            throw new InvalidDataException("Local directory policy changed.");
        var policy = JsonSerializer.Deserialize(bytes, SourceWire.Default.Policy);
        if (policy is not { Version: 1, Files.Length: > 0 and <= MaxFiles } || policy.Repository == Guid.Empty ||
            !Path.IsPathFullyQualified(policy.Directory) || Path.TrimEndingDirectorySeparator(Path.GetFullPath(policy.Directory)) != policy.Directory ||
            Overlaps(policy.Directory, policyDirectory) || Overlaps(policy.Directory, artifactDirectory) ||
            !ValidSelection(policy.Files.Concat(policy.Untracked ?? []).Concat(policy.AbsentPaths ?? [])) ||
            policy.GitExecutable is { } executable && !Path.IsPathFullyQualified(executable))
            throw new InvalidDataException("Invalid local directory policy.");
        return policy;
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static async Task<Entry> ReadEntryAsync(Microsoft.Win32.SafeHandles.SafeFileHandle root, string path,
        CancellationToken token)
    {
        await using var stream = PosixPrivateStorage.OpenSourceFile(root, path);
        if (stream.Length < 0 || stream.Length > MaxFileBytes) throw new InvalidDataException("Source file outside capture limits.");
        var executable = File.GetUnixFileMode(stream.SafeFileHandle).HasFlag(UnixFileMode.UserExecute);
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token);
        if (stream.ReadByte() != -1 || File.GetUnixFileMode(stream.SafeFileHandle).HasFlag(UnixFileMode.UserExecute) != executable)
            throw new InvalidDataException("Source file changed during capture.");
        return new(path, executable, Digest(bytes), bytes);
    }

    private static bool ValidSelection(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return paths.All(path => AllowedPath(path) && seen.Add(path) && seen.Count <= MaxFiles);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static bool ConfirmAbsentPaths(Microsoft.Win32.SafeHandles.SafeFileHandle root, string[]? paths) =>
        paths is null || paths.All(path => PosixPrivateStorage.IsSourcePathAbsent(root, path));

    private static bool HasGitMetadata(string path)
    {
        var metadata = Path.Combine(path, ".git");
        try { _ = File.GetAttributes(metadata); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool Overlaps(string first, string second) =>
        Within(first, second) || Within(second, first);

    private static bool Within(string root, string path) =>
        string.Equals(path, root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static bool AllowedPath(string? path) =>
        path is { Length: > 0 and <= 512 } && path.Split('/').All(segment =>
            segment is { Length: > 0 and <= 100 } && char.IsAsciiLetterOrDigit(segment[0]) &&
            !segment.EndsWith('.') && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') &&
            !Blocked(segment));

    private static bool Blocked(string segment)
    {
        var value = segment.ToLowerInvariant();
        return value is "secrets.json" or "credentials.json" or "id_ed25519" or "id_rsa" or "con" or "prn" or "nul" or "aux" ||
            value.EndsWith(".pem", StringComparison.Ordinal) || value.EndsWith(".key", StringComparison.Ordinal) ||
            value.EndsWith(".pfx", StringComparison.Ordinal) || value.EndsWith(".p12", StringComparison.Ordinal);
    }

    private string ArtifactPath(string digest) => Path.Combine(artifactDirectory, digest + ".source");
    private static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
