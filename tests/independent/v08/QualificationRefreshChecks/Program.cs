// Catalogue qualification refresh while a personal Build call is in flight.
//
// Replacement F (run 8c5a8283) lost its author-revision call after 263.8 s: a catalogue observation replaced the
// qualification receipt, and the scheduler's one-second in-flight authority poll judged the route not current
// 48 ms later and cancelled the call. Two transient gaps let an atomic replacement look like lost authority:
//  - a reader that opened the former receipt just before the rename found it with no remaining link and refused it;
//  - the poll samples `now` once, then reads the receipt again, and a renewal observed after that sample looked like
//    evidence from the future.
// These checks reproduce both against the real receipt store, the real Worker route and the exact in-flight predicate,
// and show that genuine revocation, expiry, future evidence and hard links are still refused at once.
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;

[assembly: SupportedOSPlatform("macos")]

if (!OperatingSystem.IsMacOS() || PosixPrivateStorage.User == 0)
    return 2;

const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
var passed = 0;
var profileName = $"cx-test-{Guid.NewGuid():N}"[..24];
var profileRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    ".confluxor-local-profiles", profileName);
var profile = Path.Combine(profileRoot, "profile");
var grants = Path.Combine(profile, "chatgpt-registration");
var engineering = Path.Combine(profile, "engineering");
var senders = Path.Combine(engineering, "senders");
var receiver = Path.Combine(senders, "subscription");
var installation = new PersonalSenderInstallation(Guid.NewGuid(), profileName);
var clock = new TestClock(DateTimeOffset.UtcNow);
var socket = Path.Combine(profileRoot, "s");
var ledger = Path.Combine(profileRoot, "l");
var receipt = PersonalSubscriptionQualification.EvidenceFile;
Directory.CreateDirectory(profileRoot, privateDirectory);

