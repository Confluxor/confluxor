using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Orchestrix.Worker.Workflows;

/// <summary>Private launcher state for one trusted engine and durable state directory.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class DockerBuildOwnership : IDisposable
{
    private const string Label = DockerBuildBackend.OwnershipLabel;
    private const string Prefix = "orchestrix-build-";
    private const string RetiredPrefix = ".orchestrix-docker-retired-";
    private static readonly string[] ReceiptFiles =
        ["launcher.lock", "intent", "intent.pending", "container.id", "container.id.pending", "start", "start.pending"];
    private const UnixFileMode FileModePrivate = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode DirectoryMode = FileModePrivate | UnixFileMode.UserExecute;
    private readonly string root;
    private readonly string engine;
    private readonly Func<ImmutableArray<string>, CancellationToken, Task<string?>> docker;
    private readonly FileStream gate;

    internal DockerBuildOwnership(string root, string engine,
        Func<ImmutableArray<string>, CancellationToken, Task<string?>> docker)
    {
        this.root = root;
        this.engine = engine;
        this.docker = docker;
        VerifyDirectory(root);
        gate = OpenLock(Path.Combine(root, ".orchestrix-docker.lock"));
    }

    internal string Engine => engine;

    public void Dispose() => gate.Dispose();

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

    internal async Task<int?> RunAsync(Guid run, string operation,
        Func<string, string, CancellationToken, Task<string?>> create,
        Func<string, CancellationToken, Task<bool>> start, Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token)
    {
        var resultFile = "docker-result-" + operation;
        if (Read(root, resultFile) is { } prior)
            return ParseOutcome(prior);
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
            if (!await start(identity, token))
                SaveOutcome(operation, "unknown");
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
        if (recorded is not null && !Hex(recorded, 64) || launched is not null && launched != recorded) return false;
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
            if (launched is not null && state.ExitCode is { } exit)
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

    private static bool IsReceiptDirectory(string path) =>
        Directory.EnumerateFileSystemEntries(path).All(file =>
            ReceiptFiles.Contains(Path.GetFileName(file), StringComparer.Ordinal) &&
            (File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0);

    private static void VerifyDirectory(string path)
    {
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            if (!directory.Exists || directory.LinkTarget is not null)
                throw new IOException("Docker ownership directory is unavailable.");
            var mode = File.GetUnixFileMode(directory.FullName);
            if (directory.FullName == path ? mode != DirectoryMode :
                (mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0 && (mode & UnixFileMode.StickyBit) == 0)
                throw new IOException("Docker ownership directory is not private.");
        }
    }

    private static FileStream OpenLock(string path)
    {
        if (new FileInfo(path).LinkTarget is not null) throw new IOException("Redirected Docker ownership lock.");
        var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None,
            UnixCreateMode = FileModePrivate
        });
        if (File.GetUnixFileMode(stream.SafeFileHandle) == FileModePrivate) return stream;
        stream.Dispose();
        throw new IOException("Docker ownership lock is not private.");
    }

    private static string? Read(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        if (new FileInfo(path).LinkTarget is not null) throw new IOException("Redirected Docker ownership receipt.");
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > 256 || File.GetUnixFileMode(stream.SafeFileHandle) != FileModePrivate)
                throw new IOException("Invalid Docker ownership receipt.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException) { return null; }
    }

    private static void Write(string directory, string name, string contents)
    {
        var destination = Path.Combine(directory, name);
        var pending = destination + ".pending";
        File.Delete(pending);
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
        var descriptor = Open(directory, 0);
        if (descriptor < 0) throw new IOException("Could not open Docker ownership directory for sync.");
        try
        {
            if (Fsync(descriptor) != 0) throw new IOException("Could not sync Docker ownership directory.");
        }
        finally { Close(descriptor); }
    }

    [DllImport("libc", EntryPoint = "open")] private static extern int Open(string path, int flags);
    [DllImport("libc", EntryPoint = "fsync")] private static extern int Fsync(int descriptor);
    [DllImport("libc", EntryPoint = "close")] private static extern int Close(int descriptor);
}
