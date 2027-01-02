using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;

[assembly: System.Runtime.Versioning.UnsupportedOSPlatform("windows")]

// Offline checks of the credential guard's front door. They use real private sockets and the real user ID that the
// kernel reports. No credential, provider or administrator right is involved.
if (OperatingSystem.IsWindows() || PosixPrivateStorage.User == 0 || args.Length is not (1 or 2))
    throw new InvalidOperationException("Run as a non-root macOS or Linux user with an empty fixture directory.");
if (args is [_, "exit"]) return await ExitChecks.Run(args[0]);
if (args is [_, "sign-in"]) return await SignInChecks.Run(args[0]);
if (args is [_, "model"]) return await ModelChecks.Run(args[0]);
if (args is [_, "portal"]) return await PortalChecks.Run(args[0]);
if (args is [_, "proof"]) return await ProofChecks.Run(args[0]);
if (args is [_, "new-sign-in"]) return await NewSignInChecks.Run(args[0]);
if (args is [_, "lists"]) return await ListChecks.Run(args[0]);

const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
const UnixFileMode Visible = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
var fixture = Path.GetFullPath(args[0]);
var me = PosixPrivateStorage.User;
var asOwner = new GuardCallers(me, me + 1, me + 2);
var asSender = new GuardCallers(me + 1, me, me + 2);
var asStranger = new GuardCallers(me + 1, me + 2, me + 3);
int passed = 0, failed = 0, folders = 0;

GuardOperation[] ownerOperations = [GuardOperation.Announce, GuardOperation.Renew, GuardOperation.SignIn, GuardOperation.Status, GuardOperation.SignOut,
    GuardOperation.Cancel, GuardOperation.Confirm, GuardOperation.Challenge, GuardOperation.Approve, GuardOperation.Decline];
GuardOperation[] senderOperations = [GuardOperation.Token, GuardOperation.Connect];

// Messages
await Check("every operation has one fixed name", () =>
{
    foreach (var (name, operation) in new[] { ("announce", GuardOperation.Announce), ("renew", GuardOperation.Renew), ("token", GuardOperation.Token),
        ("connect", GuardOperation.Connect), ("sign-in", GuardOperation.SignIn), ("status", GuardOperation.Status),
        ("sign-out", GuardOperation.SignOut), ("cancel", GuardOperation.Cancel), ("confirm", GuardOperation.Confirm),
        ("challenge", GuardOperation.Challenge), ("approve", GuardOperation.Approve), ("decline", GuardOperation.Decline) })
    {
        var read = GuardMessages.ReadRequest(Bytes($$"""{"version":1,"provider":"chatgpt","operation":"{{name}}"}"""));
        Require(read is { Provider: "chatgpt", Details: null } && read.Operation == operation, name);
        Require(GuardMessages.ReadRequest(GuardMessages.Write(read!)) == read, name + " round trip");
    }
});
await Check("a request may carry one object of details", () =>
{
    var read = GuardMessages.ReadRequest(Bytes("""{"version":1,"provider":"chatgpt","operation":"renew","details":{"a":"b"}}"""));
    Require(read?.Details?.GetProperty("a").GetString() == "b", "details");
});
foreach (var (reason, message) in new[]
{
    ("another version", """{"version":2,"provider":"chatgpt","operation":"status"}"""),
    ("no version", """{"provider":"chatgpt","operation":"status"}"""),
    ("no provider", """{"version":1,"operation":"status"}"""),
    ("another provider", """{"version":1,"provider":"other","operation":"status"}"""),
    ("no operation", """{"version":1,"provider":"chatgpt"}"""),
    ("an empty operation", """{"version":1,"provider":"chatgpt","operation":null}"""),
    ("an unknown operation", """{"version":1,"provider":"chatgpt","operation":"export"}"""),
    ("an operation number", """{"version":1,"provider":"chatgpt","operation":1}"""),
    ("an operation in another case", """{"version":1,"provider":"chatgpt","operation":"Status"}"""),
    ("a field name in another case", """{"version":1,"provider":"chatgpt","Operation":"status"}"""),
    ("an extra field", """{"version":1,"provider":"chatgpt","operation":"status","user":0}"""),
    ("a repeated field", """{"version":1,"provider":"chatgpt","operation":"status","operation":"token"}"""),
    ("a repeated field in the details", """{"version":1,"provider":"chatgpt","operation":"status","details":{"a":1,"a":2}}"""),
    ("details that are not an object", """{"version":1,"provider":"chatgpt","operation":"status","details":"x"}"""),
    ("a list", """[{"version":1,"provider":"chatgpt","operation":"status"}]"""),
    ("text after the message", """{"version":1,"provider":"chatgpt","operation":"status"} {}"""),
    ("a comment", """{"version":1,/* */"provider":"chatgpt","operation":"status"}"""),
    ("deep nesting", """{"version":1,"provider":"chatgpt","operation":"status","details":{"a":[[[[[[[[[[1]]]]]]]]]]}}"""),
    ("empty text", ""), ("null", "null"), ("not JSON", "status")
})
    await Check("a request is refused with " + reason, () => Require(GuardMessages.ReadRequest(Bytes(message)) is null, "accepted"));
