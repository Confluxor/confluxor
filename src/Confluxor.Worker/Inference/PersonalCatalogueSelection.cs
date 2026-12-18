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

    internal QualifiedGateway Open(string expectedEpoch, TimeProvider clock, Func<bool>? credentialEpoch)
    {
        if (!OperatingSystem.IsMacOS() || !QualifiedGateway.ValidDigest(expectedEpoch))
            throw Invalid();
        var verified = PersonalSubscriptionQualification.Read(Directory, SettingsPin, Installation, clock, clock.GetUtcNow());
        if (verified.EpochSha256 != expectedEpoch) throw Invalid();
        return QualifiedGateway.FromPersonalCatalogue(verified, clock, () => credentialEpoch?.Invoke() != false, Current);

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
