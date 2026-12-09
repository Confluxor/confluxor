using System.Runtime.Versioning;
using System.Security.Cryptography;
using Orchestrix.Worker.Management;

[assembly: UnsupportedOSPlatform("windows")]

if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("POSIX credential coordinator fixture.");
const string reader = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const string submitter = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
var submitAuthorization = "Bearer " + submitter;
var root = Directory.CreateTempSubdirectory("diagnostic-marker-epoch-");
var checks = 0;
try
{
    var marker = Path.Combine(root.FullName, "credential-epoch.json");
    var active = """{"version":1,"generation":1,"phase":"active"}"""u8.ToArray();
    File.WriteAllBytes(marker, active);
    var epoch = new CredentialEpochFence(marker, Convert.ToHexString(SHA256.HashData(active)));
    var snapshot = Path.Combine(root.FullName, "tasks-v1.json");
    var first = Guid.NewGuid();
    var pending = Guid.NewGuid();
    var denied = Guid.NewGuid();
    using (var queue = QueueState.OpenHosted(root.FullName, 4, epoch))
    {
        var api = new ManagementApi(queue, new ManagementAccess(reader, submitter)) { Epoch = epoch };
        queue.Start();
        int? Submit(Guid id) =>
            (api.Submit(submitAuthorization, id, 0, hasTransferEncoding: false) as IStatusCodeHttpResult)?.StatusCode;

        Check(Submit(first) == 503 && !File.Exists(snapshot) && queue.Find(first) is null,
            "a hosted marker without its private rotation lease cannot publish an admission");

        using (var rotation = PosixPrivateStorage.OpenLockFile(root.FullName, "rotation.lock"))
        {
            PosixPrivateStorage.Lock(rotation);
            Check(Submit(first) == 503 && !File.Exists(snapshot) && queue.Find(first) is null,
                "the coordinator wins before admission publication even while its marker is still active");
        }

        Check(Submit(first) == 202 && queue.Find(first)?.State == "queued", "a current hosted marker can admit under the shared lease");
        var admission = File.ReadAllBytes(snapshot);
        using (var rotation = PosixPrivateStorage.OpenLockFile(root.FullName, "rotation.lock"))
        {
            PosixPrivateStorage.Lock(rotation);
            queue.ProcessOne(default);
            Check(queue.Find(first)?.State == "queued" && File.ReadAllBytes(snapshot).AsSpan().SequenceEqual(admission),
                "the same pre-publication ordering prevents completion and preserves the exact snapshot");
        }

        queue.ProcessOne(default);
        Check(queue.Find(first)?.State == "completed" && !File.ReadAllBytes(snapshot).AsSpan().SequenceEqual(admission),
            "normal guarded completion persists the queued task");
        Check(Submit(pending) == 202, "a second admitted task is pending when withdrawal begins");
        var prior = File.ReadAllBytes(snapshot);

        using (var rotation = PosixPrivateStorage.OpenLockFile(root.FullName, "rotation.lock"))
        {
            PosixPrivateStorage.Lock(rotation);
            var replacement = Path.Combine(root.FullName, "next-epoch.json");
            File.WriteAllText(replacement, """{"version":1,"generation":2,"phase":"fenced"}""");
            File.Move(replacement, marker, overwrite: true);
        }

        Check(Submit(denied) == 503 && Submit(first) == 503 && queue.Find(denied) is null,
            "withdrawal denies new admission and repeat acknowledgement");
        queue.ProcessOne(default);
        Check(File.ReadAllBytes(snapshot).AsSpan().SequenceEqual(prior) && queue.Find(pending)?.State == "queued",
            "the withdrawn process releases no new durable admission or completion");
    }
    using var reopened = new QueueState(root.FullName, 4);
    Check(reopened.Find(first)?.State == "completed" && reopened.Find(pending)?.State == "queued" && reopened.Find(denied) is null,
        "a new reader observes only the exact pre-withdrawal durable state");
}
finally { root.Delete(recursive: true); }
Console.WriteLine($"Hosted diagnostic marker queue checks: {checks} passed, 0 failed, 0 skipped.");

void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    checks++;
    Console.WriteLine("PASS " + description);
}
