using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>Installed launch selection for one personal catalogue-backed receiver.</summary>
internal sealed record PersonalCatalogueSelection(string Directory, string SettingsPin, PersonalSenderInstallation Installation)
{
    internal static PersonalCatalogueSelection? ReadLaunch(Func<string, string?> environment, Guid? enrolledPrincipal)
    {
        var directory = environment("CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_DIRECTORY");
        var pin = environment("CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256");
        if (directory is null && pin is null) return null;
        var identity = environment("CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_DIRECTORY");
        if (!OperatingSystem.IsMacOS() || enrolledPrincipal is not { } principal || principal == Guid.Empty ||
            identity is null || !QualifiedGateway.ValidDigest(pin) ||
            directory != Path.Combine(identity, "engineering", "senders", "subscription"))
            throw Invalid();
        var root = Path.GetDirectoryName(identity);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var profile = root == Path.Combine(home, ".confluxor-local") ? null : Path.GetFileName(root);
        var installation = new PersonalSenderInstallation(principal, profile);
        if (identity != Path.Combine(root ?? "", "profile") || !installation.MatchesInstallation(home, directory))
            throw Invalid();
        return new(directory, pin!, installation);
    }

    private readonly SemaphoreSlim renewal = new(1);
    internal Func<Uri, HttpMessageHandler>? CatalogueTransport { get; init; }

    internal QualifiedGateway Open(string expectedEpoch, TimeProvider clock, Func<bool>? credentialEpoch)
    {
        if (!OperatingSystem.IsMacOS() || !QualifiedGateway.ValidDigest(expectedEpoch))
            throw Invalid();
        var verified = PersonalSubscriptionQualification.Read(Directory, SettingsPin, Installation, clock, clock.GetUtcNow());
        if (verified.EpochSha256 != expectedEpoch) throw Invalid();
        return QualifiedGateway.FromPersonalCatalogue(verified, clock, () => credentialEpoch?.Invoke() != false, Current,
            verified.Sender.Route.PersonalBuildBudget is null ? null : RenewAsync);

        async Task<bool> RenewAsync(TimeSpan duration, CancellationToken token)
        {
            if (!OperatingSystem.IsMacOS() || credentialEpoch?.Invoke() == false || Current() is not { } prior) return false;
            if (prior.ExpiresUtc >= clock.GetUtcNow() + duration) return true;
            var remaining = prior.ExpiresUtc - clock.GetUtcNow();
            if (remaining <= TimeSpan.Zero) return false;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(remaining);
            try
            {
                await renewal.WaitAsync(deadline.Token);
                try
                {
                    if (credentialEpoch?.Invoke() == false || Current() is not { } observed) return false;
                    if (observed.ExpiresUtc >= clock.GetUtcNow() + duration) return true;
                    var transport = CatalogueTransport ?? ChatGptOAuthTransport.Configure(Environment.GetEnvironmentVariable);
                    await PersonalSubscriptionQualification.ObserveAsync(Directory, SettingsPin, clock, transport, deadline.Token,
                        expectedEpoch, () => credentialEpoch?.Invoke() != false && Current() is not null);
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
        {
            try
            {
                if (!OperatingSystem.IsMacOS()) return null;
                var proof = PersonalSubscriptionQualification.Read(Directory, SettingsPin, Installation, clock, clock.GetUtcNow());
                return proof.EpochSha256 == expectedEpoch ? (proof.Evidence.ObservedUtc, proof.Evidence.ExpiresUtc) : null;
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
