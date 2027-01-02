using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>Installed launch selection for one personal catalogue-backed receiver.</summary>
internal sealed record PersonalCatalogueSelection(string Directory, string SettingsPin, PersonalSenderInstallation Installation)
{
    internal const string IngressPredecessorFile = "native-receiver.ingress-predecessor.json";
    // The certificate that the enrolled settings pin, retained when the listener certificate is renewed.
    internal const string EnrolledListenerFile = "listener.enrolled.pem";
    internal const string SenderRouteVariable = "CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_SENDER_ROUTE_FILE";
    internal string? IngressPredecessorPin { get; init; }
    /// <summary>Set only when the sender runs under its own account with the guard. Then the Worker reads nothing in
    /// <see cref="Directory"/>, which belongs to that account.</summary>
    internal PersonalSenderRoute? SenderRoute { get; init; }
    /// <summary>Asks the guard for a proof that lasts for the given time, and passes it to the source.</summary>
    internal Func<PersonalProofSource, TimeSpan, CancellationToken, Task<bool>>? RenewProof { get; init; }
    /// <summary>Announces one call to the guard, and keeps that call's authority alive while it runs.</summary>
    internal Func<PersonalProofSource, SenderProof.Call, Func<bool>, CancellationToken, Task<PersonalCallAuthority>>? CallAuthority { get; init; }

    internal static PersonalCatalogueSelection? ReadLaunch(Func<string, string?> environment, Guid? enrolledPrincipal, uint installer = 0)
    {

        var directory = environment("CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_DIRECTORY");
        var pin = environment("CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256");
        var predecessor = environment("CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_INGRESS_PREDECESSOR_SHA256");
        var routeFile = environment(SenderRouteVariable);
        if (directory is null && pin is null && predecessor is null && routeFile is null) return null;
        var identity = environment("CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_DIRECTORY");
        if (routeFile is not null)
        {
            // The sender's folder belongs to another account, so it is named here only for the paths derived from it.
            if (directory is not null || predecessor is not null || identity is null) throw Invalid();
            directory = Path.Combine(identity, "engineering", "senders", "subscription");
        }
        if (!OperatingSystem.IsMacOS() || enrolledPrincipal is not { } principal || principal == Guid.Empty ||
            identity is null || !QualifiedGateway.ValidDigest(pin) ||
            (predecessor is not null && (!QualifiedGateway.ValidDigest(predecessor) || predecessor == pin)) ||
            directory != Path.Combine(identity, "engineering", "senders", "subscription"))
            throw Invalid();
        var root = Path.GetDirectoryName(identity);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var profile = root == Path.Combine(home, ".confluxor-local") ? null : Path.GetFileName(root);
        var installation = new PersonalSenderInstallation(principal, profile);
        if (identity != Path.Combine(root ?? "", "profile") || !installation.MatchesInstallation(home, directory))
            throw Invalid();
        if (routeFile is null) return new(directory, pin!, installation) { IngressPredecessorPin = predecessor };
        var route = PersonalSenderRoute.Load(routeFile, installer);
        if (route.Installation != installation || route.Sender.WorkerUid != PosixPrivateStorage.User ||
            pin != route.EnrolledReceiverSettingsSha256) throw Invalid();
        return new(directory, pin!, installation) { SenderRoute = route };
    }

    [SupportedOSPlatform("macos")]
    internal bool MatchesEnrolledReceiver(string enrolledPin)
    {
        if (IngressPredecessorPin is null) return enrolledPin == SettingsPin;
        return IngressPredecessorPin == enrolledPin && EnrolledCertificate(enrolledPin) is not null;
    }

