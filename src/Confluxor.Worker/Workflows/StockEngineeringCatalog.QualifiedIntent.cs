using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;

namespace Confluxor.Worker.Workflows;

public sealed partial class StockEngineeringCatalog
{
    private const string DirectBuildResponseContract =
        """
        Return one JSON object with exactly version (integer 3), baseRevision, policy, and edits. Copy the supplied baseRevision
        and policy unchanged. Each edit contains path, beforeSha256, and utf8 (complete replacement or new contents; null deletes),
        or path, beforeSha256, and renameTo. Use only the listed writable paths. Copy the exact beforeSha256; null is only for a
        listed absent path. Return 1 to 32 distinct edits, no markdown and no extra fields.
        """;

    private sealed record IssuedIntentGrant(GrantedEngineeringGateway Gateway, string Revision);

    private IEnumerable<LocalBuildConfiguration> DirectMeteredRoutes => local.Values.Select(entry => entry.Configuration)
        .Where(config => config.Version == 3 && config.Funding == nameof(ExecutionFunding.MeteredMonetary));

    internal bool HasDirectMeteredRoute => DirectMeteredRoutes.Any();

    internal bool MatchesPersonalOutputUpgrade(PersonalOutputAdmission upgrade) =>
        // Used only by startup provisioning (LocalExecutionProvisioning.Read). A closed recovery start
        // keeps the pinned baseline of its current epoch; admission and dispatch stay closed.
        gateways?.FindService(upgrade.Provider) is { UsesPersonalSubscription: true, InstallationCatalogueQualification: true,
            RetainsPersonalOutputProvisioning: true, PersonalBuildBudget: not null } service &&
        service.OutputTokens == upgrade.MaximumResponseTokens;

    internal int DirectOutputTokensRequired(string provider)
    {
        var policies = local.Values.Select(entry => entry.Configuration).Where(policy => policy.Version == 3 &&
            (policy.Recipient == provider || policy.Reviewer?.Recipient == provider)).ToArray();
        if (policies.Length == 0) return 0;
        if (gateways?.FindService(provider) is not { } service) return int.MaxValue;
        return service.UsesPersonalSubscription && policies.Any(policy => policy is { ReviewImportedBuild: true, Reviewer: null })
            ? checked(service.OutputTokens * EngineeringStageGraph.Roles(false).Length)
            : service.OutputTokens;
    }

    internal bool DirectMeteredFundingFits(PersonalExecutionProvisioning plan) =>
        DirectMeteredRoutes.All(config => plan.WorkspaceMeteredCapacity?.Limit >= config.MaximumUsd &&
            plan.MeteredCapacity.Any(account => account.Scope == CapacityScope.Provider &&
                account.ScopeId == config.Recipient && account.Limit >= config.MaximumUsd));

    // Renewal preserves the original qualification epoch. A newer catalogue
    // observation verifies current eligibility without redefining that epoch.
    private static bool StableBuildRouteSelected(LocalBuildConfiguration config, QualifiedGateway gateway) =>
        config is { ReviewImportedBuild: true, Reviewer: null } &&
        gateway.StableBuildRoute is { } stable && config.QualifiedEvidence == stable;

    private static bool QualifiedPolicyMatches(LocalBuildConfiguration config, QualifiedGateway? gateway,
        bool renewingPersonalWindow = false) =>
        gateway is not null && (gateway.RequiresIndependentReview ||
            gateway.InstallationCatalogueQualification && config.ReviewImportedBuild && config.Reviewer is null) &&
        gateway.Route.ProviderId == config.Recipient &&
        gateway.Route.Model == config.Model &&
        (gateway.EvidenceDigest == config.QualifiedEvidence || StableBuildRouteSelected(config, gateway)) &&
        gateway.Funding is ExecutionFunding.Subscription or ExecutionFunding.MeteredMonetary &&
        gateway.Funding.ToString() == config.Funding && gateway.MaximumUsd == config.MaximumUsd &&
        (gateway.Evidence.Native?.UsesPrivateQwenEnvelope != true || config is { ReviewImportedBuild: true, Reviewer: not null }) &&
        config.GrantExpiresAt is { Offset: var offset } expires && offset == TimeSpan.Zero &&
        expires > (renewingPersonalWindow && gateway is { InstallationCatalogueQualification: true, UsesPersonalSubscription: true }
            ? gateway.QuoteValidFrom : gateway.VerifiedAt) &&
        (StableBuildRouteSelected(config, gateway) || expires <= gateway.ExpiresAt) &&
        (gateway.Funding != ExecutionFunding.MeteredMonetary || gateway.Evidence.Native is not null);

