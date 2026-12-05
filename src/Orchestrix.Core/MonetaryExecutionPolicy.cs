using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core;

/// <summary>Trusted deployment registration. The integrating deployment must independently verify
/// the exact route's upstream cap, pricing, attributable charge reporting and absence of top-ups,
/// outstanding billing, other funding sources and automatic retries before registering this evidence.</summary>
public sealed record VerifiedMonetaryRoute(RouteIdentity Route, ExecutionFunding Funding, string PriceVersion,
    string Currency, string EvidenceDigest, DateTimeOffset VerifiedAt, DateTimeOffset ExpiresAt);

public sealed record FundingTaskScope(Guid Workspace, Guid Member, Guid WorkId, string Revision);

/// <summary>Workspace-issued authority for one selected task and funding mechanism.</summary>
public sealed record MonetaryRouteAuthorisation(Guid Workspace, Guid Member, Guid WorkId, string Task, string Revision,
    RouteIdentity Route, ExecutionFunding Funding, string PriceVersion, MonetaryAmount Maximum,
    DateTimeOffset ValidFrom, DateTimeOffset ExpiresAt);

/// <summary>The upstream enforcer must atomically reject any effect exceeding this non-transferable
/// single-dispatch limit. No retry, other funding, or replenishment may occur under this grant.</summary>
public sealed record MonetaryInvocationLimit(Guid Dispatch, MonetaryRouteAuthorisation Authorisation, string EvidenceDigest);

public sealed record MonetaryChargeReceipt(Guid Dispatch, ExecutionFunding Funding, string PriceVersion, MonetaryAmount Actual);

/// <summary>Exclusive paid effect path. Adapters must bind the exact limit before disclosing the prompt
/// or making a chargeable request and return independently attributable final price/usage evidence.</summary>
public interface IMonetaryBoundExecution : IExecutionProvider
{
    Task<ExecutionResult> ExecuteWithMonetaryLimitAsync(ExecutionRequest request, TaskExecutionRequirements effectiveRequirements,
        ServiceTier? tier, MonetaryInvocationLimit limit, CancellationToken cancellationToken);
}

public static class MonetaryExecutionPolicy
{
    public static bool IsMonetary(ExecutionFunding funding) =>
        funding is ExecutionFunding.MeteredMonetary or ExecutionFunding.PrepaidMonetaryCredit;

    public static bool Supports(ProviderCapabilities capabilities) => IsMonetary(capabilities.Funding) &&
        capabilities.PerInvocationMonetaryLimit == CapabilitySupport.Supported &&
        capabilities.MonetaryCostReporting == CapabilitySupport.Supported;

    internal static bool Allowed(ProviderRegistration registration, string task, RouteIdentity route, SpendingAuthorisation spending,
        EstimatedExecutionResources estimate, DateTimeOffset at)
    {
        if (registration.MonetaryEvidence is not { } proof || spending.MonetaryRoute is not { } grant ||
            !Supports(registration.Capabilities) || grant.WorkId == Guid.Empty || grant.Workspace == Guid.Empty || grant.Member == Guid.Empty ||
            string.IsNullOrWhiteSpace(grant.Revision) || grant.Task != task || grant.Route != route || proof.Route != route ||
            !spending.MonetaryApiSpending || grant.Funding != registration.Capabilities.Funding || proof.Funding != grant.Funding ||
            string.IsNullOrWhiteSpace(grant.PriceVersion) || grant.PriceVersion != proof.PriceVersion ||
            proof.EvidenceDigest is not { Length: 64 } || !proof.EvidenceDigest.All(char.IsAsciiHexDigit) ||
            proof.VerifiedAt > at || proof.ExpiresAt <= at || grant.ValidFrom > at || grant.ExpiresAt <= at ||
            grant.Maximum is not { Amount: > 0 } || !BudgetPolicyEngine.ValidMoney(grant.Maximum) ||
            spending.MonetaryCeiling != grant.Maximum || proof.Currency != grant.Maximum.CurrencyCode) return false;
        var reserved = grant.Funding == ExecutionFunding.MeteredMonetary ? estimate.MeteredSpend : estimate.PrepaidCreditDebit;
        return reserved == grant.Maximum;
    }

    internal static bool HasReservedScope(MonetaryRouteAuthorisation grant, ScheduledWork work, ScheduledStepInputs? inputs) =>
        inputs is { MembershipRevision: not null, UsageQuote: { Enforceable: true } quote } &&
        inputs.Authority.Requester == grant.Member && inputs.Authority.Scope.Workspace == grant.Workspace.ToString("D") &&
        inputs.Authority.Scope.Task == grant.Task && inputs.Authority.Scope.Revision == grant.Revision &&
        work.Id == grant.WorkId && work.WorkVersion == grant.Revision && work.Funding == grant.Funding &&
        grant.Maximum is { CurrencyCode: "USD" } && quote.PriceVersion == grant.PriceVersion &&
        quote.MaximumUsd == grant.Maximum.Amount;

    internal static MonetaryAmount? Attributed(ExecutionResult? result, MonetaryInvocationLimit limit)
    {
        var grant = limit.Authorisation;
        return result?.ChargeReceipt is { Actual: { } actual } charge && charge.Dispatch == limit.Dispatch &&
            charge.Funding == grant.Funding && charge.PriceVersion == grant.PriceVersion &&
            actual.CurrencyCode == grant.Maximum.CurrencyCode && BudgetPolicyEngine.ValidMoney(actual) ? actual : null;
    }
}
