using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Workflows;

/// <summary>
/// Fresh Git metadata with read-only source objects. Never load a materializer's config,
/// hooks, grafts, replacement refs, worktree config, helpers, URL rewrites or transport settings.
/// </summary>
internal sealed class IsolatedGitRepository : IDisposable
{
    private readonly string executable;
    private readonly string source;
    private readonly string directory;
    private readonly GitScratchScope scope;
    private readonly IDisposable? sourceAuthority;
    private readonly IDisposable? scratchAuthority;
    private readonly IDisposable? toolAuthority;
    private readonly FileStream? executableAuthority;

    private IsolatedGitRepository(string executable, string source, GitScratchScope scope,
        IDisposable? sourceAuthority = null, FileStream? executableAuthority = null,
        IDisposable? scratchAuthority = null, IDisposable? toolAuthority = null)
    {
        this.executable = executable;
        this.source = source;
        this.scope = scope;
        directory = scope.Metadata;
        this.sourceAuthority = sourceAuthority;
        this.executableAuthority = executableAuthority;
        this.scratchAuthority = scratchAuthority;
        this.toolAuthority = toolAuthority;
    }

    internal static async Task<IsolatedGitRepository> OpenAsync(string executable, string source, int oidLength,
        CancellationToken token, GitOperation operation, string? scratchParent = null)
    {
        if (!Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(source) ||
            oidLength is not (40 or 64) || source.Any(char.IsControl))
            throw new IOException("Unsupported Git object source.");
        if (OperatingSystem.IsWindows()) WindowsManagementStorage.RequireCanonicalPath(source);
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        IsolatedGitRepository repository;
        if (OperatingSystem.IsWindows())
            repository = OpenWindows(executable, source, scratchParent, operation, token);
        else
        {
            CheckObjectSource(source);
            try { executable = PosixPrivateStorage.VerifyTool(executable); }
            catch (IOException error) { throw new ExecutableUnavailableException(error); }
            repository = new(executable, source, GitScratchScope.Create(scratchParent, operation, executable, source));
        }
        try
        {
            if (await repository.RunAsync(token, "init", "--quiet", "--bare", "--template=",
                    "--object-format=" + (oidLength == 40 ? "sha1" : "sha256"), repository.directory) is null)
                throw new IOException("Could not initialize isolated Git metadata.");
            return repository;
        }
        catch { repository.Dispose(); throw; }
    }

    internal sealed class ExecutableUnavailableException(IOException cause)
        : IOException("The Git executable could not be verified.", cause);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IsolatedGitRepository OpenWindows(string executable, string source, string? scratch,
        GitOperation operation, CancellationToken token)
    {
        if (scratch is null) throw new IOException("A private Windows Git scratch root is required.");
        var sourceAuthority = WindowsManagementStorage.HoldPrivateDirectory(source);
        FileStream? executableAuthority = null;
        IDisposable? scratchAuthority = null;
        IDisposable? toolAuthority = null;
        try
        {
            WindowsManagementStorage.VerifyPrivateTree(source, token);
            CheckObjectSource(source);
            WindowsManagementStorage.RequireCanonicalPath(executable);
            toolAuthority = WindowsManagementStorage.HoldPrivateDirectory(Path.GetDirectoryName(executable)!);
            executableAuthority = WindowsManagementStorage.OpenPrivateFile(executable);
            scratchAuthority = WindowsManagementStorage.HoldPrivateDirectory(scratch);
            var scope = GitScratchScope.Create(scratch, operation, executable, source);
            return new(executable, source, scope, sourceAuthority, executableAuthority, scratchAuthority, toolAuthority);
        }
        catch
        {
            executableAuthority?.Dispose();
            toolAuthority?.Dispose();
            scratchAuthority?.Dispose();
            sourceAuthority.Dispose();
            throw;
        }
    }

    private static void CheckObjectSource(string source)
    {
        if (!DirectObjectStore(Path.Combine(source, "objects")) || ExistsOrLinked(Path.Combine(source, "commondir")))
            throw new IOException("Unsupported Git object source.");
    }

    private static bool ExistsOrLinked(string path)
    {
        var entry = new FileInfo(path);
        return entry.Exists || entry.LinkTarget is not null || Directory.Exists(path);
    }

