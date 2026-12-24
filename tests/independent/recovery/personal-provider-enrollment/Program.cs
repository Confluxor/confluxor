using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

if (!OperatingSystem.IsMacOS()) return 77;

const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
const UnixFileMode privateDirectory = privateFile | UnixFileMode.UserExecute;
var custody = Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_CUSTODY");
var directory = args switch
{
    [var selected] when Path.IsPathFullyQualified(selected) => selected,
    [] when Path.IsPathFullyQualified(custody ?? "") =>
        Path.Combine(Path.GetFullPath(custody!), $"personal-provider-enrollment-{Guid.NewGuid():N}"),
    _ => throw new InvalidOperationException("Persistent enrollment verification custody is required.")
};
Directory.CreateDirectory(directory, privateDirectory);
var root = Path.Combine(directory, PersonalProviderEnrollment.RelativeRoot);
Directory.CreateDirectory(root, privateDirectory);
var marker = Path.Combine(root, PersonalProviderEnrollment.Marker);
var journal = Path.Combine(root, "personal-enrollment.json");
var selectionPin = new string('1', 64);
var inventoryPin = new string('2', 64);
var qualification = new string('3', 64);
var principal = Guid.NewGuid();
var installation = new PersonalSenderInstallation(principal, "enrollment-fixture");
var catalogue = new PersonalCatalogueSelection(Path.Combine(directory, "senders", "subscription"), selectionPin, installation);
var enrollment = new PersonalProviderEnrollment.Evidence(PersonalProviderEnrollment.Kind, principal, installation.Profile!,
    selectionPin, "fixture-provider", "fixture-model", "fixture-binding", qualification, selectionPin);
int checks = 0;

var pin = WriteMarker(enrollment);
var personal = CredentialEpochFence.LoadProviderOnly(marker, pin, catalogue);
Require(personal.Current() && personal.PersonalEnrollment == enrollment, "exact personal marker and journal load");
Require(personal.ArtifactPin("provider") == inventoryPin, "original inventory remains pinned");
Deny(() => new CredentialEpochFence(marker, pin), "managed Worker rejects personal evidence");
Deny(() => CredentialEpochFence.LoadProviderOnly(marker, pin, catalogue with { SettingsPin = qualification }),
    "changed receiver settings reject the initial marker");
Deny(() => CredentialEpochFence.LoadProviderOnly(marker, pin,
    catalogue with { Installation = installation with { Deployment = Guid.NewGuid() } }),
    "another installation cannot replay the initial marker");
Deny(() => CredentialEpochFence.LoadProviderOnly(marker, pin,
    catalogue with { Installation = installation with { Profile = "other-fixture" } }),
    "another named profile cannot replay the initial marker");

pin = WriteMarker(enrollment, generation: 2);
Deny(() => CredentialEpochFence.LoadProviderOnly(marker, pin, catalogue), "initial evidence cannot authorize a later rotation");
Require(!personal.Current(), "the previously selected process fences after marker replacement");
pin = WriteMarker(enrollment, approval: new string('4', 64));
Deny(() => CredentialEpochFence.LoadProviderOnly(marker, pin, catalogue), "personal evidence cannot claim managed approval");
pin = WriteMarker(enrollment);
File.WriteAllText(journal, "{}");
Deny(() => CredentialEpochFence.LoadProviderOnly(marker, pin, catalogue), "published marker must match the durable journal");

Directory.CreateDirectory(catalogue.Directory, privateDirectory);
var executable = Path.Combine(directory, "synthetic-ingress");
File.Copy("/usr/bin/true", executable);
File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
var oldSettings = new DedicatedSubscriptionNativeHost.Settings(1, 12345, principal, null, null, new string('A', 64),
    DateTimeOffset.UnixEpoch, "localhost", 5432, "synthetic", "synthetic", new string('B', 64), Guid.NewGuid(),
    Path.Combine(directory, "previous-ingress"), new string('C', 64), directory)
{
    PersonalInstallation = installation,
    QualificationMode = PersonalSubscriptionQualification.EvidenceKind
};
var settingsPath = Path.Combine(catalogue.Directory, "native-receiver.json");
var predecessorPath = Path.Combine(catalogue.Directory, PersonalCatalogueSelection.IngressPredecessorFile);
var enrolledSettingsPin = WriteSettings(predecessorPath, oldSettings);
var activeSettings = oldSettings with
{
    MacTlsIngressPath = executable,
    MacTlsIngressSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(executable)))
};
var activeSettingsPin = WriteSettings(settingsPath, activeSettings);
pin = WriteMarker(enrollment with { ReceiverSettingsSha256 = enrolledSettingsPin });
var transition = catalogue with { SettingsPin = activeSettingsPin, IngressPredecessorPin = enrolledSettingsPin };
Deny(() => CredentialEpochFence.LoadProviderOnly(marker, pin, transition with { IngressPredecessorPin = null }),
    "a new ingress keeps the original enrollment pin unless a predecessor is explicitly selected");
var transitioned = CredentialEpochFence.LoadProviderOnly(marker, pin, transition);
Require(transitioned.Current() && transitioned.PersonalEnrollment?.ReceiverSettingsSha256 == enrolledSettingsPin,
    "a selected ingress-only transition reuses the exact enrolled credential and historical settings");
var otherAuthorityPin = WriteSettings(settingsPath, activeSettings with { AuthorityEpoch = Guid.NewGuid() });
Deny(() => CredentialEpochFence.LoadProviderOnly(marker, pin, transition with { SettingsPin = otherAuthorityPin }),
    "the ingress transition cannot change the sender authority epoch");
