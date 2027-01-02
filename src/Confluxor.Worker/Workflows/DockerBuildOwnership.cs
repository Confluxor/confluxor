using System.Collections.Immutable;
using System.Globalization;
using Confluxor.Worker.Management;
using System.Runtime.Versioning;

namespace Confluxor.Worker.Workflows;

/// <summary>The exclusive lock for the checks of one Build in a private ownership directory.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class DockerCheckReservation : IDisposable
{
    private const string LockFile = ".orchestrix-docker.lock";
    private readonly Microsoft.Win32.SafeHandles.SafeFileHandle handle;

    private DockerCheckReservation(string root, Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        Root = root;
        this.handle = handle;
    }

    internal string Root { get; }

    internal bool Held => !handle.IsClosed;

    /// <summary>Null while another Build holds the lock. An unusable directory or lock file is an error instead.</summary>
    internal static DockerCheckReservation? TryAcquire(string root)
    {
        var handle = Open(root);
        try
        {
            if (PosixPrivateStorage.TryLock(handle)) return new(root, handle);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
        handle.Dispose();
        return null;
    }

    /// <summary>Checks the directory and its lock file without taking the lock.</summary>
    internal static void VerifyLock(string root) => Open(root).Dispose();

    public void Dispose() => handle.Dispose();

    private static Microsoft.Win32.SafeHandles.SafeFileHandle Open(string root)
    {
        using var verified = PosixPrivateStorage.OpenDirectory(root);
        return PosixPrivateStorage.OpenLockFile(root, LockFile);
    }
}

/// <summary>Private launcher state for one trusted engine and durable state directory.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class DockerBuildOwnership : IDisposable
{
    private const string Label = DockerBuildBackend.OwnershipLabel;
    private const string Prefix = "orchestrix-build-";
    private const string RetiredPrefix = ".orchestrix-docker-retired-";
    private static readonly string[] ReceiptFiles =
        ["launcher.lock", "intent", "intent.pending", "container.id", "container.id.pending", "start", "start.pending", "attachment", "attachment.pending"];
    private const UnixFileMode FileModePrivate = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode DirectoryMode = FileModePrivate | UnixFileMode.UserExecute;
    private readonly string root;
    private readonly string engine;
    private readonly Func<ImmutableArray<string>, CancellationToken, Task<string?>> docker;
    private readonly DockerCheckReservation? ownedGate;

    // A caller's reservation stays the caller's to release. Without one, this instance takes the lock for its own lifetime.
    internal DockerBuildOwnership(string root, string engine,
        Func<ImmutableArray<string>, CancellationToken, Task<string?>> docker, DockerCheckReservation? reservation = null)
    {
        this.root = root;
        this.engine = engine;
        this.docker = docker;
        VerifyDirectory(root);
        if (reservation is not null)
        {
            if (reservation.Root != root || !reservation.Held) throw new IOException("The Docker check reservation is not valid here.");
        }
        else ownedGate = DockerCheckReservation.TryAcquire(root) ?? throw new IOException("The checks of another Build are running.");
    }

    internal string Engine => engine;

    public void Dispose() => ownedGate?.Dispose();

    internal static bool ValidEngine(string value) => value.Length is >= 8 and <= 128 &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '_' or '-');

    private static bool Hex(string value, int length) => value.Length == length &&
        value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    internal static bool IsUnavailable(Exception e) => e is IOException or UnauthorizedAccessException or
        OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception;

    internal async Task<bool> ReconcileAsync(CancellationToken token)
    {
        if (!await SameEngineAsync(token)) return false;
        var ready = true;
        foreach (var retired in Directory.EnumerateFileSystemEntries(root, RetiredPrefix + "*"))
        {
            if (!Hex(Path.GetFileName(retired)[RetiredPrefix.Length..], 32)) { ready = false; continue; }
            try { DeleteRetired(retired); }
            catch (IOException) { ready = false; }
        }
        foreach (var path in Directory.EnumerateFileSystemEntries(root, Prefix + "*"))
        {
            try
            {
                VerifyDirectory(path);
                // Pre-upgrade receipts remain owned by the legacy recovery command.
                var nonce = Path.GetFileName(path)[Prefix.Length..];
                if (!Hex(nonce, 32)) { ready = false; continue; }
                using var activity = OpenLock(Path.Combine(path, "launcher.lock"));
                var intent = Read(path, "intent");
                if (intent is null)
                {
                    var files = Directory.EnumerateFileSystemEntries(path).Select(Path.GetFileName);
                    if (files.Any(file => file is not ("launcher.lock" or "intent.pending")))
                    { ready = false; continue; }
                    Retire(path, nonce);
                    continue;
                }
                if (intent.Split('\n') is not [var expectedEngine, var run, var operation] ||
                    expectedEngine != engine || !Hex(run, 32) || !Hex(operation, 64) ||
                    !await RecoverAsync(path, nonce, run, operation, token))
                    ready = false;
            }
            catch (IOException) { ready = false; }
        }
        // A dedicated engine cannot have launcher-owned objects without matching local receipts.
        return ready && await ListAsync("label=" + Label, token) == "";
    }

    internal async Task<int?> RunAsync(Guid run, string operation, string legacyOperation,
        Func<string, string, CancellationToken, Task<string?>> create,
        Func<string, CancellationToken, Task<int?>> start, Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token)
    {
        var resultFile = "docker-result-" + operation;
        if (Read(root, resultFile) is { } prior)
            return ParseOutcome(prior);
        // Older results did not bind workspace or attachment evidence. Their presence
        // prevents an automatic second start, while preserving the original bytes.
        if (Read(root, "docker-result-" + legacyOperation) is not null) return null;
        var nonce = Guid.NewGuid().ToString("N");
        var runId = run.ToString("N");
        var path = Path.Combine(root, Prefix + nonce);
        Directory.CreateDirectory(path, DirectoryMode);
        using var activity = OpenLock(Path.Combine(path, "launcher.lock"));
        Sync(root);
        Write(path, "intent", engine + "\n" + runId + "\n" + operation);
        var recovered = false;
        try
        {
            var identity = await create("orchestrix-check-" + nonce, Owner(nonce, runId, operation), token);
            if (identity is null || !Hex(identity, 64) ||
                await InspectAsync(identity, Owner(nonce, runId, operation), token) is not { State: "created" })
                return null;
            Write(path, "container.id", identity);
            if (!await checkpoint(token) || !await SameEngineAsync(token)) return null;
            token.ThrowIfCancellationRequested();
            Write(path, "start", identity);
            if (await start(identity, token) is { } attachedExit)
                Write(path, "attachment", identity + "\n" + attachedExit.ToString(CultureInfo.InvariantCulture));
            else SaveOutcome(operation, "unknown");
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            // A helper exit can leave either a daemon object or a completed workload.
        }
        finally
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { recovered = await RecoverAsync(path, nonce, runId, operation, deadline.Token); }
            catch (Exception error) when (IsUnavailable(error)) { }
        }
        return recovered && Read(root, resultFile) is { } result ? ParseOutcome(result) : null;
    }

    private async Task<bool> RecoverAsync(string path, string nonce, string run, string operation, CancellationToken token)
    {
        var owner = Owner(nonce, run, operation);
        if (!IsReceiptDirectory(path) || !await SameEngineAsync(token)) return false;
        var recorded = Read(path, "container.id");
        var launched = Read(path, "start");
        var attachment = Read(path, "attachment");
        var prior = Read(root, "docker-result-" + operation);
        int? attachedExit = null;
        if (attachment is not null)
        {
            if (attachment.Split('\n') is not [var attachedId, var exitCode] || attachedId != launched ||
                (attachedExit = ParseOutcome(exitCode)) is null) return false;
        }
        if (recorded is not null && !Hex(recorded, 64) || launched is not null && launched != recorded ||
            prior is not null && prior != "unknown" && ParseOutcome(prior) is null) return false;
        var ids = await ListAsync("label=" + Label + "=" + owner, token);
        if (ids is null) return false;
        if (ids.Length != 0)
        {
            if (!Hex(ids, 64) || recorded is not null && recorded != ids ||
                await InspectAsync(ids, owner, token) is not { } state ||
                launched is null && state.State != "created") return false;
            if (recorded is null)
            {
                Write(path, "container.id", ids);
                recorded = ids;
            }
            if (state.ExitCode is { } exit && exit == attachedExit)
                SaveOutcome(operation, exit.ToString(CultureInfo.InvariantCulture));
            await docker(["container", "rm", "--force", ids], token);
            if (await ListAsync("label=" + Label + "=" + owner, token) != "") return false;
        }
        // Absence before an acknowledged create can race a daemon request still in progress.
        if (recorded is null || await ListAsync("id=" + recorded, token) != "") return false;
        if (launched is not null && Read(root, "docker-result-" + operation) is null)
            SaveOutcome(operation, "unknown");
        Retire(path, nonce);
        return true;
    }

    private static string Owner(string nonce, string run, string operation) => nonce + "-" + run + "-" + operation;

    private async Task<bool> SameEngineAsync(CancellationToken token) =>
        await docker(["info", "--format", "{{.ID}} {{.OSType}}"], token) == engine + " linux";

    private Task<string?> ListAsync(string filter, CancellationToken token) =>
        docker(["container", "ls", "--all", "--no-trunc", "--filter", filter, "--format", "{{.ID}}"], token);

    private async Task<(string State, int? ExitCode)?> InspectAsync(string id, string owner, CancellationToken token)
    {
        const string template = "{{.Id}} {{index .Config.Labels \"org.orchestrix.build.owner\"}} {{.State.Status}} {{.State.ExitCode}} {{.State.OOMKilled}} {{json .State.Error}}";
        var output = await docker(["container", "inspect", "--format", template, id], token);
        if (output?.Split(' ', 6) is not [var actualId, var actualOwner, var state, var code, var oom, var error] ||
            actualId != id || actualOwner != owner) return null;
        return (state, state == "exited" && oom == "false" && error == "\"\"" ? ParseOutcome(code) : null);
    }

    private void SaveOutcome(string operation, string status)
    {
        var file = "docker-result-" + operation;
        if (Read(root, file) is null) Write(root, file, status);
    }

    private static int? ParseOutcome(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var exit) && exit is >= 0 and < 124 ? exit : null;

    private void Retire(string path, string nonce)
    {
        var retired = Path.Combine(root, RetiredPrefix + nonce);
        Directory.Move(path, retired);
        Sync(root);
        DeleteRetired(retired);
    }

    private void DeleteRetired(string retired)
    {
        VerifyDirectory(retired);
        if (!IsReceiptDirectory(retired)) throw new IOException("Unexpected Docker ownership files.");
        foreach (var file in ReceiptFiles)
            File.Delete(Path.Combine(retired, file));
        Directory.Delete(retired);
        Sync(root);
    }

    private static bool IsReceiptDirectory(string path)
    {
        using var directory = PosixPrivateStorage.OpenDirectory(path);
        foreach (var file in Directory.EnumerateFileSystemEntries(path).Select(Path.GetFileName))
        {
            if (file is null || !ReceiptFiles.Contains(file, StringComparer.Ordinal)) return false;
            using var entry = PosixPrivateStorage.OpenReceipt(directory, file);
            if (entry is null) return false;
        }
        return true;
    }

    private static void VerifyDirectory(string path)
    {
        using var verified = PosixPrivateStorage.OpenDirectory(path);
    }

    private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenLock(string path)
    {
        var handle = PosixPrivateStorage.OpenLockFile(Path.GetDirectoryName(path)!, Path.GetFileName(path));
        try { PosixPrivateStorage.Lock(handle); return handle; }
        catch { handle.Dispose(); throw; }
    }

    private static string? Read(string directory, string name)
    {
        using var parent = PosixPrivateStorage.OpenDirectory(directory);
        using var handle = PosixPrivateStorage.OpenReceipt(parent, name);
        if (handle is null) return null;
        using var stream = new FileStream(handle, FileAccess.Read);
        if (stream.Length is <= 0 or > 256) throw new IOException("Invalid Docker ownership receipt.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1 || bytes.Any(value => value > 0x7F))
            throw new IOException("Invalid Docker ownership receipt.");
        return System.Text.Encoding.ASCII.GetString(bytes);
    }

    private static void Write(string directory, string name, string contents)
    {
        var destination = Path.Combine(directory, name);
        var pending = destination + ".pending";
        using var parent = PosixPrivateStorage.OpenDirectory(directory);
        using (var existing = PosixPrivateStorage.OpenReceipt(parent, name + ".pending"))
            if (existing is not null) File.Delete(pending);
        using (var stream = new FileStream(pending, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = FileModePrivate
        }))
        {
            stream.Write(System.Text.Encoding.ASCII.GetBytes(contents));
            stream.Flush(flushToDisk: true);
        }
        File.Move(pending, destination);
        Sync(directory);
    }

    private static void Sync(string directory)
    {
        using var handle = PosixPrivateStorage.OpenDirectory(directory);
        PosixPrivateStorage.Sync(handle);
    }
}
