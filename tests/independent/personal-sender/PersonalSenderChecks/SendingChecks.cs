using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Confluxor.Worker.Transport;
using Microsoft.AspNetCore.Http;
using static Checks;

/// <summary>One call of the sender that works with the guard: proof, token, connection, one-use claim, then the send.</summary>
internal static class SendingChecks
{
    internal static async Task Run(Checks checks)
    {
        var log = new StringWriter();
        var error = Console.Error;
        Console.SetError(TextWriter.Synchronized(log));
        try { await Cases(checks); }
        finally { Console.SetError(error); }

        await checks.Check("the sender's log holds no token and no proof", () =>
        {
            var text = log.ToString();
            Require(text.Contains("stage=guard reason=guard-busy", StringComparison.Ordinal), "no reason for a refusal");
            Require(!text.Contains(Fixture.Token, StringComparison.Ordinal) && !text.Contains("\"signature\"", StringComparison.Ordinal) &&
                !text.Contains("ES256", StringComparison.Ordinal), "a secret or a proof");
        }, macOnly: true);
    }

    private static async Task Cases(Checks checks)
    {
        Task Case(string name, Func<Fixture, Task> body, Func<Fixture, Fixture>? setup = null) => checks.Check(name, async () =>
        {
            var made = new Fixture(checks);
            await using var fixture = setup?.Invoke(made) ?? made;
            await body(fixture);
        }, macOnly: true); // The rule for three accounts is only for macOS.

        await Case("a call goes token, connect, scheduler, claim, send, over the guard's connection", async f =>
        {
            Is(await f.Receive(), ExecutionStatus.Succeeded);
            Require(string.Join(' ', f.Steps) == "token connect scheduler claim send", string.Join(' ', f.Steps));
            Require(f.Sent == 1 && await f.OverGuard == "call bytes", "the call did not use the guard's connection");
            Require(f.Bearer == Fixture.Token, "another token");
            Require(!f.Files().Any(file => Encoding.Latin1.GetString(File.ReadAllBytes(file)).Contains(Fixture.Token, StringComparison.Ordinal)),
                "the token is on disk");
        });
        await Case("the guard hears the hash of the exact permit", async f =>
        {
            await f.Receive();
            Require(f.Connected is { } asked && asked.GetProperty("dispatch").GetGuid() == f.Permit.Scope.Dispatch &&
                asked.GetProperty("permitSha256").GetString() == DedicatedProviderSender.Digest(f.PermitBytes), "another call");
        });
        await Case("the same permit cannot send twice", async f =>
        {
            Is(await f.Receive(), ExecutionStatus.Succeeded);
            var again = await f.Receive();
            Require(again?.Status != ExecutionStatus.Succeeded && again?.NotSent != true && f.Sent == 1, "a second send or a false 'not sent'");
        });
        foreach (var stage in new[] { "token", "connect", "scheduler" })
            await Case($"duplicates and an outcome read leave the first call alone at {stage}", async f =>
            {
                var first = await WhileHeld(f, stage, async () =>
                {
                    var duplicate = await f.Receive();
                    var badProof = await f.Receive("{}"u8.ToArray());
                    var outcome = await f.Outcome();
                    Unknown(f, duplicate);
                    Unknown(f, badProof);
                    Require(outcome is (404, null) && !Directory.Exists(f.Claim), "outcome read fenced a running call");
                });
                Is(first, ExecutionStatus.Succeeded);
                Require(f.Sent == 1 && await f.Outcome() is (200, { Status: ExecutionStatus.Succeeded, NotSent: false }),
                    "missing successful outcome");
            });
        await Case("a different dispatch for the same work leaves the first call alone", async f =>
        {
            var first = await WhileHeld(f, "scheduler", async () =>
            {
                f.NewDispatch();
                Unknown(f, await f.Receive());
                Require(!Directory.Exists(f.Claim), "the other dispatch claimed the work");
            });
            Is(first, ExecutionStatus.Succeeded);
            Require(f.Sent == 1, "expected one send");
        });
        await Case("after a duplicate the guard can still refuse the first call as not sent", async f =>
        {
            var first = await WhileHeld(f, "token", async () =>
            {
                Unknown(f, await f.Receive());
                Require(!Directory.Exists(f.Claim), "duplicate claimed the work");
            }, refuse: true);
            Require(first is { NotSent: true } && f.Sent == 0 && await f.Outcome() is (200, { NotSent: true }),
                "missing guard refusal");
        });
        await Case("an outcome read fences work that never started", async f =>
        {
            Require(await f.Outcome() is (200, { NotSent: true }) && Directory.Exists(f.Claim), "unused permit not fenced");
            Require(await f.Receive() is { Status: not ExecutionStatus.Succeeded } && f.Sent == 0, "sent after the fence");
        });

        foreach (var apart in new[] { false, true })
            await Case(apart ? "the same dispatch at the same moment in two senders that share only the permit ledger is sent exactly once"
                : "the same dispatch twice at the same moment is sent exactly once", async f =>
            {
                // In one sender only the first request should reach the claim. In two senders both wait just
                // before the claim so that only the shared ledger can decide.
                // Many rounds, because a claim that looks first and creates afterwards fails only now and then.
                using var together = new Barrier(2);
                if (apart) f.OnScheduler = () => Require(together.SignalAndWait(TimeSpan.FromSeconds(10)), "only one request came as far as the claim");
                for (int round = 1, before = 0; round <= 50; round++)
                {
                    var both = await Task.WhenAll(Task.Run(() => f.Receive(apart: apart)), Task.Run(() => f.Receive(apart: apart)));
                    var after = f.Steps.Count(step => step == "send");
                    var (sent, answers, unsent) = (after - before, both.Count(receipt => receipt?.Status == ExecutionStatus.Succeeded), both.Count(receipt => receipt?.NotSent == true));
                    Require((sent, answers, unsent) is (1, 1, 0),
                        $"round {round}: sent {sent} times, {answers} answers, {unsent} times called unsent");
                    before = after;
                    f.NewDispatch(newWork: true);
                }
            });
        await Case("another dispatch for used work closes its connection and sends nothing", async f =>
        {
            Is(await f.Receive(), ExecutionStatus.Succeeded);
            f.NewDispatch();
            var again = await f.Receive();
            Require(again?.Status != ExecutionStatus.Succeeded && again?.NotSent != true && f.Sent == 1, "sent again");
            await f.Closed(2);
        });

        foreach (var reason in new[] { "busy", "unavailable", "not-permitted" })
            await Case($"the guard answers '{reason}' to token: nothing is sent and the permit is provably unused", async f =>
            {
                await f.NotSent("guard-" + reason);
                Require(string.Join(' ', f.Steps) == "token", string.Join(' ', f.Steps));
            }, f => { f.OnToken = () => Refuse(reason); return f; });
        await Case("the guard answers 'unavailable' to connect: nothing is sent and the permit is provably unused", async f =>
        {
            await f.NotSent("guard-unavailable");
            Require(string.Join(' ', f.Steps) == "token connect", string.Join(' ', f.Steps));
        }, f => { f.OnConnect = () => Refuse("unavailable"); return f; });
        await Case("after a refusal the same work can never be sent later", async f =>
        {
            f.OnConnect = () => Refuse("unavailable");
            await f.NotSent();
            f.OnConnect = () => Done;
            f.NewDispatch();
            Require((await f.Receive())?.Status != ExecutionStatus.Succeeded && f.Sent == 0, "sent after 'not sent'");
        });
        await Case("without a guard nothing is sent", async f =>
        {
            await f.DisposeGuard();
            await f.NotSent("guard-unreachable");
        });
        await Case("a token that ends before the permit is refused before connect", async f =>
        {
            await f.NotSent("guard-token-expires");
            Require(!f.Steps.Contains("connect"), "connected");
        }, f => { f.TokenEnds = f.Clock.Now.AddSeconds(99); return f; });
        await Case("a token that ends exactly with the permit is enough", async f => Is(await f.Receive(), ExecutionStatus.Succeeded),
            f => { f.TokenEnds = f.Clock.Now.AddSeconds(100); return f; });

        await Case("a missing proof never reaches the guard", async f =>
        {
            Require((await f.Receive(null, direct: true))?.NotSent == true && f.Steps.Count == 0 && f.Sent == 0, "went on");
        });
        var badProofs = new (string Name, Func<Fixture, byte[]> Proof)[]
        {
            ("signed with another key", f => { using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256); return SenderProof.Sign(f.Proof(), other); }),
            ("for another account", f => f.Sign(f.Proof() with { Binding = f.Binding with { AccountSha256 = Hex('0') } })),
            ("for another route", f => f.Sign(f.Proof() with { Binding = f.Binding with { RouteSha256 = Hex('0') } })),
            ("that has expired", f => f.Sign(f.Proof() with { ObservedUnixMs = f.Now - 60_000, ExpiresUnixMs = f.Now })),
            ("from the future", f => f.Sign(f.Proof() with { ObservedUnixMs = f.Now + 1, ExpiresUnixMs = f.Now + 60_000 })),
            ("that only continues a call", f => f.Sign(f.Proof() with { Call = f.Call })),
            ("that is not a proof", _ => "{}"u8.ToArray())
        };
        foreach (var (name, proof) in badProofs)
            await Case("a proof " + name + " never reaches the guard", async f =>
            {
                var receipt = await f.Receive(proof(f));
                Require(receipt is { NotSent: true } && f.Steps.Count == 0 && f.Sent == 0, "went on: " + string.Join(' ', f.Steps));
            });
        await Case("an older proof after a newer one is refused", async f =>
        {
            Is(await f.Receive(f.Sign(f.Proof() with { Sequence = 9 })), ExecutionStatus.Succeeded);
            f.NewDispatch(newWork: true);
            Require(await f.Receive(f.Sign(f.Proof() with { Sequence = 8 })) is { NotSent: true } && f.Sent == 1, "an older proof");
        });

