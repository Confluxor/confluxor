using System.Security.AccessControl;
using System.Security.Principal;
using Orchestrix.Worker.Management;

if (!OperatingSystem.IsWindows() || args.Length != 1 || !Path.IsPathFullyQualified(args[0]))
{
    Console.Error.WriteLine("A designated private local Windows test directory is required.");
    return 2;
}

// Only create data below the pre-provisioned disposable service directory.
var parent = new DirectoryInfo(args[0]);
if (!parent.Exists || parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) return 2;
var directory = parent.CreateSubdirectory("v06-queue-" + Guid.NewGuid().ToString("N"));
try
{
    var id = Guid.NewGuid();
    using (var queue = new QueueState(directory.FullName, 2))
    {
        queue.Start();
        if (queue.Submit(id) != 202) return 1;
        queue.Stop();
        if (queue.Submit(Guid.NewGuid()) != 503) return 1;
    }
    using (var queue = new QueueState(directory.FullName, 2))
    {
        queue.Start();
        if (queue.Find(id)?.State != "queued") return 1;
        queue.ProcessOne(default);
        if (queue.Find(id)?.State != "completed") return 1;
    }
    // A readable snapshot must be rejected even under the private parent.
    var state = new FileInfo(Path.Combine(directory.FullName, "tasks-v1.json"));
    var original = state.GetAccessControl();
    var exposed = state.GetAccessControl();
    exposed.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
        FileSystemRights.Read, AccessControlType.Allow));
    state.SetAccessControl(exposed);
    try
    {
        using var unsafeState = new QueueState(directory.FullName, 2);
        return 1;
    }
    catch (InvalidOperationException) { }
    finally { state.SetAccessControl(original); }
    Console.WriteLine("Windows state checks: 3 passed, 0 failed, 0 skipped.");
    return 0;
}
finally
{
    foreach (var path in new[] { "management.lock", "tasks-v1.json" }) File.Delete(Path.Combine(directory.FullName, path));
    directory.Delete();
}
