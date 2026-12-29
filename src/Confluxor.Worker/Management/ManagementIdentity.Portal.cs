namespace Confluxor.Worker.Management;

/// <summary>Portal registration support, kept apart so identity-only builds need no portal types.</summary>
public sealed partial class ManagementIdentity
{
    internal TeamPortalRegistration AdaptPortalRegistration(TeamPortalRegistration registration)
    {
        var issuer = issuers.OfType<OfflineRsaApiIssuer>().SingleOrDefault(candidate => candidate.Issuer == registration.Issuer);
        if (issuer?.ScopeMappings is not { } mappings) return registration with { ScopeMappings = null };
        ApiScopeMappings.RequireMapped(registration.Scope, mappings);
        return registration with { ScopeMappings = mappings };
    }
}
