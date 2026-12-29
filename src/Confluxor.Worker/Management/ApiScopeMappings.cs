using System.Collections.Immutable;

namespace Confluxor.Worker.Management;

internal static class ApiScopeMappings
{
    internal const int MaximumEntries = 32;
    internal const int MaximumScopeLength = 2048;

    private static readonly HashSet<string> KnownConfluxorScopes = new(StringComparer.Ordinal)
    {
        "governance:exception", "identity:read", "installation:bootstrap", "platform:configuration:activate",
        "platform:configuration:plan", "platform:configuration:read", "platform:configuration:rollback",
        "platform:configuration:stage", "platform:credentials:read", "platform:credentials:validate",
        "platform:credentials:verify-custody", "platform:engineering:activate", "platform:engineering:read",
        "platform:engineering:rollback", "platform:engineering:stage", "platform:execution:manage",
        "platform:execution:read", "platform:finance:allocations:manage", "platform:finance:allocations:read",
        "platform:finance:manage", "platform:finance:read", "platform:finance:reconcile",
        "platform:governance:exceptions:read", "platform:governance:read", "platform:incidents:read",
        "platform:infrastructure:read", "platform:observe", "platform:providers:configure",
        "platform:providers:discover", "platform:providers:read", "platform:providers:registration:manage",
        "platform:providers:registration:read", "platform:queue:read", "platform:recovery:read",
        "platform:routing:manage", "platform:routing:read", "platform:telemetry:deliveries:read",
        "platform:telemetry:drift:read", "platform:telemetry:profiles:manage",
        "platform:telemetry:profiles:read", "platform:telemetry:quality:read", "platform:trust:read",
        "platform:workspace-providers:manage", "platform:workspaces:create", "platform:workspace-governance:delegate",
        "question:answer", "question:assign", "question:read", "question:supersede", "report:read", "report:write",
        "service:identify", "workflow:approve-publication", "workflow:review", "workflow:run",
        "workspace:admin", "workspace:delegations:manage", "workspace:governance:read", "workspace:join",
        "workspace:providers:read", "workspace:routing:manage", "workspace:read"
    };

    internal static IReadOnlyDictionary<string, string>? Validate(IReadOnlyDictionary<string, string>? scopes)
    {
        if (scopes is null) return null;
        if (scopes.Count > MaximumEntries)
            throw new ArgumentException("Issuer scope mappings cannot contain more than 32 entries.");

        var targets = new HashSet<string>(StringComparer.Ordinal);
        var result = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var (providerScope, confluxorScope) in scopes)
        {
            if (!Valid(providerScope) || !Valid(confluxorScope))
                throw new ArgumentException("Issuer scope mappings must use non-empty, bounded scope names without whitespace or control characters.");
            if (!KnownConfluxorScopes.Contains(confluxorScope))
                throw new ArgumentException("Issuer scope mapping targets an unknown Confluxor scope.");
            if (!targets.Add(confluxorScope))
                throw new ArgumentException("Issuer scope mappings must have unique Confluxor scope targets.");
            result.Add(providerScope, confluxorScope);
        }
        return result.ToImmutable();
    }

    /// <summary>Registrations keep the provider's own scope names; each one must be a key of the issuer map.</summary>
    internal static void RequireMapped(string providerScopes, IReadOnlyDictionary<string, string> mapping)
    {
        if (providerScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(scope => !mapping.ContainsKey(scope)))
            throw new InvalidOperationException("Portal registration requests a provider scope absent from its issuer mapping.");
    }

    /// <summary>Finds the provider name for a Confluxor scope that the Worker requests itself.</summary>
    internal static string ToProviderScope(string confluxorScope, IReadOnlyDictionary<string, string> mapping) =>
        mapping.FirstOrDefault(pair => pair.Value == confluxorScope).Key ??
            throw new InvalidOperationException($"The issuer scope mapping must include a provider scope for {confluxorScope}.");

    private static bool Valid(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= MaximumScopeLength &&
        !value.Any(character => char.IsWhiteSpace(character) || char.IsControl(character));
}
