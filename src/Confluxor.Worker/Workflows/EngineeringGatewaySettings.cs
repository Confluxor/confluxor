using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;

namespace Confluxor.Worker.Workflows;

public sealed record EngineeringGatewaySettings(string[] EvidenceFiles, EngineeringRunGrant[] Runs)
{
    public Dictionary<string, EngineeringConcurrency>? Capacity { get; init; }
    public EngineeringOutcomeFixture[]? ReviewedAuthorFixtures { get; init; }
    public EngineeringRoutePreference? Routing { get; init; }
    public bool DirectIntents { get; init; }
    public string? PersonalCatalogueEpoch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PersonalBuildRoute { get; init; }
}

/// <summary>Versioned deployment settings. Optional constructor parameters retain defaults in generated JSON metadata.</summary>
public sealed record EngineeringRoutePreference(string Version, RoutePriority Priority = RoutePriority.Weighted,
    string? PreferredProvider = null, bool SubscriptionFirst = false, int QualityWeight = 8,
    int LatencyWeight = 1, int TokenWeight = 1, int MinimumReviewedFixtures = 2)
{
    internal RoutingPreferences ToPreferences() => new(Version) { Priority = Priority,
        PreferredProvider = PreferredProvider, SubscriptionFirst = SubscriptionFirst, QualityWeight = QualityWeight,
        LatencyWeight = LatencyWeight, TokenWeight = TokenWeight, MinimumReviewedFixtures = MinimumReviewedFixtures };
}

/// <summary>Deployment-issued authority for one run. The qualification signer cannot issue a run grant.</summary>
public sealed record EngineeringRunGrant(Guid Run, Guid Member, Guid Task, string Revision, string Mode,
    string Provider, string Model, string Funding, string Recipient, string QualificationSha256,
    decimal MaximumRunUsd, DateTimeOffset ExpiresAt)
{
    public Guid? FallbackFrom { get; init; }
    public bool AllowPaidFallback { get; init; }
    public string? Role { get; init; }
    public int MinimumInputTokens { get; init; }
    public int MinimumOutputTokens { get; init; }
}

internal sealed record GrantedEngineeringGateway(QualifiedGateway Service, EngineeringRunGrant Grant)
{
    internal static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(PersonalBuildLimits.Compatibility.ExecutionSeconds);
    private static readonly TimeSpan PersonalBuildCoordinationTimeout = TimeSpan.FromSeconds(60);

    private bool PersonalBuild => Service.InstallationCatalogueQualification && Service.UsesPersonalSubscription &&
        Grant.Mode == nameof(WorkflowMode.Build) &&
        BuildStageRole.TryParse(Grant.Role, out _, out _);

    private TimeSpan ExecutionTimeout => PersonalBuild ? Service.ProviderDuration : ProviderTimeout;
    internal TimeSpan CoordinationTimeout => PersonalBuild
        ? TimeSpan.FromSeconds(Service.PersonalBuildBudget?.CoordinationSeconds ?? PersonalBuildLimits.Compatibility.CoordinationSeconds) : ProviderTimeout;

    internal RoutingDecision? Decision { get; init; }
    internal string? StableRouteVersion { get; init; }
    internal bool IsPaid => MonetaryExecutionPolicy.IsMonetary(Service.Funding);

    internal bool Current(DateTimeOffset now, bool alreadyInvoking = false)
    {
        // The signed personal sender already enforces the deadline fixed at handoff.
        // Poll current authority without requiring room for another full call.
        var deadline = now + (alreadyInvoking && PersonalBuild ? TimeSpan.Zero : ExecutionTimeout);
        return (Service.PersonalBuildBudget is null || PersonalBuild) && Service.Current && Service.QualifiedBy(now) && now < Service.StatusExpiresAt &&
            deadline <= Service.ExpiresAt && now < Grant.ExpiresAt && deadline <= Grant.ExpiresAt &&
            (Service.Funding != ExecutionFunding.Subscription && Service.Evidence.DedicatedMetered is null ||
                deadline <= Service.StatusExpiresAt);
    }

    internal ImmutableArray<ResourceQuantity> Resources(bool localVerifier)
    {
        var limits = ImmutableArray.CreateBuilder<ResourceQuantity>();
        limits.Add(new(new(ResourceKind.OutputTokens), Service.OutputTokens));
        if (IsPaid && !localVerifier)
            limits.Add(new(new(Service.Funding == ExecutionFunding.MeteredMonetary ? ResourceKind.MonetarySpend :
                ResourceKind.PrepaidDebit, "USD"), Service.MaximumUsd));
        else if (localVerifier || Service.Funding == ExecutionFunding.Local) limits.Add(new(new(ResourceKind.LocalComputeSlots), 1));
        return limits.ToImmutable();
    }