    private static bool ExactIntentSource(EngineeringRunIntent intent, EngineeringSourceBaseline source) =>
        source.Valid && source.Workspace == intent.Workspace && source.Run == intent.Run &&
        source.Repository == intent.Policy.Repository && source.SourcePolicy == intent.Policy.SourcePolicy;

    // Materialize authority only from the current pinned deployment policy and the server-minted
    // intent. Admission persists the resulting revision with the source, route and ceiling.
    private IssuedIntentGrant? IssueQualifiedIntent(LocalExecution execution, EngineeringRunIntent intent,
        EngineeringSourceBaseline source, DateTimeOffset now)
    {
        var policy = execution.Configuration;
        var gateway = gateways?.FindService(policy.Recipient);
        if (policy.Version != 3 || intent.Imported || intent.TaskRevision != intent.RequestDigest ||
            !WorkspaceProviderPolicy.ValidRevision(intent.TaskRevision) || !ExactIntentSource(intent, source) ||
            !QualifiedPolicyMatches(policy, gateway) || gateway is null || !Controls.MayDispatch(policy.Recipient) ||
            gateways?.RegistrationCurrent(policy.Recipient, now, hasDirectPolicy: true) != true)
            return null;

        var grant = new EngineeringRunGrant(intent.Run, intent.Principal, intent.Task, intent.TaskRevision,
            nameof(WorkflowMode.Build), gateway.Route.ProviderId, gateway.Route.Model, gateway.Funding.ToString(), gateway.Recipient,
            gateway.EvidenceDigest, gateway.MaximumUsd, policy.GrantExpiresAt!.Value);
        var exact = new GrantedEngineeringGateway(gateway, grant);
        if (!exact.Current(now)) return null;

        return new(exact, QualifiedGrantRevision(execution, intent, source, gateway));
    }

    private static string QualifiedGrantRevision(LocalExecution execution, EngineeringRunIntent intent,
        EngineeringSourceBaseline source, QualifiedGateway gateway)
    {
        // All variable-width untrusted text is already sealed in the stored intent request digest.
        var domain = execution.Configuration.ReviewImportedBuild ? "qualified-imported-intent-v1" : "qualified-direct-intent-v1";
        var qualification = intent.Policy.BuildPolicy is not null && StableBuildRouteSelected(execution.Configuration, gateway)
            ? gateway.StableBuildRoute : gateway.EvidenceDigest;
        var binding = FormattableString.Invariant(
            $"{domain}|{execution.Pin}|{intent.Workspace:D}|{intent.Principal:D}|{intent.Operation:D}|{intent.Run:D}|{intent.Project:D}|{intent.Profile:D}|{intent.ProfileRevision}|{intent.Task:D}|{intent.RequestDigest}|{intent.Policy.Binding.Policy:D}|{intent.Policy.Binding.Revision}|{source.Repository:D}|{source.SourcePolicy}|{source.Digest}|{qualification}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(binding)));
    }

    private async Task<EngineeringIntentPlan?> PrepareQualifiedIntentAsync(LocalExecution execution, EngineeringRunIntent intent,
        EngineeringSourceBaseline source, StepInputAuthority authority, (GeneratedBuildPolicy Policy, DateTimeOffset CapturedAt) build,
        CancellationToken token)
    {
        var now = clock.GetUtcNow();
        if (IssueQualifiedIntent(execution, intent, source, now) is not { } grant ||
            await ReadIntentInstructionAsync(execution, intent, source, token) is not { } instruction ||
            QualifiedPrompt(grant.Gateway.Service, build.Policy, source, instruction, now) is null)
            return null;

        return PrepareQualifiedPlan(execution, intent, source, authority, build, grant, now);
    }

    private EngineeringIntentPlan? PrepareQualifiedPlan(LocalExecution execution, EngineeringRunIntent intent,
        EngineeringSourceBaseline source, StepInputAuthority authority, (GeneratedBuildPolicy Policy, DateTimeOffset CapturedAt) build,
        IssuedIntentGrant grant, DateTimeOffset now)
    {
        var service = grant.Gateway.Service;
        var resources = grant.Gateway.Resources(localVerifier: false);
        var work = new ScheduledWork(grant.Gateway.Grant.Run, service.Route.ProviderId, authority.Scope.Task, intent.Project.ToString("D"),
            QualifiedIntentReference + execution.Pin, intent.TaskRevision, service.Funding, resources,
            new DateTimeOffset(build.CapturedAt.Ticks - build.CapturedAt.Ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero));
        var decision = EvidenceRouter.Evaluate(execution.Registry, grant.Gateway.RoutingFor(work, intent.Workspace, now));
        if (decision.ProposedRoute != service.Route) return null;

        var repository = source.Repository.ToString("D");
        var requirement = new StepInputRequirement("source-baseline", "Authorized source baseline", TimeSpan.FromDays(30),
            [new(ContextOrigin.Repository, repository)], [source.Digest]);
        var definition = new StepInputDefinition(1, execution.Pin, "qualified-author", WorkflowMode.Build,
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry, WorkflowBoundary.Resume], [requirement]);
        var checks = build.Policy.Baseline.Checks;
        ImmutableHashSet<string> egress = service.Location == InferenceLocation.OutsideDeployment ? [service.Route.ProviderId] : [];
        var step = new EngineeringWorkflowStep(definition, [repository], [], [service.Route.ProviderId],
            QualifiedBuildIsolation, service.OutputTokens, service.MaximumUsd, checks)
        {
            RoutingEvidence = decision,
            Capacity = gateways!.Capacity(service.Route.ProviderId),
            AllowedEgress = egress
        };
        var action = new EngineeringWorkflowAction(WorkflowMode.Build, service.Route.ProviderId, ExecutionMode.PureInference,
            [repository], [], checks, service.OutputTokens, true, false)
        {
            BuildInputDigest = build.Policy.Digest(), Egress = egress, InferenceFunding = service.Funding
        };
        var input = new StepInputEvidence(authority.Scope, requirement.Key, source.Digest,
            new(ContextOrigin.Repository, repository, build.CapturedAt, source.Digest));
        return new(new(work, step, action, [input]), grant.Revision, service.MaximumUsd);
    }