await Check("a request is refused with invalid UTF-8", () =>
{
    var message = Bytes("""{"version":1,"provider":"chatgpt","operation":"status","details":{"a":"?"}}""");
    message[Array.LastIndexOf(message, (byte)'?')] = 0xFF;
    Require(GuardMessages.ReadRequest(message) is null, "accepted");
});
await Check("details that are null are refused in a request and in a reply", () =>
{
    Require(GuardMessages.ReadRequest(Bytes("""{"version":1,"provider":"chatgpt","operation":"status","details":null}""")) is null, "request");
    Require(GuardMessages.ReadReply(Bytes("""{"version":1,"details":null}""")) is null, "reply");
    Require(GuardMessages.ReadReply(Bytes("""{"version":1,"refused":"busy","details":null}""")) is null, "refusal");
});
await Check("a request or reply that is too large is refused", () =>
{
    foreach (var (size, accepted) in new[] { (GuardMessages.MaximumBytes, true), (GuardMessages.MaximumBytes + 1, false) })
        Require(GuardMessages.ReadRequest(Bytes("""{"version":1,"provider":"chatgpt","operation":"status"}""".PadRight(size))) is not null == accepted &&
            GuardMessages.ReadReply(Bytes("""{"version":1}""".PadRight(size))) is not null == accepted, "size " + size);
});

// Who may ask for what
await Check("the owner may ask only for announce, renew, sign-in, status and sign-out", () =>
{
    foreach (var operation in Enum.GetValues<GuardOperation>())
        Require(GuardCallers.MayAsk(GuardCaller.Owner, operation) == ownerOperations.Contains(operation), operation.ToString());
});
await Check("the sender may ask only for token and connect", () =>
{
    foreach (var operation in Enum.GetValues<GuardOperation>())
        Require(GuardCallers.MayAsk(GuardCaller.Sender, operation) == senderOperations.Contains(operation), operation.ToString());
});
await Check("owner, sender and guard must be three different accounts and none may be root", () =>
{
    Require(new GuardCallers(501, 498, 499).Valid, "three accounts");
    foreach (var wrong in new GuardCallers[] { new(501, 501, 499), new(501, 498, 498), new(501, 498, 501),
        new(0, 498, 499), new(501, 0, 499), new(501, 498, 0) })
        Require(!wrong.Valid, wrong.ToString());
});
await Check("only the owner and the sender are recognised", () =>
{
    var callers = new GuardCallers(501, 498, 499);
    Require(callers.Identify(501) == GuardCaller.Owner && callers.Identify(498) == GuardCaller.Sender, "known");
    foreach (var stranger in new uint[] { 0, 499, 500, 502, uint.MaxValue }) Require(callers.Identify(stranger) is null, stranger.ToString());
});
await Check("a busy owner account cannot use up the sender's places", () =>
{
    var slots = new CallerSlots(2);
    Require(slots.TryEnter(GuardCaller.Owner) && slots.TryEnter(GuardCaller.Owner) && !slots.TryEnter(GuardCaller.Owner), "owner limit");
    Require(slots.TryEnter(GuardCaller.Sender), "sender still served");
    slots.Leave(GuardCaller.Owner);
    Require(slots.TryEnter(GuardCaller.Owner), "a freed place is reused");
});

