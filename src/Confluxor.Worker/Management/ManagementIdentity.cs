using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Confluxor.Worker.Management;

public sealed partial class ManagementIdentity
{
    private readonly ScopedApiIdentity boundary;
    private readonly IReadOnlyList<IApiIssuerAdapter> issuers;
    private readonly string resource;
    private Func<bool>? credentialEpochCurrent;

    public ManagementIdentity(ScopedApiIdentity boundary, IReadOnlyList<IApiIssuerAdapter> issuers, string resource)
    {
        if (issuers.Count is < 1 or > 32 || issuers.Select(adapter => adapter.Issuer).Distinct(StringComparer.Ordinal).Count() != issuers.Count ||
            string.IsNullOrWhiteSpace(resource))
            throw new ArgumentException("Distinct trusted issuers and an API resource are required.");
        this.boundary = boundary;
        this.issuers = issuers.ToArray();
        this.resource = resource;
    }

    public ApiActor? Authorize(string? header, string scope, ApiIdentityKind kind, CryptoEvidence transport)
    {
        if (header is null || header.Length > 8192 || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return null;
        ApiActor? actor = null;
        foreach (var issuer in issuers)
        {
            var candidate = boundary.Authorize(issuer, header[7..], resource, scope, kind, transport);
            if (candidate is null) continue;
            if (actor is not null) return null;
            actor = candidate;
        }
        return actor != null && credentialEpochCurrent?.Invoke() != false ? actor : null;
    }

    internal ApiActor? AuthenticateForAudit(string? header, CryptoEvidence transport)
    {
        if (header is null || header.Length > 8192 || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return null;
        ApiActor? actor = null;
        foreach (var issuer in issuers)
        {
            var candidate = boundary.AuthenticateForAudit(issuer, header[7..], resource, transport);
            if (candidate is null) continue;
            if (actor is not null) return null;
            actor = candidate;
        }
        return actor != null && credentialEpochCurrent?.Invoke() != false ? actor : null;
    }

    internal string? OwnerRevocationFile { get; private init; }
    internal Func<byte[], Func<VerifiedApiToken, Guid, bool>> OwnerDeclaration { get; private init; } = ReadRevocationDecision;

    internal static ManagementIdentity CreateLocal(ScopedApiIdentity boundary, IApiIssuerAdapter issuer, string resource,
        OwnerReauthentication owner, string declaration, Func<byte[], Func<VerifiedApiToken, Guid, bool>> readDeclaration) =>
        new(boundary, [issuer], resource) { Owner = owner, OwnerRevocationFile = declaration, OwnerDeclaration = readDeclaration };

    internal OwnerReauthentication? Owner { get; private init; }

    internal ApiActor? ReauthenticatedOwner(string? header, CryptoEvidence transport) =>
        ReauthenticatedOwner(header, transport, "governance:exception");

    internal ApiActor? ReauthenticatedOwner(string? header, CryptoEvidence transport, string scope,
        Func<VerifiedApiToken, Guid, bool>? activatedTrust = null)
    {
        if (Owner is not { } owner || header is null || header.Length > 8192 ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var issuer = issuers.Single(a => a.Issuer == owner.Issuer);
        var actor = boundary.Authorize(issuer, header[7..], owner.Resource, scope,
            ApiIdentityKind.User, transport, owner, activatedTrust);
        return actor != null && credentialEpochCurrent?.Invoke() != false ? actor : null;
    }

    internal int PolicyVersion => boundary.PolicyVersion;
    internal (CryptoRequirement Transport, CryptoRequirement Signature) CryptoRequirements => boundary.CryptoRequirements;

    internal ApiCryptoStatus DescribeCrypto(CryptoEvidence transport) =>
        boundary.Describe(transport, CryptoEvidence.Unverified);

    internal bool SupportsWorkspaceClients =>
        issuers.All(issuer => issuer is not OfflineRsaApiIssuer offline || offline.ConstrainsClients);

    internal TeamPortalRegistration AdaptPortalRegistration(TeamPortalRegistration registration)
    {
        var issuer = issuers.OfType<OfflineRsaApiIssuer>().SingleOrDefault(candidate => candidate.Issuer == registration.Issuer);
        if (issuer?.ScopeMappings is not { } mappings) return registration with { ScopeMappings = null };
        ApiScopeMappings.RequireMapped(registration.Scope, mappings);
        return registration with { ScopeMappings = mappings };
    }

    internal bool IsVerifiedUser(Guid principalId) => boundary.IsVerifiedUser(principalId) && credentialEpochCurrent?.Invoke() != false;

    internal static ManagementIdentity Load(string path) => Load(path, null);

    internal static ManagementIdentity Load(string path, string? recoveryRevocationsSha256)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("An absolute identity configuration path is required.");
        using var stream = OperatingSystem.IsWindows()
            ? WindowsManagementStorage.OpenPrivateFile(path) : File.OpenRead(path);
        return Load(stream, recoveryRevocationsSha256);
    }

    internal static ManagementIdentity Load(Stream stream) => Load(stream, null);

    internal static ManagementIdentity Load(Stream stream, string? recoveryRevocationsSha256) =>
        Load(stream, recoveryRevocationsSha256, path => OperatingSystem.IsWindows()
            ? WindowsManagementStorage.OpenPrivateFile(path)
            : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));

    private static ManagementIdentity Load(Stream stream, string? recoveryRevocationsSha256, Func<string, Stream> openRevocations,
        string? requiredRevocationFile = null, Revocations? retainedFloor = null)
    {
        byte[]? expectedRevocations = null;
        if (recoveryRevocationsSha256 is not null)
        {
            if (recoveryRevocationsSha256.Length != 64 || !recoveryRevocationsSha256.All(char.IsAsciiHexDigit))
                throw new InvalidOperationException("Invalid recovery revocation snapshot digest.");
            expectedRevocations = Convert.FromHexString(recoveryRevocationsSha256);
        }
        if (stream.Length > 256 * 1024)
            throw new InvalidOperationException("Identity configuration exceeds its size limit.");
        var options = new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false
        };
        options.Converters.Add(new JsonStringEnumConverter<CryptoRequirement>(allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<ApiIdentityKind>(allowIntegerValues: false));
        var context = new ConfigurationJsonContext(options);
        var config = JsonSerializer.Deserialize(stream, context.IdentityConfiguration)
            ?? throw new InvalidOperationException("Identity configuration is unavailable.");
        var policy = new ApiTokenPolicy(TimeSpan.FromSeconds(config.MaximumLifetimeSeconds),
            config.Transport, config.Signature, config.PolicyVersion, TimeSpan.FromSeconds(config.ClockSkewSeconds));
        if (!policy.IsSupported)
            throw new InvalidOperationException("Unsupported identity policy or token time bounds.");
        var adapters = config.Issuers.Select<IssuerConfiguration, IApiIssuerAdapter>(issuer => issuer.Provider switch
        {
            null or "cognito" => new CognitoApiIssuer(issuer.Issuer, issuer.Keys, issuer.Clients, issuer.Scopes),
            "auth0" => new Auth0ApiIssuer(issuer.Issuer, issuer.Keys, issuer.Clients, issuer.Scopes),
            _ => throw new InvalidOperationException("Unsupported configured issuer.")
        }).ToArray();
        if (config.Links.Any(link => !adapters.Any(adapter => adapter.Issuer == link.Issuer)))
            throw new InvalidOperationException("Identity links require a trusted issuer.");
        if (requiredRevocationFile != null && config.RevocationFile != requiredRevocationFile)
            throw new InvalidOperationException("The configured identity differs from the managed revocation source.");
        Func<Revocations?>? currentRevocations = null;
        if (config.RevocationFile is { } file)
        {
            if (adapters.OfType<OfflineRsaApiIssuer>().Any(adapter => adapter.HasKeyAliases))
                throw new InvalidOperationException("Key withdrawal requires unique public key material within each issuer.");
            if (!Path.IsPathFullyQualified(file))
                throw new InvalidOperationException("An absolute revocation file is required.");
            var initial = ReadRevocations(file, context, openRevocations, expectedRevocations);
            if (retainedFloor != null && !initial.Includes(retainedFloor))
                throw new InvalidOperationException("Current revocations omit the managed withdrawal floor.");
            var observedMinimum = initial;
            currentRevocations = () =>
            {
                try
                {
                    var current = ReadRevocations(file, context, openRevocations);
                    if (retainedFloor == null)
                        return expectedRevocations is null || current.Includes(initial) ? current : null;
                    while (true)
                    {
                        var minimum = Volatile.Read(ref observedMinimum);
                        if (!current.Includes(minimum)) return null;
                        if (ReferenceEquals(Interlocked.CompareExchange(ref observedMinimum, current, minimum), minimum))
                            return current;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    InvalidOperationException or JsonException)
                {
                    return null;
                }
            };
        }
        if (expectedRevocations is not null && currentRevocations is null)
            throw new InvalidOperationException("Recovery requires an authoritative revocation file.");
        var links = new IdentityLinks(config.Links, currentRevocations);
        var boundary = new ScopedApiIdentity(links, policy, TimeProvider.System,
            currentRevocations is null ? null : (token, principal) => currentRevocations()?.Allows(token, principal) == true);
        if (config.Owner is { } owner && (currentRevocations is null ||
            !owner.Valid(config.Resource) || !config.Links.Any(link => link.Issuer == owner.Issuer &&
                link.Kind == ApiIdentityKind.User && link.PrincipalId == owner.Principal) ||
            !config.Issuers.Any(issuer => issuer.Issuer == owner.Issuer &&
                issuer.Clients?.Contains(owner.Client, StringComparer.Ordinal) == true)))
            throw new InvalidOperationException("Invalid privileged owner authentication policy.");
        return new(boundary, adapters, config.Resource) { Owner = config.Owner, OwnerRevocationFile = config.Owner == null ? null : config.RevocationFile };
    }

    private static Revocations ReadRevocations(string path, ConfigurationJsonContext context, Func<string, Stream> open, byte[]? expectedDigest = null)
    {
        const int limit = 64 * 1024;
        using var file = open(path);
        var length = file.Length;
        if (length is < 1 or > limit)
            throw new InvalidOperationException("Invalid revocation data size.");
        var bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1)
            throw new InvalidOperationException("Revocation data changed during read.");
        if (expectedDigest is not null && !CryptographicOperations.FixedTimeEquals(expectedDigest, SHA256.HashData(bytes)))
            throw new InvalidOperationException("Recovery revocation snapshot digest mismatch.");
        return ParseRevocations(bytes, context);
    }

    internal static Func<VerifiedApiToken, Guid, bool> ReadRevocationDecision(byte[] bytes) => ReadRevocationSnapshot(bytes).Allows;

    private static Revocations ReadRevocationSnapshot(byte[] bytes) =>
        ParseRevocations(bytes, new ConfigurationJsonContext(new JsonSerializerOptions {
            AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow }));

    private static Revocations ParseRevocations(byte[] bytes, ConfigurationJsonContext context)
    {
        var value = JsonSerializer.Deserialize(bytes, context.Revocations);
        if (value is not { Version: 1, Issuers: not null, Keys: not null, Principals: not null } ||
            value.Issuers.Any(string.IsNullOrWhiteSpace) || value.Principals.Contains(Guid.Empty) ||
            value.Keys.Any(key => key is null || string.IsNullOrWhiteSpace(key.Issuer) || string.IsNullOrWhiteSpace(key.Id)))
            throw new InvalidOperationException("Unsupported revocation data.");
        return value;
    }

    private sealed record RevokedKey(string Issuer, string Id);
    private sealed record Revocations(int Version, string[] Issuers, RevokedKey[] Keys, Guid[] Principals)
    {
        public bool Includes(Revocations baseline) =>
            baseline.Principals.ToHashSet().IsSubsetOf(Principals) &&
            baseline.Issuers.ToHashSet(StringComparer.Ordinal).IsSubsetOf(Issuers) &&
            baseline.Keys.ToHashSet().IsSubsetOf(Keys);

        public bool Allows(VerifiedApiToken token, Guid principal) =>
            !Issuers.Contains(token.Issuer, StringComparer.Ordinal) && !Principals.Contains(principal) &&
            !Keys.Any(key => key.Issuer == token.Issuer && (token.SigningKeyId is null || key.Id == token.SigningKeyId));
    }

    [JsonSerializable(typeof(IdentityConfiguration))]
    [JsonSerializable(typeof(Revocations))]
    private sealed partial class ConfigurationJsonContext : JsonSerializerContext
    {
    }

    private sealed record IdentityConfiguration(string Resource, int MaximumLifetimeSeconds,
        [property: JsonRequired] CryptoRequirement Transport, [property: JsonRequired] CryptoRequirement Signature,
        IssuerConfiguration[] Issuers, IdentityMapping[] Links, int PolicyVersion = 1, int ClockSkewSeconds = 0,
        string? RevocationFile = null, OwnerReauthentication? Owner = null);
    private sealed record IssuerConfiguration(string Issuer, ApiRsaKey[] Keys, string? Provider, string[]? Clients,
        Dictionary<string, string>? Scopes = null);
    private sealed record IdentityMapping(string Issuer, string Subject, Guid PrincipalId, ApiIdentityKind Kind);

    private sealed class IdentityLinks : IApiIdentityLinks
    {
        private readonly Dictionary<(string Issuer, string Subject), ApiIdentityLink> entries;
        private readonly Dictionary<Guid, string[]> userIssuers;
        private readonly Func<Revocations?>? currentRevocations;

        public IdentityLinks(IEnumerable<IdentityMapping> links, Func<Revocations?>? currentRevocations)
        {
            entries = links.ToDictionary(link => (link.Issuer, link.Subject), link => new ApiIdentityLink(link.PrincipalId, link.Kind));
            if (entries.Any(entry => string.IsNullOrWhiteSpace(entry.Key.Issuer) || string.IsNullOrWhiteSpace(entry.Key.Subject) ||
                entry.Value.PrincipalId == Guid.Empty || !Enum.IsDefined(entry.Value.Kind)))
                throw new InvalidOperationException("An identity link is invalid.");
            this.currentRevocations = currentRevocations;
            userIssuers = entries.Where(entry => entry.Value.Kind == ApiIdentityKind.User)
                .GroupBy(entry => entry.Value.PrincipalId)
                .ToDictionary(group => group.Key, group => group.Select(entry => entry.Key.Issuer).Distinct().ToArray());
            if (entries.Values.GroupBy(link => link.PrincipalId).Any(group => group.Select(link => link.Kind).Distinct().Count() != 1))
                throw new InvalidOperationException("User and service principals must be distinct.");
        }

        public bool IsVerifiedUser(Guid principalId)
        {
            if (!userIssuers.TryGetValue(principalId, out var issuers)) return false;
            if (currentRevocations is null) return true;
            var revoked = currentRevocations();
            return revoked is not null && !revoked.Principals.Contains(principalId) &&
                issuers.Any(issuer => !revoked.Issuers.Contains(issuer, StringComparer.Ordinal));
        }

        public ApiIdentityLink? FindVerified(string issuer, string subject) => entries.GetValueOrDefault((issuer, subject));
    }
}
