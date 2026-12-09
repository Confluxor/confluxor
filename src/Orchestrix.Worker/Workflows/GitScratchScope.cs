using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
using Orchestrix.Worker.Management;

namespace Orchestrix.Worker.Workflows;

internal sealed record GitOperation(Guid Workspace, Guid Run, string Purpose, string Candidate);

/// <summary>The durable ticket owns one disposable Git metadata tree and every helper that can use it.</summary>
internal sealed class GitScratchScope : IDisposable
{
    private const string ScopePrefix = "work-";
    private const string TicketSuffix = ".owner";
    private const string RetiredSuffix = ".retired";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly IDisposable owner;
    private readonly string root;
    private readonly string ticket;
    private readonly string path;
    private readonly string nonce;
    private int disposed;

    private GitScratchScope(string root, string path, string ticket, string nonce, IDisposable owner)
    {
        this.root = root;
        this.path = path;
        this.ticket = ticket;
        this.nonce = nonce;
        this.owner = owner;
    }

    internal string Metadata => Path.Combine(path, "metadata");

    internal static GitScratchScope Create(string? parent, GitOperation operation, string executable, string source)
    {
        var root = ScratchRoot(parent);
        using var gate = LockRoot(root);
        var nonce = Guid.NewGuid().ToString("N");
        var name = ScopePrefix + nonce;
        var path = Path.Combine(root, name);
        var ticket = path + TicketSuffix;
        if (Exists(path)) throw new IOException("Conflicting Git scratch path.");
        // The ticket precedes directory creation. The platform lock keeps live scopes out of recovery.
        Write(root, name + TicketSuffix, JsonSerializer.Serialize(new string[]
        {
            "git-scratch-v1", nonce, operation.Workspace.ToString("D"), operation.Run.ToString("D"),
            operation.Purpose, operation.Candidate, executable, source
        }, GitScratchJsonContext.Default.StringArray));
        var owner = LockExisting(ticket);
        try
        {
            CreatePrivate(root, name);
            CreatePrivate(path, "metadata");
            Write(path, "ready", nonce + ":" + DirectoryIdentity(path));
            return new(root, path, ticket, nonce, owner);
        }
        catch { owner.Dispose(); throw; }
    }