// The private socket
await Check("the owner's request reaches its handler and the answer comes back", async () =>
{
    GuardRequest? seen = null;
    await using var door = Door(asOwner, out var socket, (request, _) =>
    {
        seen = request;
        return Task.FromResult(GuardReply.Done(JsonSerializer.SerializeToElement(new { ok = "yes" })));
    });
    var reply = await Ask(socket, GuardOperation.Status);
    Require(reply is { Refusal: null } && reply.Details?.GetProperty("ok").GetString() == "yes", "reply");
    Require(seen?.Operation == GuardOperation.Status, "handler");
});
foreach (var (who, callers, allowed) in new[] { ("owner", asOwner, ownerOperations), ("sender", asSender, senderOperations) })
    await Check($"over the socket, the {who} gets only its own operations", async () =>
    {
        var handled = new List<GuardOperation>();
        await using var door = Door(callers, out var socket, (request, _) =>
        {
            lock (handled) handled.Add(request.Operation);
            return Task.FromResult(GuardReply.Done());
        });
        foreach (var operation in Enum.GetValues<GuardOperation>())
        {
            var reply = await Ask(socket, operation);
            Require(reply is not null && reply.Refusal == (allowed.Contains(operation) ? null : GuardRefusal.NotPermitted), operation.ToString());
        }
        Require(handled.Order().SequenceEqual(allowed.Order()), "a refused operation reached its handler");
    });
await Check("any other account is disconnected without an answer", async () =>
{
    var handled = 0;
    await using var door = Door(asStranger, out var socket, (_, _) => { handled++; return Task.FromResult(GuardReply.Done()); });
    foreach (var operation in Enum.GetValues<GuardOperation>())
        Require(await Ask(socket, operation) is null, operation.ToString());
    Require(handled == 0, "a handler ran");
});
await Check("an operation that is not built yet is unavailable", async () =>
{
    await using var door = GuardFrontDoor.Open(Folder(out var socket), asOwner, new Dictionary<GuardOperation, GuardHandler>());
    foreach (var operation in ownerOperations)
        Require((await Ask(socket, operation))?.Refusal == GuardRefusal.Unavailable, operation.ToString());
});
await Check("a failing handler reveals nothing and the guard keeps working", async () =>
{
    var first = true;
    await using var door = Door(asOwner, out var socket, (_, _) =>
    {
        if (!first) return Task.FromResult(GuardReply.Done());
        first = false;
        throw new InvalidOperationException("private-detail");
    });
    var raw = await Exchange(socket, Frame(GuardMessages.Write(new GuardRequest("chatgpt", GuardOperation.Status))));
    Require(raw is not null && !Encoding.UTF8.GetString(raw).Contains("private-detail"), "detail");
    Require(GuardMessages.ReadReply(raw)?.Refusal == GuardRefusal.Unavailable, "refusal");
    Require(await Ask(socket, GuardOperation.Status) is { Refusal: null }, "next request");
});
foreach (var (who, callers) in new[] { ("owner", asOwner), ("sender", asSender) })
    await Check($"a wrong message from the {who} is refused before any handler", async () =>
    {
        var handled = 0;
        await using var door = Door(callers, out var socket, (_, _) => { handled++; return Task.FromResult(GuardReply.Done()); });
        var oversized = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(oversized, GuardMessages.MaximumBytes + 1);
        foreach (var frame in new[] { Frame(Bytes("{}")), new byte[4], oversized, [0xFF, 0xFF, 0xFF, 0xFF] })
            Require(GuardMessages.ReadReply(await Exchange(socket, frame) ?? [])?.Refusal == GuardRefusal.InvalidRequest, "refusal");
        Require(handled == 0, "a handler ran");
    });
