using System.Diagnostics;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Worker.Inference;

if (OperatingSystem.IsWindows()) return 77;
if (args.Length > 0) return await ChildAsync(args);
var custody = Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_CUSTODY")
    ?? throw new InvalidOperationException("A persistent engineering custody root is required.");
var directory = Directory.CreateDirectory(Path.Combine(custody, "dispatch-fixtures-" + Guid.NewGuid().ToString("N")),
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
var passed = 0;
var bytes = Encoding.UTF8.GetBytes("SYNTHETIC PRIVATE REQUEST MUST NEVER BE STORED " + Guid.NewGuid());
var now = DateTimeOffset.UtcNow;
await Case("success consumes exact request once", async () =>
{
    var (sender, clock, id) = Fresh();
    var sends = 0;
    Check(await sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () => true, _ => Task.FromResult(++sends), default) == 1);
    await Denied(() => sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () => true, _ => Task.FromResult(++sends), default));
    Check(sends == 1);
    Check(File.GetUnixFileMode(Permit(id)) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
    Check(File.GetUnixFileMode(Path.Combine(Permit(id), "request.sha256")) == (UnixFileMode.UserRead | UnixFileMode.UserWrite));
    Check(File.ReadAllBytes(Path.Combine(Permit(id), "request.sha256")).SequenceEqual(SHA256.HashData(bytes)));
});
await Case("restart refuses exact replay", async () =>
{
    var (sender, _, id) = Fresh();
    await Send(sender, id);
    await Denied(() => Send(new(directory, new Clock(now)), id));
});
await Case("changed request cannot reclaim consumed dispatch", async () =>
{
    var (sender, _, id) = Fresh();
    await Send(sender, id);
    await Denied(() => sender.SendAsync<int>(id, now.AddMinutes(1), Encoding.UTF8.GetBytes("different"), () => true,
        _ => throw new Exception("changed bytes reached transport"), default));
});
await Case("two instances admit one simultaneous send", async () =>
{
    var id = Guid.NewGuid();
    using var start = new ManualResetEventSlim(false);
    var sends = 0;
    var attempts = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
    {
        start.Wait();
        try { await new ExclusiveProviderDispatch(directory, new Clock(now)).SendAsync<int>(id, now.AddMinutes(1), bytes,
            () => true, _ => Task.FromResult(Interlocked.Increment(ref sends)), default); return true; }
        catch (InvalidOperationException) { return false; }
    })).ToArray();
    start.Set();
    var result = await Task.WhenAll(attempts);
    Check(result.Count(x => x) == 1 && sends == 1);
});
await Case("expired authority before claim sends nothing", async () =>
{
    var (sender, _, id) = Fresh();
    await Denied(() => sender.SendAsync<int>(id, now, bytes, () => true, _ => throw new Exception("expired send"), default));
    Check(!Directory.Exists(Permit(id)));
});
await Case("withdrawal before claim sends nothing", async () =>
{
    var (sender, _, id) = Fresh();
    await Denied(() => sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () => false, _ => throw new Exception("withdrawn send"), default));
    Check(!Directory.Exists(Permit(id)));
});
await Case("deadline drift after durable claim is retained", async () =>
{
    var (sender, clock, id) = Fresh(); var calls = 0;
    await Denied(() => sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () =>
    { if (++calls == 2) { Check(Directory.Exists(Permit(id))); clock.Now = now.AddMinutes(1); } return true; },
        _ => throw new Exception("late send"), default));
    Check(calls == 2 && Directory.Exists(Permit(id)));
    await Denied(() => Send(new(directory, new Clock(now)), id));
});
await Case("withdrawal after durable claim is retained", async () =>
{
    var (sender, _, id) = Fresh(); var calls = 0;
    await Denied(() => sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () => ++calls == 1,
        _ => throw new Exception("withdrawn send"), default));
    Check(calls == 2 && Directory.Exists(Permit(id)));
    await Denied(() => Send(new(directory, new Clock(now)), id));
});
await Case("pre-cancellation does not consume a permit", async () =>
{
    var (sender, _, id) = Fresh(); using var cts = new CancellationTokenSource(); cts.Cancel();
    await Cancelled(() => sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () => true,
        _ => throw new Exception("cancelled send"), cts.Token));
    Check(!Directory.Exists(Permit(id)));
});
await Case("post-claim cancellation retains permit", async () =>
{
    var (sender, _, id) = Fresh(); using var cts = new CancellationTokenSource(); var calls = 0;
    await Cancelled(() => sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () => { if (++calls == 2) cts.Cancel(); return true; },
        _ => throw new Exception("cancelled send"), cts.Token));
    Check(Directory.Exists(Permit(id)));
    await Denied(() => Send(new(directory, new Clock(now)), id));
});
foreach (var asynchronous in new[] { false, true })
await Case(asynchronous ? "uncertain asynchronous transport failure cannot retry" : "synchronous transport failure cannot retry", async () =>
{
    var (sender, _, id) = Fresh(); var sends = 0; var fault = new IOException("synthetic uncertain outcome");
    try
    {
        await sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () => true, _ =>
        { ++sends; if (!asynchronous) throw fault; return Task.FromException<int>(fault); }, default);
        throw new Exception("Expected original transport fault");
    }
    catch (IOException observed) { Check(ReferenceEquals(observed, fault)); }
    await Denied(() => Send(new(directory, new Clock(now)), id));
    Check(sends == 1 && Directory.Exists(Permit(id)));
});
await Case("transport cancellation retains uncertain exposure", async () =>
{
    var (sender, _, id) = Fresh(); using var cts = new CancellationTokenSource();
    await Cancelled(() => sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () => true, token =>
    { Check(token == cts.Token); cts.Cancel(); return Task.FromCanceled<int>(token); }, cts.Token));
    await Denied(() => Send(new(directory, new Clock(now)), id));
});
await Case("multi-process race performs one physical fixture send", async () =>
{
    var id = Guid.NewGuid();
    var children = Enumerable.Range(0, 6).Select(_ => StartChild("race", directory, id)).ToArray();
    await WaitUntil(() => Directory.GetFiles(directory, id.ToString("N") + ".ready.*").Length == children.Length);
    File.WriteAllText(Path.Combine(directory, id.ToString("N") + ".go"), "ready");
    var exits = await Task.WhenAll(children.Select(Exit));
    Check(exits.Count(x => x == 0) == 1 && exits.Count(x => x == 19) == children.Length - 1);
    Check(File.ReadAllLines(Path.Combine(directory, id.ToString("N") + ".sends")).Length == 1);
});
await Case("process death after consumption cannot redispatch", async () =>
{
    var id = Guid.NewGuid();
    Check(await Exit(StartChild("crash", directory, id)) == 23);
    Check(Directory.Exists(Permit(id)));
    Check(await Exit(StartChild("retry", directory, id)) == 19);
    Check(!File.Exists(Path.Combine(directory, id.ToString("N") + ".sends")));
});
await Case("retained claims contain no prompt text", () =>
{
    foreach (var permit in Directory.GetDirectories(directory, "*.inference-permit"))
    { var content = File.ReadAllBytes(Path.Combine(permit, "request.sha256")); Check(content.Length == 32 && !Encoding.UTF8.GetString(content).Contains("SYNTHETIC PRIVATE")); }
    return Task.CompletedTask;
});
await Case("incomplete durable claim remains blocked after restart", async () =>
{
    var id = Guid.NewGuid();
    Directory.CreateDirectory(Permit(id), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    await Denied(() => Send(new(directory, new Clock(now)), id));
    Check(Directory.Exists(Permit(id)) && !File.Exists(Path.Combine(Permit(id), "request.sha256")));
});
await Case("private claim directory cannot be replaced by a symlink", async () =>
{
    var id = Guid.NewGuid();
    var target = Directory.CreateDirectory(Path.Combine(directory, "synthetic-target"),
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
    Directory.CreateSymbolicLink(Permit(id), target);
    await Denied(() => Send(new(directory, new Clock(now)), id));
    Check(!Directory.EnumerateFileSystemEntries(target).Any());
});
await Case("count and inference have distinct durable single-use permits", async () =>
{
    var (sender, _, id) = Fresh(); var counts = 0; var sends = 0;
    Check(await sender.SendCountAsync(id, now.AddMinutes(1), bytes, () => true, _ => Task.FromResult(++counts), default) == 1);
    await Denied(() => new ExclusiveProviderDispatch(directory, new Clock(now)).SendCountAsync(id, now.AddMinutes(1), bytes,
        () => true, _ => Task.FromResult(++counts), default));
    Check(await sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () => true, _ => Task.FromResult(++sends), default) == 1);
    Check(counts == 1 && sends == 1);
});
await Case("quiesced permit archive restores the original replay fence", async () =>
{
    const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    var original = Directory.CreateDirectory(Path.Combine(directory, "archive-source"), privateDirectory).FullName;
    var restored = Directory.CreateDirectory(Path.Combine(directory, "archive-restored"), privateDirectory).FullName;
    var id = Guid.NewGuid();
    Check(await Exit(StartChild("crash", original, id)) == 23);
    var archive = Path.Combine(directory, "permit-cutoff.tar");
    TarFile.CreateFromDirectory(original, archive, includeBaseDirectory: false);
    TarFile.ExtractToDirectory(archive, restored, overwriteFiles: false);
    string RelativeDigest() => Path.Combine($"{id:N}.inference-permit", "request.sha256");
    Check(File.ReadAllBytes(Path.Combine(original, RelativeDigest()))
        .SequenceEqual(File.ReadAllBytes(Path.Combine(restored, RelativeDigest()))));
    Check(await Exit(StartChild("retry", restored, id)) == 19);
    Check(!File.Exists(Path.Combine(restored, id.ToString("N") + ".sends")));
});
Console.WriteLine($"PASS V09.1 exclusive provider dispatch ({passed} checks)");
return 0;

(string Path, string Go, string Sends) ChildPaths(string root, Guid id) =>
    (Path.Combine(root, id.ToString("N") + ".ready." + Environment.ProcessId),
     Path.Combine(root, id.ToString("N") + ".go"), Path.Combine(root, id.ToString("N") + ".sends"));
async Task<int> ChildAsync(string[] childArgs)
{
    var mode = childArgs[0]; var root = childArgs[1]; var id = Guid.Parse(childArgs[2]);
    var paths = ChildPaths(root, id);
    if (mode == "race") { File.WriteAllText(paths.Path, "ready"); await WaitUntil(() => File.Exists(paths.Go)); }
    try
    {
        return await new ExclusiveProviderDispatch(root, TimeProvider.System).SendAsync<int>(id, DateTimeOffset.UtcNow.AddSeconds(30),
            Encoding.UTF8.GetBytes("synthetic child request"), () => true, _ =>
            { if (mode == "crash") Environment.Exit(23); File.AppendAllText(paths.Sends, "send\n"); return Task.FromResult(0); }, default);
    }
    catch (InvalidOperationException) { return 19; }
}
Process StartChild(string mode, string root, Guid id)
{
    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
        start.ArgumentList.Add(typeof(Clock).Assembly.Location);
    start.ArgumentList.Add(mode); start.ArgumentList.Add(root); start.ArgumentList.Add(id.ToString("D"));
    return Process.Start(start) ?? throw new Exception("Could not start fixture process");
}
async Task<int> Exit(Process process)
{
    using (process) { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); return process.ExitCode; }
}
async Task WaitUntil(Func<bool> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    while (!condition()) await Task.Delay(10, timeout.Token);
}
(ExclusiveProviderDispatch, Clock, Guid) Fresh() { var clock = new Clock(now); return (new(directory, clock), clock, Guid.NewGuid()); }
string Permit(Guid id) => Path.Combine(directory, id.ToString("N") + ".inference-permit");
Task<int> Send(ExclusiveProviderDispatch sender, Guid id) => sender.SendAsync<int>(id, now.AddMinutes(1), bytes, () => true, _ => Task.FromResult(1), default);
async Task Case(string name, Func<Task> body) { await body(); ++passed; Console.WriteLine("PASS " + name); }
static void Check(bool value) { if (!value) throw new Exception("Exclusive dispatch invariant failed"); }
static async Task Denied(Func<Task> body) { try { await body(); } catch (InvalidOperationException) { return; } throw new Exception("Expected dispatch refusal"); }
static async Task Cancelled(Func<Task> body) { try { await body(); } catch (OperationCanceledException) { return; } throw new Exception("Expected cancellation"); }
sealed class Clock(DateTimeOffset now) : TimeProvider { public DateTimeOffset Now { get; set; } = now; public override DateTimeOffset GetUtcNow() => Now; }