    private static bool DirectObjectStore(string path)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists || directory.LinkTarget is not null || directory.Parent?.LinkTarget is not null) return false;
        var info = Path.Combine(path, "info");
        return new DirectoryInfo(info).LinkTarget is null &&
            !ExistsOrLinked(Path.Combine(info, "alternates")) && !ExistsOrLinked(Path.Combine(info, "http-alternates"));
    }

    internal static IDisposable? IncludeReviewedObjects(ProcessStartInfo start, string? directory, CancellationToken token)
    {
        if (directory is null) return null;
        if (!DirectObjectStore(directory)) throw new IOException("Reviewed Git object storage is unavailable.");
        var held = OperatingSystem.IsWindows() ? WindowsManagementStorage.HoldPrivateDirectory(directory) :
            (IDisposable)PosixPrivateStorage.OpenDirectory(directory);
        try
        {
            if (OperatingSystem.IsWindows()) WindowsManagementStorage.VerifyPrivateTree(directory, token);
            start.Environment["GIT_ALTERNATE_OBJECT_DIRECTORIES"] += Path.PathSeparator + QuotedObjectPath(directory);
            return held;
        }
        catch { held.Dispose(); throw; }
    }

    private static string QuotedObjectPath(string path) =>
        "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    internal ProcessStartInfo Start(params string[] arguments)
    {
        if (!DirectObjectStore(Path.Combine(source, "objects")))
            throw new IOException("Indirect Git object sources are unavailable.");
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true
        };
        start.Environment.Clear();
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        if (OperatingSystem.IsWindows())
        {
            start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            start.Environment["PATH"] = Path.GetDirectoryName(executable) + ";" + Environment.SystemDirectory;
            start.Environment["TMP"] = start.Environment["TEMP"] = directory;
        }
        // Git's quoted-path list syntax handles path separators and quotes without splitting grants.
        var objects = Path.Combine(source, "objects");
        start.Environment["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = QuotedObjectPath(objects);
        foreach (var arg in new[] { "--no-replace-objects", "--git-dir", directory }.Concat(arguments))
            start.ArgumentList.Add(arg);
        return start;
    }

    internal Task<string?> RunAsync(CancellationToken token, params string[] arguments) =>
        RunWithInputAsync(ReadOnlyMemory<byte>.Empty, null, token, arguments);

    // Optional loose-object store is owned by the engine. No repository config is loaded from it.
    internal async Task<string?> RunWithInputAsync(ReadOnlyMemory<byte> input, string? objectDirectory,
        CancellationToken token, params string[] arguments)
    {
        var start = Start(arguments);
        using var scratch = OperatingSystem.IsWindows() ? WindowsManagementStorage.HoldPrivateDirectory(directory) : null;
        using var output = OperatingSystem.IsWindows() && objectDirectory is not null
            ? WindowsManagementStorage.HoldPrivateDirectory(objectDirectory) : null;
        if (objectDirectory is not null)
        {
            if (!DirectObjectStore(objectDirectory)) throw new IOException("Private Git object storage is unavailable.");
            start.ArgumentList.Insert(0, "core.fsync=loose-object");
            start.ArgumentList.Insert(0, "-c");
            start.Environment["GIT_OBJECT_DIRECTORY"] = objectDirectory;
            // Stable identities for a reproducible local candidate commit.
            start.Environment["GIT_AUTHOR_NAME"] = start.Environment["GIT_COMMITTER_NAME"] = "Confluxor";
            start.Environment["GIT_AUTHOR_EMAIL"] = start.Environment["GIT_COMMITTER_EMAIL"] = "candidate@localhost";
            start.Environment["GIT_AUTHOR_DATE"] = start.Environment["GIT_COMMITTER_DATE"] = "2000-01-01T00:00:00Z";
        }
        return await RunStartAsync(start, input, token);
    }

    internal async Task<string?> RunStartAsync(ProcessStartInfo start, ReadOnlyMemory<byte> input, CancellationToken token,
        Func<CancellationToken, Task<bool>>? authorizeLaunch = null)
    {
        token.ThrowIfCancellationRequested();
        var invocation = scope.RecordLaunch(start);
        if (OperatingSystem.IsWindows())
        {
            if (authorizeLaunch != null && !await authorizeLaunch(token)) return null;
            using var process = WindowsTrustedProcess.Start(start, scope.JobName(invocation));
            try
            {
                var windowsResult = await ReadAsync(process.Input, process.Output, process.Error);
                return windowsResult is not null && await process.Completion.WaitAsync(token) == 0 ? windowsResult : null;
            }
            finally
            {
                process.Stop();
                await process.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        var supervised = scope.Supervise(start, invocation);
        if (authorizeLaunch != null && !await authorizeLaunch(token)) return null;
        using var unix = Process.Start(supervised) ?? throw new IOException("Could not open supervised Git.");
        var result = await ReadAsync(unix.StandardInput.BaseStream, unix.StandardOutput.BaseStream,
            unix.StandardError.BaseStream);
        if (result is null) return null;
        await unix.WaitForExitAsync(token);
        return unix.ExitCode == 0 ? result : null;

        async Task<string?> ReadAsync(Stream stdin, Stream stdout, Stream stderr)
        {
            var errors = stderr.CopyToAsync(Stream.Null, token);
            await stdin.WriteAsync(input, token).AsTask().WaitAsync(token);
            stdin.Close();
            using var reader = new StreamReader(stdout, Encoding.UTF8, leaveOpen: true);
            var buffer = new char[8192];
            var result = new StringBuilder();
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), token).AsTask().WaitAsync(token)) > 0)
            {
                if (result.Length + count > 8 * 1024 * 1024) return null;
                result.Append(buffer, 0, count);
            }
            await errors.WaitAsync(token);
            return result.ToString();
        }
    }

    internal async Task<(string ObjectId, string Text)?> ReadOrdinaryTextBlobAsync(string commit, string path,
        int minimumBytes, int maximumBytes, CancellationToken token)
    {
        var entry = await RunAsync(token, "ls-tree", "-z", commit, "--", path);
        const string prefix = "100644 blob ";
        if (entry is null || !entry.StartsWith(prefix, StringComparison.Ordinal) ||
            entry.Length != prefix.Length + commit.Length + path.Length + 2 ||
            !entry.EndsWith("\t" + path + "\0", StringComparison.Ordinal)) return null;
        var oid = entry.Substring(prefix.Length, commit.Length);
        if (!oid.All(char.IsAsciiHexDigit) || !int.TryParse(await RunAsync(token, "cat-file", "-s", oid), out var size) ||
            size < minimumBytes || size > maximumBytes) return null;
        var text = await RunAsync(token, "cat-file", "blob", oid);
        if (text is null || text.Contains('\uFFFD') || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ||
            Encoding.UTF8.GetByteCount(text) != size) return null;
        var blob = Encoding.UTF8.GetBytes("blob " + size.ToString(CultureInfo.InvariantCulture) + "\0" + text);
        var computed = Convert.ToHexString(oid.Length == 64 ? SHA256.HashData(blob) : SHA1.HashData(blob));
        return string.Equals(computed, oid, StringComparison.OrdinalIgnoreCase) ? (oid, text) : null;
    }

    internal async Task<bool> SourceIsBareAsync(CancellationToken token)
    {
        var config = Path.Combine(source, "config");
        return File.Exists(config) && new FileInfo(config).LinkTarget is null &&
            (await RunAsync(token, "config", "--no-includes", "--file", config, "--type=bool", "--get", "core.bare"))?.TrimEnd() == "true";
    }

    internal async Task<string?> SourceRefAsync(string name, CancellationToken token)
    {
        if (await RunAsync(token, "check-ref-format", name) is null) return null;
        return await ReadConfiguredSourceRefAsync(name, token);
    }

    internal Task<string?> ReadConfiguredSourceRefAsync(string name, CancellationToken token) =>
        ReadValidatedSourceRefAsync(source, name, token);

    // The stock catalog admits only validated branch names.
    internal static async Task<string?> ReadVerifiedSourceRefAsync(string source, string name, CancellationToken token)
    {
        source = Path.TrimEndingDirectorySeparator(source);
        using var held = OperatingSystem.IsWindows() ? WindowsManagementStorage.HoldPrivateDirectory(source) : null;
        if (OperatingSystem.IsWindows()) WindowsManagementStorage.VerifyPrivateTree(source, token);
        CheckObjectSource(source);
        return await ReadValidatedSourceRefAsync(source, name, token);
    }

    private static async Task<string?> ReadValidatedSourceRefAsync(string source, string name, CancellationToken token)
    {
        var path = Path.Combine(source, name.Replace('/', Path.DirectorySeparatorChar));
        for (var parent = new DirectoryInfo(Path.GetDirectoryName(path)!); parent.FullName != source; parent = parent.Parent!)
            if (parent.LinkTarget is not null) return null;
        var loose = new FileInfo(path);
        if (loose.LinkTarget is not null || Directory.Exists(path)) return null;
        if (loose.Exists)
        {
            // Symbolic refs are not supported review pins. The caller compares the exact object ID.
            return (await ReadRefFileAsync(path, 128, token))?.TrimEnd();
        }

        var packed = Path.Combine(source, "packed-refs");
        if (!File.Exists(packed)) return null;
        if (await ReadRefFileAsync(packed, 8 * 1024 * 1024, token) is not { } content) return null;
        var encodedName = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(name));
        string? selected = null;
        using var lines = new StringReader(content);
        while (lines.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (line.StartsWith('#') || line.StartsWith('^')) continue;
            var candidate = line.TrimEnd(' ', '\t');
            var delimiter = candidate.Length - encodedName.Length - 1;
            if (delimiter < 0 || candidate[delimiter] is not (' ' or '\t') ||
                !candidate.EndsWith(encodedName, StringComparison.Ordinal)) continue;
            var oid = candidate[..delimiter];
            if (candidate != line || candidate[delimiter] != ' ' || selected is not null ||
                oid.Length is not (40 or 64) || !oid.All(char.IsAsciiHexDigit)) return null;
            selected = oid;
        }
        return selected;
    }

    private static async Task<string?> ReadRefFileAsync(string path, int limit, CancellationToken token)
    {
        try
        {
            using var file = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) :
                PosixPrivateStorage.OpenDeploymentFile(path);
            var length = file.Length;
            if (length <= 0 || length > limit) return null;
            var bytes = new byte[(int)length];
            await file.ReadExactlyAsync(bytes, token);
            return file.ReadByte() == -1 ? Encoding.Latin1.GetString(bytes) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException ||
            OperatingSystem.IsWindows() && error is InvalidOperationException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        try { scope.Dispose(); }
        finally
        {
            executableAuthority?.Dispose();
            toolAuthority?.Dispose();
            scratchAuthority?.Dispose();
            sourceAuthority?.Dispose();
        }
    }
}
