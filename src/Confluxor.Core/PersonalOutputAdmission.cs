namespace Confluxor.Core.Scheduling;

/// <summary>A pinned local admission ceiling for one subscription deployment.</summary>
public sealed record PersonalOutputAdmission(int Version, Guid Owner, Guid Workspace, string Provider,
    Guid GlobalAccount, Guid ProviderAccount, int OriginalLimit, int OutputLimit, int MaximumResponseTokens = 1024)
{
    // A pinned, human-readable legacy manifest may carry ten full bindings,
    // including 128-character provider IDs. Bound parsing on every reader.
    public const int MaximumDocumentBytes = 8 * 1024;

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PersonalQualificationQuarantine[]? Quarantines { get; init; }

    public bool Valid => (Version switch
    {
        1 => Quarantines is null && OriginalLimit <= MaximumLegacyOriginalLimit &&
            OutputLimit <= 2 * OriginalLimit && MaximumResponseTokens <= PersonalBuildLimits.Compatibility.OutputTokens,
        2 => Quarantines is { Length: > 0 } &&
            Quarantines.All(plan => plan is not null && plan.Owner == Owner && plan.Workspace == Workspace && plan.Provider == Provider &&
                plan.Version == 1 && plan.Operation != Guid.Empty && plan.Dispatch != Guid.Empty &&
                plan.Qualification is { Length: 64 } qualification && qualification.All(char.IsAsciiHexDigit) &&
                plan.EvidenceSha256 is { Length: 64 } evidence && evidence.All(char.IsAsciiHexDigit)) &&
            Quarantines.Select(plan => plan.Operation).Distinct().Count() == Quarantines.Length &&
            Quarantines.Select(plan => plan.Dispatch).Distinct().Count() == Quarantines.Length &&
            OutputLimit <= ExecutionComputeProvisioning.MaximumTokenCapacity &&
            MaximumResponseTokens <= Math.Min(OutputLimit, PersonalBuildTechnicalBounds.OutputTokens),
        _ => false
    }) && Owner != Guid.Empty && Workspace != Guid.Empty &&
        WorkspaceProviderPolicy.ValidProvider(Provider) && GlobalAccount != Guid.Empty && ProviderAccount != Guid.Empty &&
        GlobalAccount != ProviderAccount && OriginalLimit > 0 &&
        OutputLimit > OriginalLimit && MaximumResponseTokens > 0;

    private const int MaximumLegacyOriginalLimit = 32768;

    public bool AllowsProvisionedBaseline(CapacityDefinition account, int required, CapacityScope scope, string? scopeId) =>
        Version == 2 && Valid && account.Scope == scope && account.ScopeId == scopeId &&
        account.Id == (scope == CapacityScope.Global ? GlobalAccount : ProviderAccount) &&
        account.Resource.Kind == ResourceKind.OutputTokens && account.Limit == OriginalLimit && OutputLimit >= required;
}

public sealed partial class SchedulingTransaction
{
    public PersonalOutputAdmission? PersonalOutputPolicy { private get; init; }

    private decimal PersonalOutputIncrement(CapacityAccount account, ScheduledWork work,
        Guid? workspace, Guid? owner, bool qualified, decimal responseTokens)
    {
        if (!qualified || PersonalOutputPolicy is not { Valid: true } policy ||
            workspace != policy.Workspace || owner != policy.Owner || work.ProviderId != policy.Provider ||
            policy.Version == 2 && responseTokens > policy.MaximumResponseTokens ||
            account.ManagedCeiling is not null || account.Definition.Limit != policy.OriginalLimit ||
            account.Definition is not { Resource.Kind: ResourceKind.OutputTokens, StartsAt: null, EndsAt: null } definition)
            return 0;
        if (!(definition.Scope == CapacityScope.Global && definition.Id == policy.GlobalAccount ||
              definition.Scope == CapacityScope.Provider && definition.Id == policy.ProviderAccount && definition.ScopeId == policy.Provider))
            return 0;

        // Apply only while every original quarantined operation retains its exact reservation binding.
        return QuarantinedLeases(policy.Provider, workspace, owner).Count > 0
            ? policy.OutputLimit - policy.OriginalLimit : 0;
    }
}
