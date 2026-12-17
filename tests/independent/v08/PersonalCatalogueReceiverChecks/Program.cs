using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

if (!OperatingSystem.IsMacOS() || PosixPrivateStorage.User == 0)
    return 2;

const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
var profileName = $"cx-test-{Guid.NewGuid():N}"[..24];
var profileRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    ".confluxor-local-profiles", profileName);
var profile = Path.Combine(profileRoot, "profile");
var grants = Path.Combine(profile, "chatgpt-registration");
var engineering = Path.Combine(profile, "engineering");
var receiver = Path.Combine(engineering, "sender");
var installation = new PersonalSenderInstallation(Guid.NewGuid(), profileName);
var calls = 0;
var clock = new TestClock(DateTimeOffset.UtcNow);
var socket = Path.Combine(profileRoot, "s");
var ledger = Path.Combine(profileRoot, "l");
Directory.CreateDirectory(profileRoot, privateDirectory);

try
{
    foreach (var directory in new[] { profile, grants, engineering, receiver, socket, ledger })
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
    var settings = new DedicatedSubscriptionNativeHost.Settings(1, 41234, installation.Deployment, null,
        null, DedicatedProviderSender.Digest(certificate.RawData), clock.GetUtcNow().AddSeconds(-1),
        "127.0.0.1", 41235, "fixture", "fixture", keyDigest, Guid.NewGuid(),
        MacTlsIngressPath: "/usr/bin/true", MacTlsIngressSha256: keyDigest, MacSocketDirectory: socket)
        { PersonalInstallation = installation, QualificationMode = PersonalSubscriptionQualification.EvidenceKind };
    var pin = Settings(settings);
    await Observe(pin);
    using var selection = new DedicatedSubscriptionNativeHost.Selection(receiver, clock, personalSettingsPin: pin);
    var gateway = selection.LoadQualification();
    Require(gateway.InstallationCatalogueQualification && !gateway.RequiresIndependentReview &&
        gateway.ModelQualificationCurrent && gateway.Route.Model == route.Model && gateway.Funding == ExecutionFunding.Subscription &&
        gateway.Comparison.Observations.Length == 0, "native receiver uses explicit local evidence with no assessment");

    clock.Now = clock.Now.AddSeconds(12);
    await Observe(pin);
    var renewed = selection.LoadQualification();
    Require(renewed.EvidenceDigest == gateway.EvidenceDigest && renewed.VerifiedAt > gateway.VerifiedAt &&
        renewed.ModelQualificationCurrent && calls == 2, "catalogue renewal preserves the exact qualification epoch");

    clock.Now = clock.Now.AddSeconds(60);
    Require(!renewed.ModelQualificationCurrent, "expiry closes the native receiver route");
    Refuse(() => selection.LoadQualification(), "expired proof cannot load");
    await Observe(pin);
    var refreshed = selection.LoadQualification();
    store.Replace(session with { AccessToken = "rotated-fixture-access" });
    Require(!refreshed.ModelQualificationCurrent, "grant rotation closes the active receiver route");
    Refuse(() => selection.LoadQualification(), "rotated grant cannot load old receipt");
    store.Replace(session);

    Write(receiver, "withdrawn", [1]);
    Require(!refreshed.ModelQualificationCurrent, "withdrawal closes the active receiver route");
    File.Delete(Path.Combine(receiver, "withdrawn"));
    Write(receiver, SenderSubscriptionActivation.PendingFile, [1]);
    Require(!refreshed.ModelQualificationCurrent, "pending activation closes the active receiver route");
    File.Delete(Path.Combine(receiver, SenderSubscriptionActivation.PendingFile));

    var nextPin = Settings(settings with { AuthorityEpoch = Guid.NewGuid() });
    using var next = new DedicatedSubscriptionNativeHost.Selection(receiver, clock, personalSettingsPin: nextPin);
    Refuse(() => next.LoadQualification(), "different receiver epoch cannot load old receipt");
    var managedPin = Settings(settings with { PersonalInstallation = null });
    Refuse(() => new DedicatedSubscriptionNativeHost.Selection(receiver, clock, personalSettingsPin: managedPin).Dispose(),
        "managed receiver cannot select personal catalogue qualification");
    return 0;

    string Settings(DedicatedSubscriptionNativeHost.Settings value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
        Write(receiver, "native-receiver.json", bytes);
        return DedicatedProviderSender.Digest(bytes);
    }

    Task Observe(string settingsPin) => PersonalSubscriptionQualification.ObserveAsync(receiver, settingsPin,
        clock, _ => new Catalogue(() => calls++), default);

    static void Refuse(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { Console.WriteLine($"PASS {message}"); return; }
        throw new InvalidOperationException(message);
    }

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

sealed class Catalogue(Action sent) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri != ChatGptRegistration.ModelsEndpoint ||
            request.Headers.Authorization?.Parameter != "fixture-access")
            throw new InvalidOperationException("Catalogue did not use the activated grant and fixed endpoint.");
        sent();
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