        await Case("a withdrawn sender never reaches the guard", async f =>
        {
            f.Withdraw();
            Require(await f.Receive() is { NotSent: true } && f.Steps.Count == 0 && f.Sent == 0, "went on");
        });
        await Stops("a withdrawal", f => f.Withdraw());
        await Stops("the end of the proof during Mac sleep", f => f.Clock.Now += TimeSpan.FromSeconds(60));
        await Stops("the end of the proof after the clock was set back", f =>
            { f.Clock.Elapsed += TimeSpan.FromSeconds(60); f.Clock.Now -= TimeSpan.FromHours(1); });
        await Stops("the permit's deadline", f => f.Clock.Now += TimeSpan.FromSeconds(100));
        async Task Stops(string name, Action<Fixture> change)
        {
            foreach (var step in new[] { "token", "connect", "scheduler" })
                await Case($"{name} during {step} stops the call, which is recorded as not sent", async f =>
                {
                    if (step == "token") f.OnToken = () => { change(f); return null; };
                    else if (step == "connect") f.OnConnect = () => { change(f); return Done; };
                    else f.OnScheduler = () => change(f);
                    var receipt = await f.Receive();
                    Require(receipt is { NotSent: true, Status: ExecutionStatus.PolicyUnavailable } && f.Sent == 0 && !f.Steps.Contains("claim"), receipt + " went on: " + string.Join(' ', f.Steps));
                    Require(f.Steps.Contains("connect") == (step != "token"), "wrong steps: " + string.Join(' ', f.Steps));
                    if (step != "token") await f.Closed(1);
                    // The record is durable, so the same work can never be sent later.
                    Require(Directory.Exists(f.Claim), "no record");
                });
        }

