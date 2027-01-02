using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Worker.Management;
using Confluxor.Core;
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
            string? stable = null;
            var epoch = await ObserveAsync(directory, receiverSettingsPin, TimeProvider.System,
                ChatGptOAuthTransport.Configure(Environment.GetEnvironmentVariable), CancellationToken.None,
                retainStableRoute: digest => stable = digest);
            Console.WriteLine("Personal subscription catalogue observation retained.");
            Console.WriteLine($"Qualification epoch {epoch}");
            if (stable is not null) Console.WriteLine($"Stable Build route {stable}");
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

    internal static async Task<string> ObserveAsync(string directory, string receiverSettingsPin, TimeProvider clock,
        Func<Uri, HttpMessageHandler> transport, CancellationToken token, string? expectedEpoch = null,
        Func<bool>? stillCurrent = null, Action<string>? retainStableRoute = null)
    {
        using var root = Open(directory, receiverSettingsPin);
        var selection = ReadSelection(root, directory, receiverSettingsPin);
        if (expectedEpoch is not null && selection.EpochSha256 != expectedEpoch || stillCurrent?.Invoke() == false)
            throw Refused();
        var store = GrantStore(directory, selection);
        ChatGptCredentialStore.CatalogueObservation? catalogue = null;
        var result = await store.ObserveRegisteredModelAsync(clock, transport, token, value => catalogue = value,
            value => selection.Matches(value, clock.GetUtcNow().AddSeconds(selection.Sender.Route.TimeoutSeconds)));
        if (result != ChatGptRegistration.RegisteredModelResult.Visible || catalogue is not { } active)
            throw Refused();

        using var current = Open(directory, receiverSettingsPin);
        if (PosixPrivateStorage.Identity(current) != PosixPrivateStorage.Identity(root) ||
            ReadSelection(current, directory, receiverSettingsPin).SenderHash != selection.SenderHash)
            throw Refused();

        var expires = active.ObservedUtc.AddSeconds(selection.Sender.Route.CatalogueValiditySeconds);
        if (active.GrantExpiresUtc < expires) expires = active.GrantExpiresUtc;
        if (expires <= clock.GetUtcNow().AddSeconds(selection.Sender.Route.TimeoutSeconds)) throw Refused();
        token.ThrowIfCancellationRequested();
        if (stillCurrent?.Invoke() == false) throw Refused();
        var receipt = selection.Bind(active.ObservedUtc, expires);
        // The Host's own renewal and an operator's catalogue read may publish at once.
        PosixPrivateStorage.PublishReceipt(current, EvidenceFile, JsonSerializer.SerializeToUtf8Bytes(receipt, QualifiedGateway.Json),
            uniqueStage: true);
        PosixPrivateStorage.Sync(current);
        if (selection.Sender.Route.PersonalBuildBudget is not null)
            retainStableRoute?.Invoke(StableRoute(receipt, selection.Sender));
        return selection.EpochSha256;
    }

    internal static string StableRoute(Observation evidence, DedicatedProviderSender.Configuration sender) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1, evidence.Installation, evidence.AuthorityEpoch, evidence.Provider, evidence.Model, evidence.Recipient,
            evidence.PermitAuthoritySha256, evidence.GrantBindingSha256, sender.PermitLedgerIdentity,
            Upstream = sender.Route.Endpoint.AbsoluteUri
        }, QualifiedGateway.Json)));

    internal sealed record Verified(Observation Evidence, string EpochSha256, DedicatedProviderSender.Configuration Sender,
        DateTimeOffset GrantExpiresAt, byte[] ListenerTrustDer, DateTimeOffset QualificationStartsAt)
    {
        // The active epoch still authenticates each request. This identity binds
        // the installed route and account across credential and listener rotation.
        internal string StableBuildRoute() => StableRoute(Evidence, Sender);

        // Recover the exact predecessor digest from the currently authenticated
        // sender. Only the activated credential bytes may differ.
        internal bool MatchesCredentialPredecessor(string qualification, string credential)
        {
            if (!QualifiedGateway.ValidDigest(qualification) || !QualifiedGateway.ValidDigest(credential) ||
                credential == Evidence.ActivatedCredentialSha256 || qualification == EpochSha256) return false;
            var sender = Sender with { SubscriptionCredentialSha256 = credential };
            var predecessor = Evidence with
            {
                SenderConfigurationSha256 = DedicatedProviderSender.Digest(JsonSerializer.SerializeToUtf8Bytes(sender, QualifiedGateway.Json)),
                ActivatedCredentialSha256 = credential,
                ObservedUtc = DateTimeOffset.UnixEpoch,
                ExpiresUtc = DateTimeOffset.UnixEpoch
            };
            return DedicatedProviderSender.Digest(JsonSerializer.SerializeToUtf8Bytes(predecessor, QualifiedGateway.Json)) == qualification;
        }
    }

    // Both consumers must supply installation identity and settings pin from their approved configuration.
    // The short-lived read may be renewed without changing the selected qualification identity.
    // Local recovery reads the exact selected epoch after its provider grant lapsed. It authorizes only
    // authenticated local outcome reads, fences and closed startup; every inference path re-reads strictly.
    internal static Verified Read(string directory, string receiverSettingsPin, PersonalSenderInstallation installation,
        TimeProvider clock, DateTimeOffset requiredThrough, bool allowExpiredCatalogue = false, bool localRecovery = false)
    {
        using var root = Open(directory, receiverSettingsPin);
        var selection = ReadSelection(root, directory, receiverSettingsPin);
        if (selection.Installation != installation) throw Refused();
        var receipt = JsonSerializer.Deserialize<Observation>(
            DedicatedProviderSender.Read(root, EvidenceFile, 8192), QualifiedGateway.Json) ?? throw Refused();
        var now = clock.GetUtcNow();
        var requireFresh = !allowExpiredCatalogue || selection.Sender.Route.PersonalBuildBudget is null;
        // Only personal Build routes, which settle by authenticated outcome, have a local recovery read.
        localRecovery &= !requireFresh;
        if (selection.Settings.QualificationMode != EvidenceKind || selection.Settings.MinimumVerifiedAt == default ||
            receipt != selection.Bind(receipt.ObservedUtc, receipt.ExpiresUtc) ||
            receipt.ObservedUtc < selection.Settings.MinimumVerifiedAt || receipt.ObservedUtc > now ||
            requireFresh && (receipt.ExpiresUtc <= now || receipt.ExpiresUtc < requiredThrough) ||
            receipt.ExpiresUtc <= receipt.ObservedUtc ||
            receipt.ExpiresUtc - receipt.ObservedUtc > TimeSpan.FromSeconds(selection.Sender.Route.CatalogueValiditySeconds))
            throw Refused();

        var currentGrant = GrantStore(directory, selection).CurrentCatalogueGrant(clock);
        if (!localRecovery && currentGrant.GrantExpiresUtc <= now || !selection.Matches(currentGrant, receipt.ExpiresUtc)) throw Refused();
        using var selected = Open(directory, receiverSettingsPin);
        if (PosixPrivateStorage.Identity(selected) != PosixPrivateStorage.Identity(root) ||
            ReadSelection(selected, directory, receiverSettingsPin).SenderHash != selection.SenderHash)
            throw Refused();

        using var listener = X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(
            DedicatedProviderSender.Read(selected, "listener.pem", 32768)));
        if (DedicatedProviderSender.Digest(listener.RawData) != receipt.ListenerCertificateSha256 ||
            !listener.SubjectName.RawData.AsSpan().SequenceEqual(listener.IssuerName.RawData) ||
            !listener.MatchesHostname("localhost", allowWildcards: false, allowCommonName: false) ||
            listener.NotBefore.ToUniversalTime() > now.UtcDateTime ||
            listener.NotAfter.ToUniversalTime() <= now.UtcDateTime ||
            listener.NotAfter.ToUniversalTime() < receipt.ExpiresUtc.UtcDateTime)
            throw Refused();
        return new(receipt, selection.EpochSha256, selection.Sender, currentGrant.GrantExpiresUtc,
            listener.RawData, selection.Settings.MinimumVerifiedAt);
    }

    private static SafeFileHandle Open(string directory, string receiverSettingsPin)
    {
        if (!OperatingSystem.IsMacOS() || PosixPrivateStorage.User == 0 ||
            !QualifiedGateway.ValidDigest(receiverSettingsPin))
            throw Refused();
        var root = PosixPrivateStorage.OpenDirectory(directory);
        try
        {
            PosixPrivateStorage.RequireExclusiveAcl(root);
            return root;
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    private sealed record Selection(DedicatedSubscriptionNativeHost.Settings Settings,
        PersonalSenderInstallation Installation, string SettingsHash, DedicatedProviderSender.Configuration Sender, string SenderHash)
    {
        internal bool Matches(ChatGptCredentialStore.CatalogueObservation grant, DateTimeOffset requiredThrough) =>
            grant.GrantBindingSha256 == Sender.SubscriptionGrantBindingSha256 &&
            grant.ActivatedCredentialSha256 == Sender.SubscriptionCredentialSha256 &&
            grant.GrantExpiresUtc >= requiredThrough;

        internal string EpochSha256 => DedicatedProviderSender.Digest(JsonSerializer.SerializeToUtf8Bytes(
            Bind(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch), QualifiedGateway.Json));

        internal Observation Bind(DateTimeOffset observed, DateTimeOffset expires) =>
            new(EvidenceKind, Installation, Settings.AuthorityEpoch, Sender.Route.Id, Sender.Route.Model,
                $"https://localhost:{Settings.Port}{DedicatedSubscriptionHandoff.Path}", SenderHash, SettingsHash,
                Settings.ListenerCertificateSha256, Sender.AuthorizationKeySha256,
                Sender.SubscriptionGrantBindingSha256!, Sender.SubscriptionCredentialSha256!, observed, expires);
    }

    private static Selection ReadSelection(SafeFileHandle root, string directory, string receiverSettingsPin)
    {
        using var withdrawn = PosixPrivateStorage.OpenReceipt(root, "withdrawn");
        using var pending = PosixPrivateStorage.OpenReceipt(root, SenderSubscriptionActivation.PendingFile);
        var settingsBytes = DedicatedProviderSender.Read(root, "native-receiver.json", 8192);
        var settingsHash = DedicatedProviderSender.Digest(settingsBytes);
        var settings = JsonSerializer.Deserialize<DedicatedSubscriptionNativeHost.Settings>(settingsBytes, QualifiedGateway.Json);
        if (withdrawn is not null || pending is not null || settingsHash != receiverSettingsPin ||
            settings is not { Version: 1, PersonalInstallation: { } installation, MeteredWorkspace: null,
                Port: >= 1024 and <= 65535 } ||
            settings.AuthorityEpoch == Guid.Empty || settings.Deployment != installation.Deployment ||
            settings.DatabaseHost is not ("localhost" or "127.0.0.1") ||
            !QualifiedGateway.ValidDigest(settings.ListenerCertificateSha256))
            throw Refused();

        var configurationBytes = DedicatedProviderSender.Read(root, "configuration.json", 16384);
        var configurationHash = DedicatedProviderSender.Digest(configurationBytes);
        var sender = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configurationBytes, QualifiedGateway.Json);
        if (sender is not { Version: 1, TransportPolicy: "tls13", InputTokens: > 0 and <= 4096, Route:
                { Protocol: NativeInferenceRoute.ChatGpt, Authentication: "registered-oauth", RegistrationDirectory: null,
                  SubscriptionInputLimits: not null } } ||
            (sender.Route.PersonalBuildBudget is null && (sender.Route.TimeoutSeconds != PersonalBuildLimits.Compatibility.ExecutionSeconds ||
                sender.Route.SubscriptionInputLimits is not { Valid: true })) ||
            sender.Route.OutputTokens > sender.Route.MaximumDedicatedOutputTokens ||
            !PersonalSenderInstallation.Allows(sender, installation, directory) ||
            !QualifiedGateway.Identifier(sender.PriceVersion) ||
            !QualifiedGateway.ValidDigest(sender.SubscriptionGrantBindingSha256) ||
            !QualifiedGateway.ValidDigest(sender.SubscriptionCredentialSha256) ||
            !QualifiedGateway.ValidDigest(sender.AuthorizationKeySha256) ||
            DedicatedProviderSender.Digest(DedicatedProviderSender.Read(root, "authorization.der", 4096)) != sender.AuthorizationKeySha256)
            throw Refused();
        sender.Route.Validate();
        var credential = DedicatedProviderSender.Read(root, "subscription.json", 16384);
        try
        {
            if (DedicatedProviderSender.Digest(credential) != sender.SubscriptionCredentialSha256) throw Refused();
        }
        finally { CryptographicOperations.ZeroMemory(credential); }
        return new(settings, installation, settingsHash, sender, configurationHash);
    }

    private static ChatGptCredentialStore GrantStore(string directory, Selection selection)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var installationRoot = selection.Installation.Profile is null ? Path.Combine(home, ".confluxor-local") :
            Path.Combine(home, ".confluxor-local-profiles", selection.Installation.Profile);
        var grants = Path.Combine(installationRoot, "profile", "chatgpt-registration");
        if (PosixPrivateStorage.DirectoryTreesOverlap(directory, grants)) throw Refused();
        return new(grants, selection.Sender.Route);
    }

    private static InvalidDataException Refused() => new("Personal subscription catalogue observation was refused.");
}
