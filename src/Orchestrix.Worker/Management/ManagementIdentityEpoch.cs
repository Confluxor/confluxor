namespace Orchestrix.Worker.Management;

public sealed partial class ManagementIdentity
{
    private static FileStream OpenDeploymentIdentityFile(string path) => OperatingSystem.IsWindows()
        ? WindowsManagementStorage.OpenPrivateFile(path) : PosixPrivateStorage.OpenDeploymentFile(path);

    internal static ManagementIdentity LoadDeployed(string profile, string? recoveryRevocations)
    {
        using var input = OpenDeploymentIdentityFile(profile);
        return Load(input, recoveryRevocations, OpenDeploymentIdentityFile);
    }

    internal static ManagementIdentity LoadEpoch(string profile, CredentialEpochFence epoch, string? recoveryRevocations)
    {
        using var approved = epoch.OpenApprovedPublicArtifact("oidc", profile, 256 * 1024);
        ManagementIdentity identity;
        if (epoch.ManagedOidc is { } managed)
        {
            if (profile != managed.Profile(epoch.ArtifactPin("oidc")) || recoveryRevocations != null)
                throw new InvalidOperationException("Select the approved managed OIDC profile and revocation floor.");
            identity = LoadManagedOidc(approved, managed, ReadManagedFloor(managed, epoch.OidcRevocations!));
        }
        else identity = Load(approved, recoveryRevocations, OpenDeploymentIdentityFile);
        identity.credentialEpochCurrent = epoch.Current;
        return identity;
    }

    internal static byte[] ReadManagedFloor(ManagedOidcConfiguration managed, string pin)
    {
        using var input = OpenDeploymentIdentityFile(managed.Floor(pin));
        return ManagedOidcConfiguration.Verify(ManagedOidcConfiguration.ReadBytes(input, 64 * 1024), pin);
    }

    private static ManagementIdentity LoadManagedOidc(Stream profile, ManagedOidcConfiguration managed, byte[] floor) =>
        Load(profile, null, OpenDeploymentIdentityFile, managed.RevocationFile, ReadRevocationSnapshot(floor));

    internal static (byte[] Before, byte[] After) RequireManagedOidcFloor(
        ManagedOidcConfiguration managed, string formerFloorPin, string selectedFloorPin, string? pendingFloorPin)
    {
        var before = ReadManagedFloor(managed, formerFloorPin);
        var after = ReadManagedFloor(managed, selectedFloorPin);
        RequireExactLiveOidcFloor(managed, selectedFloorPin);
        var withdrawals = ReadRevocationSnapshot(after);
        if (!withdrawals.Includes(ReadRevocationSnapshot(before)) ||
            (pendingFloorPin != null && selectedFloorPin != pendingFloorPin &&
                !withdrawals.Includes(ReadRevocationSnapshot(ReadManagedFloor(managed, pendingFloorPin)))))
            throw new InvalidDataException("The selected floor omits a retained withdrawal.");
        return (before, after);
    }

    internal static void RequireExactLiveOidcFloor(ManagedOidcConfiguration managed, string floorPin)
    {
        using var current = OpenDeploymentIdentityFile(managed.RevocationFile);
        ManagedOidcConfiguration.Verify(ManagedOidcConfiguration.ReadBytes(current, 64 * 1024), floorPin);
    }

    internal static void ObserveOidc(ManagedOidcConfiguration managed, string formerPin, string selectedPin,
        byte[] oldFloor, byte[] selectedFloor, OidcWitness former, OidcWitness selected, OidcWitness withdrawn)
    {
        var formerProfile = ReadManagedProfile(managed, formerPin);
        var selectedProfile = ReadManagedProfile(managed, selectedPin);
        if (!ReadRevocationSnapshot(selectedFloor).Principals.Contains(withdrawn.Principal))
            throw new InvalidDataException("The approved floor omits the witnessed principal withdrawal.");

        var previous = AtSnapshot(managed, formerProfile, oldFloor);
        var current = LoadManagedOidc(new MemoryStream(selectedProfile, writable: false), managed, selectedFloor);
        var withoutWithdrawal = AtSnapshot(managed, selectedProfile, """{"Version":1,"Issuers":[],"Keys":[],"Principals":[]}"""u8.ToArray());
        if (!former.AdmittedBy(previous) || current.RetainsSigningTrust(previous, former.Bearer) || former.AdmittedBy(current) ||
            !selected.AdmittedBy(current) || previous.RetainsSigningTrust(current, selected.Bearer) ||
            !withdrawn.AdmittedBy(withoutWithdrawal) || withdrawn.AdmittedBy(current) ||
            current.TrustsIssuerAndKey(OidcWitness.Mix(former, selected)))
            throw new InvalidDataException("The stock identity boundary did not demonstrate all OIDC observations.");
    }

