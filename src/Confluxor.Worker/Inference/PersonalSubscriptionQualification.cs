using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.Worker.Inference;

/// <summary>Local evidence of authenticated catalogue visibility for an activated personal sender.</summary>
[UnsupportedOSPlatform("windows")]
internal static class PersonalSubscriptionQualification
{
    internal const string EvidenceFile = "personal-subscription-qualification.json";
    internal const string EvidenceKind = "personal-installed-subscription-catalogue-v1";

    internal sealed record Observation(string Kind, PersonalSenderInstallation Installation, Guid AuthorityEpoch,
        string Provider, string Model, string Recipient, string SenderConfigurationSha256, string ReceiverSettingsSha256,
        string ListenerCertificateSha256, string PermitAuthoritySha256, string GrantBindingSha256,
        string ActivatedCredentialSha256, DateTimeOffset ObservedUtc, DateTimeOffset ExpiresUtc);

    internal static async Task<int> RunAsync(string directory, string receiverSettingsPin)
    {
        if (!OperatingSystem.IsMacOS()) return 1;
        try
        {
            await ObserveAsync(directory, receiverSettingsPin, TimeProvider.System,
                ChatGptOAuthTransport.Configure(Environment.GetEnvironmentVariable), CancellationToken.None);
            Console.WriteLine("Personal subscription catalogue observation retained.");
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or JsonException or HttpRequestException or CryptographicException or
            OperationCanceledException or NotSupportedException)
        {
            Console.Error.WriteLine("Personal subscription catalogue observation refused.");
            return 1;
        }
    }

    internal static async Task ObserveAsync(string directory, string receiverSettingsPin, TimeProvider clock,
        Func<Uri, HttpMessageHandler> transport, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS() || PosixPrivateStorage.User == 0 ||
            !QualifiedGateway.ValidDigest(receiverSettingsPin))
            throw Refused();

        using var root = PosixPrivateStorage.OpenDirectory(directory);
        PosixPrivateStorage.RequireExclusiveAcl(root);
        var settingsBytes = DedicatedProviderSender.Read(root, "native-receiver.json", 8192);
        var settingsHash = DedicatedProviderSender.Digest(settingsBytes);
        var settings = JsonSerializer.Deserialize<DedicatedSubscriptionNativeHost.Settings>(settingsBytes, QualifiedGateway.Json);
        if (!settingsHash.Equals(receiverSettingsPin, StringComparison.OrdinalIgnoreCase) ||
            settings is not { Version: 1, PersonalInstallation: { } installation, MeteredWorkspace: null,
                Port: >= 1024 and <= 65535 } ||
            settings.AuthorityEpoch == Guid.Empty || settings.Deployment != installation.Deployment ||
            settings.DatabaseHost is not ("localhost" or "127.0.0.1") ||
            !QualifiedGateway.ValidDigest(settings.ListenerCertificateSha256))
            throw Refused();

        var configurationBytes = DedicatedProviderSender.Read(root, "configuration.json", 16384);
        var configurationHash = DedicatedProviderSender.Digest(configurationBytes);
        var sender = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configurationBytes, QualifiedGateway.Json);
        if (sender is not { Version: 1, TransportPolicy: "tls13", Route:
                { Protocol: NativeInferenceRoute.ChatGpt, Authentication: "registered-oauth", RegistrationDirectory: null,
                  TimeoutSeconds: 30, SubscriptionInputLimits.Valid: true } } ||
            !PersonalSenderInstallation.Allows(sender, installation, directory) ||
            !QualifiedGateway.ValidDigest(sender.SubscriptionGrantBindingSha256) ||
            !QualifiedGateway.ValidDigest(sender.SubscriptionCredentialSha256) ||
            !QualifiedGateway.ValidDigest(sender.AuthorizationKeySha256))
            throw Refused();
        sender.Route.Validate();

        RequireCurrent(root);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var installationRoot = installation.Profile is null ? Path.Combine(home, ".confluxor-local") :
            Path.Combine(home, ".confluxor-local-profiles", installation.Profile);
        var grantDirectory = Path.Combine(installationRoot, "profile", "chatgpt-registration");
        if (PosixPrivateStorage.DirectoryTreesOverlap(directory, grantDirectory)) throw Refused();
        var store = new ChatGptCredentialStore(grantDirectory, sender.Route);
        ChatGptCredentialStore.CatalogueObservation? catalogue = null;
        var result = await store.ObserveRegisteredModelAsync(clock, transport, token, value => catalogue = value,
            value => value.GrantBindingSha256 == sender.SubscriptionGrantBindingSha256 &&
                value.ActivatedCredentialSha256 == sender.SubscriptionCredentialSha256 &&
                value.GrantExpiresUtc > clock.GetUtcNow().AddSeconds(sender.Route.TimeoutSeconds));
        if (result != ChatGptRegistration.RegisteredModelResult.Visible || catalogue is not { } active)
            throw Refused();

        using var current = PosixPrivateStorage.OpenDirectory(directory);
        PosixPrivateStorage.RequireExclusiveAcl(current);
        if (PosixPrivateStorage.Identity(current) != PosixPrivateStorage.Identity(root) ||
            !PersonalSenderInstallation.Allows(sender, installation, directory))
            throw Refused();
        RequireCurrent(current);

        var expires = active.ObservedUtc.AddSeconds(60);
        if (active.GrantExpiresUtc < expires) expires = active.GrantExpiresUtc;
        if (expires <= clock.GetUtcNow().AddSeconds(sender.Route.TimeoutSeconds)) throw Refused();
        var receipt = new Observation(EvidenceKind, installation, settings.AuthorityEpoch, sender.Route.Id, sender.Route.Model,
            $"https://localhost:{settings.Port}{DedicatedSubscriptionHandoff.Path}", configurationHash, settingsHash,
            settings.ListenerCertificateSha256, sender.AuthorizationKeySha256,
            active.GrantBindingSha256, active.ActivatedCredentialSha256, active.ObservedUtc, expires);
        PosixPrivateStorage.PublishReceipt(current, EvidenceFile, JsonSerializer.SerializeToUtf8Bytes(receipt, QualifiedGateway.Json));
        PosixPrivateStorage.Sync(current);

        void RequireCurrent(SafeFileHandle selected)
        {
            using var withdrawn = PosixPrivateStorage.OpenReceipt(selected, "withdrawn");
            using var pending = PosixPrivateStorage.OpenReceipt(selected, SenderSubscriptionActivation.PendingFile);
            if (withdrawn is not null || pending is not null ||
                DedicatedProviderSender.Digest(DedicatedProviderSender.Read(selected, "native-receiver.json", 8192)) != settingsHash ||
                DedicatedProviderSender.Digest(DedicatedProviderSender.Read(selected, "configuration.json", 16384)) != configurationHash ||
                DedicatedProviderSender.Digest(DedicatedProviderSender.Read(selected, "subscription.json", 16384)) != sender.SubscriptionCredentialSha256 ||
                DedicatedProviderSender.Digest(DedicatedProviderSender.Read(selected, "authorization.der", 4096)) != sender.AuthorizationKeySha256)
                throw Refused();
        }
    }

    private static InvalidDataException Refused() => new("Personal subscription catalogue observation was refused.");
}