    private static readonly ImmutableHashSet<ToolIsolationGuarantee> QualifiedBuildIsolation =
        [ToolIsolationGuarantee.BlocksAllToolExecution, ToolIsolationGuarantee.BlocksExternalDataDisclosure,
            ToolIsolationGuarantee.BlocksExternalSideEffects];

    private EngineeringInferencePlan? ResolveQualifiedIntent(LocalExecution execution, EngineeringIntentExecution admission,
        ScheduledWork work, EngineeringSubmissionPlan plan, GeneratedBuildPolicy policy, string instruction)
    {
        var now = clock.GetUtcNow();
        if (IssueQualifiedIntent(execution, admission.Intent, admission.Source, now) is not { } grant ||
            grant.Revision != admission.GrantRevision || work.ProviderId != grant.Gateway.Service.Route.ProviderId ||
            work.Funding != grant.Gateway.Service.Funding ||
            QualifiedPrompt(grant.Gateway.Service, policy, admission.Source, instruction, now) is not { } payload)
            return null;

        var resolved = grant.Gateway.Plan(plan, work, payload.Prompt, admission.Intent.Workspace, now);
        return resolved with
        {
            Routing = resolved.Routing with { ProjectId = work.ProjectId },
            Execution = resolved.Execution with
            {
                ProjectId = work.ProjectId,
                Execution = resolved.Execution.Execution with
                {
                    ContextBudget = payload.Budget,
                    ContextReceipt = IntentReceipt(admission, plan, payload.Prompt, payload.Budget)
                }
            }
        };
    }

    private static (string Prompt, ExecutionContextBudget Budget)? QualifiedPrompt(QualifiedGateway route,
        GeneratedBuildPolicy policy, EngineeringSourceBaseline source, string instruction, DateTimeOffset now)
    {
        if (ContextDisclosure.ContainsCredential(instruction)) return null;
        try
        {
            if (policy.Baseline.BaseFiles.Values.Any(bytes => ContextDisclosure.ContainsCredential(LocalUtf8.GetString(bytes.AsSpan()))))
                return null;
            var prompt = BuildIntentPrompt(policy, source, instruction, DirectBuildResponseContract);
            var maximum = policy.EffectiveSubscriptionInputLimits?.MaximumSerializedBytes ?? SubscriptionInputLimits.MaximumSupportedSerializedBytes;
            var budget = route.LocalSubscriptionLimits is not null && route.LegacySubscriptionBound is null
                ? new ExecutionContextBudget(maximum, maximum, route.OutputTokens, 0)
                : new ExecutionContextBudget(route.InputBytes, route.InputTokens, route.OutputTokens, 256);
            return budget.Fits(prompt) && QualifiedProviderInputFits(route, prompt, now, policy.EffectiveSubscriptionInputLimits) ? (prompt, budget) : null;
        }
        catch (DecoderFallbackException) { return null; }
    }
    // Only a measured excess over an enforced subscription byte or word limit is durable for unchanged inputs.
    private static bool QualifiedProviderInputExceedsLimit(QualifiedGateway route, string prompt,
        SubscriptionInputLimits? effectiveInput = null) =>
        route.Evidence.DedicatedSubscription is not null && route.LocalSubscriptionLimits is { } limits &&
        ProviderPreventiveLimits.LocalSubscriptionPayloadFit(route.Route.Model, prompt,
            effectiveInput is null ? limits : limits.Tighten(effectiveInput),
            personalBuild: route.PersonalBuildBudget is not null) == SubscriptionPayloadFit.ExceedsLimit;