    internal static bool Reconcile(string? parent, CancellationToken token)
    {
        var root = ScratchRoot(parent);
        using var gate = LockRoot(root);
        var entries = Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        var ready = true;
        foreach (var name in entries)
        {
            token.ThrowIfCancellationRequested();
            if (name == ".lock") continue;
            if (name is null || !name.StartsWith(ScopePrefix, StringComparison.Ordinal)) { ready = false; continue; }
            if (name.EndsWith(TicketSuffix + ".pending", StringComparison.Ordinal))
            {
                var scratch = name[..^(TicketSuffix.Length + ".pending".Length)];
                if (!ValidName(scratch) || entries.Contains(scratch)) { ready = false; continue; }
                ValidateFile(root, name);
                File.Delete(Path.Combine(root, name));
                Sync(root);
                continue;
            }
            if (name.EndsWith(RetiredSuffix, StringComparison.Ordinal))
            {
                var scopeName = name[..^RetiredSuffix.Length];
                if (!ValidName(scopeName)) { ready = false; continue; }
                if (entries.Contains(scopeName + TicketSuffix)) continue;
                if (entries.Contains(scopeName) || !Read(root, name).StartsWith(scopeName[ScopePrefix.Length..] + ":", StringComparison.Ordinal))
                { ready = false; continue; }
                File.Delete(Path.Combine(root, name));
                Sync(root);
                continue;
            }
            if (name.EndsWith(RetiredSuffix + ".pending", StringComparison.Ordinal))
            {
                var scopeName = name[..^(RetiredSuffix.Length + ".pending".Length)];
                if (!ValidName(scopeName) || !entries.Contains(scopeName + TicketSuffix)) ready = false;
                continue;
            }
            if (!name.EndsWith(TicketSuffix, StringComparison.Ordinal))
            {
                if (!ValidName(name) || !entries.Contains(name + TicketSuffix)) ready = false;
                continue;
            }
            var scope = name[..^TicketSuffix.Length];
            if (!ValidName(scope)) { ready = false; continue; }
            var ticket = Path.Combine(root, name);
            try
            {
                using (LockExisting(ticket, out var receipt))
                {
                    if (!ValidTicket(receipt, scope[ScopePrefix.Length..]) ||
                        !Clean(root, scope, token)) { ready = false; continue; }
                }
                RemoveTicket(root, scope, ticket);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            { ready = false; }
        }
        return ready;
    }

    internal string RecordLaunch(ProcessStartInfo start)
    {
        var invocation = Guid.NewGuid().ToString("N");
        Write(path, "launch-" + invocation, JsonSerializer.Serialize(
            start.ArgumentList.Prepend(start.FileName).ToArray(), GitScratchJsonContext.Default.StringArray));
        return invocation;
    }

    internal ProcessStartInfo Supervise(ProcessStartInfo git, string invocation)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var python = Environment.GetEnvironmentVariable("ORCHESTRIX_ENGINEERING_POSIX_PYTHON") ?? "/usr/bin/python3";
        python = PosixPrivateStorage.VerifyTool(python);
        using var source = typeof(GitScratchScope).Assembly.GetManifestResourceStream("Orchestrix.GitSupervisor")
            ?? throw new IOException("The trusted Git supervisor is unavailable.");
        using var reader = new StreamReader(source, Utf8);
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, WorkingDirectory = root
        };
        start.Environment.Clear();
        foreach (var pair in git.Environment) start.Environment.Add(pair.Key, pair.Value);
        foreach (var arg in new[] { "-I", "-S", "-B", "-c", reader.ReadToEnd(),
                     path, ticket, nonce, invocation })
            start.ArgumentList.Add(arg);
        return start;
    }

    internal string JobName(string invocation) => JobName(nonce, invocation);

    private static string JobName(string nonce, string invocation) => @"Global\OrchestrixGit-" + nonce + "-" + invocation;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        using (owner)
        {
            // A timed-out POSIX supervisor can still hold the exact scratch lock. Retain its ticket.
            try { Clean(root, Path.GetFileName(path), CancellationToken.None); }
            catch (IOException) { }
        }
        // Keep ticket retirement under the root gate, including the Windows close-before-delete.
        try
        {
            using var gate = LockRoot(root);
            if (!Exists(path) && Exists(ticket))
            {
                using (LockExisting(ticket)) { }
                RemoveTicket(root, Path.GetFileName(path), ticket);
            }
        }
        catch (IOException) { }
    }

    private static bool Clean(string root, string name, CancellationToken token)
    {
        var path = Path.Combine(root, name);
        var retired = name + RetiredSuffix;
        var nonce = name[ScopePrefix.Length..];
        if (!Exists(path)) return true;
        using var activity = HoldScratch(path);
        if (Exists(Path.Combine(root, retired)))
        {
            if (Read(root, retired) != nonce + ":" + DirectoryIdentity(path)) return false;
        }
        else
        {
            var files = Directory.EnumerateFileSystemEntries(path).Select(Path.GetFileName).ToArray();
            var acknowledged = files.Contains("ready", StringComparer.Ordinal);
            if (acknowledged && Read(path, "ready") != nonce + ":" + DirectoryIdentity(path)) return false;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                if (file == "metadata")
                {
                    if (OperatingSystem.IsWindows()) WindowsManagementStorage.VerifyPrivateTree(Path.Combine(path, file), token);
                    else using (PosixPrivateStorage.OpenDirectory(Path.Combine(path, file), requirePrivate: false)) { }
                    continue;
                }
                if (file == "ready") continue;
                if (file == "ready.pending") { ValidateFile(path, file); continue; }
                if (!acknowledged || file is null || !file.StartsWith("launch-", StringComparison.Ordinal)) return false;
                var pending = file.EndsWith(".pending", StringComparison.Ordinal);
                var invocation = pending ? file[7..^8] : file[7..];
                if (!Hex(invocation)) return false;
                if (pending) { ValidateFile(path, file); continue; }
                if (JsonSerializer.Deserialize(Read(path, file), GitScratchJsonContext.Default.StringArray) is not { Length: > 1 } ||
                    OperatingSystem.IsWindows() && !WindowsTrustedProcess.JobAbsent(JobName(nonce, invocation)))
                    return false;
            }
            var pendingRetirement = retired + ".pending";
            if (Exists(Path.Combine(root, pendingRetirement)))
            {
                ValidateFile(root, pendingRetirement);
                File.Delete(Path.Combine(root, pendingRetirement));
            }
            // A durable tombstone preserves the inactivity decision across interrupted recursive deletion.
            Write(root, retired, nonce + ":" + DirectoryIdentity(path));
        }
        if (OperatingSystem.IsWindows()) activity.Dispose(); // NTFS pin denies deletion until closed.
        Directory.Delete(path, recursive: true);
        Sync(root);
        return true;
    }

    private static string DirectoryIdentity(string path)
    {
        if (OperatingSystem.IsWindows()) return WindowsManagementStorage.DirectoryIdentity(path);
        using var directory = PosixPrivateStorage.OpenDirectory(path);
        return PosixPrivateStorage.Identity(directory);
    }

    private static void RemoveTicket(string root, string scope, string ticket)
    {
        var retired = Path.Combine(root, scope + RetiredSuffix);
        var pending = retired + ".pending";
        if (Exists(pending)) { ValidateFile(root, Path.GetFileName(pending)); File.Delete(pending); }
        if (Exists(retired)) { ValidateFile(root, Path.GetFileName(retired)); File.Delete(retired); }
        File.Delete(ticket);
        Sync(root);
    }

    private static void ValidateFile(string parent, string name)
    {
        if (OperatingSystem.IsWindows())
        {
            using var file = WindowsManagementStorage.OpenPrivateFile(Path.Combine(parent, name));
            return;
        }
        using var directory = PosixPrivateStorage.OpenDirectory(parent);
        using var fileHandle = PosixPrivateStorage.OpenReceipt(directory, name) ??
            throw new IOException("The Git scratch receipt is unavailable.");
    }

    private static IDisposable HoldScratch(string path)
    {
        if (OperatingSystem.IsWindows()) return WindowsManagementStorage.HoldPrivateDirectory(path);
        var handle = PosixPrivateStorage.OpenDirectory(path);
        try { PosixPrivateStorage.Lock(handle); return handle; }
        catch { handle.Dispose(); throw; }
    }

    private static string ScratchRoot(string? parent)
    {
        if (OperatingSystem.IsWindows())
        {
            if (parent is null) throw new IOException("A private Windows Git scratch root is required.");
            return WindowsManagementStorage.EnsurePrivateChildDirectory(parent, "git-scratch-v1");
        }
        if (parent is null)
        {
            parent = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
            if (OperatingSystem.IsMacOS() && (parent == "/tmp" || parent.StartsWith("/var/", StringComparison.Ordinal)))
                parent = "/private" + parent;
            using var temp = PosixPrivateStorage.OpenDirectory(parent, requirePrivate: false);
            return CreatePrivate(parent, "orchestrix-git-v1-" + PosixPrivateStorage.User);
        }
        return CreatePrivate(parent, "git-scratch-v1");
    }

    private static string CreatePrivate(string parent, string name)
    {
        if (OperatingSystem.IsWindows()) return WindowsManagementStorage.EnsurePrivateChildDirectory(parent, name);
        using var directory = PosixPrivateStorage.OpenDirectory(parent, requirePrivate: false);
        var path = Path.Combine(parent, name);
        if (!Exists(path)) Directory.CreateDirectory(path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var child = PosixPrivateStorage.OpenDirectory(path);
        PosixPrivateStorage.Sync(directory);
        return path;
    }

    private static IDisposable LockRoot(string root)
    {
        if (!OperatingSystem.IsWindows())
        {
            var gate = PosixPrivateStorage.OpenLockFile(root, ".lock");
            try
            {
                for (int attempt = 0; attempt < 100; attempt++)
                {
                    if (PosixPrivateStorage.TryLock(gate)) return gate;
                    Thread.Sleep(10);
                }
                throw new IOException("The Git scratch root is active.");
            }
            catch { gate.Dispose(); throw; }
        }
        var lockPath = Path.Combine(root, ".lock");
        if (!Exists(lockPath))
        {
            try { using var created = WindowsManagementStorage.CreatePrivateFile(lockPath); }
            catch (IOException) when (Exists(lockPath)) { }
        }
        for (int attempt = 0; ; attempt++)
        {
            try { return WindowsManagementStorage.OpenPrivateFile(lockPath, exclusive: true); }
            catch (IOException) when (attempt < 99) { Thread.Sleep(10); }
        }
    }

    private static IDisposable LockExisting(string ticket) => LockExisting(ticket, out _);

    private static IDisposable LockExisting(string ticket, out string contents)
    {
        if (OperatingSystem.IsWindows())
        {
            var stream = WindowsManagementStorage.OpenPrivateFile(ticket, exclusive: true);
            try { contents = Contents(stream); return stream; }
            catch { stream.Dispose(); throw; }
        }
        using var parent = PosixPrivateStorage.OpenDirectory(Path.GetDirectoryName(ticket)!);
        var handle = LockPosix(PosixPrivateStorage.OpenReceipt(parent, Path.GetFileName(ticket))
            ?? throw new IOException("Missing Git scratch ticket."));
        // Read through a separate descriptor while the exact lock is held.
        try { contents = Read(Path.GetDirectoryName(ticket)!, Path.GetFileName(ticket)); return handle; }
        catch { handle.Dispose(); throw; }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static SafeFileHandle LockPosix(SafeFileHandle handle)
    {
        try { PosixPrivateStorage.Lock(handle); return handle; }
        catch { handle.Dispose(); throw; }
    }

    private static string Read(string parent, string name)
    {
        var path = Path.Combine(parent, name);
        if (OperatingSystem.IsWindows())
        {
            using var stream = WindowsManagementStorage.OpenPrivateFile(path);
            return Contents(stream);
        }
        using var directory = PosixPrivateStorage.OpenDirectory(parent);
        using var handle = PosixPrivateStorage.OpenReceipt(directory, name) ??
            throw new IOException("Missing Git scratch receipt.");
        using var file = new FileStream(handle, FileAccess.Read);
        return Contents(file);
    }

    private static string Contents(FileStream file)
    {
        if (file.Length is <= 0 or > 131072) throw new IOException("Invalid Git scratch receipt.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new IOException("Git scratch receipt changed during read.");
        return Utf8.GetString(bytes);
    }

    private static void Write(string directory, string name, string contents)
    {
        var pending = Path.Combine(directory, name + ".pending");
        var destination = Path.Combine(directory, name);
        using (var file = OperatingSystem.IsWindows() ? WindowsManagementStorage.CreatePrivateFile(pending) :
            new FileStream(pending, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            }))
        {
            file.Write(Utf8.GetBytes(contents));
            file.Flush(flushToDisk: true);
        }
        if (OperatingSystem.IsWindows()) WindowsManagementStorage.PublishPrivateFile(pending, destination);
        else File.Move(pending, destination);
        Sync(directory);
    }

    private static void Sync(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        using var directory = PosixPrivateStorage.OpenDirectory(path);
        PosixPrivateStorage.Sync(directory);
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

    private static bool ValidName(string name) => name.StartsWith(ScopePrefix, StringComparison.Ordinal) && Hex(name[ScopePrefix.Length..]);
    private static bool Hex(string value) => value.Length == 32 && value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static bool ValidTicket(string value, string nonce) => JsonSerializer.Deserialize(value, GitScratchJsonContext.Default.StringArray) is
        ["git-scratch-v1", var id, var workspace, var run, var purpose, var candidate, var executable, var source] &&
        id == nonce && Guid.TryParseExact(workspace, "D", out _) && Guid.TryParseExact(run, "D", out _) &&
        purpose.Length is > 0 and <= 64 && candidate.Length is > 0 and <= 256 &&
        Path.IsPathFullyQualified(executable) && Path.IsPathFullyQualified(source);
}

[JsonSerializable(typeof(string[]))]
internal partial class GitScratchJsonContext : JsonSerializerContext;
