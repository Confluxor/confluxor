using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orchestrix.Worker.Management;

public sealed record TaskReceipt(Guid Id, string State);

internal sealed record QueueObservation(int Version, DateTimeOffset ObservedAtUtc, bool Ready,
    int Capacity, int QueuedChecks, int CompletedChecks);

// One process owns an operator-provisioned local state directory. Each successful
// replacement publishes the entire bounded snapshot before acknowledging a change.
public sealed class QueueState : IDisposable
{
    private readonly object gate = new();
    private readonly FileStream ownership;
    private readonly string snapshot;
    private readonly int capacity;
    private Dictionary<Guid, QueueEntry> tasks;
    private bool ready;
    private bool failed;

    private readonly CredentialEpochFence? epoch;
    private readonly bool requireCoordinatedEpoch;

    public QueueState(string directory, int capacity) : this(directory, capacity, null) { }

    internal static QueueState OpenHosted(string directory, int capacity, CredentialEpochFence? epoch) =>
        new(directory, capacity, epoch, requireCoordinatedEpoch: true);

    internal QueueState(string directory, int capacity, CredentialEpochFence? epoch)
        : this(directory, capacity, epoch, requireCoordinatedEpoch: false) { }

    private QueueState(string directory, int capacity, CredentialEpochFence? epoch, bool requireCoordinatedEpoch)
    {
        this.epoch = epoch;
        this.requireCoordinatedEpoch = requireCoordinatedEpoch;
        if (capacity is < 1 or > 4096 || !Path.IsPathFullyQualified(directory))
            throw new InvalidOperationException("Invalid management state configuration.");
        var root = new DirectoryInfo(Path.GetFullPath(directory));
        for (DirectoryInfo? parent = root; parent is not null; parent = parent.Parent)
            if (!parent.Exists || (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Management state requires a local directory without links.");
        if (OperatingSystem.IsWindows())
            WindowsManagementStorage.VerifyDirectory(root);
        else if (File.GetUnixFileMode(root.FullName) != (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute))
            throw new InvalidOperationException("Management state requires a private Unix directory with mode 0700.");

        var lockPath = Path.Combine(root.FullName, "management.lock");
        snapshot = Path.Combine(root.FullName, "tasks-v1.json");
        RejectSpecialAttributes(lockPath);
        RejectSpecialAttributes(snapshot);
        this.capacity = capacity;
        ownership = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (OperatingSystem.IsWindows()) WindowsManagementStorage.VerifyFile(ownership);
            tasks = Load();
        }
        catch
        {
            ownership.Dispose();
            throw;
        }
    }

    public bool Ready { get { lock (gate) return ready && !failed; } }

    internal QueueObservation Observe()
    {
        lock (gate)
        {
            if (failed) throw new InvalidOperationException("Queue observation is unavailable.");
            var completed = tasks.Values.Count(entry => entry.Complete);
            return new(1, DateTimeOffset.UtcNow, ready, capacity, tasks.Count - completed, completed);
        }
    }

    public void Start()
    {
        lock (gate)
            if (!failed)
                ready = true;
    }

    public void Stop()
    {
        lock (gate)
            ready = false;
    }

    public int Submit(Guid id) => Submit(id, QueueActor.TrustedLocal, null, null);

    internal int Submit(Guid id, QueueActor actor, Guid? deployment, string? policy)
    {
        lock (gate)
        {
            if (!ready || failed || epoch?.Current() == false) return 503;
            if (id == Guid.Empty) return 400;
            if (tasks.ContainsKey(id)) return 200;
            if (tasks.Count >= capacity) return 429;
            return TrySave(new(tasks) { [id] = new(false, actor, deployment, policy, DateTimeOffset.UtcNow, null) })
                ? 202 : 503;
        }
    }

    public TaskReceipt? Find(Guid id)
    {
        lock (gate)
            return tasks.TryGetValue(id, out var entry) ? new(id, entry.Complete ? "completed" : "queued") : null;
    }

    public void ProcessOne(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (!ready || failed || cancellationToken.IsCancellationRequested) return;
            var next = tasks.FirstOrDefault(task => !task.Value.Complete);
            // The only operation is an idempotent queue check. No external dispatch.
            if (next.Key != Guid.Empty)
                TrySave(new(tasks) { [next.Key] = next.Value with { Complete = true, CompletedAt = DateTimeOffset.UtcNow } });
        }
    }

