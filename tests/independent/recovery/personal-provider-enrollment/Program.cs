using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

if (!OperatingSystem.IsMacOS() || args is not [var directory] || !Path.IsPathFullyQualified(directory))
    return 2;

const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
const UnixFileMode privateDirectory = privateFile | UnixFileMode.UserExecute;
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

Console.WriteLine($"Passed {checks} personal provider epoch checks.");
return 0;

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
