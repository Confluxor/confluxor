using System.Collections.Immutable;

namespace Confluxor.Core.Scheduling;

/// <summary>A workspace can intersect its allowed providers with installation routing authority.</summary>
public sealed record WorkspaceProviderPolicy(Guid Workspace, long Revision, Guid Operation,
    ImmutableArray<string> AllowedProviderRefs, string InstallationRevision)
{
    public WorkspaceRoutingLimit? RoutingLimit { get; init; }
    public bool InheritsProviderEligibility { get; init; }
    public ImmutableArray<WorkspaceSubscriptionInputLimit> SubscriptionInputLimitOverrides { get; init; } = [];

    public SubscriptionInputLimits EffectiveSubscriptionInputLimits(string provider, SubscriptionInputLimits ceiling) =>
        SubscriptionInputLimitOverrides.FirstOrDefault(item => item.Provider == provider) is { } selected
            ? ceiling.Tighten(selected.Limits) : ceiling;

    public static bool ValidProvider(string? value) => value is { Length: > 0 and <= 128 } &&
        char.IsAsciiLetterOrDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '/');

    public static bool ValidProviders(ImmutableArray<string> providers) => !providers.IsDefault &&
        providers.Length <= 64 && providers.All(ValidProvider) &&
        providers.Distinct(StringComparer.Ordinal).Count() == providers.Length;

    public static bool ValidRevision(string? revision) => revision is { Length: 64 } &&
        revision.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public bool Valid => Workspace != Guid.Empty && Revision > 0 && Operation != Guid.Empty &&
        ValidProviders(AllowedProviderRefs) && (!InheritsProviderEligibility || AllowedProviderRefs.IsEmpty) &&
        ValidRevision(InstallationRevision) && RoutingLimit?.Valid != false &&
        WorkspaceSubscriptionInputLimit.ValidOverrides(SubscriptionInputLimitOverrides);

    internal bool Allows(ScheduledWork work, ScheduledStepInputs inputs, bool prepared = false) =>
        (InheritsProviderEligibility || AllowedProviderRefs.Contains(work.ProviderId, StringComparer.Ordinal) &&
            (inputs.StageGraph is not { } graph || !graph.HasQualifiedPair() ||
                graph.Grants.All(g => AllowedProviderRefs.Contains(g.Provider, StringComparer.Ordinal)))) &&
        (RoutingLimit is null || RoutingLimit.Allows(work, inputs, prepared));
}

public sealed record WorkspaceSubscriptionInputLimit(string Provider, int MaximumWords, int MaximumSerializedBytes)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public SubscriptionInputLimits Limits => new(MaximumWords, MaximumSerializedBytes);

    public static bool ValidOverrides(ImmutableArray<WorkspaceSubscriptionInputLimit> overrides) =>
        !overrides.IsDefault && overrides.Length <= 64 &&
        overrides.All(item => item is not null && WorkspaceProviderPolicy.ValidProvider(item.Provider) && item.Limits.ValidPersonalWire) &&
        overrides.Select(item => item.Provider).Distinct(StringComparer.Ordinal).Count() == overrides.Length;
}

/// <summary>The installation's signed route evidence identifies the exact model revision.</summary>
public sealed record WorkspaceModelRevision(string Provider, string Model, string Revision, string Reference, string Funding);