    public void Dispose()
    {
        Stop();
        ownership.Dispose();
    }

    private Dictionary<Guid, QueueEntry> Load()
    {
        if (!File.Exists(snapshot)) return [];
        using var input = File.OpenRead(snapshot);
        if (OperatingSystem.IsWindows()) WindowsManagementStorage.VerifyFile(input);
        if (input.Length > 1024 * 1024)
            throw new InvalidDataException("Management state exceeds its size limit.");
        using var document = JsonDocument.Parse(input, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 5 });
        var root = document.RootElement;
        var entries = root.TryGetProperty("Version", out _)
            ? root.Deserialize(QueueSnapshotJsonContext.Default.QueueSnapshot) is { Version: 2 } saved ? saved.Tasks : null
            : root.Deserialize(QueueSnapshotJsonContext.Default.TaskStates)?.ToDictionary(item => item.Key,
                item => new QueueEntry(item.Value, QueueActor.Historical, null, null, null, null));
        if (entries is null || entries.Count > capacity || entries.ContainsKey(Guid.Empty) ||
            entries.Values.Any(entry => !Enum.IsDefined(entry.Actor) || entry.Deployment == Guid.Empty ||
                entry.Policy is { } policy && (policy.Length != 64 || !policy.All(char.IsAsciiHexDigit)) ||
                entry.Actor != QueueActor.Historical && (entry.RequestedAt is null || entry.Complete != entry.CompletedAt.HasValue)))
            throw new InvalidDataException("Invalid management state.");
        return entries;
    }

    private bool TrySave(Dictionary<Guid, QueueEntry> next)
    {
        IDisposable? lease;
        try
        {
            // The hosted writer must order snapshot publication with the coordinator even
            // when the epoch does not configure a managed listener.
            lease = requireCoordinatedEpoch ? epoch?.HoldActiveEpoch() : epoch?.HoldDiagnosticOperation();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The coordinator may be fencing or holding the exclusive gate.
            return false;
        }
        using (lease) return Publish(next);
    }

    private bool Publish(Dictionary<Guid, QueueEntry> next)
    {
        if (epoch?.Current() == false) return false;
        var temporary = snapshot + "." + Guid.NewGuid().ToString("N");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var output = new FileStream(temporary, options))
            {
                if (OperatingSystem.IsWindows()) WindowsManagementStorage.VerifyFile(output);
                JsonSerializer.Serialize(output, new QueueSnapshot(2, next), QueueSnapshotJsonContext.Default.QueueSnapshot);
                output.Flush(flushToDisk: true);
            }
            if (epoch?.Current() == false)
            {
                File.Delete(temporary);
                return false;
            }
            File.Move(temporary, snapshot, overwrite: true);
            tasks = next;
            return true;
        }
        catch
        {
            failed = true;
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void RejectSpecialAttributes(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new InvalidDataException("Invalid management state file.");
        }
        catch (FileNotFoundException)
        {
            // First startup.
        }
    }
}

internal enum QueueActor { Historical, TrustedLocal, ManagementSubmitter }
internal sealed record QueueEntry([property: JsonPropertyName("c")] bool Complete,
    [property: JsonPropertyName("a")] QueueActor Actor, [property: JsonPropertyName("d")] Guid? Deployment,
    [property: JsonPropertyName("p")] string? Policy, [property: JsonPropertyName("r")] DateTimeOffset? RequestedAt,
    [property: JsonPropertyName("f")] DateTimeOffset? CompletedAt);
internal sealed record QueueSnapshot(int Version, Dictionary<Guid, QueueEntry> Tasks);

[JsonSerializable(typeof(Dictionary<Guid, bool>), TypeInfoPropertyName = "TaskStates")]
[JsonSerializable(typeof(QueueSnapshot))]
internal partial class QueueSnapshotJsonContext : JsonSerializerContext
{
}