WriteSettings(settingsPath, activeSettings);
var wrongPredecessor = WriteSettings(predecessorPath, oldSettings with { Port = 12346 });
Deny(() => CredentialEpochFence.LoadProviderOnly(marker, pin, transition with { IngressPredecessorPin = wrongPredecessor }),
    "the predecessor must bind the original enrolled receiver");
Require(!transitioned.Current(), "an altered predecessor fences the active transition");

// A listener certificate renewal keeps the enrolled key, name and every other setting.
using var listenerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var issued = DateTimeOffset.UtcNow.AddDays(-7);
using var enrolledListener = Listener(listenerKey, "CN=localhost", issued.AddDays(7));
using var renewedListener = Listener(listenerKey, "CN=localhost", issued.AddDays(14));
using var rekeyedListener = Listener(otherKey, "CN=localhost", issued.AddDays(14));
using var renamedListener = Listener(listenerKey, "CN=other", issued.AddDays(14));
using var shorterListener = Listener(listenerKey, "CN=localhost", issued.AddDays(6));
var enrolledListenerPath = Path.Combine(catalogue.Directory, PersonalCatalogueSelection.EnrolledListenerFile);
var listenerPath = Path.Combine(catalogue.Directory, "listener.pem");
var listenerEnrolled = oldSettings with { ListenerCertificateSha256 = Pin(enrolledListener) };
var listenerEnrolledPin = WriteSettings(predecessorPath, listenerEnrolled);
pin = WriteMarker(enrollment with { ReceiverSettingsSha256 = listenerEnrolledPin });
Deny(() => Select(renewedListener), "a renewed listener certificate needs the retained enrolled certificate");
WriteCertificate(enrolledListenerPath, enrolledListener);
var renewal = Select(renewedListener);
Require(renewal.Current() && renewal.PersonalEnrollment?.ReceiverSettingsSha256 == listenerEnrolledPin,
    "a listener certificate renewed with the enrolled key keeps the enrollment");
Require(Select(renewedListener, listenerEnrolled with { MacTlsIngressPath = executable,
    MacTlsIngressSha256 = activeSettings.MacTlsIngressSha256 }, predecessorIngress: true).Current(),
    "a listener renewal does not need an ingress change");
listenerEnrolledPin = WriteSettings(predecessorPath, listenerEnrolled);
pin = WriteMarker(enrollment with { ReceiverSettingsSha256 = listenerEnrolledPin });
Deny(() => Select(rekeyedListener), "a listener certificate with another key is not a renewal");
Deny(() => Select(renamedListener), "a listener certificate with another name is not a renewal");
Deny(() => Select(shorterListener), "a listener certificate that ends earlier is not a renewal");
Deny(() => Select(renewedListener, listenerEnrolled with { Port = 12346 }), "a listener renewal cannot change another setting");
Deny(() => Select(renewedListener, installed: rekeyedListener), "the installed listener certificate must be the selected one");
WriteCertificate(enrolledListenerPath, rekeyedListener);
Deny(() => Select(renewedListener), "the retained certificate must be the enrolled one");
File.WriteAllText(enrolledListenerPath, "not a certificate");
Deny(() => Select(renewedListener), "an unreadable retained certificate is refused");

Console.WriteLine($"PASS Personal provider epoch ({checks} checks)");
return 0;

CredentialEpochFence Select(X509Certificate2 listener, DedicatedSubscriptionNativeHost.Settings? basis = null,
    bool predecessorIngress = false, X509Certificate2? installed = null)
{
    if (predecessorIngress)
    {
        listenerEnrolledPin = WriteSettings(predecessorPath, basis!);
        pin = WriteMarker(enrollment with { ReceiverSettingsSha256 = listenerEnrolledPin });
    }
    WriteCertificate(listenerPath, installed ?? listener);
    var selected = WriteSettings(settingsPath, (basis ?? listenerEnrolled) with
    {
        MacTlsIngressPath = executable, MacTlsIngressSha256 = activeSettings.MacTlsIngressSha256,
        ListenerCertificateSha256 = Pin(listener)
    });
    return CredentialEpochFence.LoadProviderOnly(marker, pin,
        catalogue with { SettingsPin = selected, IngressPredecessorPin = listenerEnrolledPin });
}

X509Certificate2 Listener(ECDsa key, string name, DateTimeOffset ends) =>
    new CertificateRequest(name, key, HashAlgorithmName.SHA256).CreateSelfSigned(issued, ends);

string Pin(X509Certificate2 certificate) => Convert.ToHexString(SHA256.HashData(certificate.RawData));

void WriteCertificate(string path, X509Certificate2 certificate)
{
    File.WriteAllText(path, certificate.ExportCertificatePem());
    File.SetUnixFileMode(path, privateFile);
}

string WriteSettings(string path, DedicatedSubscriptionNativeHost.Settings settings)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json);
    File.WriteAllBytes(path, bytes);
    File.SetUnixFileMode(path, privateFile);
    return Convert.ToHexString(SHA256.HashData(bytes));
}

string WriteMarker(PersonalProviderEnrollment.Evidence evidence, int generation = 1, string? approval = null)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1,
        phase = "active",
        generation,
        artifacts = new Dictionary<string, string> { ["provider"] = inventoryPin },
        approval,
        proof = (string?)null,
        personalEnrollment = evidence
    }, QualifiedGateway.Json);
    File.WriteAllBytes(marker, bytes);
    File.SetUnixFileMode(marker, privateFile);
    File.WriteAllBytes(journal, bytes);
    File.SetUnixFileMode(journal, privateFile);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}

void Require(bool value, string description)
{
    if (!value) throw new InvalidOperationException(description);
    checks++;
    Console.WriteLine($"PASS {description}");
}

void Deny(Action action, string description)
{
    try { action(); }
    catch (InvalidDataException)
    {
        Require(true, description);
        return;
    }
    throw new InvalidOperationException(description);
}