        // ---- a slow start: the proof must last 15 more seconds just before the permit is used up, or until its deadline

        await Case("a start that leaves the proof exactly 15 seconds goes on", async f =>
        {
            f.OnConnect = () => { f.Pass(45_000); return Done; };
            Is(await f.Receive(), ExecutionStatus.Succeeded);
        });
        var slow = new (string Name, Action<Fixture, Action> Where, Action<Fixture> Wait)[]
        {
            ("connect", (f, wait) => f.OnConnect = () => { wait(); return Done; }, f => f.Pass(45_001)),
            ("token", (f, wait) => f.OnToken = () => { wait(); return null; }, f => f.Pass(45_001)),
            ("the database", (f, wait) => f.OnScheduler = wait, f => f.Pass(45_001)),
            ("connect, while the Mac slept,", (f, wait) => f.OnConnect = () => { wait(); return Done; }, f => f.Clock.Now += TimeSpan.FromMilliseconds(45_001)),
            ("connect, while the clock was set back,", (f, wait) => f.OnConnect = () => { wait(); return Done; },
                f => f.Clock.Elapsed += TimeSpan.FromMilliseconds(45_001)),
            ("all three together", (f, wait) => { f.OnToken = () => { wait(); return null; }; f.OnConnect = () => { wait(); return Done; }; f.OnScheduler = wait; }, f => f.Pass(15_001))
        };
        foreach (var (name, where, wait) in slow)
            await Case($"a start that is too slow at {name} is recorded as not sent", async f =>
            {
                where(f, () => wait(f));
                await f.NotSent("proof-ends-soon", "launch");
                Require(string.Join(' ', f.Steps) == "token connect scheduler", string.Join(' ', f.Steps));
                await f.Closed(1);
                f.NewDispatch();
                (f.OnToken, f.OnConnect, f.OnScheduler) = (null, null, null);
                Require((await f.Receive(f.Sign(f.Proof() with { Sequence = 2 })))?.Status != ExecutionStatus.Succeeded && f.Sent == 0, "sent after 'not sent'");
            });
        await Case("a proof that already ended is recorded as not sent", async f =>
        {
            f.OnConnect = () => { f.Pass(60_000); return Done; };
            await f.NotSent("proof-ends-soon", "launch");
        });
        await Case("a short call is not refused when the proof lasts until its deadline", async f =>
        {
            f.Shorten(50);
            f.OnConnect = () => { f.Pass(46_000); return Done; };
            Is(await f.Receive(), ExecutionStatus.Succeeded);
        });
        await Case("a short call is refused when the proof ends just before its deadline", async f =>
        {
            f.Shorten(61);
            f.OnConnect = () => { f.Pass(50_000); return Done; };
            await f.NotSent("proof-ends-soon", "launch");
        });
        foreach (var (left, enough) in new[] { (14_998, false), (14_999, true) }) // The confirmation includes its last millisecond.
            await Case($"an owner's confirmation with {left} milliseconds left is {(enough ? "enough" : "too short")}", async f =>
            {
                var receipt = await f.Receive(f.Sign(f.Proof() with { OwnerConfirmedUnixMs = f.Now + left - SenderProof.MaximumConfirmationAgeMs }));
                Require(enough ? receipt?.Status == ExecutionStatus.Succeeded : receipt is { NotSent: true } && f.Sent == 0, receipt?.ToString() ?? "none");
            });
        await Case("no proof lasts once the permit's deadline has passed, and asking keeps what the clock showed", f =>
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var spki = key.ExportSubjectPublicKeyInfo();
            var verifier = new SenderProofVerifier(new(spki, Convert.ToHexString(SHA256.HashData(spki)), f.Binding), f.Clock);
            Require(verifier.Verify(SenderProof.Sign(f.Proof() with { Call = null }, key)) == SenderProof.Refusal.None, "refused");
            var brief = verifier.StartCall(f.Call with { PermitDeadlineUnixMs = f.Now + 20_000 })!;
            var other = f.Call with { Dispatch = Guid.NewGuid() };
            Require(brief.LastsFor(15_000), "before the deadline");
            f.Clock.Now += TimeSpan.FromSeconds(20);
            Require(!brief.LastsFor(15_000) && !brief.LastsFor(1), "after the deadline");
            // The Mac slept past the proof. Only this question saw it before the clock was set back.
            f.Clock.Now += TimeSpan.FromSeconds(41);
            Require(!brief.LastsFor(1), "after the proof");
            f.Clock.Now -= TimeSpan.FromSeconds(60);
            Require(verifier.StartCall(other) is null, "another call started with the ended proof");
            return Task.CompletedTask;
        });
        await Case("a renewed proof of the same call counts, and a proof that ended never does", f =>
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var spki = key.ExportSubjectPublicKeyInfo();
            var verifier = new SenderProofVerifier(new(spki, Convert.ToHexString(SHA256.HashData(spki)), f.Binding), f.Clock);
            byte[] Signed(long sequence, SenderProof.Call? call) => SenderProof.Sign(f.Proof() with { Sequence = sequence, Call = call }, key);
            Require(verifier.Verify(Signed(1, null)) == SenderProof.Refusal.None, "refused");
            var call = verifier.StartCall(f.Call)!;
            Require(call.LastsFor(60_000) && !call.LastsFor(60_001), "the first proof");
            f.Pass(50_000);
            Require(!call.LastsFor(15_000) && call.LastsFor(10_000), "after 50 seconds");
            Require(call.Renew(SenderProof.Sign(f.Proof() with { Sequence = 2, Call = f.Call, ExpiresUnixMs = f.Now + 45_000 }, key)) == SenderProof.Refusal.None && call.LastsFor(15_000), "renewed");
            Require(call.LastsFor(45_000) && !call.LastsFor(45_001), "the renewed proof");
            f.Pass(46_000);
            Require(!call.LastsFor(1) && call.Renew(SenderProof.Sign(f.Proof() with { Sequence = 3, Call = f.Call, ExpiresUnixMs = f.Now + 1_000 }, key)) == SenderProof.Refusal.Lapsed && !call.LastsFor(1), "revived");
            return Task.CompletedTask;
        });

        await Case("a refusal by the scheduler closes the connection and claims nothing by sending", async f =>
        {
            f.Allowed = false;
            Require(await f.Receive() is { NotSent: true } && f.Sent == 0, "went on");
            await f.Closed(1);
        });
        await Case("a caller that leaves while the guard answers stops the call", async f =>
        {
            using var caller = new CancellationTokenSource();
            f.OnToken = () => { caller.Cancel(); Thread.Sleep(200); return null; };
            Require(await f.Receive(token: caller.Token) is { NotSent: true } && f.Sent == 0 && !f.Steps.Contains("connect"), "went on");
        });
        foreach (var (name, failure) in new (string, Exception)[] { ("an I/O error", new IOException("made up")), ("a cancelled operation", new OperationCanceledException()),
            ("a database error", (Exception)RuntimeHelpers.GetUninitializedObject(typeof(Confluxor.Persistence.PostgreSql.PostgreSqlPersistenceException))), ("another error", new InvalidOperationException("made up")) })
            await Case($"a scheduler that fails with {name} leaves the call recorded as not sent", async f =>
            {
                f.OnScheduler = () => throw failure;
                Require(await f.Receive() is { NotSent: true } && f.Sent == 0, "uncertain");
                await f.Closed(1);
            });
        await Case("a token that ends exactly with the permit is enough while the clock runs on", async f =>
        {
            f.TokenEnds = f.Permit.Deadline;
            f.Clock.Tick = TimeSpan.FromMilliseconds(1);
            Is(await f.Receive(), ExecutionStatus.Succeeded);
        });
        await Case("a call that failed after its claim is never called unsent", async f =>
        {
            f.OnSend = () => throw new HttpRequestException("made up");
            Require(await f.Receive() is { NotSent: false, Status: not ExecutionStatus.Succeeded } && f.Sent == 1, "called unsent");
        });
        await Case("a transport that cannot start closes the connection", async f =>
        {
            f.BreakTransport = true;
            var receipt = await f.Receive();
            Require(receipt is { NotSent: false } && receipt.Status != ExecutionStatus.Succeeded, "a used permit was called unsent");
            await f.Closed(1);
        });

        var wrongSettings = new (string Name, Func<DedicatedProviderSender.Configuration, DedicatedProviderSender.Configuration> Change)[]
        {
            ("still names a saved token", c => c with { SubscriptionCredentialSha256 = Hex('9') }),
            ("names another account", c => c with { SubscriptionGrantBindingSha256 = Hex('9') }),
            ("names no account", c => c with { SubscriptionGrantBindingSha256 = null }),
            ("names another transport", c => c with { TransportPolicy = "hybrid-required" }),
            ("names one account for owner and sender", c => c with { WorkerUid = c.SenderUid })
        };
        foreach (var (name, change) in wrongSettings)
            await checks.Check("a configuration that " + name + " never reaches the guard", async () =>
            {
                await using var f = new Fixture(checks, change);
                Require((await f.Receive())?.Status != ExecutionStatus.Succeeded && f.Steps.Count == 0 && f.Sent == 0, "went on: " + string.Join(' ', f.Steps));
            }, macOnly: true);
        await Case("trust for another model, address, installation or profile fits no configuration", f =>
        {
            Require(f.Route(f.Binding).Matches(f.Configuration), "the right one");
            foreach (var other in new[] { f.Binding with { Model = "other" }, f.Binding with { Destination = "https://other.example.invalid/" },
                f.Binding with { Deployment = Guid.NewGuid() }, f.Binding with { Profile = "other" } })
                Require(!f.Route(other).Matches(f.Configuration), "accepted " + other);
            return Task.CompletedTask;
        });
        await Case("without the guard's settings, the new configuration sends nothing", async f =>
        {
            f.WithoutGuard = true;
            Require((await f.Receive())?.Status != ExecutionStatus.Succeeded && f.Sent == 0 && f.Steps.Count == 0, "went on");
        });

        var headers = new (string Name, string[] Values)[]
        {
            ("no proof", []), ("two proofs", ["{}", "{}"]), ("an empty proof", [""]), ("a proof that is too long", [new string('a', 4097)]),
            ("a proof with other characters", ["{\u00e9}"]), ("a proof with a control character", ["{\t}"])
        };
        foreach (var (name, values) in headers)
            await Case("a request with " + name + " is refused before its permit is read", async f =>
            {
                var (status, read) = await f.Post(values);
                Require(status == 403 && read == 0 && f.Steps.Count == 0 && f.Sent == 0, $"{status} after {read} bytes");
            });
        await Case("a proof of exactly 4096 characters is read", f =>
        {
            Require(PersonalGuardedRoute.ReadProof(new HeaderDictionary { [PersonalGuardedRoute.ProofHeader] = new string('a', 4096) })?.Length == 4096, "refused");
            return Task.CompletedTask;
        });
        await Case("a request with its permit and proof sends once", async f =>
        {
            var (status, _) = await f.Post([Encoding.ASCII.GetString(f.Sign(f.Proof()))]);
            Require(status == 200 && f.Sent == 1, status.ToString());
        });
    }

    // How one call lends its connection to the native library, which works on its own copy.
    internal static async Task Handover(Checks checks)
    {
        var path = Path.Combine(checks.Folder(0b111_000_000), "s");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(4);
        await checks.Check("a call borrows its connection, closes it and leaves no .NET handle in memory", async () =>
        {
            var handles = new List<WeakReference>();
            for (var i = 0; i < 20; i++) await One(handles, fail: i % 2 == 1);
            for (var i = 0; i < 4; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            var alive = handles.Count(handle => handle.IsAlive);
            Require(alive <= 2, alive + " of 20 stay"); // The last one may still be on the stack.
        });
        await checks.Check("a second request is refused, also while the first one runs", async () =>
        {
            var (connection, peer) = await Pair();
            using var _ = peer;
            using ManualResetEventSlim started = new(), finish = new();
            var one = new HybridCurlTransport.OneCall(connection);
            var first = Task.Run(() => one.Use(_ => { started.Set(); finish.Wait(10_000); return 5; }));
            Require(started.Wait(10_000), "not started");
            var asked = 0;
            string Second()
            {
                try { one.Use(_ => ++asked); return "accepted"; }
                catch (HttpRequestException error) { return error.Message; }
            }
            var during = Second();
            finish.Set();
            Require(await first == 5 && during == "The open connection was already used." && Second() == during && asked == 0, during);
        });
        await checks.Check("a connection that was closed before its call is not used", async () =>
        {
            var (connection, peer) = await Pair();
            using var _ = peer;
            connection.Dispose();
            var asked = 0;
            try { new HybridCurlTransport.OneCall(connection).Use(_ => ++asked); }
            catch (HttpRequestException) { Require(asked == 0, "used"); return; }
            throw new InvalidOperationException("accepted");
        });

        async Task<(Socket Connection, Socket Peer)> Pair()
        {
            var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await connection.ConnectAsync(new UnixDomainSocketEndPoint(path));
            return (connection, await listener.AcceptAsync());
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        async Task One(List<WeakReference> handles, bool fail)
        {
            var (connection, peer) = await Pair();
            using var _ = peer;
            var buffer = new byte[4];
            var waiting = connection.ReceiveAsync(buffer.AsMemory()); // As in the client: the read waits for the guard.
            await peer.SendAsync(new byte[4]);
            await waiting;
            handles.Add(new(connection.SafeHandle));
            try
            {
                Require(new HybridCurlTransport.OneCall(connection).Use(number => fail ? throw new IOException() : (int)write(number, buffer, 1)) == 1, "not usable");
                Require(await peer.ReceiveAsync(buffer) == 1, "nothing arrived");
            }
            catch (IOException) when (fail) { }
            Require(connection.SafeHandle.IsClosed && await peer.ReceiveAsync(buffer) == 0, "still open after the call");
        }
    }

    [DllImport("libc")] private static extern nint write(int file, byte[] bytes, nint count);

    private static void Unknown(Fixture f, DedicatedSubscriptionHandoff.Receipt? receipt) =>
        Require(receipt is { Status: ExecutionStatus.UnknownProviderOutcome, NotSent: false, Text: null, Usage: null } &&
            receipt.Dispatch == f.Permit.Scope.Dispatch && receipt.PermitSha256 == DedicatedProviderSender.Digest(f.PermitBytes),
            $"expected unknown for this permit, got {receipt?.Status}, NotSent={receipt?.NotSent}");

    private static async Task<DedicatedSubscriptionHandoff.Receipt?> WhileHeld(Fixture f, string stage, Func<Task> during, bool refuse = false)
    {
        var timeout = TimeSpan.FromSeconds(10);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        void Hold()
        {
            if (reached.TrySetResult()) Require(release.Wait(timeout), "first call was never released");
        }
        if (stage == "token") f.OnToken = () => { Hold(); return refuse ? Refuse("busy") : null; };
        else if (stage == "connect") f.OnConnect = () => { Hold(); return Done; };
        else f.OnScheduler = Hold;

        var first = Task.Run(() => f.Receive());
        DedicatedSubscriptionHandoff.Receipt? receipt;
        try
        {
            await reached.Task.WaitAsync(timeout);
            await during().WaitAsync(timeout);
        }
        finally
        {
            release.Set();
            receipt = await first.WaitAsync(timeout);
        }
        return receipt;
    }

    private const string Done = """{"version":1}""";
    private static string Refuse(string reason) => $$"""{"version":1,"refused":"{{reason}}"}""";
    private static string Hex(char value) => new(value, 64);
    private static void Is(DedicatedSubscriptionHandoff.Receipt? receipt, ExecutionStatus expected) =>
        Require(receipt?.Status == expected, receipt?.Status.ToString() ?? "no receipt");

    internal sealed class MovableClock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
        internal TimeSpan Elapsed;
        internal TimeSpan Tick;
        public override DateTimeOffset GetUtcNow() => Now += Tick;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
    }

    /// <summary>A sender folder, its permit key, a guard and a scheduler, all made up. The guard runs as the current
    /// user, because the checks have no second account.</summary>
    private sealed class Fixture : ISenderDispatchAuthority, IAsyncDisposable
    {
        internal const string Token = "made-up-access-token-7f3a";
        private const string Handoff = "made-up-handoff-token";
        private readonly ECDsa guardKey = ECDsa.Create(ECCurve.NamedCurves.nistP256), permitKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly string sender, ledger, socket;
        private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly CancellationTokenSource stop = new();
        private readonly Task serving;
        private readonly List<string> steps = [];
        private readonly TaskCompletionSource<string> overGuard = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly PersonalSenderService service;
        private readonly QualifiedGateway gateway;
        private readonly PersonalGuardedRoute route;
        private readonly byte[] wire;
        private int closed;

        internal MovableClock Clock { get; } = new();
        internal DedicatedProviderSender.Configuration Configuration { get; }
        internal SenderProof.Binding Binding { get; }
        internal DedicatedProviderSender.Permit Permit { get; private set; }
        internal byte[] PermitBytes => JsonSerializer.SerializeToUtf8Bytes(Permit, QualifiedGateway.Json);
        internal SenderProof.Call Call => new(Permit.Scope.Dispatch, DedicatedProviderSender.Digest(PermitBytes), Permit.Deadline.ToUnixTimeMilliseconds());
        internal long Now => Clock.Now.ToUnixTimeMilliseconds();
        internal DateTimeOffset TokenEnds { get; set; }
        internal Func<string?>? OnToken { get; set; }
        internal Func<string?>? OnConnect { get; set; }
        internal Action? OnScheduler { get; set; }
        internal Action? OnSend { get; set; }
        internal string Claim => Path.Combine(ledger, $"{Permit.Scope.WorkId:N}.inference-permit");
        internal bool Allowed { get; set; } = true;
        internal bool BreakTransport { get; set; }
        internal bool WithoutGuard { get; set; }
        internal int Sent { get; private set; }
        internal string? Bearer { get; private set; }
        internal JsonElement? Connected { get; private set; }
        internal Task<string> OverGuard => overGuard.Task.WaitAsync(TimeSpan.FromSeconds(10));
        internal IReadOnlyList<string> Steps { get { lock (steps) return [.. steps]; } }

        internal Fixture(Checks checks, Func<DedicatedProviderSender.Configuration, DedicatedProviderSender.Configuration>? change = null)
        {
            TokenEnds = Clock.Now.AddHours(1);
            sender = checks.Folder(0b111_000_000);
            ledger = checks.Folder(0b111_000_000);
            socket = checks.Folder(0b111_000_000);
            var me = PosixPrivateStorage.User;
            var installation = new PersonalSenderInstallation(Guid.NewGuid(), null);
            service = new(1, PersonalSenderService.ExpectedPurpose, installation.Deployment, null, me + 1, me, me + 2, sender, socket);
            var limits = PersonalBuildLimits.PilotCeilings;
            var native = new NativeInferenceRoute("chatgpt-direct", NativeInferenceRoute.ChatGpt, "model-1", "registered-oauth", 4096, 1024, 120)
            {
                SubscriptionInputLimits = SubscriptionInputLimits.Default,
                PersonalBuildBudget = new(limits.FinalUtf8Bytes, limits.WritableExcerptBytes, limits.RawStreamBytes,
                    limits.CoordinationSeconds, limits.CatalogueValiditySeconds)
            };
            using var ledgerHandle = PosixPrivateStorage.OpenDirectory(ledger);
            var authority = permitKey.ExportSubjectPublicKeyInfo();
            Configuration = new DedicatedProviderSender.Configuration(1, me, me + 1, native, DedicatedProviderSender.Digest(authority), 4096, null,
                "included", null, null, PermitLedgerDirectory: ledger, PermitLedgerIdentity: PosixPrivateStorage.Identity(ledgerHandle),
                SubscriptionGrantBindingSha256: Hex('B'), RequireCommittedHandoff: true) { PersonalInstallation = installation };
            Configuration = change?.Invoke(Configuration) ?? Configuration;
            var configuration = JsonSerializer.SerializeToUtf8Bytes(Configuration, QualifiedGateway.Json);
            Store("configuration.json", configuration);
            Store("authorization.der", authority);
            Store("permit-authority.pkcs8", permitKey.ExportPkcs8PrivateKey());
            Store("handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes(Handoff)));

            Binding = new(installation.Deployment, null, Hex('A'), Hex('B'), native.Model, native.Endpoint.AbsoluteUri, Hex('C'), Hex('D'), Hex('E'), Hex('F'));
            route = Route(Binding);
            var evidence = new PersonalSubscriptionQualification.Observation(PersonalSubscriptionQualification.EvidenceKind, installation,
                Guid.NewGuid(), native.Id, native.Model, "https://localhost:4321/made-up", DedicatedProviderSender.Digest(configuration), Hex('1'),
                Hex('2'), Configuration.AuthorizationKeySha256, Hex('B'), Hex('3'), Clock.Now, Clock.Now.AddMinutes(30));
            gateway = QualifiedGateway.FromPersonalCatalogue(new(evidence, Hex('4'), Configuration, Clock.Now.AddHours(1), [], Clock.Now), Clock, () => true);

            const string prompt = "Made-up request.";
            wire = OpenAiResponsesProvider.SubscriptionPayload(native.Model, prompt);
            var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "revision");
            var binding = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch, 1, native.Id, native.Model,
                ExecutionFunding.Subscription, gateway.EvidenceDigest, null, scope.Revision, Hex('5')) { PersonalProviderManagedSubscription = true };
            Permit = new(1, "exclusive-provider-send-v1", scope, DedicatedProviderSender.Digest(configuration), native.Endpoint.AbsoluteUri, native.Model,
                prompt, DedicatedProviderSender.Digest(wire), Configuration.InputTokens, native.OutputTokens, Configuration.PriceVersion, 0,
                Clock.Now, Clock.Now.AddSeconds(100), binding) { WorkspaceSubscriptionInputLimits = SubscriptionInputLimits.Default };

            listener.Bind(new UnixDomainSocketEndPoint(service.GuardSocket));
            listener.Listen(4);
            serving = Task.Run(ServeAsync);
        }

        internal PersonalGuardedRoute Route(SenderProof.Binding binding)
        {
            var key = guardKey.ExportSubjectPublicKeyInfo();
            return new(service, binding, new(new(key, Convert.ToHexString(SHA256.HashData(key)), binding), Clock),
                new PersonalGuardClient(service.GuardSocket, PosixPrivateStorage.User), Transport);
        }

        internal SenderProof.Payload Proof() => new(1, SenderProof.Purpose, Binding, Now - 1000, 1, Now, Now + 60_000, null);
        internal byte[] Sign(SenderProof.Payload proof) => SenderProof.Sign(proof, guardKey);

        internal void NewDispatch(bool newWork = false)
        {
            var scope = Permit.Scope with { Dispatch = Guid.NewGuid(), WorkId = newWork ? Guid.NewGuid() : Permit.Scope.WorkId };
            Permit = Permit with { Scope = scope, DispatchBinding = Permit.DispatchBinding with { Dispatch = scope.Dispatch, Job = scope.WorkId } };
        }

        internal void Shorten(int seconds) => Permit = Permit with { Deadline = Permit.Issued.AddSeconds(seconds) };
        internal void Pass(int milliseconds)
        {
            Clock.Now += TimeSpan.FromMilliseconds(milliseconds);
            Clock.Elapsed += TimeSpan.FromMilliseconds(milliseconds);
        }

        internal void Withdraw() => Store("withdrawn", [1]);
        internal IEnumerable<string> Files() => new[] { sender, ledger }.SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories));

        private DedicatedSubscriptionAuthority Authority(PersonalGuardedRoute? own = null) => new(sender, gateway, service.Deployment, this)
        {
            PinnedPersonalTransport = true, PersonalInstallation = new(service.Deployment, null), Guarded = WithoutGuard ? null : own ?? route,
            FixtureTransport = (_, _) => throw new InvalidOperationException("The call left without the guard.")
        };

        internal async Task<DedicatedSubscriptionHandoff.Receipt?> Receive(byte[]? proof = null, bool direct = false, CancellationToken token = default, bool apart = false)
        {
            var own = apart ? Route(Binding) : route; // Apart: a second sender with its own proof checker.
            return await Authority(own).ExecuteAsync(new MemoryStream(PermitBytes), token, direct && proof is null ? null : own.Accept(proof ?? Sign(Proof())));
        }

        internal async Task NotSent(string? reason = null, string stage = "guard")
        {
            var log = Console.Error;
            var own = new StringWriter();
            Console.SetError(TextWriter.Synchronized(own));
            DedicatedSubscriptionHandoff.Receipt? receipt;
            try { receipt = await Receive(); }
            finally { Console.SetError(log); log.Write(own.ToString()); }
            Require(receipt is { NotSent: true } && Sent == 0, "not provably unsent: " + receipt);
            Require(reason is null || own.ToString().Contains($"stage={stage} reason={reason}\n", StringComparison.Ordinal), own.ToString());
        }

        internal async Task<(int Status, DedicatedSubscriptionHandoff.Receipt? Receipt)> Outcome()
        {
            var context = new DefaultHttpContext();
            context.Request.Scheme = "https";
            context.Request.ContentType = DedicatedSubscriptionHandoff.OutcomeMediaType;
            context.Request.Headers.Authorization = "Bearer " + Handoff;
            context.Request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(Permit.DispatchBinding, QualifiedGateway.Json));
            var result = await Authority().HandleAsync(context);
            return result is IValueHttpResult { Value: DedicatedSubscriptionHandoff.Outcome outcome }
                ? (200, outcome.Receipt) : ((result as IStatusCodeHttpResult)?.StatusCode ?? 0, null);
        }

        internal async Task<(int Status, long Read)> Post(string[] proofs)
        {
            var context = new DefaultHttpContext();
            context.Request.Scheme = "https";
            context.Request.ContentType = "application/json";
            context.Request.Headers.Authorization = "Bearer " + Handoff;
            if (proofs.Length > 0) context.Request.Headers[PersonalGuardedRoute.ProofHeader] = proofs;
            var body = new MemoryStream(PermitBytes);
            context.Request.Body = body;
            var result = await Authority().HandleAsync(context);
            return (result is IStatusCodeHttpResult { StatusCode: { } status } ? status : 200, body.Position);
        }

        /// <summary>Waits until the sender has closed this many of the guard's connections for calls.</summary>
        internal async Task Closed(int count)
        {
            for (var tries = 0; Volatile.Read(ref closed) < count; tries++)
            {
                Require(tries < 100, "the connection stays open");
                await Task.Delay(20);
            }
        }

        async Task<Task<T>?> ISenderDispatchAuthority.BeginAsync<T>(ProviderDispatchBinding binding, string task, SubscriptionInputDispatchCheck check,
            DateTimeOffset deadline, Func<CancellationToken, Task<T>> begin, CancellationToken token)
        {
            Step("scheduler");
            OnScheduler?.Invoke();
            if (!Allowed) return null;
            await Task.Yield();
            return begin(token);
        }

        private bool Claimed => Directory.Exists(Claim);

        private void Step(string name)
        {
            lock (steps)
            {
                if (name == "send" && Claimed) steps.Add("claim");
                else if (name != "send" && Claimed && Sent == 0) steps.Add("early-claim");
                steps.Add(name);
            }
        }

        private HttpMessageHandler Transport(Socket connection, Uri endpoint) => BreakTransport
            ? throw new InvalidOperationException("Made-up transport failure.") : new Provider(this, connection, endpoint);

        private sealed class Provider(Fixture fixture, Socket connection, Uri endpoint) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                fixture.Step("send");
                Require(request.RequestUri == endpoint && endpoint == fixture.Configuration.Route.Endpoint &&
                    (await request.Content!.ReadAsByteArrayAsync(token)).AsSpan().SequenceEqual(fixture.wire), "another request");
                fixture.Bearer = request.Headers.Authorization?.Parameter;
                fixture.Sent++;
                fixture.OnSend?.Invoke();
                await connection.SendAsync("call bytes"u8.ToArray(), token);
                var completed = JsonSerializer.Serialize(new { type = "response.completed", response = new { @object = "response",
                    model = fixture.Configuration.Route.Model, status = "completed",
                    usage = new { input_tokens = 13, input_tokens_details = new { cached_tokens = 0 }, output_tokens = 3, total_tokens = 16 },
                    output = new[] { new { type = "message", role = "assistant", status = "completed",
                        content = new[] { new { type = "output_text", text = "made-up answer" } } } } } });
                return new(HttpStatusCode.OK) { Content = new StringContent("data: " + completed + "\n\n", Encoding.UTF8, "text/event-stream") };
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) connection.Dispose();
                base.Dispose(disposing);
            }
        }

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    var connection = await listener.AcceptAsync(stop.Token);
                    _ = AnswerAsync(connection);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task AnswerAsync(Socket connection)
        {
            using var _ = connection;
            var connecting = false;
            try
            {
                using var stream = new NetworkStream(connection);
                var length = new byte[4];
                await stream.ReadExactlyAsync(length, stop.Token);
                var message = new byte[BinaryPrimitives.ReadUInt32BigEndian(length)];
                await stream.ReadExactlyAsync(message, stop.Token);
                var request = JsonDocument.Parse(message).RootElement;
                connecting = request.GetProperty("operation").GetString() == "connect";
                Step(connecting ? "connect" : "token");
                if (connecting) Connected = request.GetProperty("details");
                var answer = (connecting ? OnConnect : OnToken)?.Invoke() ?? (connecting ? Done : JsonSerializer.Serialize(new { version = 1,
                    details = new { accessToken = Token, expiresUnixMs = TokenEnds.ToUnixTimeMilliseconds() } }));
                var bytes = Encoding.UTF8.GetBytes(answer);
                BinaryPrimitives.WriteUInt32BigEndian(length, (uint)bytes.Length);
                await stream.WriteAsync((byte[])[.. length, .. bytes], stop.Token);
                if (!connecting) return;
                using var rest = new MemoryStream();
                await stream.CopyToAsync(rest, stop.Token);
                if (rest.Length > 0) overGuard.TrySetResult(Encoding.UTF8.GetString(rest.ToArray()));
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or SocketException) { }
            if (connecting && !stop.IsCancellationRequested) Interlocked.Increment(ref closed);
        }

        private void Store(string name, byte[] contents)
        {
            using var stream = new FileStream(Path.Combine(sender, name), new FileStreamOptions
                { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
            stream.Write(contents);
        }

        internal async Task DisposeGuard()
        {
            await stop.CancelAsync();
            listener.Dispose();
            await serving;
        }

        public async ValueTask DisposeAsync()
        {
            await DisposeGuard();
            guardKey.Dispose();
            permitKey.Dispose();
        }
    }
}