    internal static void ObservePrincipalWithdrawal(ManagedOidcConfiguration managed, string profilePin,
        byte[] oldFloor, byte[] selectedFloor, Guid principal, OidcWitness former, OidcWitness selected, OidcWitness control)
    {
        var before = ReadRevocationSnapshot(oldFloor);
        var after = ReadRevocationSnapshot(selectedFloor);
        if (before.Principals.Contains(principal) ||
            !after.Principals.ToHashSet().SetEquals(before.Principals.Append(principal)) ||
            !after.Issuers.ToHashSet(StringComparer.Ordinal).SetEquals(before.Issuers) ||
            !after.Keys.ToHashSet().SetEquals(before.Keys))
            throw new InvalidDataException("Same-profile withdrawal must add exactly the approved principal.");

        var profile = ReadManagedProfile(managed, profilePin);
        var previous = AtSnapshot(managed, profile, oldFloor);
        var current = LoadManagedOidc(new MemoryStream(profile, writable: false), managed, selectedFloor);
        if (previous.Owner?.Principal == principal || former.Principal != principal || selected.Principal != principal ||
            former.Kind != selected.Kind || control.Principal == principal || former.Bearer == selected.Bearer ||
            !former.AdmittedBy(previous) || !selected.AdmittedBy(previous) ||
            !former.DeniedBy(current) || !selected.DeniedBy(current) ||
            !control.AdmittedBy(previous) || !control.AdmittedBy(current))
            throw new InvalidDataException("The stock identity boundary did not demonstrate the approved principal withdrawal.");
    }

    private static byte[] ReadManagedProfile(ManagedOidcConfiguration managed, string pin)
    {
        using var input = OpenDeploymentIdentityFile(managed.Profile(pin));
        return ManagedOidcConfiguration.Verify(ManagedOidcConfiguration.ReadBytes(input, 256 * 1024), pin);
    }

    private static ManagementIdentity AtSnapshot(ManagedOidcConfiguration managed, byte[] profile, byte[] snapshot) =>
        Load(new MemoryStream(profile, writable: false), null, _ => new MemoryStream(snapshot, writable: false), managed.RevocationFile);

    private bool TrustsIssuerAndKey(string bearer) => issuers.Any(issuer => issuer.VerifyAccessToken(bearer) != null);

    private bool RetainsSigningTrust(ManagementIdentity source, string bearer)
    {
        if (TrustsIssuerAndKey(bearer)) return true;
        foreach (var issuer in source.issuers.OfType<OfflineRsaApiIssuer>())
        {
            if (issuer.VerifyAccessToken(bearer)?.SigningKeyId is { } keyId &&
                issuers.OfType<OfflineRsaApiIssuer>().Any(candidate => candidate.RetainsSigningMaterial(issuer, keyId)))
                return true;
        }
        return false;
    }
}

internal sealed record OidcWitness(Guid Principal, ApiIdentityKind Kind, string Bearer)
{
    internal bool AdmittedBy(ManagementIdentity identity) =>
        Authorize(identity) == new ApiActor(Principal, Kind);

    internal bool DeniedBy(ManagementIdentity identity) => Authorize(identity) == null;

    private ApiActor? Authorize(ManagementIdentity identity) =>
        identity.Authorize("Bearer " + Bearer, Kind == ApiIdentityKind.User ? "identity:read" : "service:identify",
            Kind, CryptoEvidence.VerifiedClassical);

    internal static string Mix(OidcWitness former, OidcWitness selected)
    {
        var previous = former.Bearer.Split('.');
        var replacement = selected.Bearer.Split('.');
        if (previous.Length != 3 || replacement.Length != 3 || previous[1] == replacement[1])
            throw new InvalidDataException("The observation requires distinct signed claim sets.");
        return replacement[0] + "." + previous[1] + "." + replacement[2];
    }
}
