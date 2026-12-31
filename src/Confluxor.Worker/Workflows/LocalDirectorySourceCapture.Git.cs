using System.Runtime.Versioning;
using System.Text;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.Worker.Workflows;

internal sealed partial class LocalDirectorySourceCapture
{
    private const int MaxGitMetadata = 8 * 1024 * 1024;
    private const int MaxGitObjects = 128 * 1024 * 1024;
    private const int MaxGitObjectFiles = 4096;
    private const int MaxIgnoreBytes = 256 * 1024;
    private static readonly UTF8Encoding GitUtf8 = new(false, true);

    internal sealed record GitSource(string Head, string IndexDigest, string MetadataDigest, GitEntry[] Paths);
    internal sealed record GitEntry(string Path, bool Untracked, string? HeadObject, string? HeadMode,
        string? IndexObject, string? IndexMode, string? WorkingDigest, bool? WorkingExecutable);
    private sealed record GitHeader(string Head, byte[] Index, byte[] Configuration, byte[]? Excludes,
        Dictionary<string, byte[]> Ignores, string Fingerprint);
    private sealed record GitObject(string Oid, string Mode);

    [UnsupportedOSPlatform("windows")]
    private async Task<EngineeringSourceBaseline?> CaptureGitAsync(EngineeringRunIntent intent, Policy policy,
        SafeFileHandle root, string rootIdentity, Func<CancellationToken, Task<bool>> currentAuthority, CancellationToken token)
    {
        if (policy.GitExecutable is not { } executable) return null;
        executable = PosixPrivateStorage.VerifyTool(executable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (intent.Mode != WorkflowMode.Build || intent.Policy.BuildPolicy is null)
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        try
        {
            if (!await currentAuthority(ct)) return null;
            var initial = await ReadGitHeaderAsync(policy, root, ct);
            using var scratch = GitScratchScope.Create(artifactDirectory,
                new(intent.Workspace, intent.Run, "capture-local-git", intent.Policy.SourcePolicy), executable, policy.Directory);
            await CopyGitObjectsAsync(policy, root, scratch.Metadata, currentAuthority, ct);
            using var git = await IsolatedGitRepository.OpenAsync(executable, scratch.Metadata, initial.Head.Length, ct,
                new(intent.Workspace, intent.Run, "inspect-local-git", intent.Policy.SourcePolicy), artifactDirectory);
            var config = Path.Combine(scratch.Metadata, "source-config");
            await File.WriteAllBytesAsync(config, initial.Configuration, ct);
            var configuration = await RunAsync("config", "--null", "--no-includes", "--file", config, "--list");
            if (configuration is null || !SafeConfiguration(configuration, initial.Head.Length, out var ignoreCase)) return null;
            if (await RunAsync("fsck", "--strict", "--no-reflogs", "--no-dangling", initial.Head) is null)
                return null;

            var selected = policy.Files.Concat(policy.Untracked ?? []).Order(StringComparer.Ordinal).ToArray();
            var tree = await RunAsync(["ls-tree", "-rz", "--full-tree", initial.Head + "^{commit}", "--", ..selected]);
            var stage = await RunAsync(["ls-files", "--stage", "-z", "--", ..selected]);
            if (tree is null || stage is null ||
                !ParseGitListing(tree, selected, initial.Head.Length, index: false, out var headFiles) ||
                !ParseGitListing(stage, selected, initial.Head.Length, index: true, out var indexFiles))
                return null;

            // HEAD's integrity check does not cover new staged objects. Index
            // records identify a mode and OID without proving the object type.
            var stagedObjects = indexFiles.Values.Select(value => value.Oid)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (stagedObjects.Length > 0)
            {
                var input = Encoding.ASCII.GetBytes(string.Join('\n', stagedObjects) + "\n");
                var expected = string.Concat(stagedObjects.Select(oid => oid + " blob\n"));
                if (await RunInputAsync(git.Start("cat-file", "--batch-check=%(objectname) %(objecttype)"), input) != expected)
                    return null;
            }

            var explicitlyUntracked = (policy.Untracked ?? []).ToHashSet(StringComparer.Ordinal);
            if (explicitlyUntracked.Count > 0 &&
                !await UntrackedAllowedAsync(git, scratch.Metadata, initial, explicitlyUntracked, ignoreCase, RunStartAsync, ct))
                return null;

            var files = new List<Entry>(selected.Length);
            var paths = new List<GitEntry>(selected.Length);
            var sum = 0;
            foreach (var path in selected)
            {
                if (!await currentAuthority(ct)) return null;
                headFiles.TryGetValue(path, out var head);
                indexFiles.TryGetValue(path, out var index);
                var untracked = explicitlyUntracked.Contains(path);
                if (untracked ? head is not null || index is not null : head is null && index is null)
                    return null;
                var entry = await ReadWorkingFileAsync(policy, root, path, ct);
                if (entry is null && untracked || entry is not null && index is null && !untracked) return null;
                if (entry is not null)
                {
                    sum += entry.Content.Length;
                    if (sum > MaxSourceBytes) return null;
                    files.Add(entry);
                }
                paths.Add(new(path, untracked, head?.Oid, head?.Mode, index?.Oid, index?.Mode,
                    entry?.Digest, entry?.Executable));
            }

            using var finalRoot = PosixPrivateStorage.OpenDirectory(policy.Directory, requirePrivate: false);
            if (PosixPrivateStorage.Identity(finalRoot) != rootIdentity) return null;
            foreach (var prior in paths)
            {
                if (!await currentAuthority(ct)) return null;
                var check = await ReadWorkingFileAsync(policy, finalRoot, prior.Path, ct);
                if (check?.Digest != prior.WorkingDigest || check?.Executable != prior.WorkingExecutable) return null;
            }
            var final = await ReadGitHeaderAsync(policy, finalRoot, ct);
            if (initial.Fingerprint != final.Fingerprint || !ConfirmAbsentPaths(finalRoot, policy.AbsentPaths) ||
                !await currentAuthority(ct)) return null;
            return await SealSnapshotAsync(intent, policy, rootIdentity, files.ToArray(),
                new(initial.Head, Digest(initial.Index), initial.Fingerprint, paths.ToArray()), currentAuthority, ct);

            Task<string?> RunAsync(params string[] arguments) => RunStartAsync(git.Start(arguments));

            Task<string?> RunStartAsync(System.Diagnostics.ProcessStartInfo process) =>
                RunInputAsync(process, ReadOnlyMemory<byte>.Empty);

            Task<string?> RunInputAsync(System.Diagnostics.ProcessStartInfo process, ReadOnlyMemory<byte> input)
            {
                var file = Path.Combine(scratch.Metadata, "source-index");
                if (!File.Exists(file)) File.WriteAllBytes(file, initial.Index);
                process.Environment["GIT_INDEX_FILE"] = file;
                process.Environment["GIT_OPTIONAL_LOCKS"] = "0";
                process.Environment["GIT_LITERAL_PATHSPECS"] = "1";
                return git.RunStartAsync(process, input, ct, currentAuthority);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    [UnsupportedOSPlatform("windows")]
    private static async Task<bool> MatchesGitMetadataAsync(Policy policy, Snapshot snapshot, CancellationToken token)
    {
        if (snapshot.Git is not { } git) return !HasGitMetadata(policy.Directory);
        try
        {
            using var root = PosixPrivateStorage.OpenDirectory(policy.Directory, requirePrivate: false);
            if (Digest(Encoding.UTF8.GetBytes(policy.Directory + "\n" + PosixPrivateStorage.Identity(root))) != snapshot.RootIdentity)
                return false;
            var current = await ReadGitHeaderAsync(policy, root, token);
            return current.Head == git.Head && Digest(current.Index) == git.IndexDigest && current.Fingerprint == git.MetadataDigest;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static async Task<GitHeader> ReadGitHeaderAsync(Policy policy, SafeFileHandle root, CancellationToken token)
    {
        var gitPath = Path.Combine(policy.Directory, ".git");
        using var metadata = PosixPrivateStorage.OpenDirectory(gitPath, requirePrivate: false);
        if (new[] { "commondir", "index.lock", "shallow", "MERGE_HEAD", "rebase-merge", "rebase-apply",
            "objects/info/alternates", "objects/info/http-alternates" }.Any(path => Exists(Path.Combine(gitPath, path))))
            throw new InvalidDataException("Git metadata requires an ordinary directly held checkout.");

        var headText = GitUtf8.GetString(await ReadGitFileAsync(root, ".git/HEAD", 1024, token));
        if (!headText.EndsWith('\n') || headText.Contains('\r')) throw new InvalidDataException("Invalid HEAD framing.");
        var head = headText[..^1];
        if (head.StartsWith("ref: refs/heads/", StringComparison.Ordinal))
        {
            var reference = head[5..];
            if (!AllowedPath(reference) || reference.Contains("..", StringComparison.Ordinal))
                throw new InvalidDataException("Unsupported HEAD reference.");
            head = await IsolatedGitRepository.ReadVerifiedSourceRefAsync(gitPath, reference, token) ??
                throw new InvalidDataException("HEAD reference is unavailable.");
        }
        if (head.Length is not (40 or 64) || !head.All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException("HEAD does not identify a commit.");

        var index = await ReadGitFileAsync(root, ".git/index", MaxGitMetadata, token);
        var config = await ReadGitFileAsync(root, ".git/config", 65536, token);
        var excludesPath = ".git/info/exclude";
        var excludes = Exists(Path.Combine(policy.Directory, excludesPath))
            ? await ReadGitFileAsync(root, excludesPath, 65536, token) : null;
        var ignores = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var rules = excludes?.Length ?? 0;
        string[] rulePaths = [".gitignore", .. (policy.Untracked ?? []).SelectMany(path =>
            Enumerable.Range(0, path.Length).Where(i => path[i] == '/').Select(i => path[..i] + "/.gitignore"))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        foreach (var path in rulePaths)
        {
            if (!Exists(Path.Combine(policy.Directory, path))) continue;
            var content = await ReadGitFileAsync(root, path, 65536, token);
            rules += content.Length;
            if (rules > MaxIgnoreBytes) throw new InvalidDataException("Git ignore rules exceed their capture bound.");
            ignores.Add(path, content);
        }

        var identity = new StringBuilder().Append(PosixPrivateStorage.Identity(metadata)).Append('\n').Append(headText)
            .Append(head).Append('\n').Append(Digest(index)).Append('\n').Append(Digest(config)).Append('\n')
            .Append(excludes is null ? "-" : Digest(excludes)).Append('\n');
        foreach (var (path, bytes) in ignores)
            identity.Append(path).Append(' ').Append(Digest(bytes)).Append('\n');
        return new(head, index, config, excludes, ignores, Digest(Encoding.UTF8.GetBytes(identity.ToString())));
    }

    [UnsupportedOSPlatform("windows")]
    private static async Task CopyGitObjectsAsync(Policy policy, SafeFileHandle root, string scratch,
        Func<CancellationToken, Task<bool>> authority, CancellationToken token)
    {
        var objectDirectory = Path.Combine(policy.Directory, ".git", "objects");
        using var metadata = PosixPrivateStorage.OpenDirectory(objectDirectory, requirePrivate: false);
        Directory.CreateDirectory(Path.Combine(scratch, "objects"));
        var total = 0L;
        var count = 0;
        foreach (var directory in Directory.EnumerateFileSystemEntries(objectDirectory))
        {
            token.ThrowIfCancellationRequested();
            var prefix = Path.GetFileName(directory);
            if (prefix == "info") continue;
            if (prefix != "pack" && !Hex(prefix, 2)) throw new InvalidDataException("Unexpected Git object directory.");
            using var child = PosixPrivateStorage.OpenDirectory(directory, requirePrivate: false);
            Directory.CreateDirectory(Path.Combine(scratch, "objects", prefix));
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                if (++count > MaxGitObjectFiles || !await authority(token))
                    throw new InvalidDataException("Git object capture authority or file bound changed.");
                var name = Path.GetFileName(path);
                var valid = prefix == "pack"
                    ? name.StartsWith("pack-", StringComparison.Ordinal) && name.LastIndexOf('.') is var dot && dot > 5 &&
                        name[dot..] is ".idx" or ".pack" or ".rev" && (Hex(name[5..dot], 40) || Hex(name[5..dot], 64))
                    : Hex(name, 38) || Hex(name, 62);
                if (!valid) throw new InvalidDataException("Unsupported Git object storage entry.");
                // Git rebuilds a reverse index from its pack index, so it is not captured.
                if (prefix == "pack" && name.EndsWith(".rev", StringComparison.Ordinal)) continue;
                using var gitObject = PosixPrivateStorage.OpenSourceFile(root, $".git/objects/{prefix}/{name}");
                var length = gitObject.Length;
                if (length <= 0 || length > MaxGitObjects - total) throw new InvalidDataException("Git object capture exceeds its byte bound.");
                var bytes = new byte[(int)length];
                await gitObject.ReadExactlyAsync(bytes, token);
                if (gitObject.ReadByte() != -1) throw new InvalidDataException("Git object changed while capturing.");
                await File.WriteAllBytesAsync(Path.Combine(scratch, "objects", prefix, name), bytes, token);
                total += length;
            }
        }
    }

    private static async Task<bool> UntrackedAllowedAsync(IsolatedGitRepository git, string scratch, GitHeader header,
        HashSet<string> selected, bool ignoreCase, Func<System.Diagnostics.ProcessStartInfo, Task<string?>> run, CancellationToken token)
    {
        var work = Path.Combine(scratch, "exclude-check");
        Directory.CreateDirectory(work);
        foreach (var (path, data) in header.Ignores)
        {
            var file = Path.Combine(work, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, data, token);
        }
        foreach (var path in selected)
        {
            var file = Path.Combine(work, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, [], token);
        }
        var start = git.Start("-c", "core.ignorecase=" + (ignoreCase ? "true" : "false"), "--work-tree=" + work, "ls-files", "--others", "--exclude-standard", "--full-name", "-z");
        if (header.Excludes is { } rules)
        {
            var info = Directory.CreateDirectory(Path.Combine(start.WorkingDirectory, "info"));
            await File.WriteAllBytesAsync(Path.Combine(info.FullName, "exclude"), rules, token);
        }
        return await run(start) is { } result &&
            selected.IsSubsetOf(result.Split('\0', StringSplitOptions.RemoveEmptyEntries));
    }

    [UnsupportedOSPlatform("windows")]
    private static async Task<Entry?> ReadWorkingFileAsync(Policy policy, SafeFileHandle root, string path, CancellationToken token)
        => Exists(Path.Combine(policy.Directory, path)) ? await ReadEntryAsync(root, path, token) : null;

    [UnsupportedOSPlatform("windows")]
    private static async Task<byte[]> ReadGitFileAsync(SafeFileHandle root, string path, int limit, CancellationToken token)
    {
        await using var stream = PosixPrivateStorage.OpenSourceFile(root, path);
        var length = stream.Length;
        if (length < 0 || length > limit) throw new InvalidDataException("Git metadata exceeds its capture bound.");
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, token);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Git metadata changed while capturing.");
        return bytes;
    }

    private static bool ParseGitListing(string output, string[] selected, int oidLength, bool index,
        out Dictionary<string, GitObject> entries)
    {
        entries = new(StringComparer.Ordinal);
        if (output.Length > 0 && output[^1] != '\0') return false;
        var paths = selected.ToHashSet(StringComparer.Ordinal);
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = record.IndexOf('\t');
            if (tab < 0) return false;
            var path = record[(tab + 1)..];
            var header = record[..tab].Split(' ');
            if (!paths.Contains(path) || header.Length != 3 || !RegularMode(header[0]) ||
                (index ? header[2] != "0" : header[1] != "blob"))
                return false;
            var oid = index ? header[1] : header[2];
            if (!Hex(oid, oidLength) || !entries.TryAdd(path, new(oid, header[0]))) return false;
        }
        return true;
    }

    private static bool SafeConfiguration(string configuration, int oidLength, out bool ignoreCase)
    {
        ignoreCase = false;
        foreach (var record in configuration.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var end = record.IndexOf('\n');
            var key = end < 0 ? record : record[..end];
            var value = end < 0 ? "" : record[(end + 1)..];
            if (key.StartsWith("include.", StringComparison.Ordinal) || key.StartsWith("includeif.", StringComparison.Ordinal) ||
                key is "core.excludesfile" or "core.worktree" or "core.sparsecheckout" or "core.sparsecheckoutcone" ||
                key is "core.bare" && value is not ("false" or "no" or "0" or "off") ||
                key.StartsWith("extensions.", StringComparison.Ordinal) &&
                    (key != "extensions.objectformat" || value != (oidLength == 64 ? "sha256" : "sha1")) ||
                key.StartsWith("remote.", StringComparison.Ordinal) && key.EndsWith(".promisor", StringComparison.Ordinal))
                return false;
            if (key == "core.ignorecase")
            {
                if (value.ToLowerInvariant() is "true" or "yes" or "1" or "on") ignoreCase = true;
                else if (value.ToLowerInvariant() is "false" or "no" or "0" or "off") ignoreCase = false;
                else return false;
            }
        }
        return true;
    }

    private static bool GitSnapshotValid(GitSource git, Entry[] files)
    {
        if (git.Head is not { Length: 40 or 64 } head || !Hex(head, head.Length) || !Hex(git.IndexDigest, 64) ||
            !Hex(git.MetadataDigest, 64) || git.Paths is not { Length: > 0 and <= MaxFiles }) return false;
        var working = files.ToDictionary(file => file.Path, StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in git.Paths)
        {
            if (path is null || !AllowedPath(path.Path) || !paths.Add(path.Path) ||
                !ValidObject(path.HeadObject, path.HeadMode) || !ValidObject(path.IndexObject, path.IndexMode) ||
                (path.Untracked ? path.HeadObject is not null || path.IndexObject is not null || path.WorkingDigest is null
                    : path.HeadObject is null && path.IndexObject is null))
                return false;
            if (working.Remove(path.Path, out var file))
            {
                if (file.Digest != path.WorkingDigest || file.Executable != path.WorkingExecutable) return false;
            }
            else if (path.WorkingDigest is not null || path.WorkingExecutable is not null) return false;
        }
        return working.Count == 0;

        bool ValidObject(string? oid, string? mode) =>
            oid is null ? mode is null : Hex(oid, head.Length) && RegularMode(mode);
    }

    private static bool RegularMode(string? mode) => mode is "100644" or "100755";
    private static bool Hex(string? text, int length) => text?.Length == length && text.All(char.IsAsciiHexDigitLower);

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
