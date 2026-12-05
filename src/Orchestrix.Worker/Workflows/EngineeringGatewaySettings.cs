using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Inference;

namespace Orchestrix.Worker.Workflows;

public sealed record EngineeringGatewaySettings(string[] EvidenceFiles, EngineeringRunGrant[] Runs);

/// <summary>Deployment-issued authority for one run. The qualification signer cannot issue a run grant.</summary>
public sealed record EngineeringRunGrant(Guid Run, Guid Member, Guid Task, string Revision, string Mode,
    string Provider, string Model, string Funding, string Recipient, string QualificationSha256,
    decimal MaximumRunUsd, DateTimeOffset ExpiresAt);

internal sealed record GrantedEngineeringGateway(QualifiedGateway Service, EngineeringRunGrant Grant)
{
    internal bool IsPaid => MonetaryExecutionPolicy.IsMonetary(Service.Funding);

    internal bool Current(DateTimeOffset now) =>
        Service.VerifiedAt <= now && now < Service.StatusExpiresAt && now + TimeSpan.FromSeconds(30) <= Service.ExpiresAt &&
        now + TimeSpan.FromSeconds(30) <= Grant.ExpiresAt;

    internal ImmutableArray<ResourceQuantity> Resources(bool localVerifier)
    {
        var limits = ImmutableArray.CreateBuilder<ResourceQuantity>();
        limits.Add(new(new(ResourceKind.OutputTokens), Service.OutputTokens));
        if (IsPaid && !localVerifier)
            limits.Add(new(new(Service.Funding == ExecutionFunding.MeteredMonetary ? ResourceKind.MonetarySpend :
                ResourceKind.PrepaidDebit, "USD"), Service.MaximumUsd));
        else limits.Add(new(new(ResourceKind.LocalComputeSlots), 1));
        return limits.ToImmutable();
    }

    internal EngineeringInferencePlan Plan(EngineeringSubmissionPlan plan, ScheduledWork work, string prompt,
        Guid workspace, DateTimeOffset now)
    {
        var service = Service;
        var mode = ExecutionMode.PureInference;
        var requirements = new TaskExecutionRequirements(mode);
        var authority = new ExecutionAuthorisation { AllowedModes = [mode] };
        var maximum = new MonetaryAmount(service.MaximumUsd, "USD");
        var spending = new SpendingAuthorisation();
        var budget = new BudgetPolicy { MaximumInputTokens = service.InputTokens, MaximumOutputTokens = service.OutputTokens,
            MaximumDuration = TimeSpan.FromSeconds(30) };
        if (IsPaid)
        {
            spending = spending with
            {
                MonetaryApiSpending = true, MonetaryCeiling = maximum,
                MonetaryRoute = new(workspace, Grant.Member, work.Id, work.TaskId, work.WorkVersion, service.Route,
                    service.Funding, service.PriceVersion, maximum, service.VerifiedAt, Grant.ExpiresAt)
            };
        }
        var estimate = new EstimatedExecutionResources { InputTokens = service.InputTokens, OutputTokens = service.OutputTokens,
            Duration = TimeSpan.FromSeconds(30), LocalComputeSlots = IsPaid ? null : 1,
            MeteredSpend = service.Funding == ExecutionFunding.MeteredMonetary ? maximum : null,
            PrepaidCreditDebit = service.Funding == ExecutionFunding.PrepaidMonetaryCredit ? maximum : null };
        var slots = estimate.LocalComputeSlots;
        var snapshot = new RouteSnapshot(service.Route, service.EvidenceDigest, service.VerifiedAt, true, true, true, true, estimate)
            { LocalComputeSlotsAvailable = slots, PrepaidBalance = service.PrepaidBalance };
        var routing = new RoutingRequest(work.TaskId, "engineering", now, requirements, authority, budget, spending,
            new("explicit-qualified-route-v1") { SubscriptionFirst = false, MaximumSnapshotAge = service.StatusExpiresAt - service.VerifiedAt },
            [snapshot], service.Comparison) { FundingScope = new(workspace, Grant.Member, work.Id, work.WorkVersion) };
        var request = new CoordinatedExecutionRequest(service.Route.ProviderId, work.TaskId,
            ExecutionRequest.ForPureInference(prompt, service.Route.Model, TimeSpan.FromSeconds(30)) with { AuthorityExpiresAt = Grant.ExpiresAt }, requirements, authority,
            budget, spending, estimate, TimeSpan.FromSeconds(30)) { LocalComputeSlotsAvailable = slots,
                PrepaidBalance = service.PrepaidBalance, Acceptance = new() { RequireTokenUsage = true } };
        return new(plan.Step, plan.Action, routing, request);
    }
}

