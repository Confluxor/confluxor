namespace Confluxor.Worker.Management;

/// <summary>Portal registration support, kept apart so identity-only builds need no portal types.</summary>
public sealed partial class ManagementIdentity
{
    internal TeamPortalRegistration AdaptPortalRegistration(TeamPortalRegistration registration,
        string? confluxorScope = null)
    {
        var issuer = issuers.OfType<OfflineRsaApiIssuer>().SingleOrDefault(candidate => candidate.Issuer == registration.Issuer);
        if (issuer?.ScopeMappings is not { } mappings)
            return registration with { Scope = confluxorScope ?? registration.Scope, ScopeMappings = null };

        var providerScope = confluxorScope is null
            ? registration.Scope
            : ApiScopeMappings.ToProviderScope(confluxorScope, mappings);
        ApiScopeMappings.RequireMapped(providerScope, mappings);
        var requiredScopes = providerScope.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
        var requiredMappings = mappings.Where(pair => requiredScopes.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        return registration with { Scope = providerScope, ScopeMappings = requiredMappings };
    }
}
