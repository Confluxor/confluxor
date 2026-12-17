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

    private static bool QualifiedImportedPolicyMatches(LocalBuildConfiguration config, QualifiedGateway? gateway) =>
        gateway is not null && (gateway.Funding switch
        {
            ExecutionFunding.Subscription => QualifiedPolicyMatches(config, gateway) &&
                gateway.Evidence.DedicatedSubscription is not null &&
                gateway.Evidence.Entitlement is { UsedPercent: < 10 },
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

    private static decimal ImportedRunMaximum(QualifiedGateway gateway) =>
        gateway.MaximumUsd * EngineeringStageGraph.Roles(false).Length;

    private IssuedIntentGrant? IssueQualifiedImportedStage(LocalExecution execution, EngineeringRunIntent intent,
        EngineeringSourceBaseline source, Guid child, string role, DateTimeOffset now)
    {
        var policy = execution.Configuration;
        var gateway = gateways?.FindService(policy.Recipient);
        if (policy is not { Version: 3, ReviewImportedBuild: true } ||
            intent is not { Imported: true, Policy.SourceKind: "remote-git" } ||
            !WorkspaceProviderPolicy.ValidRevision(intent.RequestDigest) || !ExactIntentSource(intent, source) ||
            !EngineeringStageGraph.Roles(false).Contains(role, StringComparer.Ordinal) || child == Guid.Empty ||
            !QualifiedImportedPolicyMatches(policy, gateway) || gateway is null || !Controls.MayDispatch(policy.Recipient) ||
            gateways?.RegistrationCurrent(policy.Recipient, now, hasDirectPolicy: true) != true)
            return null;

        var grant = new EngineeringRunGrant(child, intent.Principal, intent.Task, intent.TaskRevision,
            nameof(WorkflowMode.Build), gateway.Route.ProviderId, gateway.Route.Model, gateway.Funding.ToString(),
            gateway.Recipient, gateway.EvidenceDigest, policy.MaximumUsd, policy.GrantExpiresAt!.Value) { Role = role };
        var exact = new GrantedEngineeringGateway(gateway, grant);
        return exact.Current(now) ? new(exact, QualifiedGrantRevision(execution, intent, source, gateway)) : null;
    }

    private async Task<EngineeringIntentPlan?> PrepareQualifiedImportedIntentAsync(LocalExecution execution,
        EngineeringRunIntent intent, EngineeringSourceBaseline source, StepInputAuthority authority,
        (GeneratedBuildPolicy Policy, DateTimeOffset CapturedAt) build, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        if (IssueQualifiedImportedStage(execution, intent, source, intent.Run, "author", now) is not { } grant ||
            await ReadIntentInstructionAsync(execution, intent, source, token) is not { } instruction ||
            QualifiedPrompt(grant.Gateway.Service, build.Policy, source, instruction, now) is null ||
            PrepareQualifiedPlan(execution, intent, source, authority, build, grant, now) is not { } prepared)
            return null;

        var service = grant.Gateway.Service;
        var graph = new EngineeringStageGraph(1, false, [.. EngineeringStageGraph.Roles(false).Select(role =>
            new EngineeringStageGrant(role, service.Route.ProviderId, service.Route.Model, service.Funding,
                service.MaximumUsd, service.OutputTokens))])
        {
            QualifiedIntentGrant = grant.Revision,
            QualifiedGrantExpiresAt = grant.Gateway.Grant.ExpiresAt
        };
        var plan = prepared.Plan;
        var maximum = grant.Gateway.Grant.MaximumRunUsd;
        return prepared with
        {
            MaximumAllowanceUsd = maximum,
            Plan = plan with
            {
                Work = plan.Work with
                {
                    Funding = ExecutionFunding.Local,
                    WorkReference = service.Funding == ExecutionFunding.Local
                        ? plan.Work.WorkReference : plan.Work.WorkReference + ":Build",
                    Resources = grant.Gateway.Resources(localVerifier: true)
                },
                Step = plan.Step with { StageGraph = graph, Capacity = null, MaximumAllowanceUsd = maximum }
            }
        };
    }

    public async Task<EngineeringSubmissionPlan?> PrepareImportedStageAsync(EngineeringIntentExecution binding,
        StepInputAuthority authority, Guid child, string role, CancellationToken token)
    {
        if (child == binding.Intent.Run || authority.Scope != binding.Intent.DirectAuthority().Scope ||
            authority.Requester != binding.Intent.Principal || !authority.MayAnswer(authority.Scope, authority.Requester) ||
            SelectLocal(binding.Intent) is not { } execution || !MatchesRecordedIntentGrant(execution, binding) ||
            await PlanLocalAsync(execution, binding.Intent, binding.Source, token) is not { } build)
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
        ScheduledStepInputs inputs, string role, JsonObject payload, CancellationToken token)
    {
        if (await PrepareImportedStageAsync(binding, inputs.Authority, child.Id, role, token) is not { } plan ||
            (child with { Resources = plan.Work.Resources }) != plan.Work ||
            !child.Resources.SequenceEqual(plan.Work.Resources) ||
            SelectLocal(binding.Intent) is not { } execution ||
            await ReadIntentInstructionAsync(execution, binding.Intent, binding.Source, token) is not { } instruction ||
            await PlanLocalAsync(execution, binding.Intent, binding.Source, token) is not { } build)
            return null;

        var now = clock.GetUtcNow();
        if (IssueQualifiedImportedStage(execution, binding.Intent, binding.Source, child.Id, role, now) is not { } grant ||
            QualifiedPrompt(grant.Gateway.Service, build.Policy, binding.Source, instruction, now) is not { } bound)
            return null;
        var request = (JsonObject)payload.DeepClone();
        request["baseRevision"] = binding.Source.Digest;
        request["task"] = JsonNode.Parse(bound.Prompt)?["task"]?.DeepClone();
        if (role is "author" or "author-revision")
            request["responseContract"] = build.Policy.WritableExcerpts.IsEmpty ? DirectBuildResponseContract
                : DirectBuildResponseContract + "\n" + GeneratedBuildPolicy.ExcerptResponseContract;
        var prompt = request.ToJsonString();
        if (!bound.Budget.Fits(prompt) || ContextDisclosure.ContainsCredential(prompt) ||
            !QualifiedProviderInputFits(grant.Gateway.Service, prompt, now)) return null;
        var resolved = grant.Gateway.Plan(plan, child, prompt, binding.Intent.Workspace, now);
        return resolved with
        {
            Routing = resolved.Routing with { ProjectId = child.ProjectId },
            Execution = resolved.Execution with
            {
                ProjectId = child.ProjectId,
                Execution = resolved.Execution.Execution with
                {
                    ContextBudget = bound.Budget,
                    ContextReceipt = IntentReceipt(binding, plan, prompt, bound.Budget) with
                    {
                        ModelRevision = grant.Gateway.Service.Evidence.ModelRevision,
                        ModelRevisionReference = grant.Gateway.Service.Evidence.ModelRevision is null ? null : binding.RouteVersion
                    }
                }
            }
        };
    }
}