    // The listener certificate of the enrolled settings, when the selected settings differ from them only by an
    // ingress change or a certificate renewal. The enrolled handoff credential names this certificate.
    [SupportedOSPlatform("macos")]
    private string? EnrolledCertificate(string enrolledPin)
    {
        if (enrolledPin == SettingsPin) return null;
        using var receiver = PosixPrivateStorage.OpenDirectory(Directory);
        PosixPrivateStorage.RequireExclusiveAcl(receiver);
        var enrolled = Read(IngressPredecessorFile, enrolledPin);
        var selected = Read("native-receiver.json", SettingsPin);
        if (enrolled is not { Version: 1, MacTlsIngressPath: not null, MacTlsIngressSha256: not null } ||
            selected is not { MacTlsIngressPath: { } executable, MacTlsIngressSha256: { } digest } ||
            !QualifiedGateway.ValidDigest(enrolled.MacTlsIngressSha256) ||
            enrolled.PersonalInstallation != Installation ||
            enrolled.QualificationMode != PersonalSubscriptionQualification.EvidenceKind || enrolled.MeteredWorkspace is not null ||
            (enrolled with { MacTlsIngressPath = executable, MacTlsIngressSha256 = digest,
                ListenerCertificateSha256 = selected.ListenerCertificateSha256 }) != selected)
            return null;
        var renewed = enrolled.ListenerCertificateSha256 != selected.ListenerCertificateSha256;
        if (enrolled.MacTlsIngressSha256 == digest && (!renewed || enrolled.MacTlsIngressPath != executable) ||
            renewed && !RenewsListener(enrolled.ListenerCertificateSha256, selected.ListenerCertificateSha256))
            return null;
        _ = DedicatedSubscriptionNativeHost.VerifyMacIngressFile(executable, digest);
        return enrolled.ListenerCertificateSha256;

        DedicatedSubscriptionNativeHost.Settings? Read(string file, string pin)
        {
            var bytes = DedicatedProviderSender.Read(receiver, file, 8192);
            if (DedicatedProviderSender.Digest(bytes) != pin) return null;
            return JsonSerializer.Deserialize<DedicatedSubscriptionNativeHost.Settings>(bytes, QualifiedGateway.Json);
        }

        // A renewal keeps the enrolled key and name and only extends the validity. A new key needs a new enrollment.
        bool RenewsListener(string enrolledDigest, string selectedDigest)
        {
            try
            {
                using var before = Certificate(EnrolledListenerFile);
                using var after = Certificate("listener.pem");
                return DedicatedProviderSender.Digest(before.RawData) == enrolledDigest &&
                    DedicatedProviderSender.Digest(after.RawData) == selectedDigest &&
                    after.SubjectName.RawData.AsSpan().SequenceEqual(before.SubjectName.RawData) &&
                    after.IssuerName.RawData.AsSpan().SequenceEqual(before.IssuerName.RawData) &&
                    after.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(before.PublicKey.ExportSubjectPublicKeyInfo()) &&
                    after.NotAfter.ToUniversalTime() > before.NotAfter.ToUniversalTime();
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
            {
                return false;
            }
        }

        X509Certificate2 Certificate(string file) =>
            X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(DedicatedProviderSender.Read(receiver, file, 32768)));
    }

    internal bool CurrentIngressPredecessor() => IngressPredecessorPin is null ||
        EngineeringGenerations.FileMatches(Path.Combine(Directory, IngressPredecessorFile),
            IngressPredecessorPin.ToLowerInvariant(), 8192);

    private readonly SemaphoreSlim renewal = new(1);
    private readonly Dictionary<PersonalSenderRoute, PersonalProofSource> sources = new(ReferenceEqualityComparer.Instance);
    internal Func<Uri, HttpMessageHandler>? CatalogueTransport { get; init; }
    // Set only for a process started with admission and dispatch closed; they cannot reopen while it runs.
    internal bool LocalRecoveryOnly { get; init; }