    internal RoutingRequest RoutingFor(ScheduledWork work, Guid workspace, DateTimeOffset now)
    {
        var service = Service;
        var mode = ExecutionMode.PureInference;
        var requirements = new TaskExecutionRequirements(mode);
        var authority = new ExecutionAuthorisation { AllowedModes = [mode] };
        var maximum = new MonetaryAmount(service.MaximumUsd, "USD");
        var subscription = service.Funding == ExecutionFunding.Subscription;
        var spending = new SpendingAuthorisation { SubscriptionInference = subscription, RequireNoUsageCreditConsumption = subscription && !service.UsesPersonalSubscription,
            PersonalSubscriptionQualification = service.UsesPersonalSubscription ? service.EvidenceDigest : null };
        var budget = new BudgetPolicy
        {
            MaximumInputTokens = service.LocalSubscriptionLimits is not null && service.LegacySubscriptionBound is null
                ? null : service.InputTokens,
            MaximumOutputTokens = service.OutputTokens,
            MaximumDuration = ExecutionTimeout };
        if (IsPaid)
        {
            spending = spending with
            {
                MonetaryApiSpending = true, MonetaryCeiling = maximum, PaidFallback = Grant.AllowPaidFallback,
                MonetaryRoute = new(workspace, Grant.Member, work.Id, work.TaskId, work.WorkVersion, service.Route,
                    service.Funding, service.PriceVersion, maximum, service.VerifiedAt, Grant.ExpiresAt)
            };
        }
        var estimate = new EstimatedExecutionResources { InputTokens = service.InputTokens, OutputTokens = service.OutputTokens,
            Duration = ExecutionTimeout, LocalComputeSlots = service.Funding == ExecutionFunding.Local ? 1 : null,
            AdditionalUsageCredits = subscription && !service.UsesPersonalSubscription ? 0 : null,
            MeteredSpend = service.Funding == ExecutionFunding.MeteredMonetary ? maximum : null,
            PrepaidCreditDebit = service.Funding == ExecutionFunding.PrepaidMonetaryCredit ? maximum : null };
        var slots = estimate.LocalComputeSlots;
        // A catalogue renewal can land after the caller sampled now. The route is then evaluated at the renewed
        // observation instant, a few milliseconds later, which only shortens every expiry the router checks.
        var status = service.Status;
        var evaluated = service.InstallationCatalogueQualification && status.ObservedAt > now ? status.ObservedAt : now;
        var snapshot = new RouteSnapshot(service.Route, service.EvidenceDigest, status.ObservedAt, true, true, true, true, estimate)
        {
            LocalComputeSlotsAvailable = slots, PrepaidBalance = service.PrepaidBalance, SubscriptionQuota = service.Quota,
            StableBinding = StableRouteVersion
        };
        return new RoutingRequest(work.TaskId, "engineering", evaluated, requirements, authority, budget, spending,
            new("explicit-qualified-route-v1") { SubscriptionFirst = false, MaximumSnapshotAge = status.ExpiresAt - status.ObservedAt },
            [snapshot], service.Comparison) { IsFallback = Grant.FallbackFrom.HasValue,
            PinnedPersonalSubscription = service.InstallationCatalogueQualification,
            FundingScope = new(workspace, Grant.Member, work.Id, work.WorkVersion) };
    }

    internal EngineeringInferencePlan Plan(EngineeringSubmissionPlan plan, ScheduledWork work, string prompt,
        Guid workspace, DateTimeOffset now)
    {
        var routing = RoutingFor(work, workspace, now);
        var candidate = routing.Candidates.Single();
        var request = new CoordinatedExecutionRequest(Service.Route.ProviderId, work.TaskId,
            ExecutionRequest.ForPureInference(prompt, Service.Route.Model, ExecutionTimeout) with { AuthorityExpiresAt = Grant.ExpiresAt },
            routing.Requirements, routing.Authorisation, routing.Budget, routing.Spending, candidate.Estimate, CoordinationTimeout)
            { IsFallback = routing.IsFallback, LocalComputeSlotsAvailable = candidate.LocalComputeSlotsAvailable, PrepaidBalance = candidate.PrepaidBalance, Acceptance = new() { RequireTokenUsage = true } };
        return new(plan.Step, plan.Action, routing, request);
    }
}

