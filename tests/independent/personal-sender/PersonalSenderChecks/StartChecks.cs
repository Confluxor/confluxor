using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Microsoft.AspNetCore.Builder;
using static Checks;
using Host = Confluxor.Worker.Inference.DedicatedSubscriptionNativeHost;

/// <summary>Starting the sender under its own account from the installer's files, and one whole call from the Worker's
/// side through the running receiver, a stand-in guard and a stand-in provider.</summary>
internal static class StartChecks
{
    internal static async Task Run(Checks checks)
    {
        var me = PosixPrivateStorage.User;

        // ---- the installer's two files must describe the same sender

        await checks.Check("the installed sender loads", () =>
        {
            using var f = new Installed(checks);
            using var state = f.Open();
            var gateway = state.LoadQualification();
            state.RequirePrivateFiles(gateway);
            Require(!gateway.Current && gateway.StableBuildRoute == f.Route.StableRoute, "another route");
        }, macOnly: true);

        var services = new (string Name, Func<PersonalSenderService, PersonalSenderService> Change)[]
        {
            ("another installation", s => s with { Deployment = Guid.NewGuid() }), ("another profile", s => s with { Profile = "other" }),
            ("another owner", s => s with { OwnerUserId = me + 7 }), ("another sender account", s => s with { SenderUserId = me + 7 }),
        };
        foreach (var (name, change) in services)
            await checks.Check("a start whose settings name " + name + " than the route is refused", () =>
            {
                using var f = new Installed(checks);
                f.Service = change(f.Service);
                Refused(() => f.Open().Dispose(), name);
            }, macOnly: true);

        // ---- the receiver's own settings must match the route

        var receivers = new (string Name, Func<Host.Settings, Host.Settings> Change)[]
        {
            ("another port", s => s with { Port = 4322 }), ("another authority", s => s with { AuthorityEpoch = Guid.NewGuid() }),
            ("another TLS helper", s => s with { MacTlsIngressPath = "/usr/bin/false", MacTlsIngressSha256 = DedicatedProviderSender.Digest(File.ReadAllBytes("/usr/bin/false")) }),
            ("another installation", s => { var other = Guid.NewGuid(); return s with { Deployment = other, PersonalInstallation = s.PersonalInstallation! with { Deployment = other } }; }),
            ("another profile", s => s with { PersonalInstallation = s.PersonalInstallation! with { Profile = "other" } }),
            ("the managed mode", s => s with { PersonalInstallation = null }),
            ("a later start", s => s with { MinimumVerifiedAt = s.MinimumVerifiedAt.AddDays(1).AddHours(-1) })
        };
        foreach (var (name, change) in receivers)
            await checks.Check("receiver settings with " + name + " are refused", () =>
            {
                using var f = new Installed(checks, change);
                Refused(() => { using var state = f.Open(); state.LoadQualification(); }, name);
            }, macOnly: true);
        await checks.Check("receiver settings that differ from their pin are refused", () =>
        {
            using var f = new Installed(checks);
            Refused(() => new Host.Selection(f.Folder, f.Clock, personalSettingsPin: Hex('0'), guarded: f.Start()).Dispose(), "another pin");
            Refused(() => new Host.Selection(f.Folder, f.Clock, guarded: f.Start()).Dispose(), "no pin");
        }, macOnly: true);
        await checks.Check("a sender folder other than the installed one is refused", () =>
        {
            using var f = new Installed(checks);
            var copy = checks.Folder(0b111_000_000);
            foreach (var file in Directory.EnumerateFiles(f.Folder)) File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
            Refused(() => { using var state = new Host.Selection(copy, f.Clock, personalSettingsPin: f.Pin, guarded: f.Start()); state.LoadQualification(); }, "an exact copy");
        }, macOnly: true);
        await checks.Check("a start whose token hash differs from the route is refused", () =>
        {
            using var f = new Installed(checks, routeChange: r => r with { HandoffTokenSha256 = Hex('0') });
            using var state = f.Open();
            var gateway = state.LoadQualification();
            Refused(() => state.RequirePrivateFiles(gateway), "another token");
        }, macOnly: true);
        await checks.Check("a changed sender configuration is refused", () =>
        {
            using var f = new Installed(checks);
            File.AppendAllText(Path.Combine(f.Folder, "configuration.json"), " ");
            using var state = f.Open();
            Refused(() => state.LoadQualification(), "changed");
        }, macOnly: true);
        await checks.Check("the metered mode does not take the guard's settings", () =>
        {
            using var f = new Installed(checks, s => s with { Version = 2, MeteredWorkspace = Guid.NewGuid() });
            Refused(() => new Host.Selection(f.Folder, f.Clock, metered: true, personalSettingsPin: f.Pin, guarded: f.Start()).Dispose(), "metered");
        }, macOnly: true);
        await checks.Check("without the guard's settings the same folder is refused", () =>
        {
            using var f = new Installed(checks);
            Refused(() => { using var state = new Host.Selection(f.Folder, f.Clock, personalSettingsPin: f.Pin); state.LoadQualification(allowExpiredCatalogue: true); }, "today's rule");
        }, macOnly: true);

        // ---- one whole call

        await checks.Check("a call goes from the Worker through the guard and back", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove();
            var result = await f.Send();
            Require(result is { Status: ExecutionStatus.Succeeded, FinalResponse: "made-up answer" } && f.Steps == "token connect send", $"{result.Status} {f.Steps}");
        }, macOnly: true);
        await checks.Check("a second call can use the same proof", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove();
            await f.Send();
            Require((await f.Send()).Status == ExecutionStatus.Succeeded && f.Steps == "token connect send token connect send", f.Steps);
        }, macOnly: true);
        await checks.Check("a request without a proof is refused before the guard", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove();
            Require((await f.Send(request => request.Headers.Remove(PersonalGuardedRoute.ProofHeader))).Status == ExecutionStatus.PolicyUnavailable && f.Steps == "", f.Steps);
        }, macOnly: true);
        await checks.Check("a request with a proof for another account is refused before the guard", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove();
            var other = Encoding.ASCII.GetString(f.Sign(f.Proof(9) with { Binding = f.Files.Route.Trust.Binding with { AccountSha256 = Hex('0') } }));
            var result = await f.Send(request => { request.Headers.Remove(PersonalGuardedRoute.ProofHeader); request.Headers.Add(PersonalGuardedRoute.ProofHeader, other); });
            Require(result.Status != ExecutionStatus.Succeeded && f.Steps == "", f.Steps);
        }, macOnly: true);
        await checks.Check("a sender whose guard runs as another account sends nothing", async () =>
        {
            await using var f = await Running.Create(checks, otherGuard: true);
            f.Prove();
            Require((await f.Send()).Status != ExecutionStatus.Succeeded && f.Steps == "", f.Steps);
        }, macOnly: true);
        await checks.Check("results can still be read after the proof has ended", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove();
            await f.Send();
            await f.Send();
            f.Files.Clock.Now += TimeSpan.FromMinutes(5);
            Require(await f.Outcome() == HttpStatusCode.OK, (await f.Outcome()).ToString());
            f.Prove(2);
            Require((await f.Send()).Status == ExecutionStatus.Succeeded, "a new proof does not help");
        }, macOnly: true);

        await checks.Check("an older proof is refused after a newer one came with a refused permit", async () =>
        {
            await using var f = await Running.Create(checks);
            var older = Encoding.ASCII.GetString(f.Sign(f.Proof(1)));
            f.Prove(2);
            Require((await f.Send(configuration: Hex('0'))).Status == ExecutionStatus.PolicyUnavailable && f.Steps == "", "the permit");
            var result = await f.Send(request => { request.Headers.Remove(PersonalGuardedRoute.ProofHeader); request.Headers.Add(PersonalGuardedRoute.ProofHeader, older); });
            Require(result.Status == ExecutionStatus.PolicyUnavailable && f.Steps == "", $"{result.Status} {f.Steps}");
            Require((await f.Send()).Status == ExecutionStatus.Succeeded, "the newer proof");
        }, macOnly: true);
        await checks.Check("a clock set back after a refused permit gives its proof no new time", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove();
            Require((await f.Send(configuration: Hex('0'))).Status == ExecutionStatus.PolicyUnavailable && f.Steps == "", "the permit");
            f.Files.Clock.Elapsed += TimeSpan.FromSeconds(50);
            f.Files.Clock.Now += TimeSpan.FromSeconds(10);
            Require((await f.Send(seconds: 100)).Status == ExecutionStatus.PolicyUnavailable && f.Steps == "token connect", f.Steps);
        }, macOnly: true);
        await checks.Check("a result can still be read after a new certificate and new settings", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove();
            Require((await f.Send()).Status == ExecutionStatus.Succeeded, "not sent");
            await f.Renew();
            var (status, text) = await f.ReadOutcome();
            Require(status == HttpStatusCode.OK && text.Contains("made-up answer", StringComparison.Ordinal), $"{status} {text}");
            f.Prove(2);
            Require((await f.Send()).Status == ExecutionStatus.Succeeded, "a new call");
        }, macOnly: true);

        await checks.Check("a call may last longer than its first proof", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove();
            f.OnSend = () => { f.Files.Clock.Now += TimeSpan.FromSeconds(110); f.Files.Clock.Elapsed += TimeSpan.FromSeconds(110); };
            var result = await f.Send(seconds: 120);
            Require(result is { Status: ExecutionStatus.Succeeded, FinalResponse: "made-up answer" } && f.Steps == "token connect send", $"{result.Status} {f.Steps}");
        }, macOnly: true);
        await checks.Check("a call may not last longer than the owner's confirmation", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove(1, confirmedAgo: TimeSpan.FromDays(30) - TimeSpan.FromSeconds(100));
            Require((await f.Send(seconds: 101)).Status == ExecutionStatus.PolicyUnavailable && f.Steps == "", "too long: " + f.Steps);
            Require((await f.Send(seconds: 100)).Status == ExecutionStatus.Succeeded, "exactly as long");
        }, macOnly: true);
        await checks.Check("a call may not last longer than the route's own limit", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove();
            Require((await f.Send(seconds: 121)).Status == ExecutionStatus.PolicyUnavailable && f.Steps == "", f.Steps);
        }, macOnly: true);
        await checks.Check("a permit from before a change of settings is refused", async () =>
        {
            await using var f = await Running.Create(checks);
            var before = f.Files.Route with { Sender = f.Files.Route.Sender with { Route = f.Files.Route.Sender.Route with { TimeoutSeconds = 119 } } };
            Require(before.StableRoute == f.Files.Route.StableRoute, "another route");
            f.Prove();
            var old = DedicatedProviderSender.Digest(JsonSerializer.SerializeToUtf8Bytes(before.Sender, QualifiedGateway.Json));
            Require((await f.Send(configuration: old)).Status == ExecutionStatus.PolicyUnavailable && f.Steps == "", f.Steps);
            Require((await f.Send()).Status == ExecutionStatus.Succeeded, "a new permit");
        }, macOnly: true);
        await checks.Check("a call that starts too slowly is refused, and the Worker can read later that it was not sent", async () =>
        {
            await using var f = await Running.Create(checks);
            f.Prove();
            f.OnConnect = () => { f.Files.Clock.Now += TimeSpan.FromSeconds(46); f.Files.Clock.Elapsed += TimeSpan.FromSeconds(46); };
            Require((await f.Send(seconds: 120)).Status == ExecutionStatus.PolicyUnavailable && f.Steps == "token connect", f.Steps);
            f.Files.Clock.Now += TimeSpan.FromMinutes(5); // No proof is current any more.
            var (status, text) = await f.ReadOutcome();
            Require(status == HttpStatusCode.OK && JsonDocument.Parse(text).RootElement.GetProperty("receipt").GetProperty("notSent").GetBoolean(), $"{status} {text}");
        }, macOnly: true);

        // ---- the start command

        await checks.Check("the start command refuses a pinned library that cannot be loaded", async () =>
        {
            using var f = new Installed(checks);
            var pin = f.Transport("not a library"u8.ToArray());
            var (code, text) = await Quiet(() => Host.RunGuardedAsync(f.ServicePath, f.RoutePath, f.Pin, pin, checkOnly: true, me));
            Require(code == 1 && !text.Contains(f.Folder, StringComparison.Ordinal), $"{code} {text}");
        }, macOnly: true);
        await checks.Check("the start command refuses files that root did not install", async () =>
        {
            using var f = new Installed(checks);
            foreach (var check in new[] { true, false })
            {
                var (code, text) = await Quiet(() => Host.RunGuardedAsync(f.ServicePath, f.RoutePath, f.Pin, Hex('0'), check));
                Require(code == 1 && !text.Contains(f.Folder, StringComparison.Ordinal), $"{code} {text}");
            }
        }, macOnly: true);
        await checks.Check("the start command refuses a missing connection library", async () =>
        {
            using var f = new Installed(checks);
            Require((await Quiet(() => Host.RunGuardedAsync(f.ServicePath, f.RoutePath, f.Pin, Hex('0'), checkOnly: true, me))).Code == 1, "started");
        }, macOnly: true);
    }

    private static async Task<(int Code, string Text)> Quiet(Func<Task<int>> run)
    {
        var (output, error, text) = (Console.Out, Console.Error, new StringWriter());
        Console.SetOut(TextWriter.Synchronized(text));
        Console.SetError(TextWriter.Synchronized(text));
        try { return (await run(), text.ToString()); }
        finally { Console.SetOut(output); Console.SetError(error); }
    }

    private static string Hex(char value) => new(value, 64);

    /// <summary>The installer's two files and the sender's folder, all made up and owned by the current user.</summary>
    internal sealed class Installed : IDisposable
    {
        internal const string Handoff = "made-up-handoff-token";
        internal readonly ECDsa GuardKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly ECDsa permitKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly string installer;

        internal SendingChecks.MovableClock Clock { get; } = new() { Now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) };
        internal string Folder { get; }
        internal string Sockets { get; }
        internal PersonalSenderRoute Route { get; private set; }
        internal string Pin { get; private set; }
        internal string ServicePath => Path.Combine(installer, "service.json");
        internal string RoutePath => Path.Combine(installer, "route.json");

        private PersonalSenderService service;
        internal PersonalSenderService Service
        {
            get => service;
            set { service = value; Install("service.json", value); }
        }

        internal Installed(Checks checks, Func<Host.Settings, Host.Settings>? change = null, Func<PersonalSenderRoute, PersonalSenderRoute>? routeChange = null)
        {
            var me = PosixPrivateStorage.User;
            installer = checks.Folder();
            Folder = checks.Folder(0b111_000_000);
            Sockets = checks.Folder(0b111_000_000);
            string ledger = checks.Folder(0b111_000_000), guard = checks.Folder(0b111_000_000);
            using var ledgerHandle = PosixPrivateStorage.OpenDirectory(ledger);
            var authority = permitKey.ExportSubjectPublicKeyInfo();
            var example = WorkerChecks.Example(GuardKey, Clock.Now);
            Route = example with { Sender = example.Sender with { SenderUid = me, WorkerUid = me + 1, PermitLedgerDirectory = ledger,
                PermitLedgerIdentity = PosixPrivateStorage.Identity(ledgerHandle), AuthorizationKeySha256 = DedicatedProviderSender.Digest(authority) },
                HandoffTokenSha256 = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(Handoff))) };
            const string ingress = "/usr/bin/true"; // Only checked here. No check starts it.
            if (File.Exists(ingress)) Route = Route with { TlsHelperSha256 = DedicatedProviderSender.Digest(File.ReadAllBytes(ingress)) };
            Route = routeChange?.Invoke(Route) ?? Route;
            service = new(1, PersonalSenderService.ExpectedPurpose, Route.Installation.Deployment, Route.Installation.Profile, me + 1, me, me + 2, Folder, guard);
            Install("service.json", service);
            Install("route.json", Route);

            using var listener = X509CertificateLoader.LoadCertificate(Route.ListenerCertificate);
            using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=made-up database root", rootKey, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            using var root = request.CreateSelfSigned(Clock.Now.AddDays(-1), Clock.Now.AddDays(300));
            var database = Encoding.ASCII.GetBytes(root.ExportCertificatePem());
            var settings = new Host.Settings(1, Route.Port, Route.Installation.Deployment, null, null, DedicatedProviderSender.Digest(Route.ListenerCertificate),
                Route.QualifiedSince, "localhost", 5432, "made_up", "made_up", DedicatedProviderSender.Digest(database), Route.AuthorityEpoch, ingress,
                File.Exists(ingress) ? DedicatedProviderSender.Digest(File.ReadAllBytes(ingress)) : null, Sockets)
                { PersonalInstallation = Route.Installation, QualificationMode = PersonalSubscriptionQualification.EvidenceKind };
            var receiver = JsonSerializer.SerializeToUtf8Bytes(change?.Invoke(settings) ?? settings, QualifiedGateway.Json);
            Pin = DedicatedProviderSender.Digest(receiver);
            Store("native-receiver.json", receiver);
            Store("configuration.json", JsonSerializer.SerializeToUtf8Bytes(Route.Sender, QualifiedGateway.Json));
            Store("listener.pem", Encoding.ASCII.GetBytes(listener.ExportCertificatePem()));
            Store("listener.p12", [1]);
            Store("listener-password", [1]);
            Store("authorization.der", authority);
            Store("permit-authority.pkcs8", permitKey.ExportPkcs8PrivateKey());
            Store("handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes(Handoff)));
            Store("database-password", "made-up"u8.ToArray());
            Store("database-ca.pem", database);
        }

        /// <summary>What an installer writes for a renewed certificate and a new time limit.</summary>
        internal void Renew()
        {
            var sender = Route.Sender with { Route = Route.Sender.Route with { TimeoutSeconds = 119 } };
            Route = Route with { ListenerCertificate = WorkerChecks.Example(GuardKey, Clock.Now).ListenerCertificate, Sender = sender };
            using var listener = X509CertificateLoader.LoadCertificate(Route.ListenerCertificate);
            var settings = JsonSerializer.Deserialize<Host.Settings>(File.ReadAllBytes(Path.Combine(Folder, "native-receiver.json")), QualifiedGateway.Json)!;
            var receiver = JsonSerializer.SerializeToUtf8Bytes(settings with { ListenerCertificateSha256 = DedicatedProviderSender.Digest(Route.ListenerCertificate) }, QualifiedGateway.Json);
            foreach (var name in new[] { "native-receiver.json", "configuration.json", "listener.pem" }) File.Delete(Path.Combine(Folder, name));
            Pin = DedicatedProviderSender.Digest(receiver);
            Store("native-receiver.json", receiver);
            Store("configuration.json", JsonSerializer.SerializeToUtf8Bytes(sender, QualifiedGateway.Json));
            Store("listener.pem", Encoding.ASCII.GetBytes(listener.ExportCertificatePem()));
            Install("route.json", Route);
        }

        /// <summary>The pinned transport folder with this library. Returns the pin of its selection.</summary>
        internal string Transport(byte[] library)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=made-up provider root", key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            using var root = request.CreateSelfSigned(Clock.Now.AddDays(-1), Clock.Now.AddDays(2));
            var (trust, revocations) = (root.RawData, "made up"u8.ToArray());
            var selection = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, librarySha256 = DedicatedProviderSender.Digest(library),
                rootSha256 = DedicatedProviderSender.Digest(trust), revocationsSha256 = DedicatedProviderSender.Digest(revocations) });
            Directory.CreateDirectory(Path.Combine(Folder, "transport"), (UnixFileMode)0b111_000_000);
            Store("transport/bridge.dylib", library);
            Store("transport/root.der", trust);
            Store("transport/revocations.pem", revocations);
            Store("transport/selection.json", selection);
            return DedicatedProviderSender.Digest(selection);
        }

        internal PersonalSenderStart Start() => PersonalSenderStart.Load(ServicePath, RoutePath, Clock, PosixPrivateStorage.User);
        internal Host.Selection Open(PersonalSenderStart? start = null) => new(Folder, Clock, personalSettingsPin: Pin, guarded: start ?? Start());

        private void Install<T>(string name, T value)
        {
            var path = Path.Combine(installer, name);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json));
            File.SetUnixFileMode(path, (UnixFileMode)0b110_100_100);
        }

        private void Store(string name, byte[] contents)
        {
            using var stream = new FileStream(Path.Combine(Folder, name), new FileStreamOptions
                { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
            stream.Write(contents);
        }

        public void Dispose()
        {
            GuardKey.Dispose();
            permitKey.Dispose();
        }
    }

    /// <summary>The running receiver on its private socket, without the TLS program in front of it.</summary>
    private sealed class Running : ISenderDispatchAuthority, IAsyncDisposable
    {
        private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly List<string> steps = [];
        private PersonalProofSource worker;
        private QualifiedGateway gateway;
        private PersonalSenderStart start;
        private Host.Selection state;
        private WebApplication? app;
        private ProviderDispatchBinding? last;

        internal Installed Files { get; }
        internal string Steps { get { lock (steps) return string.Join(' ', steps); } }

        private Running(Checks checks)
        {
            Files = new(checks);
            start = Files.Start();
            state = Files.Open(start);
            worker = new(Files.Route, Files.Clock);
            gateway = worker.Open(Files.Route.StableRoute, null);
            listener.Bind(new UnixDomainSocketEndPoint(Files.Service.GuardSocket));
            listener.Listen(4);
            _ = GuardAsync();
        }

        internal static async Task<Running> Create(Checks checks, bool otherGuard = false)
        {
            var running = new Running(checks);
            // The checks have one account, so the stand-in guard runs as the sender. The installed settings name another.
            var guard = otherGuard ? running.start.Guard(running.Provider)
                : running.start.Guard(running.Provider, new PersonalGuardClient(running.Files.Service.GuardSocket, PosixPrivateStorage.User));
            running.app = Host.Build(running.state, running, running.start, guard);
            await running.app.StartAsync();
            return running;
        }

        /// <summary>A renewal: new installed files, then the sender and the Worker start again.</summary>
        internal async Task Renew()
        {
            await app!.StopAsync();
            await app.DisposeAsync();
            state.Dispose();
            Files.Renew();
            start = Files.Start();
            state = Files.Open(start);
            worker = new(Files.Route, Files.Clock);
            gateway = worker.Open(Files.Route.StableRoute, null);
            app = Host.Build(state, this, start, start.Guard(Provider, new PersonalGuardClient(Files.Service.GuardSocket, PosixPrivateStorage.User)));
            await app.StartAsync();
        }

        internal SenderProof.Payload Proof(long sequence)
        {
            var now = Files.Clock.Now.ToUnixTimeMilliseconds();
            return new(1, SenderProof.Purpose, Files.Route.Trust.Binding, now - 1000, sequence, now, now + 60_000, null);
        }
        internal byte[] Sign(SenderProof.Payload proof) => SenderProof.Sign(proof, Files.GuardKey);
        internal void Prove(long sequence = 1, TimeSpan? confirmedAgo = null)
        {
            var proof = Proof(sequence);
            if (confirmedAgo is { } ago) proof = proof with { OwnerConfirmedUnixMs = (Files.Clock.Now - ago).ToUnixTimeMilliseconds() };
            Require(worker.Accept(Sign(proof)) == SenderProof.Refusal.None, "the Worker refused the proof");
        }
        internal Action? OnConnect { get; set; }
        internal Action? OnSend { get; set; }

        internal async Task<ExecutionResult> Send(Action<HttpRequestMessage>? change = null, int seconds = 50, string? configuration = null)
        {
            const string prompt = "Made-up request.";
            var (sender, now) = (Files.Route.Sender, Files.Clock.Now);
            var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "revision");
            last = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch, 1, sender.Route.Id, sender.Route.Model,
                ExecutionFunding.Subscription, gateway.EvidenceDigest, null, scope.Revision, Hex('5')) { PersonalProviderManagedSubscription = true };
            var permit = new DedicatedProviderSender.Permit(1, "exclusive-provider-send-v1", scope, configuration ?? gateway.Evidence.DedicatedSubscription!.ConfigurationSha256,
                sender.Route.Endpoint.AbsoluteUri, sender.Route.Model, prompt, DedicatedProviderSender.Digest(OpenAiResponsesProvider.SubscriptionPayload(sender.Route.Model, prompt)),
                sender.InputTokens, sender.Route.OutputTokens, sender.PriceVersion, 0, now, now.AddSeconds(seconds), last)
                { WorkspaceSubscriptionInputLimits = SubscriptionInputLimits.Default };
            return await DedicatedSubscriptionHandoff.SendAsync(gateway, ExecutionRequest.ForPureInference(prompt, sender.Route.Model), permit,
                Installed.Handoff, () => new Plain(state.MacSocket!, change), new(sender.Route.Id, SubscriptionInputLimits.Default, 1, 1), default);
        }

        internal async Task<HttpStatusCode> Outcome() => (await ReadOutcome()).Status;

        internal async Task<(HttpStatusCode Status, string Text)> ReadOutcome()
        {
            using var client = new HttpClient(new Plain(state.MacSocket!, null));
            using var request = new HttpRequestMessage(HttpMethod.Post, gateway.Endpoint)
                { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(last, QualifiedGateway.Json)) };
            request.Headers.Authorization = new("Bearer", Installed.Handoff);
            request.Content.Headers.ContentType = new(DedicatedSubscriptionHandoff.OutcomeMediaType);
            using var response = await client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        async Task<Task<T>?> ISenderDispatchAuthority.BeginAsync<T>(ProviderDispatchBinding binding, string task, SubscriptionInputDispatchCheck check,
            DateTimeOffset deadline, Func<CancellationToken, Task<T>> begin, CancellationToken token)
        {
            await Task.Yield();
            return begin(token);
        }

        private void Step(string name) { lock (steps) steps.Add(name); }

        private async Task GuardAsync()
        {
            try { while (true) _ = AnswerAsync(await listener.AcceptAsync()); }
            catch (Exception error) when (error is SocketException or ObjectDisposedException) { }
        }

        private async Task AnswerAsync(Socket connection)
        {
            try
            {
                using var stream = new NetworkStream(connection, ownsSocket: true);
                var length = new byte[4];
                await stream.ReadExactlyAsync(length);
                var message = new byte[BinaryPrimitives.ReadUInt32BigEndian(length)];
                await stream.ReadExactlyAsync(message);
                var operation = JsonDocument.Parse(message).RootElement.GetProperty("operation").GetString()!;
                Step(operation);
                if (operation == "connect") OnConnect?.Invoke();
                var answer = operation == "connect" ? "{\"version\":1}"u8.ToArray() : JsonSerializer.SerializeToUtf8Bytes(new { version = 1,
                    details = new { accessToken = "made-up-access-token", expiresUnixMs = Files.Clock.Now.AddHours(1).ToUnixTimeMilliseconds() } });
                BinaryPrimitives.WriteUInt32BigEndian(length, (uint)answer.Length);
                await stream.WriteAsync((byte[])[.. length, .. answer]);
                if (operation == "connect") await stream.CopyToAsync(Stream.Null);
            }
            catch (IOException) { }
        }

        private HttpMessageHandler Provider(Socket connection, Uri endpoint) => new Answer(this, connection);

        private sealed class Answer(Running running, Socket connection) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                running.Step("send");
                running.OnSend?.Invoke();
                var completed = JsonSerializer.Serialize(new { type = "response.completed", response = new { @object = "response",
                    model = running.Files.Route.Sender.Route.Model, status = "completed",
                    usage = new { input_tokens = 13, input_tokens_details = new { cached_tokens = 0 }, output_tokens = 3, total_tokens = 16 },
                    output = new[] { new { type = "message", role = "assistant", status = "completed",
                        content = new[] { new { type = "output_text", text = "made-up answer" } } } } } });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent("data: " + completed + "\n\n", Encoding.UTF8, "text/event-stream") });
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) connection.Dispose();
                base.Dispose(disposing);
            }
        }

        // The TLS program normally ends the encrypted hop and passes the request to this socket.
        private sealed class Plain(string socket, Action<HttpRequestMessage>? change) : DelegatingHandler(new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket), token);
                return new NetworkStream(connection, ownsSocket: true);
            }
        })
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                request.RequestUri = new UriBuilder(request.RequestUri!) { Scheme = "http" }.Uri;
                change?.Invoke(request);
                return base.SendAsync(request, token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            listener.Dispose();
            if (app is not null) { using var soon = new CancellationTokenSource(1000); await app.StopAsync(soon.Token); await app.DisposeAsync(); }
            state.Dispose();
            Files.Dispose();
        }
    }
}