await Check("the largest allowed message is accepted", async () =>
{
    await using var door = Door(asOwner, out var socket, (_, _) => Task.FromResult(GuardReply.Done()));
    var message = Bytes("""{"version":1,"provider":"chatgpt","operation":"status"}""".PadRight(GuardMessages.MaximumBytes));
    Require(GuardMessages.ReadReply(await Exchange(socket, Frame(message)) ?? []) is { Refusal: null }, "refused");
});
await Check("a caller that does not read its answer loses its place in time", async () =>
{
    var answers = 0;
    await using var door = GuardFrontDoor.Open(Folder(out var socket), asOwner,
        new Dictionary<GuardOperation, GuardHandler> { [GuardOperation.Status] = (_, _) =>
            Task.FromResult(Interlocked.Increment(ref answers) <= GuardFrontDoor.ConnectionsPerCaller ? Huge() : GuardReply.Done()) },
        TimeSpan.FromMilliseconds(300));
    var silent = new List<Socket>();
    for (var i = 0; i < GuardFrontDoor.ConnectionsPerCaller; i++) silent.Add(await AskWithoutReading(socket));
    for (var attempt = 0; attempt < 200 && answers < GuardFrontDoor.ConnectionsPerCaller; attempt++) await Task.Delay(20);
    GuardReply? next = null;
    for (var attempt = 0; attempt < 100 && next is not { Refusal: null }; attempt++, await Task.Delay(50)) next = await Ask(socket, GuardOperation.Status);
    foreach (var connection in silent) connection.Dispose();
    Require(next is { Refusal: null }, "the places were not freed");
});
await Check("a caller that does not read its answer cannot hold up a stop", async () =>
{
    var answered = false;
    var door = GuardFrontDoor.Open(Folder(out var socket), asOwner,
        new Dictionary<GuardOperation, GuardHandler> { [GuardOperation.Status] = (_, _) => { answered = true; return Task.FromResult(Huge()); } },
        TimeSpan.FromSeconds(30));
    using var silent = await AskWithoutReading(socket);
    for (var attempt = 0; attempt < 200 && !answered; attempt++) await Task.Delay(20);
    await door.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
});
await Check("a caller that stops halfway is disconnected in time", async () =>
{
    await using var door = GuardFrontDoor.Open(Folder(out var socket), asOwner,
        new Dictionary<GuardOperation, GuardHandler> { [GuardOperation.Status] = (_, _) => Task.FromResult(GuardReply.Done()) },
        TimeSpan.FromMilliseconds(300));
    foreach (var partial in new byte[][] { [], [0, 0], [0, 0, 0, 90, (byte)'{'] })
    {
        var timer = Stopwatch.StartNew();
        Require(await Exchange(socket, partial, finish: false) is null, "answered");
        Require(timer.Elapsed < TimeSpan.FromSeconds(5), "took " + timer.Elapsed);
    }
    Require(await Ask(socket, GuardOperation.Status) is { Refusal: null }, "next request");
});
await Check("too many requests at once are told to wait and later ones are served", async () =>
{
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var running = new CountdownEvent(GuardFrontDoor.ConnectionsPerCaller);
    await using var door = Door(asOwner, out var socket, async (_, _) =>
    {
        if (!running.IsSet) running.Signal();
        await release.Task;
        return GuardReply.Done();
    });
    var waiting = Enumerable.Range(0, GuardFrontDoor.ConnectionsPerCaller).Select(_ => Ask(socket, GuardOperation.Status)).ToArray();
    Require(await Task.Run(() => running.Wait(TimeSpan.FromSeconds(10))), "requests did not start");
    Require((await Ask(socket, GuardOperation.Status))?.Refusal == GuardRefusal.Busy, "no limit");
    release.SetResult();
    Require((await Task.WhenAll(waiting)).All(reply => reply is { Refusal: null }), "a waiting request was lost");
    GuardReply? next = null;
    for (var attempt = 0; attempt < 50 && next is not { Refusal: null }; attempt++, await Task.Delay(20))
        next = await Ask(socket, GuardOperation.Status);
    Require(next is { Refusal: null }, "the places were not freed");
});
await Check("stopping the guard cancels running requests and removes the socket", async () =>
{
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var cancelled = false;
    var door = Door(asOwner, out var socket, async (_, token) =>
    {
        started.SetResult();
        try { await Task.Delay(Timeout.Infinite, token); }
        catch (OperationCanceledException) { cancelled = true; throw; }
        return GuardReply.Done();
    });
    var request = Ask(socket, GuardOperation.Status);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
    await door.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    Require(await request is null or { Refusal: GuardRefusal.Unavailable }, "answered as done");
    Require(cancelled && !File.Exists(socket), "still present");
});

