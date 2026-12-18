namespace Confluxor.Core.Scheduling;

/// <summary>A pinned local admission ceiling for one subscription deployment.</summary>
public sealed record PersonalOutputAdmission(int Version, Guid Owner, Guid Workspace, string Provider,
    Guid GlobalAccount, Guid ProviderAccount, int OriginalLimit, int OutputLimit, int MaximumResponseTokens = 1024)
{
    public bool Valid => Version == 1 && Owner != Guid.Empty && Workspace != Guid.Empty &&
        WorkspaceProviderPolicy.ValidProvider(Provider) && GlobalAccount != Guid.Empty && ProviderAccount != Guid.Empty &&
        GlobalAccount != ProviderAccount && OriginalLimit is > 0 and <= 32768 &&
        OutputLimit > OriginalLimit && OutputLimit <= 2 * OriginalLimit && MaximumResponseTokens is > 0 and <= PersonalProviderQualification.MaximumAcceptedOutputTokens;
}

public sealed partial class SchedulingTransaction
{
    public PersonalOutputAdmission? PersonalOutputPolicy { private get; init; }

    private decimal PersonalOutputIncrement(CapacityAccount account, ScheduledWork work,
        Guid? workspace, Guid? owner, bool qualified)
    {
        if (!qualified || PersonalOutputPolicy is not { Valid: true } policy ||
            workspace != policy.Workspace || owner != policy.Owner || work.ProviderId != policy.Provider ||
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