    internal QualifiedGateway Open(string pinnedIdentity, TimeProvider clock, Func<bool>? credentialEpoch,
        bool stableBuildRoute = false)
    {
        if (!OperatingSystem.IsMacOS() || !(stableBuildRoute
            ? EngineeringGenerationInventory.Digest(pinnedIdentity) : QualifiedGateway.ValidDigest(pinnedIdentity)))
            throw Invalid();
        if (SenderRoute is { } route)
        {
            // Only the lasting route opens: its name never has the form of an epoch.
            // Every gateway shares one source, so all of them know the newest proof and one renewal serves them all.
            PersonalProofSource proofs;
            lock (sources) proofs = sources.TryGetValue(route, out var known) ? known : sources[route] = new(route, clock);
            return proofs.Open(pinnedIdentity, credentialEpoch,
                (duration, token) => RenewProof?.Invoke(proofs, duration, token) ?? Task.FromResult(false), LocalRecoveryOnly,
                CallAuthority is { } open ? (call, current, token) => open(proofs, call, current, token) : null);
        }
        var verified = PersonalSubscriptionQualification.Read(Directory, SettingsPin, Installation, clock, clock.GetUtcNow(),
            allowExpiredCatalogue: true, localRecovery: LocalRecoveryOnly);
        if (stableBuildRoute
            ? verified.Sender.Route.PersonalBuildBudget is null || verified.StableBuildRoute() != pinnedIdentity
            : verified.EpochSha256 != pinnedIdentity) throw Invalid();
        string? enrolledCertificate = null;
        if (IngressPredecessorPin is { } enrolledPin && (enrolledCertificate = EnrolledCertificate(enrolledPin)) is null)
            throw Invalid();
        // The durable Build pins the route. This process still checks the exact
        // activated credential and receiver epoch on every subsequent use.
        var expectedEpoch = verified.EpochSha256;
        return QualifiedGateway.FromPersonalCatalogue(verified, clock, () => credentialEpoch?.Invoke() != false, Current,
            verified.Sender.Route.PersonalBuildBudget is null ? null : RenewAsync, LocalRecoveryOnly, enrolledCertificate);

        async Task<bool> RenewAsync(TimeSpan duration, CancellationToken token)
        {
            if (!OperatingSystem.IsMacOS() || ReadSnapshot(allowExpiredCatalogue: true) is not { } prior) return false;
            if (prior.Evidence.ExpiresUtc >= clock.GetUtcNow() + duration) return true;
            var remaining = prior.GrantExpiresAt - clock.GetUtcNow() - duration;
            if (remaining <= TimeSpan.Zero) return false;
            using var grantBudget = new CancellationTokenSource(remaining, clock);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, grantBudget.Token);
            try
            {
                await renewal.WaitAsync(deadline.Token);
                try
                {
                    if (ReadSnapshot(allowExpiredCatalogue: true) is not { } observed ||
                        observed.GrantExpiresAt <= clock.GetUtcNow() + duration) return false;
                    if (observed.Evidence.ExpiresUtc >= clock.GetUtcNow() + duration) return true;
                    var transport = CatalogueTransport ?? ChatGptOAuthTransport.Configure(Environment.GetEnvironmentVariable);
                    await PersonalSubscriptionQualification.ObserveAsync(Directory, SettingsPin, clock, transport, deadline.Token,
                        expectedEpoch, () => ReadSnapshot(allowExpiredCatalogue: true) is not null);
                    return credentialEpoch?.Invoke() != false && Current() is { } refreshed &&
                        refreshed.ExpiresUtc >= clock.GetUtcNow() + duration;
                }
                finally { renewal.Release(); }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or
                HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or
                System.Security.Cryptography.CryptographicException or NotSupportedException ||
                failure is OperationCanceledException && !token.IsCancellationRequested)
            {
                return false;
            }
        }

        (DateTimeOffset ObservedUtc, DateTimeOffset ExpiresUtc)? Current()
            => OperatingSystem.IsMacOS() && ReadSnapshot(allowExpiredCatalogue: false) is { } proof
                ? (proof.Evidence.ObservedUtc, proof.Evidence.ExpiresUtc) : null;

        PersonalSubscriptionQualification.Verified? ReadSnapshot(bool allowExpiredCatalogue)
        {
            try
            {
                if (!OperatingSystem.IsMacOS() || credentialEpoch?.Invoke() == false) return null;
                var proof = PersonalSubscriptionQualification.Read(Directory, SettingsPin, Installation, clock, clock.GetUtcNow(),
                    allowExpiredCatalogue);
                return proof.EpochSha256 == expectedEpoch ? proof : null;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or
                System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
            {
                return null;
            }
        }
    }

    private static InvalidDataException Invalid() => new("The installed personal catalogue route does not match its launch selection.");
}