try
{
    foreach (var directory in new[] { profile, grants, engineering, senders, receiver, socket, ledger })
        Directory.CreateDirectory(directory, privateDirectory);

    Write(profileRoot, "installation", Encoding.ASCII.GetBytes($"named-v1:{profileName}:{installation.Deployment:D}\n"));
    var route = new NativeInferenceRoute("fixture-provider", NativeInferenceRoute.ChatGpt, "fixture-model",
        "registered-oauth", 32768, 1024, 30) { SubscriptionInputLimits = new SubscriptionInputLimits(2000, 32768) };
    var session = new ChatGptRegistration.Session(route.Id, route.Model, "fixture-host", "fixture-client",
        "fixture-subject", "fixture-access", "fixture-refresh", DateTimeOffset.UtcNow.AddMinutes(10),
        ["offline_access", "resource.invoke", "chatgpt.tokens.use.direct"]);
    Write(grants, "host.json", JsonSerializer.SerializeToUtf8Bytes(session.HostId));
    var store = new ChatGptCredentialStore(grants, route);
    store.Replace(session);

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var ledgerRoot = PosixPrivateStorage.OpenDirectory(ledger);
    var tlsRequest = new CertificateRequest("CN=fixture", key, HashAlgorithmName.SHA256);
    var names = new SubjectAlternativeNameBuilder();
    names.AddDnsName("localhost");
    tlsRequest.CertificateExtensions.Add(names.Build());
    using var certificate = tlsRequest.CreateSelfSigned(clock.GetUtcNow().AddMinutes(-1), clock.GetUtcNow().AddMinutes(15));
    Write(receiver, "listener.pem", Encoding.UTF8.GetBytes(certificate.ExportCertificatePem()));
    var publicKey = key.ExportSubjectPublicKeyInfo();
    var keyDigest = DedicatedProviderSender.Digest(publicKey);
    var activated = Encoding.UTF8.GetBytes(ChatGptCredentialStore.ProjectCredential(route, session));
    Write(receiver, "authorization.der", publicKey);
    Write(receiver, "subscription.json", activated);
    var sender = new DedicatedProviderSender.Configuration(1, PosixPrivateStorage.User, PosixPrivateStorage.User,
        route, keyDigest, 4096, null, "fixture-price", null, null,
        SubscriptionCredentialSha256: DedicatedProviderSender.Digest(activated),
        PermitLedgerDirectory: ledger, PermitLedgerIdentity: PosixPrivateStorage.Identity(ledgerRoot),
        SubscriptionGrantBindingSha256: SenderSubscriptionActivation.Binding(session), RequireCommittedHandoff: true)
        { PersonalInstallation = installation };
    Write(receiver, "configuration.json", JsonSerializer.SerializeToUtf8Bytes(sender, QualifiedGateway.Json));
    var settings = new DedicatedSubscriptionNativeHost.Settings(1, 41234, installation.Deployment, null,
        null, DedicatedProviderSender.Digest(certificate.RawData), clock.GetUtcNow().AddSeconds(-1),
        "127.0.0.1", 41235, "fixture", "fixture", keyDigest, Guid.NewGuid(),
        MacTlsIngressPath: "/usr/bin/true", MacTlsIngressSha256: keyDigest, MacSocketDirectory: socket)
        { PersonalInstallation = installation, QualificationMode = PersonalSubscriptionQualification.EvidenceKind };
    var settingsBytes = JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json);
    Write(receiver, "native-receiver.json", settingsBytes);
    var pin = DedicatedProviderSender.Digest(settingsBytes);
    await Observe(clock);

    var launch = new Dictionary<string, string>
    {
        ["CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_DIRECTORY"] = receiver,
        ["CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256"] = pin,
        ["CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_DIRECTORY"] = profile
    };
    var selection = PersonalCatalogueSelection.ReadLaunch(launch.GetValueOrDefault, installation.Deployment)
        ?? throw new InvalidOperationException("Personal launch selection missing.");
    var epoch = PersonalSubscriptionQualification.Read(receiver, pin, installation, clock, clock.Now).EpochSha256;
    var configuration = new EngineeringGatewaySettings([], []) { DirectIntents = true, PersonalCatalogueEpoch = epoch };
    var routes = new EngineeringGatewayRoutes(configuration, null, clock, personalInstallation: true, personalCatalogue: selection);
    var gateway = routes.FindService(route.Id) ?? throw new InvalidOperationException("Worker route missing.");
    var grant = new EngineeringRunGrant(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "fixture-revision", "Build",
        route.Id, route.Model, nameof(ExecutionFunding.Subscription), gateway.Recipient, epoch, 0, session.ExpiresAt);
    string[] roles = ["author", "review", "author-revision", "review-revision"];
    // IssueQualifiedImportedStage: the registration, then the exact stage grant, both at one sampled instant.
    bool InFlight(EngineeringGatewayRoutes selected, QualifiedGateway service, string role, DateTimeOffset sampled) =>
        selected.RegistrationCurrent(route.Id, sampled, hasDirectPolicy: true) &&
        new GrantedEngineeringGateway(service, grant with { Role = role }).Current(sampled, alreadyInvoking: true);
    Require(roles.All(role => InFlight(routes, gateway, role, clock.Now)), "every personal Build stage is current in flight");

    // 1. The receipt store: an atomic replacement is never read as a missing or refused receipt.
    var current = Bytes(receipt);
    var (reads, replacements, readFailures) = await Race(TimeSpan.FromSeconds(2.5),
        () =>
        {
            using var root = PosixPrivateStorage.OpenDirectory(receiver);
            if (!DedicatedProviderSender.Read(root, receipt, 8192).AsSpan().SequenceEqual(current))
                throw new InvalidDataException("A torn receipt was read.");
        },
        () =>
        {
            using var root = PosixPrivateStorage.OpenDirectory(receiver);
            PosixPrivateStorage.PublishReceipt(root, receipt, current);
        });
    Require(readFailures == 0 && reads >= 1000 && replacements >= 200,
        $"a receipt read never fails while the receipt is atomically replaced ({reads} reads, {replacements} replacements, {readFailures} refused)");

    // 2. The exact observed interleaving: the poll samples now, the renewal lands, then the poll reads the route.
    var sampled = clock.Now;
    clock.Now = sampled.AddMilliseconds(7);
    await Observe(clock);
    Require(gateway.VerifiedAt == clock.Now && gateway.VerifiedAt > sampled && gateway.ModelQualificationCurrent &&
        roles.All(role => InFlight(routes, gateway, role, sampled)),
        "a renewal observed after the poll sampled its instant keeps every in-flight stage current");
    // Stage registration samples now the same way: its quote and its routing must survive the same interleaving.
    await using var registry = new ProviderRegistry();
    gateway.Register(registry, null, personalInstallation: true);
    var work = new ScheduledWork(grant.Run, route.Id, "fixture-task", null, "fixture-work", "fixture-revision",
        ExecutionFunding.Subscription, [], sampled);
    var routing = new GrantedEngineeringGateway(gateway, grant with { Role = "author-revision" }).RoutingFor(work, Guid.NewGuid(), sampled);
    Require(routes.Quote(work, sampled) is { } quote && quote.ValidFrom <= sampled &&
        EvidenceRouter.Evaluate(registry, routing).ProposedRoute == gateway.Route && routing.EvaluationTime == gateway.VerifiedAt,
        "a renewal after the stage sampled its instant keeps its quote and routes it at the renewed observation instant");

    // 2b. Separate processes publish renewals at once (the Host's own renewal and an operator's catalogue read):
    // no publisher may remove or rename another's partly written stage, so every full receipt read succeeds.
    await Observe(TimeProvider.System);
    var publisherFailures = 0;
    var publications = 0;
    var (verifiedReads, _, tornReads) = await Race(TimeSpan.FromSeconds(2.5),
        () => PersonalSubscriptionQualification.Read(receiver, pin, installation, TimeProvider.System, TimeProvider.System.GetUtcNow()),
        () => Task.WaitAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            try { await Observe(TimeProvider.System); Interlocked.Increment(ref publications); }
            catch (Exception failure) when (failure is IOException or InvalidDataException) { Interlocked.Increment(ref publisherFailures); }
        })).ToArray()));
    Require(publisherFailures == 0 && tornReads == 0 && publications >= 100 && verifiedReads >= 100,
        $"concurrent publishers never refuse each other or expose a torn receipt ({publications} publications, " +
        $"{verifiedReads} verified reads, {publisherFailures + tornReads} refused)");

    // 3. The same race in real time: the actual refresh path renews continuously while the in-flight predicate polls.
    await Observe(TimeProvider.System);
    var live = new EngineeringGatewayRoutes(configuration, null, TimeProvider.System, personalInstallation: true,
        personalCatalogue: selection);
    var liveGateway = live.FindService(route.Id) ?? throw new InvalidOperationException("Live Worker route missing.");
    var (polls, renewals, pollFailures) = await Race(TimeSpan.FromSeconds(3),
        () =>
        {
            if (!InFlight(live, liveGateway, "author-revision", TimeProvider.System.GetUtcNow()))
                throw new InvalidOperationException("The in-flight route was not current.");
        },
        () => Observe(TimeProvider.System).GetAwaiter().GetResult());
    Require(pollFailures == 0 && polls >= 50 && renewals >= 50,
        $"continuous catalogue renewal never interrupts the in-flight predicate ({polls} polls, {renewals} renewals, {pollFailures} refused)");

    // 4. Genuine revocation still takes effect on the very next evaluation, even while renewals continue.
    var revoked = await RevokeDuringRenewal(
        () => Write(receiver, "withdrawn", "withdrawn\n"u8.ToArray()),
        () => File.Delete(Path.Combine(receiver, "withdrawn")));
    Require(revoked, "a withdrawn route is refused on the first evaluation after withdrawal, during renewals");
    revoked = await RevokeDuringRenewal(
        () => store.Replace(session with { AccessToken = "rotated-fixture-access" }),
        () => store.Replace(session));
    Require(revoked, "a rotated provider credential is refused on the first evaluation after rotation, during renewals");
    using (var root = PosixPrivateStorage.OpenDirectory(receiver))
        PosixPrivateStorage.RemoveReceipt(root, receipt);
    Require(!InFlight(live, liveGateway, "author-revision", TimeProvider.System.GetUtcNow()) && !liveGateway.Current,
        "a removed qualification receipt is refused at once");
    await Observe(TimeProvider.System);
    Require(InFlight(live, liveGateway, "author-revision", TimeProvider.System.GetUtcNow()),
        "the live route is current again after its fixtures are restored");

    // 5. Expired authority and evidence from the future are still refused.
    clock.Now = DateTimeOffset.UtcNow;
    await Observe(clock);
    var expires = gateway.StatusExpiresAt;
    Require(roles.All(role => InFlight(routes, gateway, role, clock.Now)), "the fixture route is current before expiry");
    clock.Now = expires;
    Require(roles.All(role => !InFlight(routes, gateway, role, clock.Now)) && !gateway.ModelQualificationCurrent,
        "an expired catalogue observation cancels every in-flight stage");
    clock.Now = expires.AddSeconds(-30);
    Require(!new GrantedEngineeringGateway(gateway, grant with { Role = "author-revision", ExpiresAt = clock.Now })
            .Current(clock.Now, alreadyInvoking: true),
        "an expired run grant cancels the in-flight stage");
    var present = clock.Now;
    clock.Now = present.AddSeconds(20);
    await Observe(clock);
    clock.Now = present;
    Require(!gateway.Current && roles.All(role => !InFlight(routes, gateway, role, present)),
        "a receipt observed later than the reading clock is refused as evidence from the future");
    clock.Now = present.AddSeconds(20);
    Require(roles.All(role => InFlight(routes, gateway, role, clock.Now)), "the same receipt is current once its instant arrives");
    Require(!InFlight(routes, gateway, "author-revision", settings.MinimumVerifiedAt.AddTicks(-1)),
        "an instant before the epoch's activation is never qualified");

    // 6. Signed (non-catalogue) evidence keeps its exact verification instant.
    using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var signedAt = clock.Now;
    var document = new QualifiedGateway.Document(5, "dedicated-subscription-v1", route.Id, route.Model,
        "subscription", "https://localhost:41300/v1/dedicated-subscription", keyDigest, route.Id, "outside",
        "entitlement-only-v2", true, true, keyDigest, null, 1, "fixture-price", "USD", 0, null, 32768, 4096, 1024, 32768,
        signedAt, signedAt.AddSeconds(60), signedAt.AddMinutes(5),
        [new("fixture-a", "fixture-review", signedAt, 100, 100, true), new("fixture-b", "fixture-review", signedAt, 100, 100, true)],
        new("fixture-entitlement", 1, 10, signedAt.AddMinutes(5), true, false), TransportPolicy: "tls13")
    {
        DedicatedSubscription = new(keyDigest, keyDigest),
        SubscriptionInputLimits = route.SubscriptionInputLimits
    };
    var payload = JsonSerializer.SerializeToUtf8Bytes(document, QualifiedGateway.Json);
    var signature = signingKey.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    var envelope = JsonSerializer.SerializeToUtf8Bytes(new QualifiedGateway.Envelope(1, "ES256", payload, signature), QualifiedGateway.Json);
    var signed = QualifiedGateway.Load(envelope, signingKey.ExportSubjectPublicKeyInfo(), clock, null);
    var signedGrant = new GrantedEngineeringGateway(signed, grant with { Role = "author", ExpiresAt = signedAt.AddMinutes(3) });
    Require(signedGrant.Current(signedAt) && !signedGrant.Current(signedAt.AddTicks(-1)),
        "signed evidence is not current at an instant before its verification");

    // 7. A hard link to the receipt is still refused: only a superseded (unlinked) receipt is read again.
    var linked = Path.Combine(receiver, "qualification-link");
    if (link(Path.Combine(receiver, receipt), linked) != 0) throw new InvalidOperationException("Hard link fixture failed.");
    try
    {
        using var root = PosixPrivateStorage.OpenDirectory(receiver);
        DedicatedProviderSender.Read(root, receipt, 8192);
        throw new InvalidOperationException("A hard-linked receipt was accepted.");
    }
    catch (IOException) { Require(true, "a hard-linked receipt is still refused"); }
    finally { File.Delete(linked); }

    Console.WriteLine($"Qualification refresh: {passed} passed, 0 failed, 0 skipped.");
    return 0;

    Task Observe(TimeProvider time) =>
        PersonalSubscriptionQualification.ObserveAsync(receiver, pin, time, _ => new Catalogue(), default);

    byte[] Bytes(string name)
    {
        using var root = PosixPrivateStorage.OpenDirectory(receiver);
        return DedicatedProviderSender.Read(root, name, 8192);
    }

    // Start renewing, revoke, then require every evaluation from the first one on to refuse the route.
    async Task<bool> RevokeDuringRenewal(Action revoke, Action restore)
    {
        await Observe(TimeProvider.System);
        if (!InFlight(live, liveGateway, "author-revision", TimeProvider.System.GetUtcNow())) return false;
        using var stop = new CancellationTokenSource();
        var renewing = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
                // A revoked route refuses its own renewal; keep trying until the check ends.
                try { await Observe(TimeProvider.System); }
                catch (Exception) when (!stop.IsCancellationRequested) { await Task.Yield(); }
                catch (Exception) { }
        });
        try
        {
            await Task.Delay(200);
            revoke();
            var refused = 0;
            var until = DateTime.UtcNow.AddMilliseconds(500);
            do
            {
                if (InFlight(live, liveGateway, "author-revision", TimeProvider.System.GetUtcNow())) return false;
                refused++;
            } while (DateTime.UtcNow < until);
            return refused > 0;
        }
        finally
        {
            stop.Cancel();
            await renewing;
            restore();
            await Observe(TimeProvider.System);
        }
    }

    void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        passed++;
        Console.WriteLine($"PASS {message}");
    }
}
finally
{
    Directory.Delete(profileRoot, recursive: true);
}

