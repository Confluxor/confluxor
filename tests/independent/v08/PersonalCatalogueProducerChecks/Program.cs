using System.Net;
using System.Security.Cryptography;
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
Directory.CreateDirectory(profileRoot, privateDirectory);

try
{
    foreach (var directory in new[] { profile, grants, engineering, receiver })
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
    var publicKey = key.ExportSubjectPublicKeyInfo();
    var keyDigest = DedicatedProviderSender.Digest(publicKey);
    var activated = Encoding.UTF8.GetBytes(ChatGptCredentialStore.ProjectCredential(route, session));
    var activatedDigest = DedicatedProviderSender.Digest(activated);
    Write(receiver, "authorization.der", publicKey);
    Write(receiver, "subscription.json", activated);
    var sender = new DedicatedProviderSender.Configuration(1, PosixPrivateStorage.User, PosixPrivateStorage.User,
        route, keyDigest, 4096, null, "fixture-price", null, null, SubscriptionCredentialSha256: activatedDigest,
        SubscriptionGrantBindingSha256: SenderSubscriptionActivation.Binding(session), RequireCommittedHandoff: true)
        { PersonalInstallation = installation };
    var senderSettings = JsonSerializer.SerializeToUtf8Bytes(sender, QualifiedGateway.Json);
    Write(receiver, "configuration.json", senderSettings);
    var settings = new DedicatedSubscriptionNativeHost.Settings(1, 41234, installation.Deployment, keyDigest,
        "fixture", keyDigest, DateTimeOffset.UtcNow.AddMinutes(-1), "127.0.0.1", 41235, "fixture", "fixture",
        keyDigest, Guid.NewGuid()) { PersonalInstallation = installation };

    var pin = Settings(settings);
    await Observe(pin);
    var receiptPath = Path.Combine(receiver, PersonalSubscriptionQualification.EvidenceFile);
    var receiptBytes = File.ReadAllBytes(receiptPath);
    var receipt = JsonSerializer.Deserialize<PersonalSubscriptionQualification.Observation>(receiptBytes, QualifiedGateway.Json);
    Require(receipt is not null && receipt.Kind == PersonalSubscriptionQualification.EvidenceKind &&
        receipt.Installation == installation && receipt.AuthorityEpoch == settings.AuthorityEpoch &&
        receipt.Provider == route.Id && receipt.Model == route.Model &&
        receipt.Recipient == $"https://localhost:{settings.Port}{DedicatedSubscriptionHandoff.Path}" &&
        receipt.SenderConfigurationSha256 == DedicatedProviderSender.Digest(senderSettings) &&
        receipt.ReceiverSettingsSha256 == pin && receipt.ListenerCertificateSha256 == keyDigest &&
        receipt.PermitAuthoritySha256 == keyDigest && receipt.ActivatedCredentialSha256 == activatedDigest &&
        receipt.GrantBindingSha256 == sender.SubscriptionGrantBindingSha256 &&
        receipt.ExpiresUtc == receipt.ObservedUtc.AddSeconds(60) && calls == 1 &&
        File.GetUnixFileMode(receiptPath) == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
        "installed personal catalogue producer binds exact sender and grant in private expiring evidence");

    await Refuse(new string('0', 64), "wrong receiver pin refused");
    await Refuse(Settings(settings with { PersonalInstallation = null }), "managed receiver refused");
    await Refuse(Settings(settings with { PersonalInstallation = installation with { Profile = "wrong-profile" } }),
        "other profile refused");
    Settings(settings);
    Write(receiver, "withdrawn", [1]);
    await Refuse(pin, "withdrawn sender refused");
    File.Delete(Path.Combine(receiver, "withdrawn"));
    Write(receiver, SenderSubscriptionActivation.PendingFile, [1]);
    await Refuse(pin, "pending activation refused");
    File.Delete(Path.Combine(receiver, SenderSubscriptionActivation.PendingFile));
    store.Replace(session with { AccessToken = "rotated-fixture-access" });
    await Refuse(pin, "rotated grant refused before catalogue contact");
    store.Replace(session);
    Write(receiver, "subscription.json", [1]);
    await Refuse(pin, "changed activated snapshot refused before catalogue contact");
    Require(receiptBytes.SequenceEqual(File.ReadAllBytes(receiptPath)), "refused observations did not replace evidence");
    return 0;

    string Settings(DedicatedSubscriptionNativeHost.Settings value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
        Write(receiver, "native-receiver.json", bytes);
        return DedicatedProviderSender.Digest(bytes);
    }

    Task Observe(string settingsPin) => PersonalSubscriptionQualification.ObserveAsync(receiver, settingsPin,
        TimeProvider.System, _ => new Catalogue(() => calls++), default);

    async Task Refuse(string settingsPin, string message)
    {
        try { await Observe(settingsPin); }
        catch (InvalidDataException) { Require(calls == 1, message); return; }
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
