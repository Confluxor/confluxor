#:project ../src/Orchestrix.Worker/Orchestrix.Worker.csproj

using System.Diagnostics;
using System.Globalization;
using Orchestrix.Worker.Management;

if (OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("Queue benchmark requires the G private Unix state directory adapter.");
    return 2;
}

if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(args[0]))
{
    Console.Error.WriteLine("Pass one existing canonical local scratch directory.");
    return 2;
}

var scratch = new DirectoryInfo(Path.GetFullPath(args[0]));
for (DirectoryInfo? parent = scratch; parent is not null; parent = parent.Parent)
{
    if (!parent.Exists || (parent.Attributes & FileAttributes.ReparsePoint) != 0)
    {
        Console.Error.WriteLine("Scratch path must have existing directories without links.");
        return 2;
    }
}

const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
const int samples = 5;
Console.WriteLine("fixture,capacity,sample,operation,count,p50_ms,p95_ms");
foreach (var capacity in new[] { 32, 256 })
{
    // Sample zero warms the same code paths in a separate disposable directory.
    for (var sample = 0; sample <= samples; sample++)
    {
        var path = Path.Combine(scratch.FullName, "orchestrix-h-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path, privateMode);
        try
        {
            RunSample(path, capacity, sample);
            if (sample == 0)
                CheckRecovery(path, capacity);
        }
        finally
        {
            Directory.Delete(path, recursive: true);
        }
    }
}

return 0;

static void RunSample(string path, int capacity, int sample)
{
    var submit = new double[capacity];
    var drain = new double[capacity - 1];
    var ids = Enumerable.Range(1, capacity).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray();
    Guid completed;
    using (var queue = new QueueState(path, capacity))
    {
        queue.Start();
        for (var i = 0; i < capacity; i++)
        {
            var start = Stopwatch.GetTimestamp();
            var result = queue.Submit(ids[i]);
            submit[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Require(result == 202, "initial admission");
        }

        Require(queue.Submit(new Guid(capacity + 1, 0, 0, new byte[8])) == 429, "full queue");
        queue.ProcessOne(CancellationToken.None);
        completed = ids.Single(id => queue.Find(id)?.State == "completed");
        queue.Stop();
        queue.ProcessOne(CancellationToken.None);
    }

    var pending = ids.Where(id => id != completed).ToArray();
    var restart = Stopwatch.GetTimestamp();
    using (var queue = new QueueState(path, capacity))
    {
        var reopen = Stopwatch.GetElapsedTime(restart).TotalMilliseconds;
        Require(queue.Find(completed)?.State == "completed", "terminal state survives reopen");
        Require(pending.All(id => queue.Find(id)?.State == "queued"), "pending state survives reopen");
        queue.Start();
        Require(queue.Submit(completed) == 200, "full queue accepts exact replay");
        queue.ProcessOne(new CancellationToken(canceled: true));
        Require(pending.All(id => queue.Find(id)?.State == "queued"), "cancelled tick preserves pending work");
        for (var i = 0; i < drain.Length; i++)
        {
            var start = Stopwatch.GetTimestamp();
            queue.ProcessOne(CancellationToken.None);
            drain[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        Require(ids.All(id => queue.Find(id)?.State == "completed"), "drain completes all work");
        if (sample > 0)
        {
            Report(capacity, sample, "submit", submit);
            Report(capacity, sample, "reopen", [reopen]);
            Report(capacity, sample, "drain", drain);
        }
    }
}

static void CheckRecovery(string path, int capacity)
{
    var completed = new Guid(1, 0, 0, new byte[8]);
    using (var queue = new QueueState(path, capacity))
    {
        queue.Start();
        var results = new int[8];
        Parallel.For(0, results.Length, index => results[index] = queue.Submit(completed));
        Require(results.All(status => status == 200), "concurrent replay preserves full queue");
        Require(queue.Find(completed)?.State == "completed", "concurrent replay preserves completion");
    }

    // This is a disposable snapshot. Refuse unreadable state on the next open.
    File.WriteAllText(Path.Combine(path, "tasks-v1.json"), "{");
    try
    {
        using var invalid = new QueueState(path, capacity);
    }
    catch (System.Text.Json.JsonException)
    {
        return;
    }

    throw new InvalidOperationException("Synthetic queue invariant failed: corrupt state was accepted.");
}

static void Report(int capacity, int sample, string operation, double[] measurements)
{
    Array.Sort(measurements);
    var median = measurements[(int)Math.Ceiling(measurements.Length * 0.50) - 1];
    var tail = measurements[(int)Math.Ceiling(measurements.Length * 0.95) - 1];
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"queue-v1,{capacity},{sample},{operation},{measurements.Length},{median:F4},{tail:F4}"));
}

static void Require(bool condition, string invariant)
{
    if (!condition) throw new InvalidOperationException("Synthetic queue invariant failed: " + invariant);
}