// The socket's folder
await Check("a socket left by a stopped guard is replaced", async () =>
{
    var folder = Folder(out var path);
    using (var old = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
    {
        // A clean close removes the file. Moving it aside meanwhile leaves it behind, as a killed program would.
        old.Bind(new UnixDomainSocketEndPoint(path));
        File.Move(path, path + ".kept");
    }
    File.Move(path + ".kept", path);
    Require(File.Exists(path), "fixture");
    await using var door = GuardFrontDoor.Open(folder, asOwner, new Dictionary<GuardOperation, GuardHandler>());
    Require((await Ask(path, GuardOperation.Status))?.Refusal == GuardRefusal.Unavailable, "not served");
});
await Check("a second guard cannot take over the folder", async () =>
{
    var folder = Folder(out var socket);
    await using var door = GuardFrontDoor.Open(folder, asOwner, new Dictionary<GuardOperation, GuardHandler>());
    Refused(() => GuardFrontDoor.Open(folder, asOwner, new Dictionary<GuardOperation, GuardHandler>()));
    Require((await Ask(socket, GuardOperation.Status))?.Refusal == GuardRefusal.Unavailable, "the first guard stopped");
});
await Check("a folder that others can write to is refused", () =>
{
    foreach (var mode in new[] { Visible | UnixFileMode.GroupWrite, Visible | UnixFileMode.OtherWrite,
        Visible | UnixFileMode.OtherWrite | UnixFileMode.StickyBit })
    {
        var folder = Folder(out var socket);
        File.SetUnixFileMode(folder, mode);
        Refused(() => GuardFrontDoor.Open(folder, asOwner, new Dictionary<GuardOperation, GuardHandler>()));
        Require(!File.Exists(socket), "a socket was made");
    }
    Refused(() => GuardFrontDoor.Open(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp", asOwner, new Dictionary<GuardOperation, GuardHandler>()));
});
await Check("a linked, relative or missing folder is refused", () =>
{
    var link = Path.Combine(fixture, "link");
    File.CreateSymbolicLink(link, Folder(out _));
    foreach (var folder in new[] { link, "relative", Path.Combine(fixture, "missing") })
        Refused(() => GuardFrontDoor.Open(folder, asOwner, new Dictionary<GuardOperation, GuardHandler>()));
});
await Check("accounts that are not separate are refused", () =>
    Refused(() => GuardFrontDoor.Open(Folder(out _), new GuardCallers(me, me, me + 1), new Dictionary<GuardOperation, GuardHandler>())));

// The installed program
await Check("the program starts, ignores other accounts and stops cleanly", async () =>
{
    var folder = Folder(out var socket);
    using var guard = Start(Configuration(folder, me + 1, me + 2, me));
    try
    {
        for (var attempt = 0; attempt < 200 && !File.Exists(socket) && !guard.HasExited; attempt++) await Task.Delay(50);
        Require(File.Exists(socket), "did not start");
        Require(await Ask(socket, GuardOperation.Token) is null, "the guard's own account was answered");
        Require(Native.Kill(guard.Id, 15) == 0, "signal");
    }
    catch { guard.Kill(); throw; }
    var (code, _, _) = await Finish(guard);
    Require(code == 0 && !File.Exists(socket), "exit " + code);
});
foreach (var (reason, prepare) in new (string, Func<string, string>)[]
{
    ("another account than its own", folder => Configuration(folder, me + 1, me + 2, me + 3)),
    ("accounts that are not separate", folder => Configuration(folder, me + 1, me + 1, me)),
    ("an unknown setting", folder => Configuration(folder, me + 1, me + 2, me, """, "extra": 1""")),
    ("a repeated setting", folder => Configuration(folder, me + 1, me + 2, me, """, "version": 1""")),
    ("another settings version", folder => Configuration(folder, me + 1, me + 2, me, version: 2)),
    ("settings that others can change", folder =>
    {
        var path = Configuration(folder, me + 1, me + 2, me);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite);
        return path;
    }),
    ("missing settings", _ => Path.Combine(fixture, "none.json"))
})
    await Check("the program refuses to start with " + reason, async () =>
    {
        var folder = Folder(out var socket);
        var (code, output, error) = await Finish(Start(prepare(folder)));
        Require(code == 1 && output == "" && error.Trim() == "The credential guard refused to start.", $"exit {code}: {error}");
        Require(!File.Exists(socket), "a socket was made");
    });
await Check("the program refuses to start while .NET diagnostics are on", async () =>
{
    var folder = Folder(out var socket);
    foreach (var value in new[] { null, "1" })
    {
        var (code, _, error) = await Finish(Start(Configuration(folder, me + 1, me + 2, me), value));
        Require(code == 1 && error.Trim() == "The credential guard refused to start." && !File.Exists(socket), $"exit {code}");
    }
});

Console.WriteLine($"Credential guard front door: {passed} passed, {failed} failed, 0 skipped.");
return failed == 0 && passed > 0 ? 0 : 1;

async Task Check(string name, Delegate body)
{
    try
    {
        var result = ((Func<Task>)(body as Func<Task> ?? (() => { ((Action)body)(); return Task.CompletedTask; })))();
        await result.WaitAsync(TimeSpan.FromSeconds(60));
        passed++;
        Console.WriteLine("PASS " + name);
    }
    catch (Exception error)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {error.GetType().Name}: {error.Message}");
    }
}

string Folder(out string socket)
{
    var folder = Path.Combine(fixture, "f" + folders++);
    Directory.CreateDirectory(folder);
    File.SetUnixFileMode(folder, Visible);
    socket = Path.Combine(folder, GuardFrontDoor.SocketName);
    return folder;
}

GuardFrontDoor Door(GuardCallers callers, out string socket, GuardHandler handler) =>
    GuardFrontDoor.Open(Folder(out socket), callers, Enum.GetValues<GuardOperation>().ToDictionary(operation => operation, _ => handler));

string Configuration(string folder, uint owner, uint sender, uint guard, string extra = "", int version = 1)
{
    var path = Path.Combine(fixture, "settings" + folders++ + ".json");
    File.WriteAllText(path, $$"""
        {"version": {{version}}, "ownerUserId": {{owner}}, "senderUserId": {{sender}}, "guardUserId": {{guard}},
         "socketDirectory": "{{folder}}"{{extra}}}
        """);
    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    return path;
}

static Process Start(string configuration, string? diagnostics = "0")
{
    var start = new ProcessStartInfo(Environment.ProcessPath is { } host && Path.GetFileNameWithoutExtension(host) == "dotnet" ? host : "dotnet",
        [Path.Combine(AppContext.BaseDirectory, "Confluxor.CredentialGuard.dll"), "serve", configuration])
    { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
    start.Environment.Remove("DOTNET_EnableDiagnostics");
    if (diagnostics is not null) start.Environment["DOTNET_EnableDiagnostics"] = diagnostics;
    return Process.Start(start)!;
}

static async Task<(int Code, string Output, string Error)> Finish(Process process)
{
    using (process)
    {
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); }
        catch (TimeoutException) { process.Kill(); throw; }
        return (process.ExitCode, await output, await error);
    }
}