internal sealed class EngineeringGatewayRoutes
{
    private readonly Dictionary<Guid, GrantedEngineeringGateway> grants = [];
    private readonly Dictionary<string, QualifiedGateway> services;
    internal EngineeringGatewayRoutes(EngineeringGatewaySettings settings, string trustKey, TimeProvider clock)
    {
        if (settings.EvidenceFiles is not { Length: > 0 and <= 16 } || settings.Runs is not { Length: > 0 and <= 128 })
            throw new InvalidDataException("Bounded gateway qualifications and run grants are required.");
        services = new(StringComparer.Ordinal);
        foreach (var path in settings.EvidenceFiles)
        {
            var service = QualifiedGateway.Load(path, trustKey, clock);
            if (!services.TryAdd(service.Route.ProviderId, service))
                throw new InvalidDataException("Gateway registration identities must be distinct.");
        }
        foreach (var grant in settings.Runs)
        {
            if (grant is null || !services.TryGetValue(grant.Provider ?? "", out var service) || grant.Run == Guid.Empty ||
                grant.Task == Guid.Empty || grant.Member == Guid.Empty || grant.Revision is not { Length: > 0 and <= 256 } ||
                grant.Mode is not ("Analyze" or "Assist" or "Build") || grant.Model != service.Route.Model ||
                grant.Funding != service.Funding.ToString() || grant.QualificationSha256 != service.EvidenceDigest ||
                grant.Recipient != service.Recipient || grant.ExpiresAt <= service.VerifiedAt || grant.ExpiresAt > service.ExpiresAt ||
                grant.MaximumRunUsd != service.MaximumUsd * (grant.Mode == "Build" ? 4 : 1) ||
                !grants.TryAdd(grant.Run, new(service, grant)))
                throw new InvalidDataException("Gateway run authority does not match the qualified deployment.");
        }
    }

    internal GrantedEngineeringGateway? Resolve(StepInputAuthority actor, WorkflowMode mode, Guid run, Guid? parent, DateTimeOffset now) =>
        grants.TryGetValue(parent ?? run, out var route) && route.Grant.Member == actor.Requester &&
        route.Grant.Task.ToString("D") == actor.Scope.Task && route.Grant.Revision == actor.Scope.Revision &&
        route.Grant.Mode == (parent.HasValue ? "Build" : mode.ToString()) && route.Current(now) ? route : null;

    internal void Register(ProviderRegistry registry)
    {
        foreach (var service in services.Values) service.Register(registry);
    }

    internal MemberUsageQuote? Quote(ScheduledWork work, DateTimeOffset now)
    {
        if (!services.TryGetValue(work.ProviderId, out var service) || now < service.VerifiedAt || now >= service.ExpiresAt) return null;
        bool parent = work.WorkReference.EndsWith(":Build", StringComparison.Ordinal);
        if (work.Funding != (parent ? ExecutionFunding.Local : service.Funding)) return null;
        return new(service.PriceVersion, service.VerifiedAt, service.ExpiresAt, parent ? 0 : service.MaximumUsd, true);
    }
}
