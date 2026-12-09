using System.Diagnostics;
using System.Text;
using Orchestrix.Worker.Management;

namespace Orchestrix.Worker.Workflows;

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
            executable = PosixPrivateStorage.VerifyTool(executable);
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
            start.Environment["GIT_AUTHOR_NAME"] = start.Environment["GIT_COMMITTER_NAME"] = "Orchestrix";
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

    internal async Task<bool> SourceIsBareAsync(CancellationToken token)
    {
        var config = Path.Combine(source, "config");
        return File.Exists(config) && new FileInfo(config).LinkTarget is null &&
            (await RunAsync(token, "config", "--no-includes", "--file", config, "--type=bool", "--get", "core.bare"))?.TrimEnd() == "true";
    }

    internal async Task<string?> SourceRefAsync(string name, CancellationToken token)
    {
        if (await RunAsync(token, "check-ref-format", name) is null) return null;
        var path = Path.Combine(source, name.Replace('/', Path.DirectorySeparatorChar));
        for (var parent = new DirectoryInfo(Path.GetDirectoryName(path)!); parent.FullName != source; parent = parent.Parent!)
            if (parent.LinkTarget is not null) return null;
        if (File.Exists(path))
        {
            if (new FileInfo(path) is { LinkTarget: not null } or { Length: > 128 }) return null;
            // Symbolic refs are not supported review pins. Fail closed rather than following another grant.
            return (await File.ReadAllTextAsync(path, token)).TrimEnd();
        }
        var packed = Path.Combine(source, "packed-refs");
        if (!File.Exists(packed)) return null;
        if (new FileInfo(packed) is { LinkTarget: not null } or { Length: > 8 * 1024 * 1024 }) return null;
        var matches = (await File.ReadAllLinesAsync(packed, token))
            .Where(line => line.EndsWith(" " + name, StringComparison.Ordinal)).ToArray();
        return matches.Length == 1 ? matches[0].Split(' ')[0] : null;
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
