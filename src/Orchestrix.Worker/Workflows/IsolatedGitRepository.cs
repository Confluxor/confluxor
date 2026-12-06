using System.Diagnostics;
using System.Text;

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

    private IsolatedGitRepository(string executable, string source, string directory)
    {
        this.executable = executable;
        this.source = source;
        this.directory = directory;
    }

    internal static async Task<IsolatedGitRepository> OpenAsync(string executable, string source, int oidLength,
        CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(source) ||
            oidLength is not (40 or 64) || source.Any(char.IsControl) ||
            !DirectObjectStore(Path.Combine(source, "objects")) || ExistsOrLinked(Path.Combine(source, "commondir")))
            throw new IOException("Unsupported Git object source.");
        var temporary = Path.Combine(Path.GetTempPath(), "orchestrix-publish-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(temporary);
        else Directory.CreateDirectory(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var repository = new IsolatedGitRepository(executable, Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)), temporary);
        try
        {
            if (await repository.RunAsync(token, "init", "--quiet", "--bare", "--template=",
                    "--object-format=" + (oidLength == 40 ? "sha1" : "sha256"), temporary) is null)
                throw new IOException("Could not initialize isolated Git metadata.");
            return repository;
        }
        catch { repository.Dispose(); throw; }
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
        // Git's quoted-path list syntax handles path separators and quotes without splitting grants.
        var objects = Path.Combine(source, "objects");
        start.Environment["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = "\"" + objects.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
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
        if (objectDirectory is not null)
        {
            if (!DirectObjectStore(objectDirectory)) throw new IOException("Private Git object storage is unavailable.");
            start.Environment["GIT_OBJECT_DIRECTORY"] = objectDirectory;
            // Stable identities for a reproducible local candidate commit.
            start.Environment["GIT_AUTHOR_NAME"] = start.Environment["GIT_COMMITTER_NAME"] = "Orchestrix";
            start.Environment["GIT_AUTHOR_EMAIL"] = start.Environment["GIT_COMMITTER_EMAIL"] = "candidate@localhost";
            start.Environment["GIT_AUTHOR_DATE"] = start.Environment["GIT_COMMITTER_DATE"] = "2000-01-01T00:00:00Z";
        }
        using var process = Process.Start(start) ?? throw new IOException("Could not open Git.");
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            await process.StandardInput.BaseStream.WriteAsync(input, token);
            process.StandardInput.Close();
            var buffer = new char[8192];
            var output = new StringBuilder();
            int count;
            while ((count = await process.StandardOutput.ReadAsync(buffer.AsMemory(), token)) > 0)
            {
                if (output.Length + count > 8 * 1024 * 1024) return null;
                output.Append(buffer, 0, count);
            }
            await errors;
            await process.WaitForExitAsync(token);
            return process.ExitCode == 0 ? output.ToString() : null;
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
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

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
