using System.Net;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Workflows;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

if (!OperatingSystem.IsMacOS() || PosixPrivateStorage.User == 0)
    return 2;

AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);

const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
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
Directory.CreateDirectory(profileRoot, privateDirectory);

try
{
    foreach (var directory in new[] { profile, grants, engineering, senders, receiver, socket, ledger })
        Directory.CreateDirectory(directory, privateDirectory);

    Write(profileRoot, "installation", Encoding.ASCII.GetBytes($"named-v1:{profileName}:{installation.Deployment:D}\n"));
    var route = new NativeInferenceRoute("fixture-provider", NativeInferenceRoute.ChatGpt, "fixture-model",
        "registered-oauth", 32768, 1024, 30)
        { SubscriptionInputLimits = new SubscriptionInputLimits(2000, 32768) };
    var session = new ChatGptRegistration.Session(route.Id, route.Model, "fixture-host", "fixture-client",
        "fixture-subject", "fixture-access", "fixture-refresh", DateTimeOffset.UtcNow.AddMinutes(10),
        ["resource.invoke", "chatgpt.tokens.use.direct"]);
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
    var activatedDigest = DedicatedProviderSender.Digest(activated);
    Write(receiver, "authorization.der", publicKey);
    Write(receiver, "subscription.json", activated);
    var sender = new DedicatedProviderSender.Configuration(1, PosixPrivateStorage.User, PosixPrivateStorage.User,
        route, keyDigest, 4096, null, "fixture-price", null, null, SubscriptionCredentialSha256: activatedDigest,
        PermitLedgerDirectory: ledger, PermitLedgerIdentity: PosixPrivateStorage.Identity(ledgerRoot),
        SubscriptionGrantBindingSha256: SenderSubscriptionActivation.Binding(session), RequireCommittedHandoff: true)
        { PersonalInstallation = installation };
    var senderSettings = JsonSerializer.SerializeToUtf8Bytes(sender, QualifiedGateway.Json);
    Write(receiver, "configuration.json", senderSettings);
    using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var otherRequest = new CertificateRequest("CN=fixture", otherKey, HashAlgorithmName.SHA256);
    otherRequest.CertificateExtensions.Add(names.Build());
    using var other = otherRequest.CreateSelfSigned(clock.GetUtcNow().AddMinutes(-1), clock.GetUtcNow().AddMinutes(15));
    Write(receiver, "fixture-peer.key", Encoding.ASCII.GetBytes(key.ExportPkcs8PrivateKeyPem()));
    Write(receiver, "fixture-other.pem", Encoding.ASCII.GetBytes(other.ExportCertificatePem()));
    Write(receiver, "fixture-other.key", Encoding.ASCII.GetBytes(otherKey.ExportPkcs8PrivateKeyPem()));
    var start = new ProcessStartInfo("python3")
    { WorkingDirectory = receiver, RedirectStandardOutput = true, UseShellExecute = false };
    start.ArgumentList.Add("-I");
    start.ArgumentList.Add("-B");
    start.ArgumentList.Add("-c");
    start.ArgumentList.Add("""
        import socket, ssl
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            listener.listen(2)
            listener.settimeout(15)
            print(listener.getsockname()[1], flush=True)
            for cert, key in (("listener.pem", "fixture-peer.key"), ("fixture-other.pem", "fixture-other.key")):
                context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
                context.minimum_version = ssl.TLSVersion.TLSv1_3
                context.load_cert_chain(cert, key)
                connection, _ = listener.accept()
                with connection:
                    connection.settimeout(10)
                    try:
                        with context.wrap_socket(connection, server_side=True) as peer:
                            request = b""
                            while not request.endswith(b"\r\n\r\n") and len(request) < 8192:
                                part = peer.recv(1024)
                                if not part:
                                    break
                                request += part
                            if request.startswith(b"GET /v1/dedicated-subscription HTTP/1.1\r\n"):
                                peer.sendall(b"HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n")
                    except ssl.SSLError:
                        pass
        """);
    using var listener = Process.Start(start) ?? throw new InvalidOperationException("Loopback fixture did not start.");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    if (!int.TryParse(await listener.StandardOutput.ReadLineAsync(timeout.Token), out int port))
        throw new InvalidOperationException("Synthetic TLS peer did not bind.");
    var settings = new DedicatedSubscriptionNativeHost.Settings(1, port, installation.Deployment, null,
        null, DedicatedProviderSender.Digest(certificate.RawData), clock.GetUtcNow().AddSeconds(-1),
        "127.0.0.1", 41235, "fixture", "fixture", keyDigest, Guid.NewGuid(),
        MacTlsIngressPath: "/usr/bin/true", MacTlsIngressSha256: keyDigest, MacSocketDirectory: socket)
        { PersonalInstallation = installation, QualificationMode = PersonalSubscriptionQualification.EvidenceKind };
    var pin = Settings(settings);
    await Observe(pin);
    var launch = new Dictionary<string, string> {
        ["CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_DIRECTORY"] = receiver,
        ["CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256"] = pin,
        ["CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_DIRECTORY"] = profile
    };
    var workerSelection = PersonalCatalogueSelection.ReadLaunch(launch.GetValueOrDefault, installation.Deployment)
        ?? throw new InvalidOperationException("Personal launch selection missing.");
    using var native = new DedicatedSubscriptionNativeHost.Selection(receiver, clock, personalSettingsPin: pin);
    var epoch = native.LoadQualification().EvidenceDigest;
    var configuration = new EngineeringGatewaySettings([], []) { DirectIntents = true, PersonalCatalogueEpoch = epoch };
    var selected = new EngineeringGatewayRoutes(configuration, null, clock, personalInstallation: true, personalCatalogue: workerSelection);
    var gateway = selected.FindService(route.Id) ?? throw new InvalidOperationException("Worker route missing.");
    await using var registry = new ProviderRegistry();
    gateway.Register(registry, null, personalInstallation: true);
    var provider = new GatewayInferenceProvider(gateway, registry.ListRegistered().Single().Capabilities);
    try
    {
        await RoundTrip(shouldConnect: true);
        await RoundTrip(shouldConnect: false);
        await listener.WaitForExitAsync(timeout.Token);
        Require(listener.ExitCode == 0, "isolated TLS fixture exited");
    }
    finally
    {
        if (!listener.HasExited) listener.Kill();
    }
    return 0;

    async Task RoundTrip(bool shouldConnect)
    {
        using var client = new HttpClient(provider.CreateTransport());
        try
        {
            using var reply = await client.GetAsync(gateway.Endpoint, timeout.Token);
            Require(shouldConnect && reply.StatusCode == HttpStatusCode.NoContent, "Worker transport trusts the pinned personal loopback peer");
        }
        catch (HttpRequestException) when (!shouldConnect)
        {
            Console.WriteLine("PASS Worker transport rejects a different loopback certificate");
        }
    }

    string Settings(DedicatedSubscriptionNativeHost.Settings value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
        Write(receiver, "native-receiver.json", bytes);
        return DedicatedProviderSender.Digest(bytes);
    }

    Task Observe(string settingsPin) => PersonalSubscriptionQualification.ObserveAsync(receiver, settingsPin,
        clock, _ => new Catalogue(), default);


}
finally
{
    Directory.Delete(profileRoot, recursive: true);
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

static void Require(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
    Console.WriteLine($"PASS {message}");
}

sealed class Catalogue : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri != ChatGptRegistration.ModelsEndpoint ||
            request.Headers.Authorization?.Parameter != "fixture-access")
            throw new InvalidOperationException("Catalogue did not use the activated grant and fixed endpoint.");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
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
