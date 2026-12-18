using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>First enrollment of one catalogue-qualified receiver in a closed personal installation.</summary>
internal static class PersonalProviderEnrollment
{
    internal const string Marker = "credential-epoch.json";
    internal const string Kind = "personal-provider-first-enrollment-v1";
    internal const string RelativeRoot = "subscription-handoff";
    internal sealed record Evidence(string Kind, Guid Installation, string Profile, string ReceiverSettingsSha256,
        string Provider, string Model, string Binding, string CatalogueObservationSha256, string ClosedSelectionSha256);
    private sealed record Epoch(int Version, string Phase, int Generation, Dictionary<string, string> Artifacts,
        Evidence PersonalEnrollment)
    {
        public string? Approval => null;
        public string? Proof => null;
    }

    [SupportedOSPlatform("macos")]
    internal static int Run(string receiver, string receiverPin, string inventoryPin, string selectionPin)
    {
        try
        {
            var pin = Enroll(receiver, receiverPin, inventoryPin, selectionPin, TimeProvider.System);
            Console.WriteLine(pin);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or InvalidDataException or JsonException or CryptographicException or ArgumentException)
        {
            Console.Error.WriteLine("Personal provider credential enrollment refused.");
            return 1;
        }
    }

    [SupportedOSPlatform("macos")]
    private static string Enroll(string receiver, string receiverPin, string inventoryPin, string selectionPin, TimeProvider clock)
    {
        receiverPin = NormalizePin(receiverPin);
        inventoryPin = NormalizePin(inventoryPin);
        selectionPin = NormalizePin(selectionPin);
        using var selection = new DedicatedSubscriptionNativeHost.Selection(receiver, clock, personalSettingsPin: receiverPin);
        if (selection.Configuration.PersonalInstallation is not { Profile: { } profile } installation ||
            selection.Configuration.QualificationMode != PersonalSubscriptionQualification.EvidenceKind)
            throw Refused();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var engineering = Path.Combine(home, ".confluxor-local-profiles", profile, "profile", "engineering");
        if (receiver != Path.Combine(engineering, "senders", "subscription") || !installation.MatchesInstallation(home, receiver))
            throw Refused();

        using var engineeringRoot = PosixPrivateStorage.OpenDirectory(engineering);
        PosixPrivateStorage.RequireExclusiveAcl(engineeringRoot);
        var closed = DedicatedProviderSender.Read(engineeringRoot, "selection.json", 8192);
        using var document = JsonDocument.Parse(closed, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var settings = document.RootElement;
        if (DedicatedProviderSender.Digest(closed) != selectionPin || settings.ValueKind != JsonValueKind.Object ||
            !settings.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var format) || format != 1 ||
            !settings.TryGetProperty("installation", out var principal) || principal.ValueKind != JsonValueKind.String ||
            principal.GetString() != installation.Deployment.ToString("D") ||
            !settings.TryGetProperty("admission", out var admission) || admission.ValueKind != JsonValueKind.False ||
            !settings.TryGetProperty("dispatch", out var dispatch) || dispatch.ValueKind != JsonValueKind.False ||
            settings.TryGetProperty("guardedApply", out var apply) && apply.ValueKind != JsonValueKind.False ||
            settings.TryGetProperty("personalSenders", out _))
            throw Refused();

        var enrollmentRoot = Path.Combine(engineering, RelativeRoot);
        using var root = PosixPrivateStorage.OpenDirectory(enrollmentRoot);
        PosixPrivateStorage.RequireExclusiveAcl(root);
        using var gate = PosixPrivateStorage.OpenLockFile(enrollmentRoot, "rotation.lock");
        if (!PosixPrivateStorage.TryLock(gate)) throw Refused();
        using var previous = PosixPrivateStorage.OpenReceipt(root, Marker);
        using var legacy = PosixPrivateStorage.OpenReceipt(root, "credential-1-active.json");
        if (legacy is not null) throw Refused();

        var inventory = DedicatedProviderSender.Read(root, "provider-inventory.json", 32768);
        if (DedicatedProviderSender.Digest(inventory) != inventoryPin ||
            ProviderEpochCredentials.ReadManifest(inventory) is not { Routes: [var entry] })
            throw Refused();

        var gateway = selection.LoadQualification();
        selection.RequirePrivateFiles(gateway);
        if (!gateway.InstallationCatalogueQualification || gateway.Route.ProviderId != entry.Provider ||
            gateway.Route.Model != entry.Model || gateway.CredentialVariable != entry.Binding)
            throw Refused();
        var custody = Path.Combine(enrollmentRoot, "versions");
        using var custodyRoot = PosixPrivateStorage.OpenDirectory(custody);
        PosixPrivateStorage.RequireExclusiveAcl(custodyRoot);
        ProviderCredentialVersion.Verify(custody, entry.CredentialVersion, entry.Commitment, entry.Provider, entry.Binding);
        var credential = JsonSerializer.Deserialize<GatewayInferenceProvider.Credential>(
            ProviderCredentialVersion.Open(custody, entry.CredentialVersion, entry.Commitment), QualifiedGateway.Json);
        var expected = DedicatedProviderSender.Read(selection.DirectoryHandle, "handoff-token.sha256", 32);
        if (credential is null || !CryptographicOperations.FixedTimeEquals(expected,
            SHA256.HashData(Encoding.ASCII.GetBytes(credential.Token))) || !gateway.ModelQualificationCurrent)
            throw Refused();

        using var stillSelected = PosixPrivateStorage.OpenDirectory(enrollmentRoot);
        if (PosixPrivateStorage.Identity(stillSelected) != PosixPrivateStorage.Identity(root) ||
            DedicatedProviderSender.Digest(DedicatedProviderSender.Read(engineeringRoot, "selection.json", 8192)) != selectionPin)
            throw Refused();
        var evidence = new Evidence(Kind, installation.Deployment, profile, receiverPin, entry.Provider, entry.Model,
            entry.Binding, gateway.EvidenceDigest, selectionPin);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Epoch(1, "active", 1, new() { ["provider"] = inventoryPin }, evidence),
            QualifiedGateway.Json);
        const string journal = "personal-enrollment.json";
        using var prior = PosixPrivateStorage.OpenReceipt(root, journal);
        if (previous is not null)
        {
            if (prior is null || !Matches(Marker) || !Matches(journal))
                throw Refused();
            return ReceiptPin(bytes);
        }
        if (prior is null)
        {
            PosixPrivateStorage.PublishReceipt(root, journal, bytes);
            PosixPrivateStorage.Sync(root);
        }
        else if (!Matches(journal))
            throw Refused();
        PosixPrivateStorage.PublishReceipt(root, Marker, bytes);
        PosixPrivateStorage.Sync(root);
        return ReceiptPin(bytes);

        bool Matches(string name) => CryptographicOperations.FixedTimeEquals(bytes,
            DedicatedProviderSender.Read(root, name, 65536));
    }

    internal static string NormalizePin(string pin)
    {
        if (pin.Length != 64 || !pin.All(char.IsAsciiHexDigit))
            throw Refused();
        return pin.ToUpperInvariant();
    }

    internal static string ReceiptPin(ReadOnlySpan<byte> receipt) =>
        Convert.ToHexStringLower(SHA256.HashData(receipt));

    internal static InvalidDataException Refused() => new("Personal provider enrollment does not match the closed installation.");
}