public sealed record WorkspaceRoutingLimit(ImmutableArray<string> ModelRevisionRefs, int MaximumFallbacks, ImmutableArray<string> FundingClasses)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => MaximumFallbacks is 0 or 1 && !ModelRevisionRefs.IsDefault && ModelRevisionRefs.Length <= 64 &&
        ModelRevisionRefs.All(WorkspaceProviderPolicy.ValidRevision) &&
        ModelRevisionRefs.Distinct(StringComparer.Ordinal).Count() == ModelRevisionRefs.Length &&
        !FundingClasses.IsDefault && FundingClasses.Length <= 4 && FundingClasses.All(ValidFunding) &&
        FundingClasses.Distinct(StringComparer.Ordinal).Count() == FundingClasses.Length;

    public static bool ValidFunding(string value) => value is nameof(ExecutionFunding.Subscription) or
        nameof(ExecutionFunding.PrepaidMonetaryCredit) or nameof(ExecutionFunding.MeteredMonetary) or nameof(ExecutionFunding.Local);

    internal bool Allows(ScheduledWork work, ScheduledStepInputs inputs, bool prepared)
    {
        if (inputs.StageGraph is { } pair && pair.HasQualifiedPair() &&
            pair.Grants.Any(grant => !FundingClasses.Contains(grant.Funding.ToString(), StringComparer.Ordinal) ||
                !ModelRevisionRefs.Contains(grant.Qualification!, StringComparer.OrdinalIgnoreCase)))
            return false;
        var funding = inputs.StageGraph is { QualifiedIntentGrant: not null } graph
            ? (graph.HasQualifiedPair() ? [graph.Grants[0].Funding] : graph.Grants.Select(grant => grant.Funding).Distinct().ToArray())
            : [work.Funding];
        if (funding.Length != 1 || !FundingClasses.Contains(funding[0].ToString(), StringComparer.Ordinal) || MaximumFallbacks == 0 && inputs.FallbackFrom is not null ||
            inputs.RoutingEvidence is not { ProposedRoute: { } route } evidence || route.ProviderId != work.ProviderId ||
            evidence.Assessments.IsDefaultOrEmpty)
            return false;
        if (prepared && (inputs.ContextReceipt is not { ModelRevision: not null, ModelRevisionReference: not null } receipt ||
            receipt.Model != route.Model)) return false;
        return evidence.Assessments.Any(item => item.Route == route && item.Gate == RouteGate.Eligible &&
            ModelRevisionRefs.Contains(item.SnapshotVersion, StringComparer.OrdinalIgnoreCase) &&
            (!prepared || string.Equals(inputs.ContextReceipt!.ModelRevisionReference, item.SnapshotVersion, StringComparison.OrdinalIgnoreCase)));
    }
}

public sealed record WorkspaceProviderChange(Guid Operation, long ExpectedRevision, string ExpectedInstallationRevision,
    ImmutableArray<string> AllowedProviderRefs)
{
    public WorkspaceRoutingLimit? RoutingLimit { get; init; }
    public ImmutableArray<WorkspaceModelRevision> InstallationModels { get; init; } = [];
    public bool PreserveProviderEligibility { get; init; }
    public ImmutableArray<WorkspaceSubscriptionInputLimit> SubscriptionInputLimitOverrides { get; init; }
    public ImmutableArray<WorkspaceSubscriptionInputLimit> InstallationSubscriptionInputCeilings { get; init; } = [];
}

public sealed record WorkspaceProviderPolicyResult(int Status, WorkspaceProviderPolicy? Policy = null);

public interface IWorkspaceProviderPolicies
{
    Task<WorkspaceProviderPolicyResult> ReadWorkspaceProviderPolicyAsync(Guid workspace, Guid actor, Func<bool> current,
        CancellationToken token);
    Task<WorkspaceProviderPolicyResult> SetWorkspaceProviderPolicyAsync(Guid workspace, Guid actor, Guid deployment,
        string grantRevision, string installationRevision, ImmutableArray<string> installationProviders,
        WorkspaceProviderChange change, Func<bool> current, CancellationToken token);
}

public sealed partial class SchedulingTransaction
{
    private readonly ImmutableDictionary<Guid, WorkspaceProviderPolicy> providerPolicies;

    internal bool ProviderPolicyAllows(ScheduledWork work, ScheduledStepInputs inputs, bool prepared = false) =>
        !TryWorkspace(inputs.Authority.Scope.Workspace, out var workspace) ||
        !providerPolicies.TryGetValue(workspace, out var policy) ||
        policy.Allows(work, inputs, prepared);

    private bool ProviderPolicyAllows(ScheduledJob job) =>
        !job.Governed || clarifications.LastOrDefault(item => item.JobId == job.Work.Id) is { } checkpoint &&
        ProviderPolicyAllows(job.Work, checkpoint.Inputs, prepared: checkpoint.Kind == ClarificationEventKind.Dispatched);
}
