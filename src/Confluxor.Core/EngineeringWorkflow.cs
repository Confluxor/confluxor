using System.Collections.Immutable;
using System.Security.Cryptography;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Observability;

namespace Confluxor.Core.Workflows;

/// <summary>Trusted server configuration for one workflow step. Revisions are immutable.</summary>
public sealed record EngineeringWorkflowStep(StepInputDefinition Inputs,
    ImmutableHashSet<string> Repositories, ImmutableHashSet<ManagedToolGrant> Tools,
    ImmutableHashSet<string> InferenceRecipients, ImmutableHashSet<ToolIsolationGuarantee> Isolation,
    int MaximumOutputTokens, decimal MaximumAllowanceUsd, ImmutableHashSet<string> RequiredChecks)
{
    public RoutingDecision? RoutingEvidence { get; init; }
    public Guid? FallbackFrom { get; init; }
    public EngineeringConcurrency? Capacity { get; init; }
    public EngineeringStageGraph? StageGraph { get; init; }
    public ImmutableHashSet<string> AllowedEgress { get; init; } = ImmutableHashSet<string>.Empty;

    // Canonical v1 binding over the admitted limits and action, in addition to CORE's definition binding.
    internal string Bind(EngineeringWorkflowAction action)
    {
        var legacy = BindV1(action);
        if (StageGraph is not null) legacy = StageGraph.Bind(legacy);
        return action.InferenceFunding is { } funding
            ? Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes($"engineering-funding-v2|{(int)funding}|{legacy}")))
            : legacy;
    }

    private string BindV1(EngineeringWorkflowAction action) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new WorkflowPolicyV1(
            1, Inputs.FormatVersion, Inputs.DefinitionRevision, Inputs.Step, Inputs.Mode,
            Repositories.Order(StringComparer.Ordinal),
            Tools.OrderBy(tool => tool.Operation).ThenBy(tool => tool.Path, StringComparer.Ordinal),
            InferenceRecipients.Order(StringComparer.Ordinal), Isolation.Order(), AllowedEgress.Order(StringComparer.Ordinal),
            MaximumOutputTokens, MaximumAllowanceUsd, RequiredChecks.Order(StringComparer.Ordinal),
            new WorkflowActionV1(action.Mode, action.Provider, action.ExecutionMode, action.OutputTokens,
                action.Edits, action.Publishes, action.BuildInputDigest, action.Repositories.Order(StringComparer.Ordinal),
                action.Tools.OrderBy(tool => tool.Operation).ThenBy(tool => tool.Path, StringComparer.Ordinal),
                action.Checks.Order(StringComparer.Ordinal), action.Egress.Order(StringComparer.Ordinal))),
            WorkflowJsonContext.Default.WorkflowPolicyV1)));

    public bool Allows(EngineeringWorkflowAction action, ProviderCapabilities? capabilities)
    {
        if (Inputs.FormatVersion != 1 || !Enum.IsDefined(Inputs.Mode) ||
            Inputs.Boundaries.IsDefaultOrEmpty || !Inputs.Boundaries.Contains(WorkflowBoundary.Enqueue) ||
            !Inputs.Boundaries.Contains(WorkflowBoundary.Resume) || !Inputs.Boundaries.Contains(WorkflowBoundary.Dispatch) ||
            !Inputs.Boundaries.Contains(WorkflowBoundary.Retry) ||
            MaximumOutputTokens <= 0 || MaximumAllowanceUsd < 0 ||
            action.Mode != Inputs.Mode || action.Publishes ||
            (action.Edits && Inputs.Mode != WorkflowMode.Build) ||
            !action.Egress.IsSubsetOf(AllowedEgress) ||
            (Inputs.Mode == WorkflowMode.Build && (!action.Checks.SetEquals(RequiredChecks) ||
                action.BuildInputDigest is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit))) ||
            (Inputs.Mode != WorkflowMode.Build && (action.BuildInputDigest is not null || !action.Checks.IsEmpty)) ||
            action.OutputTokens <= 0 || action.OutputTokens > MaximumOutputTokens ||
            !action.Repositories.IsSubsetOf(Repositories) || !action.Tools.IsEmpty || !action.Tools.IsSubsetOf(Tools) ||
            !action.Checks.IsSubsetOf(RequiredChecks) || capabilities is null ||
            capabilities.ProviderId != action.Provider ||
            (action.InferenceFunding is { } funding && (funding == ExecutionFunding.Unknown || funding != capabilities.Funding)) ||
            !InferenceRecipients.Contains(action.Provider) ||
            !capabilities.SupportsExecutionMode(action.ExecutionMode) ||
            !Isolation.All(control => capabilities.ToolIsolation.GetValueOrDefault(control) == CapabilitySupport.Supported))
            return false;

        // T04 adds no delegated agent execution path. Repository changes require a separate
        // preventive workspace capability. The inference recipient itself gets no host access.
        return action.ExecutionMode == ExecutionMode.PureInference &&
            capabilities.ToolIsolation.GetValueOrDefault(ToolIsolationGuarantee.BlocksAllToolExecution) ==
                CapabilitySupport.Supported;
    }
}

