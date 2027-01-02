using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using static Checks;

/// <summary>What the sender asks the guard, and what it accepts as an answer. The guard is a stand-in on a real private socket.</summary>
internal static class GuardChecks
{
    private static readonly Guid Dispatch = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private static readonly string Hash = string.Concat(Enumerable.Repeat("0A", 32));
    private const string TokenRequest = """{"version":1,"provider":"chatgpt","operation":"token"}""";
    private const string TokenAnswer = """{"version":1,"details":{"accessToken":"made-up-token","expiresUnixMs":1893456000000}}""";
    private const string Done = """{"version":1}""";
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(400);

    internal static async Task Run(Checks checks)
    {
        await checks.Check("the token request is exactly the guard's message", async () =>
        {
            await using var guard = new StandInGuard(checks.Folder(), TokenAnswer);
            var token = await Client(guard).TokenAsync(default);
            Require(token.AccessToken == "made-up-token" && token.Expires == DateTimeOffset.FromUnixTimeMilliseconds(1893456000000), "answer");
            Require(await guard.Request == TokenRequest, await guard.Request);
        });
        await checks.Check("the connect request names only the call and its permit hash", async () =>
        {
            await using var guard = new StandInGuard(checks.Folder(), Done);
            using var call = await Client(guard).ConnectAsync(Dispatch, Hash, default);
            Require(await guard.Request == $$$"""{"version":1,"provider":"chatgpt","operation":"connect","details":{"dispatch":"{{{Dispatch:D}}}","permitSha256":"{{{Hash}}}"}}""",
                await guard.Request);
        });
        await checks.Check("after connect, the same connection carries the call and no byte is lost", async () =>
        {
            // The provider's first bytes arrive together with the guard's answer.
            await using var guard = new StandInGuard(checks.Folder(), Done) { After = "first"u8.ToArray() };
            using var call = await Client(guard).ConnectAsync(Dispatch, Hash, default);
            var bytes = new byte[5];
            await call.ReceiveAsync(bytes);
            Require(Encoding.ASCII.GetString(bytes) == "first", "to the sender");
            await call.SendAsync("hello"u8.ToArray());
            call.Shutdown(SocketShutdown.Send);
            Require(await guard.Rest == "hello", "to the guard");
        });
        await checks.Check("an answer that arrives byte by byte is read whole", async () =>
        {
            await using var guard = new StandInGuard(checks.Folder(), TokenAnswer) { Pause = TimeSpan.FromMilliseconds(1) };
            Require((await Client(guard).TokenAsync(default)).AccessToken == "made-up-token", "token");
        });
        await checks.Check("the token does not appear when it is printed", () =>
            Require(!new PersonalGuardToken("made-up-token", default).ToString().Contains("made-up"), "printed"));
        await checks.Check("the client uses the socket and the account from the installer's settings", async () =>
        {
            await using var guard = new StandInGuard(checks.Folder(), TokenAnswer);
            var me = PosixPrivateStorage.User;
            var service = new PersonalSenderService(1, PersonalSenderService.ExpectedPurpose, Guid.NewGuid(), null, me + 1, me + 2, me,
                "/Library/x", Path.GetDirectoryName(guard.Path)!);
            Require((await new PersonalGuardClient(service).TokenAsync(default)).AccessToken == "made-up-token", "token");
            await Refused(() => new PersonalGuardClient(service with { GuardUserId = me + 3 }).TokenAsync(default), PersonalGuardRefusal.OtherAccount);
        });

        foreach (var connect in new[] { false, true })
        {
            var name = connect ? "connect" : "token";
            Task Ask(PersonalGuardClient client, CancellationToken token = default) =>
                connect ? client.ConnectAsync(Dispatch, Hash, token) : client.TokenAsync(token);

            foreach (var reason in new[] { "invalid-request", "not-permitted", "busy", "unavailable" })
                await checks.Check($"{name}: the guard's refusal '{reason}' ends the request", async () =>
                {
                    await using var guard = new StandInGuard(checks.Folder(), $$"""{"version":1,"refused":"{{reason}}"}""");
                    await Refused(() => Ask(Client(guard)), "guard-" + reason);
                    Require(await guard.Rest == "", "the connection stayed open");
                    Require(guard.Connections == 1, "asked again");
                });
            await checks.Check($"{name}: another account behind the socket receives nothing", async () =>
            {
                await using var guard = new StandInGuard(checks.Folder(), connect ? Done : TokenAnswer);
                await Refused(() => Ask(new(guard.Path, PosixPrivateStorage.User + 1)), PersonalGuardRefusal.OtherAccount);
                Require(await guard.Request == "", "it received the request");
            });
            await checks.Check($"{name}: a guard that is not running is refused", async () =>
            {
                await Refused(() => Ask(new(Path.Combine(checks.Folder(), "guard.sock"), PosixPrivateStorage.User)), PersonalGuardRefusal.Unreachable);
                await Refused(() => Ask(new("/" + new string('a', 200), PosixPrivateStorage.User)), PersonalGuardRefusal.Unreachable);
            });
            await checks.Check($"{name}: a silent guard is given up after the limit", async () =>
            {
                await using var guard = new StandInGuard(checks.Folder(), null);
                await Refused(() => Ask(Client(guard, Short)), PersonalGuardRefusal.Timeout);
                Require(await guard.Rest == "", "the connection stayed open");
            });
            await checks.Check($"{name}: a guard that answers very slowly does not extend the limit", async () =>
            {
                await using var guard = new StandInGuard(checks.Folder(), connect ? Done.PadRight(200) : TokenAnswer.PadRight(200))
                    { Pause = TimeSpan.FromMilliseconds(50) };
                await Refused(() => Ask(Client(guard, Short)), PersonalGuardRefusal.Timeout);
            });
            await checks.Check($"{name}: a cancelled call stops waiting and closes the connection", async () =>
            {
                await using var guard = new StandInGuard(checks.Folder(), null);
                using var cancel = new CancellationTokenSource(Short);
                try { await Ask(Client(guard), cancel.Token); }
                catch (OperationCanceledException) { Require(await guard.Rest == "", "the connection stayed open"); return; }
                throw new InvalidOperationException("not cancelled");
            });
            await checks.Check($"{name}: a call that is already cancelled asks nothing", async () =>
            {
                await using var guard = new StandInGuard(checks.Folder(), connect ? Done : TokenAnswer);
                try { await Ask(Client(guard), new(true)); }
                catch (OperationCanceledException) { Require(guard.Connections == 0, "it connected"); return; }
                throw new InvalidOperationException("not cancelled");
            });
            foreach (var (what, answer) in new[]
            {
                ("another version", """{"version":2}"""), ("no version", "{}"), ("an unknown refusal", """{"version":1,"refused":"later"}"""),
                ("a refusal with details", """{"version":1,"refused":"busy","details":{}}"""),
                ("an extra field", """{"version":1,"extra":1}"""), ("a repeated field", """{"version":1,"version":1}"""),
                ("a field in another case", """{"Version":1}"""), ("details that are null", """{"version":1,"details":null}"""),
                ("details that are a list", """{"version":1,"details":[]}"""), ("text after it", """{"version":1} {}"""),
                ("null", "null"), ("no JSON", "ok"), ("nothing", "")
            })
                await checks.Check($"{name}: an answer is refused with {what}", async () =>
                {
                    await using var guard = new StandInGuard(checks.Folder(), answer);
                    await Refused(() => Ask(Client(guard)), PersonalGuardRefusal.InvalidAnswer);
                });
            await checks.Check($"{name}: an answer that is too long is refused before it is read", async () =>
            {
                await using var guard = new StandInGuard(checks.Folder(), "") { Length = PersonalGuardClient.MaximumMessageBytes + 1 };
                await Refused(() => Ask(Client(guard)), PersonalGuardRefusal.InvalidAnswer);
            });
            await checks.Check($"{name}: an answer that breaks off is refused", async () =>
            {
                await using var guard = new StandInGuard(checks.Folder(), Done) { Length = 200, Leave = true };
                await Refused(() => Ask(Client(guard)), PersonalGuardRefusal.InvalidAnswer);
            });
        }

        foreach (var (what, details) in new[]
        {
            ("no token", """{"expiresUnixMs":1893456000000}"""), ("no end", """{"accessToken":"a"}"""),
            ("an empty token", """{"accessToken":"","expiresUnixMs":1893456000000}"""),
            ("a line break in the token", """{"accessToken":"a\nb","expiresUnixMs":1893456000000}"""),
            ("a very long token", $$"""{"accessToken":"{{new string('a', 4097)}}","expiresUnixMs":1893456000000}"""),
            ("an end at 0", """{"accessToken":"a","expiresUnixMs":0}"""), ("a token that is null", """{"accessToken":null,"expiresUnixMs":1893456000000}"""),
            ("an end before 1970", """{"accessToken":"a","expiresUnixMs":-1}"""), ("an impossible end", """{"accessToken":"a","expiresUnixMs":9223372036854775807}"""),
            ("a refresh token", """{"accessToken":"a","expiresUnixMs":1893456000000,"refreshToken":"b"}""")
        })
            await checks.Check("token: details are refused with " + what, async () =>
            {
                await using var guard = new StandInGuard(checks.Folder(), $$"""{"version":1,"details":{{details}}}""");
                await Refused(() => Client(guard).TokenAsync(default), PersonalGuardRefusal.InvalidAnswer);
            });
        await checks.Check("token: an answer without details is refused", async () =>
        {
            await using var guard = new StandInGuard(checks.Folder(), Done);
            await Refused(() => Client(guard).TokenAsync(default), PersonalGuardRefusal.InvalidAnswer);
        });
        await checks.Check("connect: an answer with details is refused and closed", async () =>
        {
            await using var guard = new StandInGuard(checks.Folder(), """{"version":1,"details":{}}""");
            await Refused(() => Client(guard).ConnectAsync(Dispatch, Hash, default), PersonalGuardRefusal.InvalidAnswer);
            Require(await guard.Rest == "", "the connection stayed open");
        });
        await checks.Check("connect: a call without an ID or an exact hash is never asked", async () =>
        {
            await using var guard = new StandInGuard(checks.Folder(), Done);
            foreach (var (dispatch, hash) in new[] { (Guid.Empty, Hash), (Dispatch, Hash.ToLowerInvariant()), (Dispatch, Hash[1..]), (Dispatch, null!) })
                try { (await Client(guard).ConnectAsync(dispatch, hash, default)).Dispose(); throw new InvalidOperationException("accepted"); }
                catch (ArgumentException) { }
            Require(guard.Connections == 0, "it connected");
        });
    }

