using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core;

/// <summary>Deployment-reviewed entitlement, zero cash/automatic replenishment and request-level credit enforcement.</summary>
public sealed record VerifiedUsageCreditRoute(RouteIdentity Route, string EntitlementVersion, string EvidenceDigest,
    DateTimeOffset VerifiedAt, DateTimeOffset ExpiresAt);

public sealed record UsageCreditAuthorisation(FundingTaskScope Scope, string Task, RouteIdentity Route,
    string EntitlementVersion, decimal MaximumCredits, DateTimeOffset ValidFrom, DateTimeOffset ExpiresAt);

public sealed record UsageCreditInvocationLimit(Guid Dispatch, UsageCreditAuthorisation Authorisation, string EvidenceDigest);
public sealed record UsageCreditReceipt(Guid Dispatch, string EntitlementVersion, decimal Credits);

/// <summary>May consume at most the explicitly authorized existing credits, once. No redemption, top-up,
/// monetary billing or switch of funding. The adapter must reject before effect if the upstream cap cannot bind.</summary>
public interface IUsageCreditBoundExecution : IExecutionProvider
{
    Task<ExecutionResult> ExecuteWithCreditLimitAsync(ExecutionRequest request, TaskExecutionRequirements effectiveRequirements,
        ServiceTier? tier, UsageCreditInvocationLimit limit, CancellationToken cancellationToken);
}

public static class SubscriptionCreditExecutionPolicy
{
    internal static bool Allowed(ProviderRegistration registration, string task, RouteIdentity route,
        SpendingAuthorisation spending, BudgetPolicy budget, EstimatedExecutionResources estimate, DateTimeOffset at)
    {
        var capabilities = registration.Capabilities;
        return capabilities.Funding == ExecutionFunding.Subscription && capabilities.SupportsSubscriptionQuota &&
            capabilities.PerInvocationUsageCreditLimit == CapabilitySupport.Supported &&
            capabilities.PreventsAdditionalUsageCredits != CapabilitySupport.Supported &&
            registration.UsageCreditEvidence is { } proof && spending.UsageCreditRoute is { Scope: { } scope } grant &&
            spending.SubscriptionInference && spending.AdditionalUsageCredits && !spending.RequireNoUsageCreditConsumption &&
            !spending.CreditRedemption && scope.Workspace != Guid.Empty && scope.WorkId != Guid.Empty &&
            scope.Member != Guid.Empty && !string.IsNullOrWhiteSpace(scope.Revision) && grant.Task == task &&
            grant.Route == route && proof.Route == route && !string.IsNullOrWhiteSpace(grant.EntitlementVersion) &&
            grant.EntitlementVersion == proof.EntitlementVersion && proof.EvidenceDigest is { Length: 64 } &&
            proof.EvidenceDigest.All(char.IsAsciiHexDigit) && proof.VerifiedAt <= at && at < proof.ExpiresAt &&
            grant.ValidFrom <= at && at < grant.ExpiresAt && grant.MaximumCredits > 0 &&
            budget.MaximumAdditionalUsageCredits == grant.MaximumCredits && estimate.AdditionalUsageCredits == grant.MaximumCredits;
    }

    internal static bool HasReservedScope(UsageCreditAuthorisation grant, ScheduledWork work, ScheduledStepInputs? inputs) =>
        inputs is { MembershipRevision: not null, UsageQuote: { Enforceable: true } quote } &&
        inputs.Authority.Requester == grant.Scope.Member && inputs.Authority.Scope.Workspace == grant.Scope.Workspace.ToString("D") &&
        inputs.Authority.Scope.Task == grant.Task && inputs.Authority.Scope.Revision == grant.Scope.Revision &&
        work.WorkVersion == grant.Scope.Revision && work.Id == grant.Scope.WorkId && work.Funding == ExecutionFunding.Subscription &&
        quote.PriceVersion == grant.EntitlementVersion;

    internal static decimal? Attributed(ExecutionResult? result, UsageCreditInvocationLimit limit) =>
        result?.UsageCreditReceipt is { Credits: >= 0 } receipt && receipt.Dispatch == limit.Dispatch &&
        receipt.EntitlementVersion == limit.Authorisation.EntitlementVersion &&
        (result.AdditionalUsageCreditsConsumed is null || result.AdditionalUsageCreditsConsumed == receipt.Credits)
            ? receipt.Credits : null;
}