public sealed record EngineeringWorkflowAction(WorkflowMode Mode, string Provider, ExecutionMode ExecutionMode,
    ImmutableHashSet<string> Repositories, ImmutableHashSet<ManagedToolGrant> Tools,
    ImmutableHashSet<string> Checks, int OutputTokens, bool Edits, bool Publishes)
{
    // For generated builds the parent performs local verification. Each provider effect has its own funding and hold.
    public ExecutionFunding? InferenceFunding { get; init; }
    public string? BuildInputDigest { get; init; }
    public ImmutableHashSet<string> Egress { get; init; } = ImmutableHashSet<string>.Empty;
}

/// <summary>Engine-resolved estimate for an immutable scheduled work reference. Resolution performs no acquisition.</summary>
public interface IEngineeringWorkflowEstimate
{
    MemberUsageQuote? Find(ScheduledWork work);
}

/// <summary>Server admission seam. The requester is the canonical principal from authenticated workspace access.</summary>
public sealed class EngineeringWorkflowAdmission(DurableScheduling scheduling, ProviderRegistry registry,
    IEngineeringWorkflowEstimate estimates, IEngineeringBuildBackend? build = null, EngineeringOperationalControls? controls = null)
{
    internal static bool DisclosureAllows(ProviderCapabilities capabilities, EngineeringWorkflowAction action)
    {
        // Historical registrations have no topology field. Preserve their original admission boundary.
        bool needsRecipientGrant = capabilities.InferenceLocation switch
        {
            InferenceLocation.OutsideDeployment => true,
            InferenceLocation.InsideDeployment => false,
            _ => capabilities.Funding != ExecutionFunding.Local
        };
        return action.Egress.Count == 0 ? !needsRecipientGrant : action.Egress.SetEquals([capabilities.ProviderId]);
    }

    private bool StageGraphAllows(EngineeringWorkflowStep step, EngineeringWorkflowAction action)
    {
        if (step.StageGraph is not { } graph) return true;
        return action.Mode == WorkflowMode.Build && graph.Within(step.MaximumAllowanceUsd) &&
            graph.Grants.All(g => g.MaximumOutputTokens <= step.MaximumOutputTokens &&
                step.InferenceRecipients.Contains(g.Provider) && registry.FindRegistration(g.Provider) is { Enabled: true } r &&
                r.Capabilities.Funding == g.Funding && r.Capabilities.SupportsExecutionMode(action.ExecutionMode) &&
                step.Isolation.All(control => r.Capabilities.ToolIsolation.GetValueOrDefault(control) == CapabilitySupport.Supported) &&
                (r.Capabilities.InferenceLocation == InferenceLocation.InsideDeployment ||
                 r.Capabilities.InferenceLocation == InferenceLocation.OutsideDeployment && step.AllowedEgress.Contains(g.Provider)));
    }

    public Task<SchedulingResult> EnqueueAsync(Guid workspace, Guid task, Guid authenticatedRequester,
        ScheduledWork work, EngineeringWorkflowStep step, EngineeringWorkflowAction action,
        ImmutableArray<StepInputEvidence> evidence, CancellationToken token = default) =>
        EnqueueAsync(workspace, task, authenticatedRequester, work, step, action, evidence, token, null);

    internal Task<SchedulingResult> EnqueueAsync(Guid workspace, Guid task, Guid authenticatedRequester,
        ScheduledWork work, EngineeringWorkflowStep step, EngineeringWorkflowAction action,
        ImmutableArray<StepInputEvidence> evidence, CancellationToken token, Func<bool>? hasCurrentIdentity)
        => EnqueueAsync(workspace, task, authenticatedRequester, work, step, action, evidence, token, hasCurrentIdentity, null, null);

    internal Task<SchedulingResult> EnqueueIntentAsync(EngineeringIntentExecution binding, EngineeringSubmissionPlan plan,
        Func<EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy, Func<bool> hasCurrentIdentity,
        CancellationToken token) =>
        EnqueueAsync(binding.Intent.Workspace, binding.Intent.Task, binding.Intent.Principal, plan.Work, plan.Step,
            plan.Action, plan.Evidence, token, hasCurrentIdentity, binding, resolvePolicy);

    private Task<SchedulingResult> EnqueueAsync(Guid workspace, Guid task, Guid authenticatedRequester,
        ScheduledWork work, EngineeringWorkflowStep step, EngineeringWorkflowAction action,
        ImmutableArray<StepInputEvidence> evidence, CancellationToken token, Func<bool>? hasCurrentIdentity,
        EngineeringIntentExecution? intent, Func<EngineeringProfileBinding, EngineeringProfilePolicy?>? resolvePolicy)
    {
        token.ThrowIfCancellationRequested();
        if (!StageGraphAllows(step, action))
            return scheduling.DenyAdmissionAsync(SecurityDecision.AuthorityDenied, SchedulingReason.PolicyDenied, token);
        if (action.Mode == WorkflowMode.Build && (build?.ContainmentApproved != true ||
            !build.SupportsChecks(action.Checks) || (action.InferenceFunding is null && action.Egress.Count != 0)))
            return scheduling.DenyAdmissionAsync(SecurityDecision.ContainmentDenied, SchedulingReason.PolicyDenied, token);
        // Direct intents verify the parsed patch in the pinned Build backend.
        // Generated backlog builds keep the pure-source verifier and local parent funding.
        bool sourceBoundDirect = intent is { Intent.Imported: false } && step.StageGraph is null &&
            action.Mode == WorkflowMode.Build && action.InferenceFunding == work.Funding;
        bool qualifiedImport = intent is { Intent.Imported: true, Intent.Policy.SourceKind: "remote-git" } &&
            step.StageGraph?.QualifiedIntentGrant == intent.GrantRevision && work.Funding == ExecutionFunding.Local &&
            (step.StageGraph.HasQualifiedPair() ? step.StageGraph.Grants[0].Funding == action.InferenceFunding :
                step.StageGraph.Grants.All(grant => grant.Funding == action.InferenceFunding));
        bool matchingResources = step.StageGraph is { LocalVerificationWithoutInference: true } graph
            ? qualifiedImport && graph.MatchesInferenceFreeVerifier(work)
            : !work.Resources.IsDefault && work.Resources.Any(limit =>
                limit.Resource.Kind == ResourceKind.OutputTokens && limit.Amount == action.OutputTokens);
        if (work.ProviderId != action.Provider ||
            registry.FindRegistration(work.ProviderId) is not { Enabled: true } registration ||
            !DisclosureAllows(registration.Capabilities, action) ||
            (action.Mode == WorkflowMode.Build && action.InferenceFunding is not null
                ? !sourceBoundDirect && !qualifiedImport &&
                    (work.Funding != ExecutionFunding.Local || build is not IPureSourceBuildVerifier)
                : registration.Capabilities.Funding != work.Funding) ||
            !step.Allows(action, registration.Capabilities) ||
            !matchingResources ||
            (step.Inputs.Mode == WorkflowMode.Assist &&
             (step.Inputs.Requirements.IsDefaultOrEmpty || !step.Inputs.Requirements.Any(r =>
                r.Key == "engineer-direction" && r.AcceptedSources.SequenceEqual(
                    [new(Context.ContextOrigin.OwnerDecision, "question-answer")])))))
            return scheduling.DenyAdmissionAsync(SecurityDecision.AuthorityDenied, SchedulingReason.PolicyDenied, token);

        var quote = estimates.Find(work);
        if (quote is not { Enforceable: true } || quote.MaximumUsd > step.MaximumAllowanceUsd)
            return scheduling.DenyAdmissionAsync(SecurityDecision.AuthorityDenied, SchedulingReason.MissingEstimate, token);

        if (intent is not null)
        {
            var schedulingRegistration = new SchedulingMutation.RegisterEngineering(work, workspace, task, authenticatedRequester,
                step.Inputs, evidence, quote, step.Bind(action), controls, step.StageGraph, step.Capacity, null,
                step.RoutingEvidence, hasCurrentIdentity);
            return scheduling.EnqueueEngineeringIntentAsync(new(schedulingRegistration, intent, resolvePolicy!), token);
        }
        return scheduling.EnqueueEngineeringAsync(work, workspace, task, authenticatedRequester,
            step.Inputs, evidence, quote, step.Bind(action), token, controls, step.StageGraph, step.Capacity, step.FallbackFrom,
            step.RoutingEvidence, hasCurrentIdentity);
    }
}

