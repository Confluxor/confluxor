using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Workflows;

public sealed partial class StockEngineeringCatalog : IEngineeringIntentBuildPlans
{
    private const string LocalBuildReference = "v08-local:";
    private const int LocalOutputLimit = 8192;
    private static readonly UTF8Encoding LocalUtf8 = new(false, true);
    private LocalExecution? local;

    private sealed record LocalBuildConfiguration(int Version, string Catalog, string Recipient, string Model,
        string Funding, decimal MaximumUsd, string? WritablePath, BuildBackendConfiguration Verification,
        string[]? WritablePaths = null)
    {
        internal int ProposalVersion => Version == 1 ? 2 : 3;

        // Multi-file checks start trusted, pinned script bodies without importing the candidate tree.
        private bool HasProtectedChecks() => Verification.Checks is { Count: > 0 } checks &&
            checks.Values.All(command => command is ["/usr/bin/python3", "-I", "-B", "-c", { Length: > 0 }, ..]);

        internal bool ValidPaths() => Version switch
        {
            1 => WritablePaths is null && GeneratedBuildPolicy.IsSourcePath(WritablePath),
            2 => WritablePath is null && WritablePaths is { Length: > 0 and <= 32 } paths &&
                paths.All(GeneratedBuildPolicy.IsWorkspacePath) &&
                paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() == paths.Length,
            _ => false
        };

        internal bool ValidVerification() => Verification is not null && (Version == 1 || HasProtectedChecks());
    }
    private sealed record LocalExecution(string ConfigurationPath, string Pin, LocalBuildConfiguration Configuration,
        IEngineeringBuildBackend Backend, LocalDirectorySourceCapture Capture, IEngineeringRunSourceStore Sources,
        IEngineeringSchedulingReads Runs, EngineeringProfilePolicies Policies, ProviderRegistry Registry,
        FileEngineeringCandidateStore Artifacts);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(LocalBuildConfiguration))]
    private sealed partial class LocalBuildWire : JsonSerializerContext;

    internal IEngineeringExecutionRecovery ConfigureLocalBuild(string path, string pin, LocalDirectorySourceCapture capture,
        IEngineeringRunSourceStore sources, IEngineeringSchedulingReads runs, EngineeringProfilePolicies policies,
        ProviderRegistry registry)
    {
        if (!IsOfflineRehearsal || gateways is not null || !Path.IsPathFullyQualified(path) ||
            !EngineeringGenerationInventory.Digest(pin) || OperatingSystem.IsWindows())
            throw new InvalidOperationException("Local Build requires an explicitly pinned offline rehearsal deployment.");
        using var input = PosixPrivateStorage.OpenDeploymentFile(path);
        if (input.Length is < 1 or > 65536) throw new InvalidDataException("Invalid local Build policy length.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
            throw new InvalidDataException("Local Build policy differs from its approved pin.");
        var config = JsonSerializer.Deserialize(bytes, LocalBuildWire.Default.LocalBuildConfiguration);
        if (config is not { Recipient: RehearsalProvider, Model: OfflineEngineeringProvider.Model,
                Funding: "local", MaximumUsd: 0 } || config.Catalog != RunningFileDigest ||
            !config.ValidPaths() || !config.ValidVerification() ||
            config.Verification.CreateBackend() is not IEngineeringBuildBackend
                { ContainmentApproved: true } backend || backend is not IEngineeringExecutionRecovery recovery)
            throw new InvalidDataException("Invalid local Build recipient, funding or verification policy.");
        local = new(path, pin, config, backend, capture, sources, runs, policies, registry,
            new FileEngineeringCandidateStore(OutputDirectory, Workspace));
        return recovery;
    }

    public IEngineeringBuildBackend? IntentBuildBackend => local?.Backend;

    public bool IsIntentCurrent(EngineeringIntentExecution admission) =>
        local is { } configured && Current(configured, admission.Intent) &&
        admission.GrantRevision == configured.Pin && admission.MaximumAllowanceUsd == 0 &&
        admission.Route == new RouteIdentity(RehearsalProvider, OfflineEngineeringProvider.Model) &&
        admission.RouteVersion == configured.Pin && admission.Source.Repository == admission.Intent.Policy.Repository;

    internal bool LocalBuildPolicyCurrent(EngineeringRunIntent intent) => local is { } configured && Current(configured, intent);

    private bool Current(LocalExecution configured, EngineeringRunIntent intent)
    {
        if (intent is not { Imported: false, Mode: WorkflowMode.Build } ||
            !LocalDirectorySourceCapture.Supports(intent.Policy.SourceKind) ||
            intent.Workspace != Workspace || intent.Policy.ExecutionPolicy != configured.Pin ||
            configured.Policies.ResolvePolicy(intent.Workspace, intent.Project, intent.Principal, intent.Policy.Binding.Policy) != intent.Policy)
            return false;
        try { return EngineeringGenerations.FileMatches(configured.ConfigurationPath, configured.Pin, 65536); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    public async Task<EngineeringIntentPlan?> PrepareIntentAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source,
        StepInputAuthority authority, CancellationToken token)
    {
        if (local is not { } selected || !Current(selected, intent) || authority.Scope != intent.DirectAuthority().Scope ||
            authority.Requester != intent.Principal || authority.Owner != intent.Principal || !authority.Delegates.IsEmpty ||
            await PlanLocalAsync(selected, intent, source, token) is not { } build) return null;
        var work = new ScheduledWork(intent.Run, RehearsalProvider, authority.Scope.Task, intent.Project.ToString("D"),
            LocalBuildReference + selected.Pin, intent.TaskRevision, ExecutionFunding.Local,
            [new(new(ResourceKind.OutputTokens), LocalOutputLimit)],
            new DateTimeOffset(build.CapturedAt.Ticks - build.CapturedAt.Ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero));
        var route = RouteLocal(selected, work, clock.GetUtcNow());
        var decision = EvidenceRouter.Evaluate(selected.Registry, route.Routing);
        if (decision.ProposedRoute is null) return null;

        var sourceId = intent.Policy.Repository.ToString("D");
        var requirement = new StepInputRequirement("source-baseline", "Authorized source baseline", TimeSpan.FromDays(30),
            [new(ContextOrigin.Repository, sourceId)], [source.Digest]);
        var definition = new StepInputDefinition(1, selected.Pin, "local-author", WorkflowMode.Build,
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry, WorkflowBoundary.Resume], [requirement]);
        var checks = build.Policy.Baseline.Checks;
        var step = new EngineeringWorkflowStep(definition, [sourceId], [], [RehearsalProvider],
            [ToolIsolationGuarantee.BlocksAllToolExecution, ToolIsolationGuarantee.BlocksExternalDataDisclosure,
                ToolIsolationGuarantee.BlocksExternalSideEffects], LocalOutputLimit, 0, checks)
            { RoutingEvidence = decision };
        var action = new EngineeringWorkflowAction(WorkflowMode.Build, RehearsalProvider, ExecutionMode.PureInference,
            [sourceId], [], checks, LocalOutputLimit, true, false) { BuildInputDigest = build.Policy.Digest() };
        var evidence = new StepInputEvidence(authority.Scope, requirement.Key, source.Digest,
            new(ContextOrigin.Repository, sourceId, build.CapturedAt, source.Digest));
        return new(new(work, step, action, [evidence]), selected.Pin, 0);
    }

    public async Task<EngineeringInferencePlan?> ResolveIntentAsync(EngineeringIntentExecution admission,
        ScheduledWork work, ScheduledStepInputs inputs, CancellationToken token)
    {
        if (local is not { } selected || !IsIntentCurrent(admission) ||
            await PrepareIntentAsync(admission.Intent, admission.Source, inputs.Authority, token) is not { Plan: var plan } ||
            plan.Work.Id != work.Id || plan.Work.WorkReference != work.WorkReference ||
            await PlanLocalAsync(selected, admission.Intent, admission.Source, token) is not { } build ||
            await selected.Sources.ReadEngineeringIntentPromptAsync(admission.Intent, admission.Source, token) is not { } instruction)
            return null;

        var files = new JsonArray();
        foreach (var entry in build.Policy.Baseline.BaseFiles.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            string text;
            try { text = LocalUtf8.GetString(entry.Value.AsSpan()); }
            catch (DecoderFallbackException) { return null; }
            files.Add(new JsonObject { ["path"] = entry.Key, ["text"] = text });
        }

        var writable = new JsonArray();
        foreach (var path in build.Policy.WritablePaths.Order(StringComparer.Ordinal))
        {
            var digest = build.Policy.Baseline.BaseFiles.TryGetValue(path, out var before)
                ? Convert.ToHexString(SHA256.HashData(before.AsSpan())) : null;
            writable.Add(new JsonObject { ["path"] = path, ["beforeSha256"] = digest });
        }
        var prompt = new JsonObject
        {
            ["stage"] = build.Policy.ProposalVersion == 2 ? "author-v2" : "author-v3",
            ["policy"] = build.Policy.Digest(), ["baseRevision"] = admission.Source.Digest,
            ["writable"] = writable,
            ["task"] = new JsonObject { ["description"] = instruction, ["files"] = files }
        }.ToJsonString();
        var budget = new ExecutionContextBudget(65536, 65536, LocalOutputLimit, 0);
        if (Encoding.UTF8.GetByteCount(prompt) > 65536) return null;
        var route = RouteLocal(selected, work, clock.GetUtcNow());
        var receipt = new ExecutionContextReceipt(1, admission.Source.Digest, plan.ComputePolicyDigest(),
            OfflineEngineeringProvider.Model, RehearsalProvider, "local-author", budget,
            [new(nameof(ContextOrigin.Repository), admission.Source.Repository.ToString("D"), admission.Source.Digest)],
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prompt))));
        return new(plan.Step, plan.Action, route.Routing, route.Execution with
        {
            Execution = ExecutionRequest.ForPureInference(prompt, OfflineEngineeringProvider.Model, TimeSpan.FromSeconds(25))
                with { ContextBudget = budget, ContextReceipt = receipt }
        });
    }

    private static (RoutingRequest Routing, CoordinatedExecutionRequest Execution) RouteLocal(LocalExecution configured,
        ScheduledWork work, DateTimeOffset now)
    {
        var route = new RouteIdentity(RehearsalProvider, OfflineEngineeringProvider.Model);
        var requirements = new TaskExecutionRequirements(ExecutionMode.PureInference);
        var authorize = new ExecutionAuthorisation { AllowedModes = [ExecutionMode.PureInference] };
        var spending = new SpendingAuthorisation { RequireNoUsageCreditConsumption = true };
        var budget = new BudgetPolicy { MaximumOutputTokens = LocalOutputLimit };
        var estimate = new EstimatedExecutionResources { LocalComputeSlots = 1, OutputTokens = LocalOutputLimit };
        var routing = new RoutingRequest(work.TaskId, "engineering-rehearsal", now, requirements, authorize, budget,
            spending, new("offline-v1"), [new(route, configured.Pin, now, true, true, true, true, estimate)
                { LocalComputeSlotsAvailable = 1 }], OfflineEngineeringProvider.ObserveComparison(route, now))
            { ProjectId = work.ProjectId };
        return (routing, new(RehearsalProvider, work.TaskId, ExecutionRequest.ForPureInference("", route.Model,
            TimeSpan.FromSeconds(25)), requirements, authorize, budget, spending, estimate, TimeSpan.FromSeconds(30))
            { ProjectId = work.ProjectId, LocalComputeSlotsAvailable = 1, Acceptance = new() { RequireTokenUsage = true } });
    }

    private static async Task<(GeneratedBuildPolicy Policy, DateTimeOffset CapturedAt)?> PlanLocalAsync(LocalExecution local,
        EngineeringRunIntent intent, EngineeringSourceBaseline source, CancellationToken token)
    {
        var snapshot = await local.Capture.ReadAsync(source, token);
        var configuration = local.Configuration;
        if (snapshot is null || (snapshot.Git is not null) != (intent.Policy.SourceKind == "local-git") ||
            snapshot.Files.Any(file => file.Executable || !(configuration.Version == 1
                ? GeneratedBuildPolicy.IsSourcePath(file.Path) : GeneratedBuildPolicy.IsWorkspacePath(file.Path))))
            return null;
        var files = snapshot.Files.ToImmutableDictionary(file => file.Path, file => (ImmutableArray<byte>)[..file.Content],
            StringComparer.Ordinal);
        var checks = local.Configuration.Verification.Checks.Keys.ToImmutableHashSet(StringComparer.Ordinal);
        var baseline = new EngineeringBuildJob(intent.Run, intent.TaskRevision,
            ImmutableDictionary<string,string>.Empty.Add(source.Repository.ToString("D"), source.Digest), files, files,
            checks, TimeSpan.FromMinutes(2)) { Workspace = intent.Workspace, VerificationPolicyDigest = local.Pin };
        var paths = configuration.Version == 1
            ? ImmutableHashSet.Create(StringComparer.Ordinal, configuration.WritablePath!)
            : configuration.WritablePaths!.ToImmutableHashSet(StringComparer.Ordinal);
        if (configuration.Version == 2 &&
            paths.Any(path => !files.ContainsKey(path) && !(snapshot.AbsentPaths?.Contains(path, StringComparer.Ordinal) ?? false)))
            return null;
        var policy = new GeneratedBuildPolicy(baseline, paths)
            { ProposalVersion = configuration.ProposalVersion, VerificationPolicyDigest = local.Pin };
        return policy.Valid ? (policy, snapshot.CapturedAt) : null;
    }

    public async Task<SchedulingResult> VerifyIntentBuildAsync(EngineeringIntentExecution binding, Guid dispatch, string response,
        Func<Task<bool>> currentAuthority, CancellationToken token)
    {
        if (local is not { } selected || !IsIntentCurrent(binding) ||
            await PlanLocalAsync(selected, binding.Intent, binding.Source, token) is not { } plan ||
            plan.Policy.Apply(response) is not { } candidate ||
            !await currentAuthority()) return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
        using var verificationLease = selected.Artifacts.TryHoldLocalVerification(binding.Intent.Run);
        if (verificationLease is null) return new(SchedulingStatus.Deferred, SchedulingReason.PolicyDeferred);
        if (await selected.Artifacts.ReadLocalReviewAsync(binding.Intent.Run, dispatch, token) is { } existing)
            return existing.Candidate.RequiredChecksPassed(candidate.Checks)
                ? new(SchedulingStatus.AlreadyApplied) : new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
        var reviewed = await EngineeringBuild.RunVerifiedReviewAsync(selected.Backend, candidate,
            _ => currentAuthority(), token);
        if (reviewed is null || !await currentAuthority()) return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
        await selected.Artifacts.StageLocalReviewAsync(reviewed, dispatch, token);
        return reviewed.Candidate.RequiredChecksPassed(candidate.Checks)
            ? new(SchedulingStatus.Applied) : new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
    }

    internal async Task<ReviewedBuild?> ReadLocalVerifiedBuildAsync(EngineeringRunIntent intent, CancellationToken token)
    {
        if (local is not { } selected || !Current(selected, intent)) return null;
        var state = await selected.Runs.ReadEngineeringRunAsync(intent.Run, token);
        if (state.Current?.Inputs.EngineeringIntent is not { } binding || binding.Intent != intent ||
            !IsIntentCurrent(binding) || state.Job is not { State: ScheduledState.Completed, TerminalConfirmed: true, DispatchId: { } dispatch } ||
            !state.HasExactReceipt || state.HasConflictingReceipt ||
            await selected.Artifacts.ReadLocalReviewAsync(intent.Run, dispatch, token) is not { } review ||
            !review.Candidate.RequiredChecksPassed(selected.Configuration.Verification.Checks.Keys.ToImmutableHashSet(StringComparer.Ordinal)))
            return null;
        return review;
    }
}
