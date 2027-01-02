using System.Collections.Immutable;
using System.Net;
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
    internal bool RequiresImportedLocalComputeSlot(string provider) =>
        local.Values.Any(execution => execution.Configuration is { Version: 3, ReviewImportedBuild: true } policy &&
            policy.Recipient == provider);

    private static bool QualifiedImportedPolicyMatches(LocalBuildConfiguration config, QualifiedGateway? gateway,
        bool renewingPersonalWindow) =>
        gateway is not null && (gateway.Funding switch
        {
            ExecutionFunding.Subscription => QualifiedPolicyMatches(config, gateway, renewingPersonalWindow) &&
                gateway.Evidence.DedicatedSubscription is not null &&
                (gateway.UsesPersonalSubscription || gateway.Evidence.Entitlement is { UsedPercent: < 10 }),
            ExecutionFunding.MeteredMonetary => gateway.Evidence.DedicatedMetered is not null &&
                ImportedRunMaximum(gateway) == config.MaximumUsd &&
                QualifiedPolicyMatches(config with { MaximumUsd = gateway.MaximumUsd }, gateway),
            ExecutionFunding.Local => gateway is { RequiresIndependentReview: true,
                    Location: InferenceLocation.InsideDeployment, MaximumUsd: 0 } &&
                IPAddress.TryParse(gateway.Endpoint.Host, out var address) && IPAddress.IsLoopback(address) &&
                config.Funding == nameof(ExecutionFunding.Local) && config.MaximumUsd == 0 &&
                gateway.Route.ProviderId == config.Recipient && gateway.Route.Model == config.Model &&
                gateway.EvidenceDigest == config.QualifiedEvidence &&
                config.GrantExpiresAt is { Offset.Ticks: 0 } expires &&
                expires > gateway.VerifiedAt && expires <= gateway.ExpiresAt,
            _ => false
        });

    private bool ImportedPolicyMatches(LocalBuildConfiguration config, bool renewingPersonalWindow = false)
    {
        var author = gateways?.FindService(config.Recipient);
        if (config.Reviewer is null) return QualifiedImportedPolicyMatches(config, author, renewingPersonalWindow);
        var reviewer = gateways?.FindService(config.Reviewer.Recipient);
        return author is { Funding: ExecutionFunding.MeteredMonetary, Evidence.DedicatedMetered: not null } &&
            reviewer is { Funding: ExecutionFunding.Subscription, Evidence.DedicatedSubscription: not null } &&
            (reviewer.UsesPersonalSubscription || reviewer.Evidence.Entitlement is { UsedPercent: < 10 }) &&
            author.Route.ProviderId != reviewer.Route.ProviderId && author.Recipient != reviewer.Recipient &&
            config.MaximumUsd == 2 * author.MaximumUsd &&
            QualifiedPolicyMatches(config with { MaximumUsd = author.MaximumUsd }, author) &&
            QualifiedPolicyMatches(config with
            {
                Recipient = config.Reviewer.Recipient, Model = config.Reviewer.Model,
                QualifiedEvidence = config.Reviewer.QualifiedEvidence, Funding = nameof(ExecutionFunding.Subscription), MaximumUsd = 0
            }, reviewer);
    }

    private static decimal ImportedRunMaximum(QualifiedGateway gateway) =>
        gateway.MaximumUsd * EngineeringStageGraph.Roles(false).Length;

    private static AcceptedIntentExecutionRenewal? RenewalFor(LocalExecution execution, EngineeringRunIntent intent,
        EngineeringSourceBaseline source) =>
        execution.Renewal is { } renewal && renewal.Matches(intent, source) && renewal.Projection == intent.AcceptedProjection ? renewal : null;

    private static string ImportedOrOriginalGrantRevision(LocalExecution execution, EngineeringRunIntent intent,
        EngineeringSourceBaseline source, QualifiedGateway gateway)
    {
        var original = QualifiedGrantRevision(execution, intent, source, gateway);
        return RenewalFor(execution, intent, source) is { } renewal
            ? renewal.AdmittedGrantRevision ?? renewal.Bind(original) : original;
    }

    private bool ImportedAuthorityCurrent(LocalExecution execution, EngineeringIntentExecution admission, bool alreadyInvoking)
    {
        var now = clock.GetUtcNow();
        return IssueQualifiedImportedStage(execution, admission.Intent, admission.Source, admission.Intent.Run, "author", now, alreadyInvoking) is not null &&
            (execution.Configuration.Reviewer is null ||
                IssueQualifiedImportedStage(execution, admission.Intent, admission.Source, admission.Intent.Run, "review", now, alreadyInvoking) is not null);
    }

    private IssuedIntentGrant? IssueQualifiedImportedStage(LocalExecution execution, EngineeringRunIntent intent,
        EngineeringSourceBaseline source, Guid child, string role, DateTimeOffset now, bool alreadyInvoking = false)
    {
        var policy = execution.Configuration;
        var author = gateways?.FindService(policy.Recipient);
        var provider = BuildStageRole.IsReview(role) && policy.Reviewer is { } reviewer
            ? reviewer.Recipient : policy.Recipient;
        var gateway = gateways?.FindService(provider);
        var renewal = RenewalFor(execution, intent, source);
        if (execution.Renewal?.Continuity is not null && renewal is null ||
            policy is not { Version: 3, ReviewImportedBuild: true } ||
            intent is not { Imported: true, Policy.SourceKind: "remote-git" } ||
            !WorkspaceProviderPolicy.ValidRevision(intent.RequestDigest) || !ExactIntentSource(intent, source) ||
            !BuildStageRole.TryParse(role, out _, out var round) ||
            round > Math.Max(1, intent.Policy.BuildPolicy?.MaximumRevisionRounds ?? 1) || child == Guid.Empty ||
            !ImportedPolicyMatches(policy, renewal is not null) || author is null || gateway is null ||
            (!Controls.MayAdmitPendingAdoption(intent, provider) && !Controls.MayDispatch(provider)) ||
            gateways?.RegistrationCurrent(provider, now, hasDirectPolicy: true) != true)
            return null;

        if (renewal is not null && (!renewal.Current(now, gateway.ExpiresAt) ||
            renewal.AuthorRecovery is { } recovery && !gateway.ConfirmsConsumedAuthorPermit(recovery)))
            return null;
        var stable = StableBuildRouteSelected(policy, gateway) || renewal?.AdmittedGrantRevision is not null
            ? gateway.StableBuildRoute : null;
        if (stable is not null && (intent.Policy.BuildPolicy is null || renewal is { AdmittedGrantRevision: null })) return null;
        var grant = new EngineeringRunGrant(child, intent.Principal, intent.Task, intent.TaskRevision,
            nameof(WorkflowMode.Build), gateway.Route.ProviderId, gateway.Route.Model, gateway.Funding.ToString(),
            gateway.Recipient, gateway.EvidenceDigest, gateway.MaximumUsd, renewal?.ExpiresAt ?? policy.GrantExpiresAt!.Value) { Role = role };
        var exact = new GrantedEngineeringGateway(gateway, grant) { StableRouteVersion = stable };
        return exact.Current(now, alreadyInvoking) ? new(exact, ImportedOrOriginalGrantRevision(execution, intent, source, author)) : null;
    }

    private async Task<EngineeringIntentPlan?> PrepareQualifiedImportedIntentAsync(LocalExecution execution,
        EngineeringRunIntent intent, EngineeringSourceBaseline source, StepInputAuthority authority,
        (GeneratedBuildPolicy Policy, DateTimeOffset CapturedAt) build, CancellationToken token)
    {
        // An admitted-grant renewal is for an existing run only. It cannot mint a new admission.
        if (execution.Renewal?.AdmittedGrantRevision is not null) return null;
        var now = clock.GetUtcNow();
        if (IssueQualifiedImportedStage(execution, intent, source, intent.Run, "author", now) is not { } grant ||
            await ReadIntentInstructionAsync(execution, intent, source, token) is not { } instruction ||
            QualifiedPrompt(grant.Gateway.Service, build.Policy, source, instruction, now) is null ||
            PrepareQualifiedPlan(execution, intent, source, authority, build, grant, now) is not { } prepared)
            return null;

        var service = grant.Gateway.Service;
        var mixed = execution.Configuration.Reviewer is not null;
        var review = mixed ? IssueQualifiedImportedStage(execution, intent, source, intent.Run, "review", now) : grant;
        if (review is null || mixed && QualifiedPrompt(review.Gateway.Service, build.Policy, source, instruction, now) is null)
            return null;
        var stages = EngineeringStageGraph.Roles(false).Select(role =>
            (Role: role, Stage: BuildStageRole.IsReview(role) ? review : grant)).ToArray();
        var egress = stages.Where(stage => stage.Stage.Gateway.Service.Location == InferenceLocation.OutsideDeployment)
            .Select(stage => stage.Stage.Gateway.Service.Route.ProviderId).ToImmutableHashSet(StringComparer.Ordinal);
        var graph = new EngineeringStageGraph(1, false, [.. stages.Select(stage =>
        {
            var selected = stage.Stage.Gateway.Service;
            return new EngineeringStageGrant(stage.Role, selected.Route.ProviderId, selected.Route.Model, selected.Funding,
                selected.MaximumUsd, selected.OutputTokens)
            {
                Qualification = mixed ? selected.EvidenceDigest : null,
                Recipient = mixed ? selected.Recipient : null
            };
        })])
        {
            QualifiedIntentGrant = grant.Revision,
            QualifiedGrantExpiresAt = grant.Gateway.Grant.ExpiresAt,
            ProviderManagedSubscriptionCompute = !mixed && service.UsesPersonalSubscription,
            LocalVerificationWithoutInference = intent.Policy.BuildPolicy is not null || !mixed && service.UsesPersonalSubscription,
            AdmittedInputs = intent.Policy.BuildPolicy is null ? null : new(build.Policy.MaximumExcerptBytes,
                build.Policy.MaximumResponseBytes, build.Policy.EffectiveSubscriptionInputLimits, [.. egress.Order(StringComparer.Ordinal)])
        };
        var plan = prepared.Plan;
        var definition = plan.Step.Inputs;
        if (RemoteDraftsEnabled && DraftTarget!.Reviewers.Contains(intent.Principal))
            definition = definition with { Boundaries = definition.Boundaries.Add(WorkflowBoundary.PreparePublication) };
        var maximum = execution.Configuration.MaximumUsd;
        return prepared with
        {
            MaximumAllowanceUsd = maximum,
            AuthorRecovery = RenewalFor(execution, intent, source)?.AuthorRecovery,
            StableRouteVersion = grant.Gateway.StableRouteVersion,
            Plan = plan with
            {
                Work = plan.Work with
                {
                    Funding = ExecutionFunding.Local,
                    MaximumClaims = intent.Policy.BuildPolicy?.MaximumVerificationClaims() ?? plan.Work.MaximumClaims,
                    WorkReference = service.Funding == ExecutionFunding.Local
                        ? plan.Work.WorkReference : plan.Work.WorkReference + ":Build",
                    Resources = graph.LocalVerificationWithoutInference
                        ? [new(new(ResourceKind.LocalComputeSlots), 1)]
                        : grant.Gateway.Resources(localVerifier: true)
                },
                Step = plan.Step with
                {
                    Inputs = definition,
                    StageGraph = graph, Capacity = null, MaximumAllowanceUsd = maximum,
                    MaximumOutputTokens = graph.Grants.Max(stage => stage.MaximumOutputTokens),
                    InferenceRecipients = graph.Grants.Select(stage => stage.Provider).ToImmutableHashSet(StringComparer.Ordinal),
                    AllowedEgress = egress
                }
            }
        };
    }

    public async Task<BuildReasonCode> CheckImportedBuildStageWindowAsync(EngineeringIntentExecution binding, string role,
        CancellationToken token, bool closedReviewRenewal = false)
    {
        if (SelectLocal(binding.Intent) is not { } execution || !MatchesRecordedIntentGrant(execution, binding))
            return BuildReasonCode.AuthorityRevoked;
        var policy = execution.Configuration;
        var recipient = BuildStageRole.IsReview(role) && policy.Reviewer is { } reviewer
            ? reviewer.Recipient : policy.Recipient;
        var service = gateways?.FindService(recipient);
        if (service is null || !(closedReviewRenewal && role == "review" &&
            Controls.MayAdmitPendingAdoption(binding.Intent, recipient) || Controls.MayDispatch(recipient)) ||
            binding.Intent.Policy.BuildPolicy is not null &&
            (OperatingSystem.IsWindows() || !await execution.Capture.RemoteRepositoryCurrentAsync(binding, AllowsLoopbackSourceFixture,
                token, useCallerDeadline: true)))
            return BuildReasonCode.AuthorityRevoked;
        var expires = RenewalFor(execution, binding.Intent, binding.Source)?.ExpiresAt ?? policy.GrantExpiresAt!.Value;
        // A route that works with the guard also ends when the owner's confirmation or the sender's certificate does, and
        // a call that would run past either must not start: the Build pauses and asks for a new confirmation or proof.
        if (service.SenderProof is not null && service.ExpiresAt < expires) expires = service.ExpiresAt;
        var executionWindow = service.InstallationCatalogueQualification && service.SupportsCatalogueRenewal
            ? service.ProviderDuration : GrantedEngineeringGateway.ProviderTimeout;
        if (clock.GetUtcNow() + executionWindow > expires ||
            !(service.ModelQualificationCurrent || service.SupportsCatalogueRenewal) ||
            !await service.EnsureCatalogueLaunchWindowAsync(token)) return BuildReasonCode.AuthorityRenewalPending;
        return BuildReasonCode.None;
    }

    public bool MatchesAdmittedBuild(EngineeringIntentExecution binding) =>
        SelectLocal(binding.Intent, historicalActivity: true) is { Configuration.ReviewImportedBuild: true } selected &&
        MatchesRecordedIntentGrant(selected, binding);

    public Task<AdmittedReviewRenewal?> PrepareAdmittedReviewRenewalAsync(EngineeringIntentExecution binding,
        EngineeringStageGraph admitted, CancellationToken token) =>
        PrepareAdmittedStageRenewalAsync(binding, admitted, "review", token);

    /// <summary>
    /// The renewed binding and stage graph for an admitted Build at <paramref name="role"/>: the operator's execution
    /// renewal must name the admitted grant revision, and the stage issued now for that role must keep the admitted
    /// provider, model, funding, output limit, price ceiling, recipient and qualification (or proven continuity).
    /// </summary>
    public async Task<AdmittedReviewRenewal?> PrepareAdmittedStageRenewalAsync(EngineeringIntentExecution binding,
        EngineeringStageGraph admitted, string role, CancellationToken token)
    {
        if (OperatingSystem.IsWindows() || binding.Intent is not { Policy.BuildPolicy: not null } ||
            !BuildStageRole.TryParse(role, out _, out _) ||
            SelectLocal(binding.Intent, historicalActivity: true) is not { Configuration.ReviewImportedBuild: true } selected ||
            RenewalFor(selected, binding.Intent, binding.Source) is not { AdmittedGrantRevision: { } previous } renewal ||
            previous != binding.GrantRevision || admitted.QualifiedIntentGrant != previous ||
            admitted.Find(role) is not { } stage ||
            !ExactIntentSource(binding.Intent, binding.Source) ||
            !await selected.Capture.RemoteRepositoryCurrentAsync(binding, AllowsLoopbackSourceFixture, token, useCallerDeadline: true) ||
            IssueQualifiedImportedStage(selected, binding.Intent, binding.Source, binding.Intent.Run,
                role, clock.GetUtcNow()) is not { } issued || issued.Revision != previous ||
            issued.Gateway.Grant.ExpiresAt != renewal.ExpiresAt ||
            issued.Gateway.Service.Route.ProviderId != stage.Provider ||
            issued.Gateway.Service.Route.Model != stage.Model ||
            issued.Gateway.Service.Funding != stage.Funding ||
            issued.Gateway.Service.OutputTokens != stage.MaximumOutputTokens ||
            issued.Gateway.Service.MaximumUsd != stage.MaximumUsd ||
            stage.Qualification is not null && issued.Gateway.Service.EvidenceDigest != stage.Qualification &&
                renewal.Continuity is null ||
            stage.Recipient is not null && issued.Gateway.Service.Recipient != stage.Recipient)
            return null;
        return new(binding with
        {
            RouteVersion = issued.Gateway.Service.EvidenceDigest,
            StableRouteVersion = binding.StableRouteVersion
        }, admitted with { QualifiedGrantExpiresAt = renewal.ExpiresAt });
    }

    public bool MatchesSealedLocalBuild(EngineeringIntentExecution binding, EngineeringStageGraph graph) =>
        graph.AdmittedInputs is null ? MatchesAdmittedBuild(binding) :
            graph.AdmittedInputs.Valid && SelectLocal(binding.Intent, historicalActivity: true) is { Configuration.ReviewImportedBuild: true } &&
            ExactIntentSource(binding.Intent, binding.Source);

    public async Task<GeneratedBuildPolicy?> ReadAdmittedBuildInputsAsync(EngineeringIntentExecution binding, EngineeringStageGraph graph,
        CancellationToken token)
    {
        if (graph.AdmittedInputs is not { } admitted) return await ResolveIntentBuildPolicyAsync(binding, token);
        if (!admitted.Valid || SelectLocal(binding.Intent, historicalActivity: true) is not { Configuration.ReviewImportedBuild: true } selected ||
            !ExactIntentSource(binding.Intent, binding.Source)) return null;
        return (await PlanLocalAsync(selected, binding.Intent, binding.Source, token,
            useSealedSource: true, admittedInputs: admitted))?.Policy;
    }

    public Task<EngineeringSubmissionPlan?> ReadAdmittedBuildPlanAsync(EngineeringIntentExecution binding,
        ScheduledJob parent, ClarificationEvent checkpoint, GeneratedBuildPolicy policy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var inputs = checkpoint.Inputs;
        var intent = binding.Intent;
        if (inputs.EngineeringIntent != binding || parent.Work.Id != intent.Run ||
            inputs.Definition is not { } definition || inputs.StageGraph is not { } graph || !MatchesSealedLocalBuild(binding, graph) ||
            graph.QualifiedIntentGrant != binding.GrantRevision || graph.Find("author") is not { } author ||
            policy.Baseline.Run != intent.Run || policy.Baseline.TaskRevision != intent.TaskRevision || !graph.Within(binding.MaximumAllowanceUsd))
            return Task.FromResult<EngineeringSubmissionPlan?>(null);

        ImmutableHashSet<string> egress, authorEgress;
        if (graph.AdmittedInputs is { } sealedInputs)
        {
            egress = sealedInputs.Egress.ToImmutableHashSet(StringComparer.Ordinal);
            authorEgress = egress.Contains(author.Provider) ? ImmutableHashSet.Create(author.Provider) : [];
        }
        else if (!TryAdmittedEgress(graph, out egress, out authorEgress)) return Task.FromResult<EngineeringSubmissionPlan?>(null);

        var plan = ReconstructAdmittedBuildPlan(parent.Work, definition, graph, author, binding.Source.Repository,
            binding.MaximumAllowanceUsd, policy, egress, authorEgress);
        return Task.FromResult<EngineeringSubmissionPlan?>(plan.ComputePolicyDigest() == inputs.EngineeringPolicyDigest ? plan : null);
    }

    internal static EngineeringSubmissionPlan ReconstructAdmittedBuildPlan(ScheduledWork work, StepInputDefinition definition,
        EngineeringStageGraph graph, EngineeringStageGrant author, Guid repository, decimal maximumAllowanceUsd,
        GeneratedBuildPolicy policy, ImmutableHashSet<string> egress, ImmutableHashSet<string> authorEgress)
    {
        var repositories = ImmutableHashSet.Create(repository.ToString("D"));
        var checks = policy.Baseline.Checks;
        var step = new EngineeringWorkflowStep(definition, repositories, [],
            graph.Grants.Select(stage => stage.Provider).ToImmutableHashSet(StringComparer.Ordinal),
            QualifiedBuildIsolation, graph.Grants.Max(stage => stage.MaximumOutputTokens), maximumAllowanceUsd, checks)
            { StageGraph = graph, AllowedEgress = egress };
        var action = new EngineeringWorkflowAction(WorkflowMode.Build, author.Provider, ExecutionMode.PureInference,
            repositories, [], checks, author.MaximumOutputTokens, true, false)
            { BuildInputDigest = policy.Digest(), Egress = authorEgress, InferenceFunding = author.Funding };
        return new(work, step, action, []);
    }

    private bool TryAdmittedEgress(EngineeringStageGraph graph, out ImmutableHashSet<string> egress,
        out ImmutableHashSet<string> authorEgress)
    {
        var routes = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        egress = authorEgress = ImmutableHashSet<string>.Empty;
        foreach (var stage in graph.Grants)
        {
            var service = gateways?.FindService(stage.Provider);
            if (service is null || service.Route.Model != stage.Model || service.Funding != stage.Funding ||
                service.MaximumUsd != stage.MaximumUsd || service.OutputTokens != stage.MaximumOutputTokens ||
                stage.Qualification is not null && stage.Qualification != service.EvidenceDigest ||
                stage.Recipient is not null && stage.Recipient != service.Recipient) return false;
            if (service.Location != InferenceLocation.OutsideDeployment) continue;
            routes.Add(stage.Provider);
            if (stage.Role == "author") authorEgress = ImmutableHashSet.Create(stage.Provider);
        }
        egress = routes.ToImmutable();
        return true;
    }

    public async Task<EngineeringSubmissionPlan?> PrepareImportedStageAsync(EngineeringIntentExecution binding,
        StepInputAuthority authority, Guid child, string role, CancellationToken token)
    {
        if (child == binding.Intent.Run || authority.Scope != binding.Intent.DirectAuthority().Scope ||
            authority.Requester != binding.Intent.Principal || !authority.MayAnswer(authority.Scope, authority.Requester) ||
            SelectLocal(binding.Intent) is not { } execution || !MatchesRecordedIntentGrant(execution, binding) ||
            await PlanLocalAsync(execution, binding.Intent, binding.Source, token,
                useSealedSource: binding.Intent.Policy.BuildPolicy is not null) is not { } build)
            return null;

        var now = clock.GetUtcNow();
        if (IssueQualifiedImportedStage(execution, binding.Intent, binding.Source, child, role, now) is not { } grant ||
            grant.Revision != binding.GrantRevision ||
            PrepareQualifiedPlan(execution, binding.Intent, binding.Source, authority, build, grant, now) is not { Plan: var prepared })
            return null;
        var stepSeal = EngineeringStageGraph.QualifiedStageRevision(grant.Revision, child, role);
        return prepared with
        {
            Step = prepared.Step with
            {
                Inputs = prepared.Step.Inputs with { DefinitionRevision = stepSeal, Step = role, Mode = WorkflowMode.Analyze },
                RequiredChecks = []
            },
            Action = prepared.Action with { Mode = WorkflowMode.Analyze, Edits = false, Checks = [], BuildInputDigest = null }
        };
    }

    public async Task<EngineeringInferencePlan?> ResolveImportedStageAsync(EngineeringIntentExecution binding, ScheduledWork child,
        ScheduledStepInputs inputs, string role, JsonObject payload, CancellationToken token) =>
        (await ResolveImportedStageWithRefusalAsync(binding, child, inputs, role, payload, token)).Plan;

    public async Task<ImportedStageResolution> ResolveImportedStageWithRefusalAsync(EngineeringIntentExecution binding,
        ScheduledWork child, ScheduledStepInputs inputs, string role, JsonObject payload, CancellationToken token)
    {
        if (await PrepareImportedStageAsync(binding, inputs.Authority, child.Id, role, token) is not { } plan ||
            (child with { Resources = plan.Work.Resources }) != plan.Work ||
            !child.Resources.SequenceEqual(plan.Work.Resources) ||
            SelectLocal(binding.Intent) is not { } execution ||
            await ReadIntentInstructionAsync(execution, binding.Intent, binding.Source, token) is not { } instruction ||
            await PlanLocalAsync(execution, binding.Intent, binding.Source, token,
                useSealedSource: binding.Intent.Policy.BuildPolicy is not null) is not { } build)
            return default;

        var now = clock.GetUtcNow();
        if (IssueQualifiedImportedStage(execution, binding.Intent, binding.Source, child.Id, role, now) is not { } grant ||
            QualifiedPrompt(grant.Gateway.Service, build.Policy, binding.Source, instruction, now) is not { } bound)
            return default;
        if (build.Policy.EffectiveSubscriptionInputLimits is not null &&
            (payload["policy"] is not JsonValue identity || !identity.TryGetValue<string>(out var digest) ||
                digest != build.Policy.Digest()))
            return default;
        var request = (JsonObject)payload.DeepClone();
        request["baseRevision"] = binding.Source.Digest;
        request["task"] = JsonNode.Parse(bound.Prompt)?["task"]?.DeepClone();
        if (BuildStageRole.IsAuthor(role))
            request["responseContract"] = build.Policy.WritableExcerpts.IsEmpty ? DirectBuildResponseContract
                : DirectBuildResponseContract + "\n" + GeneratedBuildPolicy.ExcerptResponseContract;
        // Every limit below measures these exact compact bytes, which are also the digested and transmitted stage input.
        var prompt = CompactJson.Serialize(request);
        if (ContextDisclosure.ContainsCredential(prompt)) return default;
        // A request that fits keeps its compact JSON bytes, so stages registered earlier resolve to the same input. Only
        // one that exceeds a subscription limit uses the sectioned form, which carries the same content in fewer bytes.
        if (QualifiedProviderInputExceedsLimit(grant.Gateway.Service, prompt, build.Policy.EffectiveSubscriptionInputLimits) &&
            SectionedStagePrompt(grant.Gateway.Service, request, build.Policy.EffectiveSubscriptionInputLimits) is { } sectioned)
        {
            if (ContextDisclosure.ContainsCredential(sectioned)) return default;
            prompt = sectioned;
        }
        if (!bound.Budget.Fits(prompt) ||
            !QualifiedProviderInputFits(grant.Gateway.Service, prompt, now, build.Policy.EffectiveSubscriptionInputLimits))
            return new(null, !bound.Budget.Fits(prompt) ||
                QualifiedProviderInputExceedsLimit(grant.Gateway.Service, prompt, build.Policy.EffectiveSubscriptionInputLimits)
                ? BuildReasonCode.InputLimitExceeded : BuildReasonCode.None);
        var service = grant.Gateway.Service;
        SubscriptionExecutionBudgetReceipt? budgetReceipt = null;
        if (service.PersonalBuildBudget is { } installedBudget &&
            service.LocalSubscriptionLimits is { } installedInput &&
            build.Policy.EffectiveSubscriptionInputLimits is { } effectiveInput &&
            service.Evidence.DedicatedSubscription is { } qualification)
        {
            budgetReceipt = new(qualification.ConfigurationSha256, installedInput, effectiveInput,
                execution.Configuration.PersonalBudget is null ? "installation-and-deployment-workspace-policy"
                    : "installation-and-deployment-workspace-and-workflow-policy",
                service.OutputTokens, build.Policy.MaximumResponseBytes,
                build.Policy.MaximumExcerptBytes, installedBudget.RawStreamBytes,
                service.DedicatedSubscriptionRoute.TimeoutSeconds, installedBudget.CoordinationSeconds,
                installedBudget.CatalogueValiditySeconds);
        }
        var resolved = grant.Gateway.Plan(plan, child, prompt, binding.Intent.Workspace, now);
        return new(resolved with
        {
            Routing = resolved.Routing with { ProjectId = child.ProjectId },
            Execution = resolved.Execution with
            {
                ProjectId = child.ProjectId,
                Execution = resolved.Execution.Execution.WithSubscriptionInputCeiling(build.Policy.EffectiveSubscriptionInputLimits) with
                {
                    ContextBudget = bound.Budget,
                    ContextReceipt = IntentReceipt(binding, plan, prompt, bound.Budget) with
                    {
                        SubscriptionBudget = budgetReceipt,
                        Model = service.Route.Model,
                        Recipient = execution.Configuration.Reviewer is null ? binding.Route.ProviderId : grant.Gateway.Service.Recipient,
                        ModelRevision = grant.Gateway.Service.Evidence.ModelRevision,
                        ModelRevisionReference = grant.Gateway.Service.Evidence.ModelRevision is null ? null : grant.Gateway.Service.EvidenceDigest
                    }
                }
            }
        });
    }
}