public enum EngineeringCheckOutcome { Passed, Failed, Incomplete }

public sealed record EngineeringCheckEvidence(string Name, int? ExitCode)
{
    public EngineeringCheckOutcome Outcome => ExitCode switch
    {
        null => EngineeringCheckOutcome.Incomplete,
        0 => EngineeringCheckOutcome.Passed,
        _ => EngineeringCheckOutcome.Failed
    };
}

public sealed record EngineeringCandidate(Guid Run, string TaskRevision,
    ImmutableDictionary<string, string> BaseRevisions, ImmutableArray<string> ChangedFiles,
    string DiffDigest, ImmutableArray<EngineeringCheckEvidence> Checks, ImmutableArray<string> OutstandingRisks)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? AuthorDispatch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ReviewDispatch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CoauthorDispatch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Revised { get; init; }
    /// <summary>The accepted revision round when it is later than the first; otherwise zero and not serialized.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int RevisionRound { get; init; }

    /// <summary>0 for the original proposal, otherwise the accepted round; null when the recorded round is not valid.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? AcceptedRound => (Revised, RevisionRound) switch
    {
        (false, 0) => 0,
        (true, 0) => 1,
        (true, >= 2 and <= BuildStageRole.MaximumRevisionRounds) => RevisionRound,
        _ => null
    };

    public bool HasSeparateReview() =>
        AuthorDispatch is { } author && author != Guid.Empty &&
        ReviewDispatch is { } reviewer && reviewer != Guid.Empty && reviewer != author &&
        (CoauthorDispatch is not { } coauthor || coauthor != Guid.Empty && coauthor != author && coauthor != reviewer);

    /// <summary>Records evidence supplied by the trusted checkout and check executor.</summary>
    public static EngineeringCandidate Capture(Guid run, string taskRevision, ImmutableDictionary<string, string> bases,
        ImmutableArray<string> changedFiles, ReadOnlySpan<byte> diff, ImmutableArray<EngineeringCheckEvidence> checks,
        ImmutableArray<string> outstandingRisks) =>
        new(run, taskRevision, bases, changedFiles, Convert.ToHexString(SHA256.HashData(diff)), checks, outstandingRisks);

    public bool RevisionsMatch(Guid run, string taskRevision, ImmutableDictionary<string, string> bases) =>
        Run == run && TaskRevision == taskRevision && BaseRevisions.Count > 0 &&
        BaseRevisions.Count == bases.Count && BaseRevisions.All(item =>
            bases.TryGetValue(item.Key, out var revision) && revision == item.Value);

    public bool RequiredChecksPassed(ImmutableHashSet<string> required) =>
        required.Count > 0 && !Checks.IsDefaultOrEmpty && Checks.GroupBy(check => check.Name, StringComparer.Ordinal)
            .All(group => group.Count() == 1) &&
        Checks.All(check => check.Outcome == EngineeringCheckOutcome.Passed) &&
        required.All(name => Checks.Any(check => check.Name == name));
}