    private static PersonalGuardClient Client(StandInGuard guard, TimeSpan? limit = null) =>
        new(guard.Path, PosixPrivateStorage.User, limit, limit);

    private static async Task Refused(Func<Task> ask, string reason)
    {
        try { await ask(); }
        catch (PersonalGuardRefusal refusal) { Require(refusal.Reason == reason, refusal.Reason + " instead of " + reason); return; }
        throw new InvalidOperationException("accepted");
    }
}

/// <summary>Plays the guard for one connection: it reads one message, gives a fixed answer and then records what still arrives.</summary>
internal sealed class StandInGuard : IAsyncDisposable
{
    private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly TaskCompletionSource<string> request = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> rest = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource stop = new();
    private readonly Task serving;
    private int connections;

    internal string Path { get; }
    internal byte[] After { get; init; } = [];      // Sent together with the answer.
    internal TimeSpan Pause { get; init; }          // Between single bytes of the answer.
    internal int? Length { get; init; }             // A false length.
    internal bool Leave { get; init; }              // Leaves right after the answer.
    internal int Connections => Volatile.Read(ref connections);
    internal Task<string> Request => request.Task.WaitAsync(TimeSpan.FromSeconds(10));
    internal Task<string> Rest => rest.Task.WaitAsync(TimeSpan.FromSeconds(10));