internal sealed class EngineeringGatewayRoutes
{
    private readonly Dictionary<Guid, List<GrantedEngineeringGateway>> grants = [];
    private readonly ProviderRegistry declarations = new(); // Metadata only; no acquisitions.
    private readonly RoutingPreferences? preferences;
    private readonly Dictionary<string, EngineeringConcurrency> limits = new(StringComparer.Ordinal);
    internal bool HasOnlyLoopbackTransports => services.Values.All(service => service.Evidence.Native is null &&
        Uri.TryCreate(service.Evidence.Endpoint, UriKind.Absolute, out var endpoint) &&
        System.Net.IPAddress.TryParse(endpoint.Host, out var address) && System.Net.IPAddress.IsLoopback(address));
    internal bool HasOnlyZeroCostLoopbackTransports => HasOnlyLoopbackTransports &&
        services.Values.All(service => service is { Funding: ExecutionFunding.Local, MaximumUsd: 0,
            Location: InferenceLocation.InsideDeployment });
    internal bool HasOnlyPersonalLoopbackTransports => PersonalInstallation && services.Count > 0 &&
        services.Values.All(service => service is { UsesPersonalSubscription: true, MaximumUsd: 0 } &&
            Uri.TryCreate(service.Evidence.Endpoint, UriKind.Absolute, out var endpoint) &&
            endpoint.Scheme == Uri.UriSchemeHttps &&
            (endpoint.Host == "localhost" || System.Net.IPAddress.TryParse(endpoint.Host, out var address) &&
                System.Net.IPAddress.IsLoopback(address)));