    // Room for a round's review findings and failed-checks report. The next round replaces the ones in this request.
    private const int RevisionEvidenceReserveBytes = 7168;
    // A compact revision can also leave replacements to report.
    private const int UnappliedEditsReserveBytes = RevisedBuildCandidate.MaximumListedBytes + 1024;

    /// <summary>
    /// The sectioned form of a stage request. The next round must carry the complete edits again, so a revising author
    /// also learns how much edited text the same limit can still hold.
    /// </summary>
    private static string? SectionedStagePrompt(QualifiedGateway route, JsonObject request, SubscriptionInputLimits? effectiveInput) =>
        route.LocalSubscriptionLimits is { } limits
            ? SectionedStagePrompt(route.Route.Model, request, effectiveInput is null ? limits : limits.Tighten(effectiveInput),
                route.PersonalBuildBudget is not null) : null;

    internal static string? SectionedStagePrompt(string model, JsonObject request, SubscriptionInputLimits limits, bool personalBuild)
    {
        if (SectionedRequest.Serialize(request) is not { } prompt) return null;
        if (request["previousEdits"] is not JsonArray previous) return prompt;
        var edited = previous.Sum(edit => edit?["utf8"] is JsonValue text && text.TryGetValue<string>(out var utf8)
            ? Encoding.UTF8.GetByteCount(utf8) : 0);
        var spare = limits.MaximumSerializedBytes - OpenAiResponsesProvider.SubscriptionPayload(model, prompt).Length -
            Math.Max(0, RevisionEvidenceReserveBytes - Evidence("review") - Evidence("failedChecks")) -
            (request["revisionAnswer"] is JsonValue answer && answer.TryGetValue<string>(out var contract) &&
                contract == GeneratedBuildPolicy.CompactRevisionResponseContract
                ? Math.Max(0, UnappliedEditsReserveBytes - Evidence("unappliedEdits")) : 0) -
            (request["candidateChecks"] is null ? 0 : Math.Max(0, BuildCandidateChecks.MaximumReportBytes + 1024 - Evidence("candidateChecks")));
        var room = Math.Max(0, edited + (spare > 0 ? spare * 9 / 10 : spare));
        var bounded = (JsonObject)request.DeepClone();
        bounded["editRoom"] = new JsonObject
        {
            ["previousEditsUtf8Bytes"] = edited,
            ["maximumUtf8Bytes"] = room,
            ["notice"] = "The next review and revision requests must carry the complete text of every edited file. Keep the total " +
                "UTF-8 size of that text, measured like previousEdits, within maximumUtf8Bytes, or the run stops. Consolidate " +
                "text to stay within it. This limit does not relax any requirement, test or finding."
        };
        // Only a request that states a response limit repeats it here, so every other request keeps its registered bytes.
        if (request["responseLimit"]?["maximumUtf8Bytes"] is JsonValue response)
            bounded["editRoom"]!["maximumResponseUtf8Bytes"] = response.DeepClone();
        // The note itself must not push a request over the limit that fits without it.
        return SectionedRequest.Serialize(bounded) is { } noted &&
            ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, noted, limits, personalBuild) == SubscriptionPayloadFit.Fits
                ? noted : prompt;

        int Evidence(string field) => request[field] is { } evidence ? CompactJson.SerializeToUtf8Bytes(evidence).Length : 0;
    }

    private static bool QualifiedProviderInputFits(QualifiedGateway route, string prompt, DateTimeOffset now,
        SubscriptionInputLimits? effectiveInput = null)
    {
        if (route.Evidence.DedicatedSubscription is not null)
            return route.LocalSubscriptionLimits is { } limits &&
                ProviderPreventiveLimits.LocalSubscriptionPayload(route.Route.Model, prompt,
                    effectiveInput is null ? limits : limits.Tighten(effectiveInput), personalBuild: route.PersonalBuildBudget is not null) is not null;
        if (route.Evidence.Native is not { LocalInputAccounting: not null } native) return true;
        var deadline = now.AddSeconds(native.TimeoutSeconds);
        return deadline <= route.StatusExpiresAt &&
            native.LocalInputBound(route.Evidence.ModelRevision, prompt, route.InputTokens, deadline) is { } bound &&
            ProviderPreventiveLimits.BedrockExposure(route.Evidence.BedrockPricing, native, route.PriceVersion,
                bound, route.OutputTokens, route.MaximumUsd, deadline) is not null;
    }

}