// Run a reader and a writer together for a fixed time; count reader iterations, writer iterations and reader failures.
static async Task<(int Reads, int Writes, int ReadFailures)> Race(TimeSpan duration, Action read, Action write)
{
    var reads = 0;
    var writes = 0;
    var failures = 0;
    var until = DateTime.UtcNow + duration;
    var writer = Task.Run(() =>
    {
        while (DateTime.UtcNow < until)
        {
            write();
            writes++;
        }
    });
    var reader = Task.Run(() =>
    {
        while (DateTime.UtcNow < until)
        {
            try { read(); }
            catch (Exception failure) when (failure is IOException or InvalidDataException or InvalidOperationException or
                JsonException)
            {
                failures++;
            }
            reads++;
        }
    });
    await Task.WhenAll(writer, reader);
    return (reads, writes, failures);
}

static void Write(string directory, string name, byte[] contents)
{
    using var output = new FileStream(Path.Combine(directory, name), new FileStreamOptions
    {
        Mode = FileMode.Create, Access = FileAccess.Write,
        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
    });
    output.Write(contents);
}

[DllImport("libc", SetLastError = true)]
static extern int link(string existing, string created);

sealed class Catalogue : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri != ChatGptRegistration.ModelsEndpoint ||
            request.Headers.Authorization?.Parameter != "fixture-access")
            throw new InvalidOperationException("Catalogue did not use the activated grant and fixed endpoint.");
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent("""{"models":[{"slug":"fixture-model","visibility":"list"}]}""",
                Encoding.UTF8, "application/json")
        });
    }
}

sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    internal DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