    internal StandInGuard(string folder, string? answer)
    {
        Path = System.IO.Path.Combine(folder, "guard.sock");
        listener.Bind(new UnixDomainSocketEndPoint(Path));
        listener.Listen(4);
        serving = Task.Run(() => ServeAsync(answer));
    }

    private async Task ServeAsync(string? answer)
    {
        try
        {
            while (true)
            {
                using var connection = await listener.AcceptAsync(stop.Token);
                Interlocked.Increment(ref connections);
                try
                {
                    var length = new byte[4];
                    if (!await Fill(connection, length)) { request.TrySetResult(""); continue; }
                    var message = new byte[BinaryPrimitives.ReadUInt32BigEndian(length)];
                    await Fill(connection, message);
                    request.TrySetResult(Encoding.UTF8.GetString(message));
                    if (answer is not null)
                    {
                        var text = Encoding.UTF8.GetBytes(answer);
                        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)(Length ?? text.Length));
                        byte[] all = [.. length, .. text, .. After];
                        if (Pause == TimeSpan.Zero) await connection.SendAsync(all, stop.Token);
                        else foreach (var one in all) { await connection.SendAsync(new[] { one }, stop.Token); await Task.Delay(Pause, stop.Token); }
                        if (Leave) continue;
                    }
                    var received = new MemoryStream();
                    var buffer = new byte[1024];
                    for (int count; (count = await connection.ReceiveAsync(buffer, stop.Token)) > 0;) received.Write(buffer, 0, count);
                    rest.TrySetResult(Encoding.UTF8.GetString(received.ToArray()));
                }
                catch (SocketException) { request.TrySetResult(""); rest.TrySetResult(""); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task<bool> Fill(Socket connection, Memory<byte> buffer)
    {
        while (!buffer.IsEmpty)
        {
            var count = await connection.ReceiveAsync(buffer, stop.Token);
            if (count == 0) return false;
            buffer = buffer[count..];
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await serving;
        listener.Dispose();
        stop.Dispose();
    }
}
