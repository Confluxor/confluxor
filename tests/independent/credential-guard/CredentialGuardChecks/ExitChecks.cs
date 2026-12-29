using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;

/// <summary>Offline checks of the guard's way out. "OpenAI" is a TLS server on this computer with a throwaway certificate.</summary>
internal static class ExitChecks
{
    private static readonly byte[] Hello = "hello"u8.ToArray();
    private static string fixture = "";
    private static int passed, failed, folders;

    internal static async Task<int> Run(string folder)
    {
        fixture = Path.GetFullPath(folder);

        // The Worker's announcement
        var now = DateTimeOffset.UtcNow;
        foreach (var (reason, refusal, details) in new (string, GuardRefusal, object?)[]
        {
            ("no details", GuardRefusal.InvalidRequest, null),
            ("no dispatch", GuardRefusal.InvalidRequest, new { permitSha256 = Hash, permitDeadlineUnixMs = Ms(now, 60) }),
            ("no hash", GuardRefusal.InvalidRequest, new { dispatch = Guid.NewGuid(), permitDeadlineUnixMs = Ms(now, 60) }),
            ("no deadline", GuardRefusal.InvalidRequest, new { dispatch = Guid.NewGuid(), permitSha256 = Hash }),
            ("an extra field such as the prompt", GuardRefusal.InvalidRequest, new { dispatch = Guid.NewGuid(), permitSha256 = Hash, permitDeadlineUnixMs = Ms(now, 60), prompt = "x" }),
            ("an empty dispatch", GuardRefusal.InvalidRequest, new { dispatch = Guid.Empty, permitSha256 = Hash, permitDeadlineUnixMs = Ms(now, 60) }),
            ("a null hash", GuardRefusal.InvalidRequest, new { dispatch = Guid.NewGuid(), permitSha256 = (string?)null, permitDeadlineUnixMs = Ms(now, 60) }),
            ("a short hash", GuardRefusal.InvalidRequest, new { dispatch = Guid.NewGuid(), permitSha256 = Hash[1..], permitDeadlineUnixMs = Ms(now, 60) }),
            ("a hash in small letters", GuardRefusal.InvalidRequest, new { dispatch = Guid.NewGuid(), permitSha256 = Hash.ToLowerInvariant(), permitDeadlineUnixMs = Ms(now, 60) }),
            ("an impossible deadline", GuardRefusal.InvalidRequest, new { dispatch = Guid.NewGuid(), permitSha256 = Hash, permitDeadlineUnixMs = long.MaxValue }),
            ("a passed deadline", GuardRefusal.NotPermitted, new { dispatch = Guid.NewGuid(), permitSha256 = Hash, permitDeadlineUnixMs = Ms(now, 0) }),
            ("more than 900 seconds left", GuardRefusal.NotPermitted, new { dispatch = Guid.NewGuid(), permitSha256 = Hash, permitDeadlineUnixMs = Ms(now, 930) })
        })
            await Check("an announcement is refused with " + reason, async () =>
            {
                var exit = new GuardExit(_ => DateTimeOffset.UtcNow.AddSeconds(50), TimeProvider.System);
                Require((await exit.AnnounceAsync(new("chatgpt", GuardOperation.Announce, Details(details)), default)).Refusal == refusal, "announce");
            });
        await Check("an announcement may last 900 seconds and is accepted once", async () =>
        {
            var exit = new GuardExit(_ => DateTimeOffset.UtcNow.AddSeconds(50), TimeProvider.System);
            var permit = Permit(DateTimeOffset.UtcNow, seconds: 900);
            Require((await Announce(exit, permit)).Refusal is null, "refused");
            Require((await Announce(exit, permit)).Refusal == GuardRefusal.NotPermitted, "twice");
            Require((await Announce(exit, permit with { PermitSha256 = new string('B', 64) })).Refusal == GuardRefusal.NotPermitted, "replaced");
        });
        await Check("waiting announcements are limited, and others are still served later", async () =>
        {
            var clock = new MovedClock();
            var exit = new GuardExit(_ => clock.GetUtcNow().AddSeconds(50), clock);
            for (var i = 0; i < GuardExit.MaximumWaiting; i++) Require((await Announce(exit, Permit(DateTimeOffset.UtcNow))).Refusal is null, "refused " + i);
            Require((await Announce(exit, Permit(DateTimeOffset.UtcNow))).Refusal == GuardRefusal.Busy, "no limit");
            clock.Move(TimeSpan.FromSeconds(61));
            Require((await Announce(exit, Permit(clock.GetUtcNow()))).Refusal is null, "the places were not freed");
        });

        // The sender names the announced call
        foreach (var (reason, refusal, details) in new (string, GuardRefusal, Func<GuardPermit, object?>)[]
        {
            ("no details", GuardRefusal.InvalidRequest, _ => null),
            ("no hash", GuardRefusal.InvalidRequest, permit => new { dispatch = permit.Dispatch }),
            ("the permit itself", GuardRefusal.InvalidRequest, permit => new { dispatch = permit.Dispatch, permitSha256 = permit.PermitSha256, permit = "x" }),
            ("another hash", GuardRefusal.NotPermitted, permit => new { dispatch = permit.Dispatch, permitSha256 = new string('B', 64) }),
            ("another dispatch", GuardRefusal.NotPermitted, permit => new { dispatch = Guid.NewGuid(), permitSha256 = permit.PermitSha256 })
        })
            await Check($"a call is refused with {reason}, and the announced one still works", async () =>
            {
                await using var openAi = new Provider();
                await using var guard = new Guard(openAi);
                var permit = Permit(DateTimeOffset.UtcNow);
                await Announce(guard.Exit, permit);
                var reply = await guard.Exit.ConnectAsync(new("chatgpt", GuardOperation.Connect, Details(details(permit))), default);
                Require(reply.Refusal == refusal && openAi.Connections == 0, "opened");
                await using var call = await guard.Call(permit, openAi.Certificate, announce: false);
                Require(await Echo(call.Tls!, Hello), "echo");
            });
        await Check("a sender alone cannot open a call, also after a restart of the guard", async () =>
        {
            await using var openAi = new Provider();
            var permit = Permit(DateTimeOffset.UtcNow);
            await using (var before = new Guard(openAi))
            {
                await using var refused = await before.Call(permit, null, announce: false);
                Require(refused.Reply?.Refusal == GuardRefusal.NotPermitted, "without an announcement");
                await Announce(before.Exit, permit);
            }
            await using var after = new Guard(openAi);
            await using var call = await after.Call(permit, null, announce: false);
            Require(call.Reply?.Refusal == GuardRefusal.NotPermitted && openAi.Connections == 0, "after a restart");
        });
        foreach (var (clockName, pass) in new (string, Action<MovedClock>)[]
        {
            ("wall clock", clock => clock.Move(TimeSpan.FromSeconds(61))),
            ("elapsed time, with the wall clock set back", clock => { clock.Move(TimeSpan.FromSeconds(-30)); clock.Elapse(TimeSpan.FromSeconds(61)); })
        })
            await Check($"an unused announcement ends after 60 seconds by the {clockName}", async () =>
            {
                var clock = new MovedClock();
                await using var openAi = new Provider();
                await using var guard = new Guard(openAi, clock: clock);
                var permit = Permit(DateTimeOffset.UtcNow, seconds: 300);
                await Announce(guard.Exit, permit);
                pass(clock);
                await using var late = await guard.Call(permit, null, announce: false);
                Require(late.Reply?.Refusal == GuardRefusal.NotPermitted && openAi.Connections == 0, "opened");
                clock.Move(DateTimeOffset.UtcNow - clock.GetUtcNow());
                await using var again = await guard.Call(permit, openAi.Certificate);
                Require(await Echo(again.Tls!, Hello), "the Worker could not announce it again");
            });
        await Check("a call is refused when its permit ended while it waited", async () =>
        {
            var clock = new MovedClock();
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi, clock: clock);
            var permit = Permit(DateTimeOffset.UtcNow, seconds: 20);
            await Announce(guard.Exit, permit);
            clock.Move(TimeSpan.FromSeconds(21));
            await using var call = await guard.Call(permit, null, announce: false);
            Require(call.Reply?.Refusal is not null && openAi.Connections == 0, "opened");
        });
        await Check("used calls are remembered up to a fixed number, and forgotten when they are old", async () =>
        {
            var clock = new MovedClock();
            var exit = new GuardExit(_ => clock.GetUtcNow().AddSeconds(50), clock, _ => throw new SocketException((int)SocketError.ConnectionRefused));
            for (var i = 0; i < GuardExit.RememberedPermits; i++)
            {
                var permit = Permit(clock.GetUtcNow());
                Require((await Announce(exit, permit)).Refusal is null, "refused " + i);
                await exit.ConnectAsync(new("chatgpt", GuardOperation.Connect, Details(new { dispatch = permit.Dispatch, permitSha256 = Hash })), default);
            }
            Require((await Announce(exit, Permit(clock.GetUtcNow()))).Refusal == GuardRefusal.Busy, "no limit");
            clock.Move(TimeSpan.FromSeconds(60 + 900 + 5));
            Require((await Announce(exit, Permit(clock.GetUtcNow()))).Refusal is null, "never forgotten");
        });
        await Check("setting the clock back does not make a waiting permit longer", async () =>
        {
            var clock = new MovedClock();
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi, clock: clock);
            var permit = Permit(DateTimeOffset.UtcNow);
            await Announce(guard.Exit, permit);
            clock.Move(TimeSpan.FromHours(-1));
            await using var call = await guard.Call(permit, null, announce: false);
            Require(call.Reply?.Refusal == GuardRefusal.NotPermitted && openAi.Connections == 0, "opened");
        });
        await Check("sign-out also forgets waiting announcements, even one that is being checked", async () =>
        {
            await using var openAi = new Provider();
            Guard? guard = null;
            var signOut = false;
            await using (guard = new Guard(openAi, _ => { if (signOut) guard!.Exit.CloseAll(); return DateTimeOffset.UtcNow.AddSeconds(50); }))
            {
                var waiting = Permit(DateTimeOffset.UtcNow);
                await Announce(guard.Exit, waiting);
                guard.Exit.CloseAll();
                await using var first = await guard.Call(waiting, null, announce: false);
                Require(first.Reply?.Refusal == GuardRefusal.NotPermitted, "a waiting one");
                var checking = Permit(DateTimeOffset.UtcNow);
                signOut = true;
                await using var second = await guard.Call(checking, null);
                Require(second.Reply?.Refusal == GuardRefusal.Unavailable, "the one being checked");
                signOut = false;
                await using var third = await guard.Call(checking, null, announce: false);
                Require(third.Reply?.Refusal == GuardRefusal.NotPermitted && openAi.Connections == 0, "it came back");
            }
        });

        // One call
        await Check("a call reaches OpenAI encrypted, and the sender sees OpenAI's own certificate", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi);
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow), openAi.Certificate);
            Require(await Echo(call.Tls!, Hello), "echo");
            Require(openAi.FirstByte == 0x16, "the first byte was not a TLS handshake");
            Require(openAi.Raw().AsSpan().IndexOf(Hello) < 0, "plain text left the sender");
        });
        await Check("a large request and a large answer pass unchanged", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi);
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow), openAi.Certificate);
            Require(await Echo(call.Tls!, RandomNumberGenerator.GetBytes(8 * 1024 * 1024)), "changed");
        });
        await Check("the destination is fixed", () => Require(GuardExit.Host == "api.openai.com" && GuardExit.Port == 443, "changed"));
        await Check("without a valid proof nothing is opened, and the call may still try again later", async () =>
        {
            await using var openAi = new Provider();
            DateTimeOffset? until = null;
            await using var guard = new Guard(openAi, _ => until);
            var permit = Permit(DateTimeOffset.UtcNow);
            await Announce(guard.Exit, permit);
            foreach (var bad in new DateTimeOffset?[] { null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(90) })
            {
                until = bad;
                await using var refused = await guard.Call(permit, null, announce: false);
                Require(refused.Reply?.Refusal == GuardRefusal.Unavailable && openAi.Connections == 0, "opened with " + bad);
            }
            until = DateTimeOffset.UtcNow.AddSeconds(50);
            await using var call = await guard.Call(permit, openAi.Certificate, announce: false);
            Require(await Echo(call.Tls!, Hello), "echo");
        });
        await Check("one call gets one connection, even after it ended", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi);
            var dispatch = Guid.NewGuid();
            await using (var first = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch), openAi.Certificate))
            {
                await using var second = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch), null);
                Require(second.Reply?.Refusal == GuardRefusal.NotPermitted, "second while open");
                Require(await Echo(first.Tls!, Hello), "the first call was disturbed");
            }
            await Until(() => guard.Exit.Find(dispatch) is null, "the first call did not end");
            await using var third = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch), null);
            Require(third.Reply?.Refusal == GuardRefusal.NotPermitted && openAi.Connections == 1, "third after the end");
        });
        await Check("calls at once are limited, and the sender can still ask for other things", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi);
            var calls = new List<Call>();
            for (var i = 0; i < GuardExit.MaximumCalls; i++) calls.Add(await guard.Call(Permit(DateTimeOffset.UtcNow), openAi.Certificate));
            await using (var extra = await guard.Call(Permit(DateTimeOffset.UtcNow), null))
                Require(extra.Reply?.Refusal == GuardRefusal.Busy, "no limit");
            Require((await guard.Token())?.Refusal == GuardRefusal.Unavailable, "token was shut out");
            foreach (var call in calls) { Require(await Echo(call.Tls!, Hello), "echo"); await call.DisposeAsync(); }
            Call? next = null;
            for (var attempt = 0; attempt < 50 && next?.Tls is null; attempt++, await Task.Delay(20))
                next = await guard.Call(Permit(DateTimeOffset.UtcNow), openAi.Certificate);
            Require(next?.Tls is not null, "the places were not freed");
            await next!.DisposeAsync();
        });
        await Check("when OpenAI cannot be reached the sender is told, and nothing stays open", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi, dial: _ => throw new SocketException((int)SocketError.ConnectionRefused));
            var dispatch = Guid.NewGuid();
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch), null);
            Require(call.Reply?.Refusal == GuardRefusal.Unavailable && guard.Exit.Find(dispatch) is null, "reply");
        });
        await Check("when OpenAI does not answer, the sender is told after five seconds", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi, dial: async token => { await Task.Delay(Timeout.Infinite, token); throw new InvalidOperationException(); });
            var timer = Stopwatch.StartNew();
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow), null).WaitAsync(TimeSpan.FromSeconds(9));
            Require(call.Reply?.Refusal == GuardRefusal.Unavailable && timer.Elapsed.TotalSeconds > 4, "after " + timer.Elapsed);
        });
        await Check("when the sender leaves, the connection to OpenAI closes", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi);
            await using (var call = await guard.Call(Permit(DateTimeOffset.UtcNow), openAi.Certificate))
                Require(await Echo(call.Tls!, Hello), "echo");
            await Until(() => openAi.Open == 0, "still open");
        });
        await Check("when OpenAI finishes, the sender gets every byte and then the end", async () =>
        {
            await using var openAi = new Provider(farewell: 300_000);
            await using var guard = new Guard(openAi);
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow), openAi.Certificate);
            await call.Tls!.WriteAsync(Hello);
            await Task.Delay(200);
            using var all = new MemoryStream();
            await call.Tls.CopyToAsync(all).WaitAsync(TimeSpan.FromSeconds(10));
            Require(all.Length == 300_000, "got " + all.Length);
        });

        // How long a call lives
        await Check("a call ends when its proof expires, and cannot be revived", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi, _ => DateTimeOffset.UtcNow.AddSeconds(1));
            var dispatch = Guid.NewGuid();
            var timer = Stopwatch.StartNew();
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch), openAi.Certificate);
            Require(await Ended(call.Tls!), "no end");
            Require(timer.Elapsed.TotalSeconds is > 0.8 and < 2.5, "ended after " + timer.Elapsed);
            Require(!guard.Exit.Extend(dispatch, DateTimeOffset.UtcNow.AddSeconds(30)), "revived");
            await Until(() => openAi.Open == 0, "still open at OpenAI");
        });
        await Check("a renewed proof keeps the same connection open", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi, _ => DateTimeOffset.UtcNow.AddSeconds(1));
            var dispatch = Guid.NewGuid();
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch), openAi.Certificate);
            for (var i = 0; i < 4; i++)
            {
                await Task.Delay(500);
                Require(guard.Exit.Extend(dispatch, DateTimeOffset.UtcNow.AddSeconds(1)), "renewal " + i);
                Require(await Echo(call.Tls!, Hello), "echo " + i);
            }
            Require(await Ended(call.Tls!) && openAi.Connections == 1, "end");
        });
        await Check("a proof of more than 60 seconds or for an unknown call is refused", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi);
            var dispatch = Guid.NewGuid();
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch), openAi.Certificate);
            Require(!guard.Exit.Extend(dispatch, DateTimeOffset.UtcNow.AddSeconds(62)), "long");
            Require(!guard.Exit.Extend(Guid.NewGuid(), DateTimeOffset.UtcNow.AddSeconds(30)), "unknown");
            Require(guard.Exit.Find(dispatch)?.Dispatch == dispatch && await Echo(call.Tls!, Hello), "disturbed");
        });
        await Check("no proof carries a call past its permit's deadline", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi);
            var dispatch = Guid.NewGuid();
            var timer = Stopwatch.StartNew();
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch, seconds: 2), openAi.Certificate);
            guard.Exit.Extend(dispatch, DateTimeOffset.UtcNow.AddSeconds(50));
            Require(await Ended(call.Tls!) && timer.Elapsed.TotalSeconds is > 1.5 and < 3.5, "ended after " + timer.Elapsed);
        });
        await Check("a call ends after the Mac slept past its proof", async () =>
        {
            var clock = new MovedClock();
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi, clock: clock);
            var dispatch = Guid.NewGuid();
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch, seconds: 300), openAi.Certificate);
            clock.Move(TimeSpan.FromSeconds(70)); // The elapsed-time counter stands still while a Mac sleeps.
            Require(!guard.Exit.Extend(dispatch, clock.GetUtcNow().AddSeconds(30)), "revived");
            Require(await Ended(call.Tls!), "no end");
        });
        await Check("a call ends at its permit's deadline even when the Mac slept in between", async () =>
        {
            var clock = new MovedClock();
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi, clock: clock);
            var dispatch = Guid.NewGuid();
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch, seconds: 40), openAi.Certificate);
            clock.Move(TimeSpan.FromSeconds(20));
            Require(guard.Exit.Extend(dispatch, clock.GetUtcNow().AddSeconds(50)) && await Echo(call.Tls!, Hello), "ended early");
            clock.Move(TimeSpan.FromSeconds(25));
            Require(await Ended(call.Tls!), "no end");
        });
        await Check("setting the clock back does not make a call live longer", async () =>
        {
            var clock = new MovedClock();
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi, _ => clock.GetUtcNow().AddSeconds(1.5), clock: clock);
            var timer = Stopwatch.StartNew();
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow), openAi.Certificate);
            clock.Move(TimeSpan.FromHours(-1));
            Require(await Ended(call.Tls!) && timer.Elapsed.TotalSeconds < 3.5, "ended after " + timer.Elapsed);
        });
        await Check("renewed proofs do not carry a call past its permit when the clock was set back", () =>
        {
            var clock = new MovedClock();
            var call = new GuardCall(Permit(clock.GetUtcNow(), seconds: 40), clock);
            Require(call.Extend(clock.GetUtcNow().AddSeconds(50)), "start");
            clock.Move(TimeSpan.FromHours(-1));
            clock.Elapse(TimeSpan.FromSeconds(30));
            Require(call.Extend(clock.GetUtcNow().AddSeconds(50)) && call.Current, "ended early");
            clock.Elapse(TimeSpan.FromSeconds(15));
            Require(!call.Current, "past the permit");
        });
        await Check("a call never lasts more than 900 seconds, also when its permit seems to allow more", () =>
        {
            var clock = new MovedClock();
            var call = new GuardCall(Permit(clock.GetUtcNow(), seconds: 2000), clock); // As when the clock was set back after the announcement.
            for (var i = 0; i < 18; i++)
            {
                Require(call.Extend(clock.GetUtcNow().AddSeconds(59)) && call.Current, "ended early");
                clock.Elapse(TimeSpan.FromSeconds(49));
            }
            Require(call.Extend(clock.GetUtcNow().AddSeconds(59)), "ended before 900 seconds");
            clock.Elapse(TimeSpan.FromSeconds(20));
            Require(!call.Current, "past 900 seconds");
        });
        await Check("a call that was over once stays over when the clock is set back", () =>
        {
            foreach (var look in new Func<GuardCall, bool>[] { call => call.Current, call => call.Extend(DateTimeOffset.UtcNow.AddSeconds(100)) })
            {
                var clock = new MovedClock();
                var call = new GuardCall(Permit(clock.GetUtcNow(), seconds: 300), clock);
                Require(call.Extend(clock.GetUtcNow().AddSeconds(50)), "start");
                clock.Move(TimeSpan.FromSeconds(60));
                Require(!look(call), "past its proof");
                clock.Move(TimeSpan.FromSeconds(-60));
                Require(!call.Current && !call.Extend(clock.GetUtcNow().AddSeconds(50)), "revived");
                call.End();
                Require(call.Ended.IsCancellationRequested, "nobody was told");
            }
        });
        await Check("nothing more is passed on once the proof is over, even before the connection closes", async () =>
        {
            for (var i = 0; i < 6; i++)
            {
                var clock = new MovedClock();
                await using var openAi = new Provider();
                await using var guard = new Guard(openAi, clock: clock);
                await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow, seconds: 300), openAi.Certificate);
                Require(await Echo(call.Tls!, Hello), "echo");
                clock.Move(TimeSpan.FromSeconds(61));
                try { await call.Tls!.WriteAsync(Hello); } catch (IOException) { }
                Require(await Ended(call.Tls!), "passed on");
            }
        });
        await Check("sign-out ends every call at once", async () =>
        {
            await using var openAi = new Provider();
            await using var guard = new Guard(openAi);
            await using var first = await guard.Call(Permit(DateTimeOffset.UtcNow), openAi.Certificate);
            await using var second = await guard.Call(Permit(DateTimeOffset.UtcNow), openAi.Certificate);
            var timer = Stopwatch.StartNew();
            var closed = guard.Exit.ClosedAsync();
            await Task.Delay(100);
            Require(!closed.IsCompleted, "said to be closed while calls are open");
            guard.Exit.CloseAll();
            await closed.WaitAsync(TimeSpan.FromSeconds(5));
            Require(await Ended(first.Tls!) && await Ended(second.Tls!) && timer.Elapsed < TimeSpan.FromMilliseconds(800), "took " + timer.Elapsed);
            await Until(() => openAi.Open == 0, "still open at OpenAI");
        });
        await Check("sign-out while a call is being opened stops that call", async () =>
        {
            await using var openAi = new Provider();
            var dialling = new TaskCompletionSource();
            var proceed = new TaskCompletionSource();
            await using var guard = new Guard(openAi, dial: async token =>
            {
                dialling.SetResult();
                await proceed.Task;
                return await openAi.Dial(default); // Too late to cancel: the connection is made after the sign-out.
            });
            var opening = guard.Call(Permit(DateTimeOffset.UtcNow), null);
            await dialling.Task;
            guard.Exit.CloseAll();
            proceed.SetResult();
            await using var call = await opening;
            Require(call.Reply?.Refusal == GuardRefusal.Unavailable, "opened");
            await Until(() => openAi.Open == 0, "still open at OpenAI");
        });
        await Check("stopping the guard ends the calls", async () =>
        {
            await using var openAi = new Provider();
            var guard = new Guard(openAi);
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow), openAi.Certificate);
            await guard.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Require(await Ended(call.Tls!), "no end");
            await Until(() => openAi.Open == 0, "still open at OpenAI");
        });
        await Check("a sender that stops reading cannot keep a call open", async () =>
        {
            await using var openAi = new Provider(farewell: 64 * 1024 * 1024);
            await using var guard = new Guard(openAi, _ => DateTimeOffset.UtcNow.AddSeconds(1));
            var dispatch = Guid.NewGuid();
            await using var call = await guard.Call(Permit(DateTimeOffset.UtcNow, dispatch: dispatch), openAi.Certificate);
            await call.Tls!.WriteAsync(Hello);
            await Until(() => guard.Exit.Find(dispatch) is null, "still open");
        });

        Provider.Shared.Dispose();
        Console.WriteLine($"Credential guard exit: {passed} passed, {failed} failed, 0 skipped.");
        return failed == 0 && passed > 0 ? 0 : 1;
    }

    private static readonly string Hash = new('A', 64);

    private static long Ms(DateTimeOffset now, int seconds) => now.AddSeconds(seconds).ToUnixTimeMilliseconds();

    private static JsonElement? Details(object? value) => value is null ? null : JsonSerializer.SerializeToElement(value);

    private static GuardPermit Permit(DateTimeOffset now, Guid? dispatch = null, int seconds = 60) =>
        new(dispatch ?? Guid.NewGuid(), Hash, DateTimeOffset.FromUnixTimeMilliseconds(Ms(now, seconds)));

    // The Worker's part. One account cannot play both callers at one front door, so this goes to the exit directly.
    private static Task<GuardReply> Announce(GuardExit exit, GuardPermit permit) => exit.AnnounceAsync(new("chatgpt", GuardOperation.Announce,
        Details(new { dispatch = permit.Dispatch, permitSha256 = permit.PermitSha256, permitDeadlineUnixMs = permit.Deadline.ToUnixTimeMilliseconds() })), default);

    private static async Task<bool> Echo(SslStream stream, byte[] sent)
    {
        var received = new byte[sent.Length];
        var writing = stream.WriteAsync(sent).AsTask();
        await stream.ReadExactlyAsync(received).AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        await writing;
        return received.AsSpan().SequenceEqual(sent);
    }

    // The connection ends without TLS's own goodbye, so a cut call can never look complete.
    private static async Task<bool> Ended(SslStream stream)
    {
        try { return await stream.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)) == 0; }
        catch (IOException) { return true; }
        catch (TimeoutException) { return false; }
    }

    private static async Task Until(Func<bool> condition, string problem)
    {
        for (var attempt = 0; attempt < 200; attempt++, await Task.Delay(25)) if (condition()) return;
        throw new InvalidOperationException(problem);
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static async Task Check(string name, Delegate body)
    {
        try
        {
            if (body is Func<Task> asynchronous) await asynchronous().WaitAsync(TimeSpan.FromSeconds(60));
            else ((Action)body)();
            passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception error)
        {
            failed++;
            Console.WriteLine($"FAIL {name}: {error.GetType().Name}: {error.Message}");
        }
    }

    private sealed class MovedClock : TimeProvider
    {
        private long moved, elapsed;
        internal void Move(TimeSpan by) => Interlocked.Add(ref moved, by.Ticks);
        internal void Elapse(TimeSpan by) => Interlocked.Add(ref elapsed, (long)(by.TotalSeconds * TimestampFrequency));
        public override long GetTimestamp() => base.GetTimestamp() + Interlocked.Read(ref elapsed);
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddTicks(Interlocked.Read(ref moved));
    }

    /// <summary>The guard's real front door and exit. This account plays the sender.</summary>
    private sealed class Guard : IAsyncDisposable
    {
        private readonly GuardFrontDoor door;
        private readonly string socket;
        internal GuardExit Exit { get; }

        internal Guard(Provider openAi, GuardAdmission? admit = null, Func<CancellationToken, Task<Socket>>? dial = null, TimeProvider? clock = null)
        {
            var me = PosixPrivateStorage.User;
            var time = clock ?? TimeProvider.System;
            Exit = new(admit ?? (_ => time.GetUtcNow().AddSeconds(50)), time, dial ?? openAi.Dial);
            var folder = Path.Combine(fixture, "e" + folders++);
            Directory.CreateDirectory(folder);
            socket = Path.Combine(folder, GuardFrontDoor.SocketName);
            door = GuardFrontDoor.Open(folder, new(me + 1, me, me + 2),
                new Dictionary<GuardOperation, GuardHandler> { [GuardOperation.Connect] = Exit.ConnectAsync });
        }

        internal Task<GuardReply?> Token() => Token(new("chatgpt", GuardOperation.Token));

        private async Task<GuardReply?> Token(GuardRequest request)
        {
            using var connection = await Connect();
            return await Exchange(connection, request);
        }

        // Announces the call, names it as the sender, then starts TLS on the same connection when a certificate is expected.
        internal async Task<Call> Call(GuardPermit permit, X509Certificate2? certificate, bool announce = true)
        {
            if (announce) await Announce(Exit, permit);
            var connection = await Connect();
            var reply = await Exchange(connection, new("chatgpt", GuardOperation.Connect,
                Details(new { dispatch = permit.Dispatch, permitSha256 = permit.PermitSha256 })));
            if (certificate is null || reply is not { Refusal: null }) return new(connection, reply, null);
            var tls = new SslStream(new NetworkStream(connection), false, (_, seen, _, errors) =>
                seen?.GetCertHashString() == certificate.GetCertHashString() && (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0);
            await tls.AuthenticateAsClientAsync(GuardExit.Host).WaitAsync(TimeSpan.FromSeconds(10));
            return new(connection, reply, tls);
        }

        private async Task<Socket> Connect()
        {
            var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket));
            return connection;
        }

        private static async Task<GuardReply?> Exchange(Socket connection, GuardRequest request)
        {
            var message = GuardMessages.Write(request);
            var frame = new byte[message.Length + 4];
            BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)message.Length);
            message.CopyTo(frame, 4);
            for (var sent = 0; sent < frame.Length;) sent += await connection.SendAsync(frame.AsMemory(sent));
            // Read exactly one reply. Later bytes belong to the call.
            await using var stream = new NetworkStream(connection, ownsSocket: false);
            var length = new byte[4];
            await stream.ReadExactlyAsync(length);
            var reply = new byte[BinaryPrimitives.ReadUInt32BigEndian(length)];
            await stream.ReadExactlyAsync(reply);
            return GuardMessages.ReadReply(reply);
        }

        public ValueTask DisposeAsync() => door.DisposeAsync();
    }

    private sealed record Call(Socket Connection, GuardReply? Reply, SslStream? Tls) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Connection.Dispose();
            if (Tls is not null) await Tls.DisposeAsync();
        }
    }

    /// <summary>A simulated OpenAI: a TLS server that repeats what it gets, or sends a fixed number of bytes and leaves.</summary>
    private sealed class Provider : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly MemoryStream raw = new();
        private readonly int farewell;
        private int open, connections;
        internal X509Certificate2 Certificate => Shared;
        internal int Open => Volatile.Read(ref open);
        internal int Connections => Volatile.Read(ref connections);
        internal byte[] Raw() { lock (raw) return raw.ToArray(); }
        internal int FirstByte => Raw() is [var first, ..] ? first : -1;

        internal Provider(int farewell = 0)
        {
            this.farewell = farewell;
            listener.Start();
            _ = Accept();
        }

        // One certificate for all checks. macOS keeps its key in a temporary keychain until it is disposed.
        internal static readonly X509Certificate2 Shared = MakeCertificate();

        private static X509Certificate2 MakeCertificate()
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=Simulated OpenAI", key, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(GuardExit.Host);
            request.CertificateExtensions.Add(names.Build());
            using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
            return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
        }

        internal async Task<Socket> Dial(CancellationToken token)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(listener.LocalEndpoint, token);
            return socket;
        }

        private async Task Accept()
        {
            try { while (true) _ = Serve(await listener.AcceptSocketAsync(stop.Token)); }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task Serve(Socket socket)
        {
            Interlocked.Increment(ref connections);
            Interlocked.Increment(ref open);
            try
            {
                await using var tls = new SslStream(new Recorder(new NetworkStream(socket, ownsSocket: true), raw));
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Certificate }, stop.Token);
                var buffer = new byte[65536];
                int count;
                while ((count = await tls.ReadAsync(buffer, stop.Token)) > 0)
                {
                    if (farewell == 0) { await tls.WriteAsync(buffer.AsMemory(0, count), stop.Token); continue; }
                    for (var left = farewell; left > 0; left -= buffer.Length)
                        await tls.WriteAsync(buffer.AsMemory(0, Math.Min(left, buffer.Length)), stop.Token);
                    return;
                }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or SocketException or ObjectDisposedException or System.Security.Authentication.AuthenticationException) { }
            finally { socket.Dispose(); Interlocked.Decrement(ref open); }
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            listener.Stop();
        }
    }

    /// <summary>Keeps a copy of the first bytes that arrive on the wire.</summary>
    private sealed class Recorder(Stream inner, MemoryStream seen) : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            var count = await inner.ReadAsync(buffer, token);
            lock (seen) if (seen.Length < 65536) seen.Write(buffer.Span[..count]);
            return count;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) => inner.WriteAsync(buffer, token);
        public override Task FlushAsync(CancellationToken token) => inner.FlushAsync(token);
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); }
    }
}
