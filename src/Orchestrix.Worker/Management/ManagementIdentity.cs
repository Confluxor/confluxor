using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orchestrix.Worker.Management;

public sealed partial class ManagementIdentity
{
    private readonly ScopedApiIdentity boundary;
    private readonly IReadOnlyList<IApiIssuerAdapter> issuers;
    private readonly string resource;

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
        return actor;
    }

    internal ApiCryptoStatus DescribeCrypto(CryptoEvidence transport) =>
        boundary.Describe(transport, CryptoEvidence.Unverified);

    internal bool SupportsWorkspaceClients =>
        issuers.All(issuer => issuer is not OfflineRsaApiIssuer offline || offline.ConstrainsClients);

    internal bool IsVerifiedUser(Guid principalId) => boundary.IsVerifiedUser(principalId);

    internal static ManagementIdentity Load(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("An absolute identity configuration path is required.");
        using var stream = File.OpenRead(path);
        return Load(stream);
    }

    internal static ManagementIdentity Load(Stream stream)
    {
        if (stream.Length > 256 * 1024)
            throw new InvalidOperationException("Identity configuration exceeds its size limit.");
        var options = new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
        options.Converters.Add(new JsonStringEnumConverter<CryptoRequirement>(allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<ApiIdentityKind>(allowIntegerValues: false));
        var context = new ConfigurationJsonContext(options);
        var config = JsonSerializer.Deserialize(stream, context.IdentityConfiguration)
            ?? throw new InvalidOperationException("Identity configuration is unavailable.");
        if (config.MaximumLifetimeSeconds is < 1 or > 900)
            throw new InvalidOperationException("Invalid maximum token lifetime.");
        var adapters = config.Issuers.Select<IssuerConfiguration, IApiIssuerAdapter>(issuer => issuer.Provider switch
        {
            null or "cognito" => new CognitoApiIssuer(issuer.Issuer, issuer.Keys, issuer.Clients),
            "auth0" => new Auth0ApiIssuer(issuer.Issuer, issuer.Keys, issuer.Clients),
            _ => throw new InvalidOperationException("Unsupported configured issuer.")
        }).ToArray();
        if (config.Links.Any(link => !adapters.Any(adapter => adapter.Issuer == link.Issuer)))
            throw new InvalidOperationException("Identity links require a trusted issuer.");
        return new(new(new IdentityLinks(config.Links),
            new(TimeSpan.FromSeconds(config.MaximumLifetimeSeconds), config.Transport, config.Signature), TimeProvider.System),
            adapters, config.Resource);
    }

    [JsonSerializable(typeof(IdentityConfiguration))]
    private sealed partial class ConfigurationJsonContext : JsonSerializerContext
    {
    }

    private sealed record IdentityConfiguration(string Resource, int MaximumLifetimeSeconds,
        [property: JsonRequired] CryptoRequirement Transport, [property: JsonRequired] CryptoRequirement Signature,
        IssuerConfiguration[] Issuers, IdentityMapping[] Links);
    private sealed record IssuerConfiguration(string Issuer, ApiRsaKey[] Keys, string? Provider, string[]? Clients);
    private sealed record IdentityMapping(string Issuer, string Subject, Guid PrincipalId, ApiIdentityKind Kind);

    private sealed class IdentityLinks : IApiIdentityLinks
    {
        private readonly Dictionary<(string Issuer, string Subject), ApiIdentityLink> entries;
        private readonly HashSet<Guid> verifiedUsers;

        public IdentityLinks(IEnumerable<IdentityMapping> links)
        {
            entries = links.ToDictionary(link => (link.Issuer, link.Subject), link => new ApiIdentityLink(link.PrincipalId, link.Kind));
            if (entries.Any(entry => string.IsNullOrWhiteSpace(entry.Key.Issuer) || string.IsNullOrWhiteSpace(entry.Key.Subject) ||
                entry.Value.PrincipalId == Guid.Empty || !Enum.IsDefined(entry.Value.Kind)))
                throw new InvalidOperationException("An identity link is invalid.");
            verifiedUsers = entries.Values.Where(link => link.Kind == ApiIdentityKind.User).Select(link => link.PrincipalId).ToHashSet();
            if (entries.Values.GroupBy(link => link.PrincipalId).Any(group => group.Select(link => link.Kind).Distinct().Count() != 1))
                throw new InvalidOperationException("User and service principals must be distinct.");
        }

        public bool IsVerifiedUser(Guid principalId) => verifiedUsers.Contains(principalId);

        public ApiIdentityLink? FindVerified(string issuer, string subject) => entries.GetValueOrDefault((issuer, subject));
    }
}