    internal EngineeringConcurrency Capacity(string provider) => limits[provider];
    private readonly Dictionary<string, QualifiedGateway> services;
    private readonly Dictionary<string, string> evidenceFiles = new(StringComparer.Ordinal);
    private readonly string? trustKey;
    private readonly string? trustKeyDigest;
    private readonly bool personalInstallation;
    private readonly bool allowCatalogueRenewalAtStartup;
    internal bool PersonalInstallation => personalInstallation;
    internal EngineeringGatewayRoutes(EngineeringGatewaySettings settings, string? trustKey, TimeProvider clock, bool parallelAuthors = false,
        Func<bool>? credentialEpoch = null, string? trustKeyDigest = null, bool personalInstallation = false,
        PersonalCatalogueSelection? personalCatalogue = null, bool retainExpiredMetadata = false)
    {
        var local = settings.PersonalCatalogueEpoch is not null || settings.PersonalBuildRoute is not null;
        if (settings.EvidenceFiles is not { Length: <= 16 } || settings.Runs is not { Length: <= 128 } ||
            settings.Runs.Length == 0 && !settings.DirectIntents ||
            settings.PersonalCatalogueEpoch is not null && settings.PersonalBuildRoute is not null ||
            (local
                ? !personalInstallation || personalCatalogue is null || settings.EvidenceFiles.Length != 0 ||
                    settings.Runs.Length != 0 || !settings.DirectIntents || settings.Routing is not null ||
                    parallelAuthors || settings.ReviewedAuthorFixtures is not null || trustKey is not null
                : settings.EvidenceFiles.Length == 0 || trustKey is null || personalCatalogue is not null))
            throw new InvalidDataException("Gateway qualifications and a bounded grant inventory are required.");
        this.trustKey = trustKey;
        this.trustKeyDigest = trustKeyDigest;
        this.personalInstallation = personalInstallation;
        allowCatalogueRenewalAtStartup = local && retainExpiredMetadata;
        preferences = settings.Routing?.ToPreferences();
        if (preferences is { } p && (string.IsNullOrWhiteSpace(p.Version) || !Enum.IsDefined(p.Priority) ||
            p.Priority == RoutePriority.Provider && string.IsNullOrWhiteSpace(p.PreferredProvider) ||
            p.MinimumReviewedFixtures < 1 || p.MinimumReviewedFixtures > 32 || p.MaximumSnapshotAge <= TimeSpan.Zero ||
            p.MaximumReviewAge <= TimeSpan.Zero || p.LatencyTarget <= TimeSpan.Zero || p.TokenTarget <= 0 ||
            p.QualityWeight < 0 || p.LatencyWeight < 0 || p.TokenWeight < 0 ||
            p.QualityWeight == 0 && p.LatencyWeight == 0 && p.TokenWeight == 0))
            throw new InvalidDataException("Invalid qualified route preference.");
        var roles = EngineeringStageGraph.Roles(parallelAuthors);
        services = new(StringComparer.Ordinal);
        if (local)
        {
            var service = personalCatalogue!.Open((settings.PersonalBuildRoute ?? settings.PersonalCatalogueEpoch)!,
                clock, credentialEpoch, stableBuildRoute: settings.PersonalBuildRoute is not null);
            Register(service);
        }
        foreach (var path in settings.EvidenceFiles)
        {
            var service = QualifiedGateway.Load(path, trustKey!, clock, credentialEpoch, trustKeyDigest, personalInstallation,
                retainExpiredMetadata);
            Register(service);
            evidenceFiles.Add(service.Route.ProviderId, path);
        }

        void Register(QualifiedGateway service)
        {
            // A route whose authority comes from the guard's proofs is current only while the Worker can ask for a new
            // one. Without a renewal source it would refuse every call for ever, so the Worker refuses the route instead.
            if (service.SenderProof is not null && !service.SupportsCatalogueRenewal)
                throw new InvalidDataException("The personal sender route has no source of proofs.");
            if (!services.TryAdd(service.Route.ProviderId, service))
                throw new InvalidDataException("Gateway registration identities must be distinct.");
            service.Register(declarations, null, personalInstallation: personalInstallation,
                allowCatalogueRenewalAtStartup: allowCatalogueRenewalAtStartup);
            var configured = settings.Capacity?.GetValueOrDefault(service.Route.ProviderId) ??
                new EngineeringConcurrency(service.Route.Model, service.Evidence.MaximumConcurrent);
            if (!configured.Valid || configured.Model != service.Route.Model || configured.RouteLimit > service.Evidence.MaximumConcurrent)
                throw new InvalidDataException("Route capacity exceeds qualified limits.");
            limits.Add(service.Route.ProviderId, configured);
        }
        if (settings.Capacity?.Keys.Any(k => !services.ContainsKey(k)) == true)
            throw new InvalidDataException("Capacity names an unregistered route.");
        foreach (var grant in settings.Runs)
        {
            if (grant is null || !services.TryGetValue(grant.Provider ?? "", out var service) || grant.Run == Guid.Empty ||
                grant.Task == Guid.Empty || grant.Member == Guid.Empty || grant.Revision is not { Length: > 0 and <= 256 } ||
                grant.Mode is not ("Analyze" or "Assist" or "Build") || grant.Model != service.Route.Model ||
                grant.Funding != service.Funding.ToString() || grant.QualificationSha256 != service.EvidenceDigest ||
                grant.Recipient != service.Recipient || grant.ExpiresAt <= service.VerifiedAt || grant.ExpiresAt > service.ExpiresAt ||
                grant.FallbackFrom == Guid.Empty || grant.FallbackFrom == grant.Run ||
                grant.FallbackFrom is not null && MonetaryExecutionPolicy.IsMonetary(service.Funding) && !grant.AllowPaidFallback ||
                grant.AllowPaidFallback && grant.FallbackFrom is null ||
                service.LocalSubscriptionLimits is not null && grant.FallbackFrom is not null ||
                grant.MinimumInputTokens < 0 || grant.MinimumOutputTokens < 0 ||
                grant.Role is not null && (grant.Mode != "Build" || !roles.Contains(grant.Role, StringComparer.Ordinal)))
                throw new InvalidDataException("Gateway run authority does not match the qualified deployment.");
            if (!grants.TryGetValue(grant.Run, out var choices)) grants.Add(grant.Run, choices = []);
            if (choices.Any(c => c.Grant.Role == grant.Role && c.Grant.Provider == grant.Provider))
                throw new InvalidDataException("Duplicate run, role and provider grant.");
            choices.Add(new(service, grant));
        }

        foreach (var choices in grants.Values)
        {
            var first = choices[0].Grant;
            if (first.FallbackFrom is { } predecessor && grants.TryGetValue(predecessor, out var older) &&
                older.Any(choice => choice.Service.LocalSubscriptionLimits is not null))
                throw new InvalidDataException("A qualified ChatGPT subscription run cannot trigger fallback.");
            var defaults = choices.Where(c => c.Grant.Role is null).ToArray();
            if (choices.GroupBy(c => c.Grant.Role).Any(g => g.Select(c => (c.Grant.MinimumInputTokens,
                    c.Grant.MinimumOutputTokens)).Distinct().Count() > 1) || defaults.Length == 0 || choices.Any(c => c.Grant.Member != first.Member || c.Grant.Task != first.Task ||
                c.Grant.FallbackFrom != first.FallbackFrom || c.Grant.Mode != first.Mode || c.Grant.Revision != first.Revision || c.Grant.MaximumRunUsd != first.MaximumRunUsd) ||
                preferences is null && choices.GroupBy(c => c.Grant.Role).Any(g => g.Count() > 1))
                throw new InvalidDataException("Ambiguous run authority or missing route policy.");
            decimal remaining = first.MaximumRunUsd;
            foreach (var role in first.Mode == "Build" ? roles : new string?[] { null })
            {
                var scoped = choices.Where(c => c.Grant.Role == role).ToArray();
                decimal bound = (scoped.Length > 0 ? scoped : defaults).Max(c => c.Service.MaximumUsd);
                if (bound > remaining) throw new InvalidDataException("Insufficient run cap for all granted stages.");
                remaining -= bound;
            }
            if (remaining != 0) throw new InvalidDataException("Run cap must match the combined stage limits.");
        }
    }

