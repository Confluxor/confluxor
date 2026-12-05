using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Providers.Codex;
using Orchestrix.Worker.Inference;

namespace Orchestrix.Worker.Workflows;

// Operator deployment settings. There is deliberately no configurable URL, command, capability or price.
public sealed record StockDraftTarget(string RepositoryId, string Repository, string TargetBranch, Guid[] Reviewers);
public sealed record StockEngineeringSettings(int Version, string Profile, Guid Workspace, Guid Connection,
    string Container, string Repository, string BareRepository, string GitExecutable, string BaseRevision,
    string[] ReadPaths, string[] WritablePaths, string[] Checks, string OutputDirectory,
    string? JsonCheckPath = null, string? JsonCheckProperty = null, string? JsonCheckExpected = null, StockDraftTarget? DraftTarget = null, bool IncludePriorDraftEvidence = false,
    Dictionary<string, string>? ExpectedSourceSha256 = null, PythonRangeCheck? PythonRangeCheck = null, EngineeringGatewaySettings? Gateways = null);

internal sealed record EngineeringSourceText(string Path, string Revision, string Text);
internal sealed record PriorDraftEvidence(string ApprovalDigest, string DiffDigest, string ReportDigest, DateTimeOffset ApprovedAt);
internal sealed record EngineeringPrompt(string Mode, string Title, string Description, string Revision,
    string Decision, ImmutableArray<EngineeringSourceText> Files, PriorDraftEvidence[]? PriorDrafts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ResponseContract = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(StockEngineeringSettings))]
[JsonSerializable(typeof(EngineeringPrompt))]
internal partial class StockEngineeringJson : JsonSerializerContext;

public sealed class StockEngineeringCatalog : IEngineeringWorkflowPlans, IEngineeringWorkflowEstimate, IGeneratedEngineeringCatalog, IEngineeringStagePlans
{
    private readonly StockEngineeringSettings settings;
    private readonly IAtomicSchedulingStorage storage;
    private readonly TimeProvider clock;
    private readonly string revision;
    private readonly EngineeringGatewayRoutes? gateways;
    public const string QualifiedProfile = "qualified-inference";
    public const string RehearsalProvider = "offline-rehearsal";
    public const string SubscriptionProfile = "subscription-first";
    public bool IsOfflineRehearsal => settings.Profile == RehearsalProvider;
    public string ProviderId => settings.Profile switch
    {
        RehearsalProvider => RehearsalProvider,
        QualifiedProfile => QualifiedProfile,
        AppleFoundationModelsProvider.ProviderId => AppleFoundationModelsProvider.ProviderId,
        _ => CodexProvider.Descriptor.ProviderId
    };

    // Report only public static capabilities. No connection, account inspection or model discovery.
    public ImmutableArray<string> UnavailableReasons
    {
        get
        {
            if (IsOfflineRehearsal || gateways is not null) return [];
            if (ProviderId == AppleFoundationModelsProvider.ProviderId)
                return ["on-device model variant, device resource and cancellation controls and independent route observations require verification"];
            var descriptor = CodexProvider.Descriptor;
            var reasons = ImmutableArray.CreateBuilder<string>();
            if (!descriptor.SupportsExecutionMode(ExecutionMode.PureInference)) reasons.Add("tool-free inference unsupported");
            if (descriptor.PolicyBoundExecution != CapabilitySupport.Supported) reasons.Add("per-request preventive policy binding unavailable");
            if (descriptor.PreventsAdditionalUsageCredits != CapabilitySupport.Supported) reasons.Add("additional-credit prevention unverified");
            foreach (var control in new[] { ToolIsolationGuarantee.BlocksFilesystemRead, ToolIsolationGuarantee.BlocksFilesystemWrite,
                ToolIsolationGuarantee.BlocksShellExecution, ToolIsolationGuarantee.BlocksNetworkAccess, ToolIsolationGuarantee.BlocksMcpAccess,
                ToolIsolationGuarantee.BlocksWebSearch, ToolIsolationGuarantee.BlocksBrowserAutomation,
                ToolIsolationGuarantee.BlocksExternalDataDisclosure, ToolIsolationGuarantee.BlocksExternalSideEffects })
            {
                var support = descriptor.ToolIsolation.GetValueOrDefault(control);
                if (support != CapabilitySupport.Supported) reasons.Add($"{control}: {support}");
            }
            reasons.Add("no accepted subscription model, current quota bound or independently verified deployment receipt");
            return reasons.ToImmutable();
        }
    }
    public IGeneratedBuildVerifier? Verifier { get; }
    public StockDraftTarget? DraftTarget => settings.DraftTarget is { } t ? t with { Reviewers = [.. t.Reviewers] } : null;
    public string BareRepository => settings.BareRepository;
    public string GitExecutable => settings.GitExecutable;
    public string RepositoryKey => settings.Repository;
    public Guid Workspace => settings.Workspace;
    public string OutputDirectory => settings.OutputDirectory;
    private const int OutputLimit = 8192;
    private const int PromptLimit = 98304;
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(30);

