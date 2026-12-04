using Microsoft.AspNetCore.Http;
using Orchestrix.Worker.Management;

var read = new string('a', 64);
var submit = new string('b', 64);
var reader = "Bearer " + read;
var writer = "Bearer " + submit;
var access = ManagementAccess.Load("stdin", _ => throw new Exception("Unexpected environment lookup."),
    new StringReader(read + "\n" + submit + "\n"));
Expect(200, access.Authorize(reader, submit: false));
Expect(403, access.Authorize(reader, submit: true));
Expect(200, access.Authorize(writer, submit: true));
Expect(401, access.Authorize(writer + "," + writer, submit: false));
Expect(401, access.Authorize(null, submit: false));
Expect(401, access.Authorize("Basic " + submit, submit: true));
var fromEnvironment = ManagementAccess.Load("environment", name => name switch
{
    "ORCHESTRIX_MANAGEMENT_READ_TOKEN" => read,
    "ORCHESTRIX_MANAGEMENT_SUBMIT_TOKEN" => submit,
    _ => throw new Exception("Unexpected environment lookup.")
}, TextReader.Null);
Expect(200, fromEnvironment.Authorize(writer, submit: true));
Reject<InvalidOperationException>(() => ManagementAccess.Load("stdin", _ => null, new StringReader(read)));
Reject<InvalidOperationException>(() => ManagementAccess.Load("unknown", _ => submit, TextReader.Null));
Reject<InvalidOperationException>(() => new ManagementAccess(read, read.ToUpperInvariant()));
Console.WriteLine("PASS credential selection and grants");

if (OperatingSystem.IsWindows())
{
    Console.WriteLine("SKIP queue lifecycle on Windows: no verified private state directory adapter");
    return;
}

var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    // Resolve the system temp directory's canonical parent on macOS.
    if (OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal))
        path = "/private" + path;
    var id = Guid.NewGuid();
    var second = Guid.NewGuid();
    using (var state = new QueueState(path, 2))
    {
        Reject<IOException>(() =>
        {
            using var duplicate = new QueueState(path, 2);
        });
        var api = new ManagementApi(state, access);
        Expect(503, Code(api.Health()));
        Expect(503, Code(api.Submit(writer, id, null, false)));
        state.Start();
        Expect(200, Code(api.Health()));
        Expect(401, Code(api.Status(null, id)));
        Expect(403, Code(api.Submit(reader, id, null, false)));
        Expect(400, Code(api.Submit(writer, id, 1, false)));
        Expect(400, Code(api.Submit(writer, id, null, true)));
        Expect(400, Code(api.Submit(writer, Guid.Empty, null, false)));
        Expect(404, Code(api.Status(reader, id)));
        Expect(202, Code(api.Submit(writer, id, 0, false)));
        Expect(200, Code(api.Submit(writer, id, 0, false)));
        TaskState("queued", api.Status(reader, id));
        state.Stop();
        state.ProcessOne(CancellationToken.None);
        Expect(503, Code(api.Health()));
        Expect(503, Code(api.Submit(writer, second, 0, false)));
        TaskState("queued", api.Status(reader, id));
    }
    Console.WriteLine("PASS management API admission, status and draining");

    using (var state = new QueueState(path, 2))
    {
        var api = new ManagementApi(state, access);
        state.Start();
        TaskState("queued", api.Status(reader, id));
        state.ProcessOne(new CancellationToken(canceled: true));
        TaskState("queued", api.Status(reader, id));
        state.ProcessOne(CancellationToken.None);
        TaskState("completed", api.Status(reader, id));
        Expect(202, Code(api.Submit(writer, second, 0, false)));
        Expect(429, Code(api.Submit(writer, Guid.NewGuid(), 0, false)));
        Expect(200, Code(api.Submit(writer, id, 0, false)));
    }
    using (var restarted = new QueueState(path, 2))
    {
        var api = new ManagementApi(restarted, access);
        TaskState("completed", api.Status(reader, id));
        TaskState("queued", api.Status(reader, second));
    }
    Console.WriteLine("PASS restart, idempotent replay and capacity");

    File.WriteAllText(Path.Combine(path, "tasks-v1.json"), "invalid");
    Reject<System.Text.Json.JsonException>(() => new QueueState(path, 2));
    Console.WriteLine("PASS corrupt snapshot fails closed");

    File.Delete(Path.Combine(path, "tasks-v1.json"));
    using (var state = new QueueState(path, 2))
    {
        var api = new ManagementApi(state, access);
        state.Start();
        Directory.CreateDirectory(Path.Combine(path, "tasks-v1.json"));
        var idForFailedWrite = Guid.NewGuid();
        Expect(503, Code(api.Submit(writer, idForFailedWrite, 0, false)));
        Expect(503, Code(api.Health()));
        Expect(404, Code(api.Status(reader, idForFailedWrite)));
    }
    Console.WriteLine("PASS failed persistence denies admission and readiness");
}
finally
{
    Directory.Delete(path, recursive: true);
}

static int Code(IResult result) =>
    ((IStatusCodeHttpResult)result).StatusCode ?? throw new Exception("Missing response status.");

static void TaskState(string expected, IResult result)
{
    var task = ((IValueHttpResult)result).Value as TaskReceipt;
    if (task?.State != expected) throw new Exception("Unexpected task state.");
}

static void Expect(int expected, int actual)
{
    if (actual != expected) throw new Exception($"Expected {expected}, got {actual}.");
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception("Expected rejection.");
}