    internal HashSet<string> Available(SchedulingTransaction tx, StepInputAuthority actor, EngineeringOperationalControls controls) =>
        limits.Where(pair => controls.MayDispatch(pair.Key) && tx.HasEngineeringSlot(pair.Key, actor, pair.Value))
            .Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);

    internal string[] EvidenceExcept(string provider) => evidenceFiles.Where(pair => pair.Key != provider)
        .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value).ToArray();

    internal IEnumerable<string> EvidenceSealsExcept(string provider) => services.Where(pair => pair.Key != provider)
        .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value.EvidenceDigest);

    internal QualifiedGateway? FindService(string provider) => services.GetValueOrDefault(provider);

    internal bool RetainsProvisioningMetadata(string provider) => FindService(provider) is { } service &&
        (service.DormantMetadataOnly || service.LocalRecoveryOnly || allowCatalogueRenewalAtStartup && service.SupportsCatalogueRenewal);

    internal void RequireModelQualifications(Confluxor.Worker.Management.ProviderModelQualifications qualifications)
    {
        foreach (var gateway in services.Values.Where(gateway => !gateway.InstallationCatalogueQualification))
            gateway.RequireModelQualification(qualifications.Bind(gateway));
    }


    internal bool RegistrationCurrent(string provider, DateTimeOffset now, bool hasDirectPolicy = false)
    {
        if (!services.TryGetValue(provider, out var service) || !service.Current || now >= service.StatusExpiresAt ||
            !hasDirectPolicy && !grants.Values.SelectMany(choices => choices).Any(choice => choice.Service == service)) return false;
        if (service.InstallationCatalogueQualification) return service.ModelQualificationCurrent;
        try
        {
            var evidence = QualifiedGateway.Load(evidenceFiles[provider], trustKey!, service.Clock, null, trustKeyDigest, personalInstallation);
            return evidence.Current && evidence.EvidenceDigest == service.EvidenceDigest;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    internal IEnumerable<string> RouteEvidenceSeals() => services.OrderBy(pair => pair.Key, StringComparer.Ordinal)
        .Select(pair => pair.Value.EvidenceDigest);

    internal bool RanksAlternatives => preferences is not null;
    internal bool HasStageGrants(Guid run) => grants.TryGetValue(run, out var choices) && choices.Any(c => c.Grant.Role != null);

    internal ImmutableHashSet<string> AllowedEgress(StepInputAuthority actor, WorkflowMode mode, Guid run, DateTimeOffset now) =>
        grants.TryGetValue(run, out var choices)
            ? choices.Where(c => Authorized(c, actor, mode, now) && c.Service.Location == InferenceLocation.OutsideDeployment)
                .Select(c => c.Service.Route.ProviderId).ToImmutableHashSet(StringComparer.Ordinal)
            : [];

    private static bool Authorized(GrantedEngineeringGateway c, StepInputAuthority actor, WorkflowMode mode, DateTimeOffset now) =>
        c.Grant.Member == actor.Requester && c.Grant.Task.ToString("D") == actor.Scope.Task &&
        c.Grant.Revision == actor.Scope.Revision && c.Grant.Mode == mode.ToString() && c.Current(now);

    internal GrantedEngineeringGateway? Resolve(StepInputAuthority actor, WorkflowMode mode, Guid run,
        Guid? parent, DateTimeOffset now, string? role = null, int mandatoryBytes = 0, IReadOnlySet<string>? available = null, EngineeringOperationalControls? controls = null, RouteComparison? reviewedAuthors = null)
    {
        if (!grants.TryGetValue(parent ?? run, out var choices)) return null;
        var exact = choices.Where(c => c.Grant.Role == role).ToArray();
        // An expired, denied or missing capability on an explicit role never widens its scope.
        var candidates = (exact.Length == 0 ? choices.Where(c => c.Grant.Role is null) : exact)
            .Where(c => (controls?.MayDispatch(c.Grant.Provider) ?? true) && Authorized(c, actor, parent.HasValue ? WorkflowMode.Build : mode, now) &&
                (c.Service.LocalSubscriptionLimits is not null && c.Service.LegacySubscriptionBound is null
                    ? mandatoryBytes <= SubscriptionInputLimits.MaximumSupportedSerializedBytes &&
                      c.Service.InputTokens >= c.Grant.MinimumInputTokens
                    : c.Service.InputBytes >= mandatoryBytes &&
                      c.Service.InputTokens >= Math.Max(mandatoryBytes + 256, c.Grant.MinimumInputTokens)) &&
                c.Service.OutputTokens >= c.Grant.MinimumOutputTokens).ToArray();
        if (candidates.Length == 0 || !Guid.TryParseExact(actor.Scope.Workspace, "D", out var workspace)) return null;
        // If every otherwise-qualified route is busy, bind the choice and let atomic lease admission queue it.
        if (available is not null && candidates.Any(c => available.Contains(c.Grant.Provider)))
            candidates = candidates.Where(c => available.Contains(c.Grant.Provider)).ToArray();
        if (preferences is null) return candidates.Single();
        var requests = candidates.Select(c =>
        {
            var work = new ScheduledWork(run, c.Service.Route.ProviderId, actor.Scope.Task, null, "route-admission",
                actor.Scope.Revision, c.Service.Funding, [], now);
            return c.RoutingFor(work, workspace, now) with { Preferences = preferences,
                Comparison = reviewedAuthors ?? c.Service.Comparison };
        }).ToImmutableArray();
        var decision = EvidenceRouter.EvaluateGranted(declarations, requests);
        return candidates.SingleOrDefault(c => c.Service.Route == decision.ProposedRoute) is { } selected
            ? selected with { Decision = decision } : null;
    }

    internal GrantedEngineeringGateway? Bound(StepInputAuthority actor, WorkflowMode mode, Guid run, Guid? parent,
        string? role, string provider, DateTimeOffset now)
    {
        if (!grants.TryGetValue(parent ?? run, out var choices)) return null;
        var selectedRole = choices.Any(c => c.Grant.Role == role) ? role : null;
        return choices.SingleOrDefault(c => c.Grant.Role == selectedRole && c.Grant.Provider == provider &&
            Authorized(c, actor, parent.HasValue ? WorkflowMode.Build : mode, now));
    }

    internal void Register(ProviderRegistry registry, ProviderEpochCredentials? custody = null,
        FileEngineeringCandidateStore? artifacts = null, ISubscriptionInputLimitConfiguration? inputLimits = null, Guid deployment = default)
    {
        custody?.RequireCoverage(services.Values);
        foreach (var service in services.Values)
            service.Register(registry, custody, artifacts, inputLimits, deployment, personalInstallation,
                allowCatalogueRenewalAtStartup);
    }

    internal MemberUsageQuote? Quote(ScheduledWork work, DateTimeOffset now)
    {
        if (!services.TryGetValue(work.ProviderId, out var service) || !service.QualifiedBy(now) || now >= service.ExpiresAt ||
            service.InstallationCatalogueQualification && !service.ModelQualificationCurrent) return null;
        bool parent = work.WorkReference.EndsWith(":Build", StringComparison.Ordinal);
        if (work.Funding != (parent ? ExecutionFunding.Local : service.Funding)) return null;
        // A renewed catalogue read proves current eligibility for the same pinned
        // epoch. It must not change the quote on an already registered stage.
        return new(service.PriceVersion, service.QuoteValidFrom, service.ExpiresAt, parent ? 0 : service.MaximumUsd, true);
    }
}