    private StockEngineeringCatalog(StockEngineeringSettings settings, string revision,
        IAtomicSchedulingStorage storage, TimeProvider clock, EngineeringGatewayRoutes? gateways)
    {
        this.gateways = gateways;
        this.settings = settings;
        this.revision = revision;
        this.storage = storage;
        this.clock = clock;
        if (settings.Checks.Length > 0)
            Verifier = settings.Checks[0] switch
            {
                PythonRangeBuildVerifier.CheckName => new PythonRangeBuildVerifier(settings.PythonRangeCheck!),
                SourceDigestBuildVerifier.CheckName => new SourceDigestBuildVerifier(settings.ExpectedSourceSha256!),
                _ => new JsonPropertyBuildVerifier(settings.JsonCheckPath!, settings.JsonCheckProperty!, settings.JsonCheckExpected!)
            };
    }

    public static StockEngineeringCatalog Load(string path, IAtomicSchedulingStorage storage, TimeProvider clock, string? gatewayTrustKey = null)
    {
        if (!Path.IsPathFullyQualified(path) || !TrustedParents(path) ||
            !File.Exists(path) || new FileInfo(path) is { Length: > 65536 } or { LinkTarget: not null })
            throw new InvalidDataException("Invalid engineering catalog path.");
        var bytes = File.ReadAllBytes(path);
        var settings = JsonSerializer.Deserialize(bytes, StockEngineeringJson.Default.StockEngineeringSettings)
            ?? throw new InvalidDataException("Missing engineering catalog.");
        if (settings.Version is not (1 or 2) || settings.Profile is not (RehearsalProvider or SubscriptionProfile or AppleFoundationModelsProvider.ProviderId or QualifiedProfile) ||
            (settings.Gateways is not null) != (settings.Profile == QualifiedProfile) ||
            (settings.Profile == QualifiedProfile && settings.Version != 2) ||
            settings.Workspace == Guid.Empty || settings.Connection == Guid.Empty ||
            string.IsNullOrWhiteSpace(settings.Container) || settings.Container.Length > 256 ||
            !Segment(settings.Repository) || !FullPath(settings.BareRepository) ||
            !FullPath(settings.GitExecutable) || !FullPath(settings.OutputDirectory) ||
            !File.Exists(settings.GitExecutable) || !Directory.Exists(settings.BareRepository) ||
            !TrustedParents(settings.BareRepository) || !TrustedParents(settings.OutputDirectory) ||
            Overlaps(settings.BareRepository, settings.OutputDirectory) ||
            settings.BaseRevision is not { Length: 40 or 64 } || !settings.BaseRevision.All(c => char.IsAsciiHexDigit(c) && !char.IsUpper(c)) ||
            settings.ReadPaths is not { Length: > 0 and <= 32 } || !Paths(settings.ReadPaths) ||
            settings.WritablePaths is null || !Paths(settings.WritablePaths) ||
            settings.WritablePaths.Except(settings.ReadPaths, StringComparer.Ordinal).Any() ||
            settings.Checks is null || settings.Checks.Length > 16 || !settings.Checks.All(Segment) ||
            !ValidChecks(settings))
            throw new InvalidDataException("Invalid engineering catalog configuration.");
        if (settings.IncludePriorDraftEvidence && settings.DraftTarget is null)
            throw new InvalidDataException("History retrieval requires a scoped draft target.");
        if (settings.DraftTarget is { } target &&
            (settings.Checks.Length == 0 || !Segment(target.RepositoryId) || target.Repository is null ||
            target.Repository.Split('/') is not [var owner, var name] || !Segment(owner) || !Segment(name) ||
            target.TargetBranch is null || target.TargetBranch.Length > 128 || !target.TargetBranch.Split('/').All(Segment) ||
            target.Reviewers is not { Length: > 0 and <= 64 } || target.Reviewers.Contains(Guid.Empty) ||
            target.Reviewers.Distinct().Count() != target.Reviewers.Length))
            throw new InvalidDataException("Invalid engineering draft preparation target.");
        var gateways = settings.Gateways is null ? null : new EngineeringGatewayRoutes(settings.Gateways,
            gatewayTrustKey ?? throw new InvalidDataException("An independently provisioned gateway trust key is required."), clock);
        return new(settings, Convert.ToHexString(SHA256.HashData(bytes)), storage, clock, gateways);

        static bool FullPath(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
            !path.Any(char.IsControl) && Path.GetFullPath(path) == path;
        static bool Overlaps(string a, string b) => Inside(a, b) || Inside(b, a);
        static bool Inside(string parent, string candidate)
        {
            var relative = Path.GetRelativePath(parent, candidate);
            return !Path.IsPathFullyQualified(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        static bool Paths(string[] paths) => paths.All(p => p is { Length: > 0 and <= 240 } &&
            p.Split('/').All(Segment)) && paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() == paths.Length;
    }

    private static bool ValidChecks(StockEngineeringSettings settings)
    {
        var hasJsonFields = settings.JsonCheckPath is not null || settings.JsonCheckProperty is not null ||
            settings.JsonCheckExpected is not null;
        if (settings.Version == 2)
        {
            if (hasJsonFields || !settings.ReadPaths.All(GeneratedBuildPolicy.IsSourcePath)) return false;
            if (settings.Checks.Length == 0) return settings.WritablePaths.Length == 0 && settings.ExpectedSourceSha256 is null && settings.PythonRangeCheck is null;
            if (settings.PythonRangeCheck is { } range)
                return settings.ExpectedSourceSha256 is null && range.IsValid() &&
                    settings.WritablePaths.SequenceEqual([range.Path]) && settings.Checks.SequenceEqual([PythonRangeBuildVerifier.CheckName]);
            return settings.Checks.SequenceEqual([SourceDigestBuildVerifier.CheckName]) &&
                settings.ExpectedSourceSha256 is { Count: > 0 and <= 32 } assertions &&
                assertions.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(settings.WritablePaths) &&
                assertions.Values.All(value => value is { Length: 64 } && value.All(char.IsAsciiHexDigit));
        }
        if (settings.ExpectedSourceSha256 is not null || settings.PythonRangeCheck is not null) return false;
        if (settings.Checks.Length == 0) return settings.WritablePaths.Length == 0 && !hasJsonFields;
        return settings.Checks.SequenceEqual([JsonPropertyBuildVerifier.CheckName]) &&
            settings.WritablePaths.Contains(settings.JsonCheckPath, StringComparer.Ordinal) &&
            Segment(settings.JsonCheckProperty) && settings.JsonCheckExpected is { Length: > 0 and <= 256 } &&
            !settings.JsonCheckExpected.Any(char.IsControl);
    }

    private static bool Segment(string? value) => value is { Length: > 0 and <= 128 } &&
        char.IsAsciiLetterOrDigit(value[0]) && value[^1] != '.' &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static bool TrustedParents(string path)
    {
        for (var dir = new DirectoryInfo(path); dir is not null; dir = dir.Parent)
            if (dir.LinkTarget is not null) return false;
        return true;
    }

    public void Register(ProviderRegistry registry)
    {
        if (gateways is not null) gateways.Register(registry);
        else if (IsOfflineRehearsal) OfflineEngineeringProvider.Register(registry);
        else if (ProviderId == AppleFoundationModelsProvider.ProviderId) AppleFoundationModelsProvider.RegisterDisabled(registry);
        else CodexProvider.Register(registry, enabled: false);
    }

    public MemberUsageQuote? Find(ScheduledWork work) =>
        gateways is not null ? (work.WorkReference.StartsWith("v02:" + revision + ":", StringComparison.Ordinal) ? gateways.Quote(work, clock.GetUtcNow()) : null) :
        IsOfflineRehearsal && work.ProviderId == ProviderId && work.Funding == ExecutionFunding.Local &&
        work.WorkReference.StartsWith("v02:" + revision + ":", StringComparison.Ordinal)
            ? new("offline-v1", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(500), 0, true) : null;

    public Task<EngineeringSubmissionPlan?> PrepareAsync(StepInputAuthority requester, WorkflowMode mode,
        Guid run, CancellationToken token) => PrepareAsync(requester, mode, run, null, token);

    public Task<EngineeringSubmissionPlan?> PrepareStageAsync(StepInputAuthority authority, Guid child, Guid parent,
        CancellationToken token) => PrepareAsync(authority, WorkflowMode.Analyze, child, parent, token);

    private async Task<EngineeringSubmissionPlan?> PrepareAsync(StepInputAuthority requester, WorkflowMode mode,
        Guid run, Guid? parent, CancellationToken token)
    {
        var granted = gateways?.Resolve(requester, mode, run, parent, clock.GetUtcNow());
        if (!IsOfflineRehearsal && granted is null) return null;
        var provider = granted?.Service.Route.ProviderId ?? ProviderId;
        var funding = granted?.Service.Funding ?? ExecutionFunding.Local;
        var tokens = granted?.Service.OutputTokens ?? OutputLimit;
        ImmutableHashSet<string> egress = granted?.Service.Location == InferenceLocation.OutsideDeployment ? [provider] : [];
        var item = await CurrentItemAsync(requester, token);
        if (item?.Issue is not { } issue || !Enum.IsDefined(mode) || run == Guid.Empty) return null;
        var scope = requester.Scope;
        var question = mode == WorkflowMode.Assist ? "engineer-direction" : "acceptance";
        var rule = new StepInputRequirement(question,
            mode == WorkflowMode.Assist ? "Which assistance is needed: diagnosis or verification?" :
                "Which acceptance evidence should the output prioritize: reproduction or regression?",
            TimeSpan.FromHours(24), [new(ContextOrigin.OwnerDecision, "question-answer")],
            mode == WorkflowMode.Assist ? ["diagnosis", "verification"] : ["reproduction", "regression"]);
        var repositories = ImmutableHashSet.Create(settings.Repository);
        var checks = mode == WorkflowMode.Build ? settings.Checks.ToImmutableHashSet(StringComparer.Ordinal) : [];
        var step = new EngineeringWorkflowStep(new(1, revision, mode.ToString(), mode,
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry,
             WorkflowBoundary.Resume, WorkflowBoundary.PreparePublication], [rule]), repositories, [],
            [provider], [ToolIsolationGuarantee.BlocksAllToolExecution, ToolIsolationGuarantee.BlocksExternalDataDisclosure,
                ToolIsolationGuarantee.BlocksExternalSideEffects], tokens,
            granted is null ? 0 : mode == WorkflowMode.Build ? granted.Grant.MaximumRunUsd : granted.Service.MaximumUsd, checks)
            { AllowedEgress = egress };
        var action = new EngineeringWorkflowAction(mode, provider, ExecutionMode.PureInference,
            repositories, [], checks, tokens, mode == WorkflowMode.Build, false) { Egress = egress,
                InferenceFunding = granted?.Service.Funding };
        if (mode == WorkflowMode.Build)
        {
            var policy = await ResolveBuildPolicyAsync(requester, run, token);
            if (policy is null) return null;
            action = action with { BuildInputDigest = policy.Digest() };
        }
        var at = issue.UpdatedAt.ToUniversalTime();
        var work = new ScheduledWork(run, provider, scope.Task, null, "v02:" + revision + ":" + mode,
            scope.Revision, mode == WorkflowMode.Build ? ExecutionFunding.Local : funding,
            granted?.Resources(mode == WorkflowMode.Build) ?? [new(new(ResourceKind.OutputTokens), tokens)],
            new DateTimeOffset(at.Ticks - at.Ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero));
        return new(work, step, action, []);
    }

    private Task<BacklogItem?> CurrentItemAsync(StepInputAuthority authority, CancellationToken token)
    {
        if (authority.Scope.Workspace != settings.Workspace.ToString("D") ||
            !Guid.TryParseExact(authority.Scope.Task, "D", out var task)) return Task.FromResult<BacklogItem?>(null);
        return storage.TransactAsync(tx =>
        {
            var fresh = tx.ResolveBacklogAuthority(settings.Workspace, task, authority.Requester);
            if (fresh?.Scope != authority.Scope || fresh.Owner != authority.Owner ||
                !fresh.Delegates.SequenceEqual(authority.Delegates)) return null;
            var item = tx.ReadBacklogItem(settings.Workspace, authority.Requester, task);
            return item?.Source == new WorkSourceKey(settings.Workspace, settings.Connection, settings.Container) &&
                item.Availability == IssueAvailability.Visible ? item : null;
        }, token);
    }

    public Task<EngineeringInferencePlan?> ResolveAsync(ScheduledWork work, ScheduledStepInputs current, CancellationToken token) =>
        ResolveAsync(work, current, null, token);

    public Task<EngineeringInferencePlan?> ResolveStageAsync(ScheduledWork child, ScheduledStepInputs inputs,
        Guid parent, CancellationToken token) => ResolveAsync(child, inputs, parent, token);

    private async Task<EngineeringInferencePlan?> ResolveAsync(ScheduledWork work, ScheduledStepInputs current, Guid? parent, CancellationToken token)
    {
        if (current.Definition?.Mode is not (WorkflowMode.Analyze or WorkflowMode.Assist)) return null;
        var mode = current.Definition.Mode;
        var granted = gateways?.Resolve(current.Authority, mode, work.Id, parent, clock.GetUtcNow());
        if (!IsOfflineRehearsal && granted is null) return null;
        var plan = await PrepareAsync(current.Authority, mode, work.Id, parent, token);
        if (plan is null || work.WorkReference != plan.Work.WorkReference || work.WorkVersion != plan.Work.WorkVersion ||
            work.TaskId != plan.Work.TaskId || work.ProviderId != plan.Work.ProviderId || work.Funding != plan.Work.Funding ||
            work.ProjectId is not null || !work.Resources.SequenceEqual(plan.Work.Resources)) return null;
        var files = await ReadSourcesAsync(token);
        if (files.IsDefaultOrEmpty) return null;
        var evaluation = StepInputGate.Evaluate(plan.Step.Inputs, current.Authority,
            new(revision, mode.ToString(), mode, WorkflowBoundary.Dispatch), current.Evidence, clock.GetUtcNow());
        var item = await CurrentItemAsync(current.Authority, token);
        if (!evaluation.Covered || item?.Issue is not { } issue) return null;
        var priorDrafts = await ReadPriorDraftsAsync(current.Authority, work.Id, token);
        var responseContract = granted is null || parent is not null ? null : mode == WorkflowMode.Analyze
            ? "Return only JSON with arrays of strings findings, breakdown, reproduction, acceptance, risks, and a string automationVersusAssistance."
            : "Return only JSON with a nextAction string and a risks array of strings.";
        var prompt = JsonSerializer.Serialize(new EngineeringPrompt(mode.ToString(), issue.Title, issue.Description ?? "",
            work.WorkVersion, evaluation.Citations.First().Value, files, priorDrafts, responseContract), StockEngineeringJson.Default.EngineeringPrompt);
        if (Encoding.UTF8.GetByteCount(prompt) > PromptLimit) return null;
        if (granted is not null)
            return Encoding.UTF8.GetByteCount(prompt) <= granted.Service.InputBytes
                ? granted.Plan(plan, work, prompt, settings.Workspace, clock.GetUtcNow()) : null;
        var route = new RouteIdentity(ProviderId, OfflineEngineeringProvider.Model);
        var now = clock.GetUtcNow();
        var requirements = new TaskExecutionRequirements(ExecutionMode.PureInference);
        var authorization = new ExecutionAuthorisation { AllowedModes = [ExecutionMode.PureInference] };
        var spending = new SpendingAuthorisation { RequireNoUsageCreditConsumption = true };
        var budget = new BudgetPolicy { MaximumOutputTokens = OutputLimit };
        var estimate = new EstimatedExecutionResources { LocalComputeSlots = 1, OutputTokens = OutputLimit };
        var routing = new RoutingRequest(work.TaskId, "engineering-rehearsal", now, requirements, authorization, budget,
            spending, new("offline-v1"), [new(route, revision, now, true, true, true, true, estimate) { LocalComputeSlotsAvailable = 1 }],
            OfflineEngineeringProvider.ObserveComparison(route, now));
        var request = new CoordinatedExecutionRequest(ProviderId, work.TaskId,
            ExecutionRequest.ForPureInference(prompt, route.Model, Duration), requirements, authorization, budget,
            spending, estimate, Duration) { LocalComputeSlotsAvailable = 1, Acceptance = new() { RequireTokenUsage = true } };
        return new(plan.Step, plan.Action, routing, request);
    }

    // Only opaque receipts of this user's own prior review are eligible. Publication approval is
    // recorded as historical fact, never promoted to shared knowledge, technical truth or a new grant.
    private Task<PriorDraftEvidence[]> ReadPriorDraftsAsync(StepInputAuthority authority, Guid run, CancellationToken token)
    {
        if (!settings.IncludePriorDraftEvidence || settings.DraftTarget is not { } target ||
            !target.Reviewers.Contains(authority.Requester) ||
            !Guid.TryParseExact(authority.Scope.Task, "D", out var task)) return Task.FromResult(Array.Empty<PriorDraftEvidence>());
        return storage.TransactAsync(tx =>
        {
            if (tx.ResolveBacklogAuthority(settings.Workspace, task, authority.Requester)?.Scope != authority.Scope)
                return Array.Empty<PriorDraftEvidence>();
            var now = clock.GetUtcNow();
            return tx.Snapshot.DraftIntents.Where(intent =>
                intent.Manifest is { } m && m.Run != run && m.Reviewer == authority.Requester &&
                m.Workspace == settings.Workspace && m.Task == task && m.TaskRevision == authority.Scope.Revision &&
                m.Git.RepositoryKey == settings.Repository && m.Git.BaseCommit == settings.BaseRevision &&
                m.Git.RepositoryId == target.RepositoryId && m.Git.Repository == target.Repository &&
                m.Git.TargetBranch == target.TargetBranch && intent.ApprovedAt <= now &&
                now - intent.ApprovedAt <= TimeSpan.FromDays(30) && intent.Digest == m.Seal())
                .OrderByDescending(intent => intent.ApprovedAt).ThenBy(intent => intent.Digest, StringComparer.Ordinal)
                .Take(4).Select(intent => new PriorDraftEvidence(intent.Digest, intent.Manifest.DiffDigest,
                    intent.Manifest.ReportDigest, intent.ApprovedAt)).ToArray();
        }, token);
    }

    public async Task<GeneratedBuildPolicy?> ResolveBuildPolicyAsync(StepInputAuthority authority, Guid run, CancellationToken token)
    {
        if ((!IsOfflineRehearsal && gateways?.Resolve(authority, WorkflowMode.Build, run, null, clock.GetUtcNow()) is null) || Verifier is null || run == Guid.Empty || await CurrentItemAsync(authority, token) is null) return null;
        var sources = await ReadSourcesAsync(token);
        if (sources.IsDefaultOrEmpty) return null;
        var files = sources.ToImmutableDictionary(f => f.Path, f => Encoding.UTF8.GetBytes(f.Text).ToImmutableArray(),
            StringComparer.Ordinal);
        var job = new EngineeringBuildJob(run, authority.Scope.Revision,
            ImmutableDictionary<string,string>.Empty.Add(settings.Repository, settings.BaseRevision),
            files, files, settings.Checks.ToImmutableHashSet(StringComparer.Ordinal), Duration);
        return new GeneratedBuildPolicy(job, settings.WritablePaths.ToImmutableHashSet(StringComparer.Ordinal))
            { VerificationPolicyDigest = Verifier.PolicyDigest, ProposalVersion = settings.Version };
    }

    // Read committed regular blobs only. A working tree, symbolic link, gitlink, or local repository config
    // never participates in selecting the bytes. The configured bare object store must be engine-owned.
    private async Task<ImmutableArray<EngineeringSourceText>> ReadSourcesAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Duration);
        var ct = deadline.Token;
        try
        {
            if (!TrustedParents(settings.BareRepository)) return [];
            var info = Path.Combine(settings.BareRepository, "objects", "info");
            if (!TrustedParents(info) || File.Exists(Path.Combine(info, "alternates")) ||
                File.Exists(Path.Combine(info, "http-alternates"))) return [];
            using var git = await IsolatedGitRepository.OpenAsync(settings.GitExecutable, settings.BareRepository,
                settings.BaseRevision.Length, ct);
            if (!await git.SourceIsBareAsync(ct) || await git.RunAsync(ct, "cat-file", "-t", settings.BaseRevision) != "commit\n")
                return [];
            var result = ImmutableArray.CreateBuilder<EngineeringSourceText>();
            var total = 0;
            foreach (var path in settings.ReadPaths.Order(StringComparer.Ordinal))
            {
                var entry = await git.RunAsync(ct, "ls-tree", "-z", settings.BaseRevision, "--", path);
                var prefix = "100644 blob ";
                if (entry is null || !entry.StartsWith(prefix, StringComparison.Ordinal) ||
                    entry.Length != prefix.Length + settings.BaseRevision.Length + path.Length + 2 ||
                    !entry.EndsWith("\t" + path + "\0", StringComparison.Ordinal)) return [];
                var oid = entry.Substring(prefix.Length, settings.BaseRevision.Length);
                if (!oid.All(char.IsAsciiHexDigit) || !int.TryParse(await git.RunAsync(ct, "cat-file", "-s", oid), out var size) ||
                    size is <= 0 or > 32768 || (total += size) > 65536) return [];
                var text = await git.RunAsync(ct, "cat-file", "blob", oid);
                if (text is null || text.Contains('\uFFFD') || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ||
                    Encoding.UTF8.GetByteCount(text) != size) return [];
                var blob = Encoding.UTF8.GetBytes("blob " + size.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\0" + text);
                var computed = Convert.ToHexString(oid.Length == 64 ? SHA256.HashData(blob) : SHA1.HashData(blob));
                if (!string.Equals(computed, oid, StringComparison.OrdinalIgnoreCase)) return [];
                result.Add(new(path, oid, text));
            }
            return result.ToImmutable();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return []; }
    }
}