static async Task<GuardReply?> Ask(string socket, GuardOperation operation) =>
    await Exchange(socket, Frame(GuardMessages.Write(new GuardRequest("chatgpt", operation)))) is { } reply
        ? GuardMessages.ReadReply(reply) ?? throw new InvalidOperationException("unreadable reply") : null;

// Returns the reply's message, or null when the guard closed the connection without one.
static async Task<byte[]?> Exchange(string path, byte[] frame, bool finish = true)
{
    using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    await socket.ConnectAsync(new UnixDomainSocketEndPoint(path));
    using var received = new MemoryStream();
    try
    {
        await socket.SendAsync(frame);
        if (finish) socket.Shutdown(SocketShutdown.Send);
        var buffer = new byte[4096];
        int count;
        while ((count = await socket.ReceiveAsync(buffer)) > 0) received.Write(buffer, 0, count);
    }
    catch (SocketException) { }
    var bytes = received.ToArray();
    if (bytes.Length == 0) return null;
    Require(bytes.Length > 4 && BinaryPrimitives.ReadUInt32BigEndian(bytes) == bytes.Length - 4, "reply frame");
    return bytes[4..];
}

static GuardReply Huge() => GuardReply.Done(JsonSerializer.SerializeToElement(new { text = new string('x', 8 * 1024 * 1024) }));

static async Task<Socket> AskWithoutReading(string path)
{
    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    await socket.ConnectAsync(new UnixDomainSocketEndPoint(path));
    await socket.SendAsync(Frame(GuardMessages.Write(new GuardRequest("chatgpt", GuardOperation.Status))));
    return socket;
}

static byte[] Frame(byte[] message)
{
    var frame = new byte[message.Length + 4];
    BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)message.Length);
    message.CopyTo(frame, 4);
    return frame;
}

static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

static void Require(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

static void Refused(Action action)
{
    try { action(); }
    catch (IOException) { return; }
    throw new InvalidOperationException("it was accepted");
}

internal static class Native
{
    [DllImport("libc", EntryPoint = "kill")] internal static extern int Kill(int process, int signal);
}
