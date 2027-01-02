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
using Confluxor.Worker.Transport;

namespace Confluxor.Worker.Workflows;

public sealed partial class StockEngineeringCatalog : IQualifiedImportedBuildStages, IEngineeringExecutionRecovery
{
    private const string LocalBuildReference = "v08-local:";
    private const string QualifiedIntentReference = "v09.1-qualified-intent:";
    private const int LocalOutputLimit = 8192;
    // How soon a Build that waits for the checks of another Build asks again.
    private static readonly TimeSpan CheckCapacityRetry = TimeSpan.FromSeconds(2);
    // One author/reviewer pair, at most one revision pair, and the verification lease.
    internal int RehearsalTokenCapacity => 5 * LocalOutputLimit;
    internal int PersonalBuildConcurrency => local.Values.Any(value => value.Configuration.ParallelAuthorPaths is { Length: > 0 }) ? 2 : 1;

    private static readonly UTF8Encoding LocalUtf8 = new(false, true);
    private (string File, string Pin)? localInventory;
    private bool allowLocalSources = true;
    private bool allowRemoteSources;
    private bool qualifiedSourceFixture;
    private bool isolatedPersonalSourceFixture;
    internal bool AllowsLoopbackSourceFixture => IsOfflineRehearsal || qualifiedSourceFixture;

    internal bool SupportsQualifiedSourceFixture => settings.Profile == QualifiedProfile &&
        gateways?.HasOnlyZeroCostLoopbackTransports == true && settings.NativeRoutes is not { Length: > 0 };

    internal void EnableQualifiedSourceFixture()
    {
        if (!SupportsQualifiedSourceFixture)
            throw new InvalidOperationException("Qualified source fixtures require only zero-dollar loopback recipients.");
        qualifiedSourceFixture = true;
    }

    internal void EnableIsolatedPersonalSourceFixture()
    {
        if (settings.Profile != QualifiedProfile || gateways?.HasOnlyPersonalLoopbackTransports != true ||
            settings.NativeRoutes is { Length: > 0 })
            throw new InvalidOperationException("The isolated personal source fixture requires one selected loopback catalogue.");
        qualifiedSourceFixture = true;
        isolatedPersonalSourceFixture = true;
    }
    private ImmutableDictionary<string, LocalExecution> local = ImmutableDictionary<string, LocalExecution>.Empty;

    private sealed record LocalBuildPolicyFile(string File, string Sha256, Guid? Workspace = null);
    private sealed record LocalBuildInventory(int Version, LocalBuildPolicyFile[] Policies,
        AcceptedIntentExecutionRenewal? ExecutionRenewal = null);

    private sealed record LocalBuildConfiguration(int Version, string Catalog, string Recipient, string Model,
        string Funding, decimal MaximumUsd, string? WritablePath, BuildBackendConfiguration Verification,
        string[]? WritablePaths = null, string[]? ParallelAuthorPaths = null,
        string? QualifiedEvidence = null, DateTimeOffset? GrantExpiresAt = null, bool ReviewImportedBuild = false,
        ImmutableDictionary<string, BuildTextExcerpt>? WritableExcerpts = null, ImportedReviewer? Reviewer = null,
        PersonalBuildScopeLimits? PersonalBudget = null)
    {
        internal int ProposalVersion => Version == 1 ? 2 : 3;

        // Checks start deployment-pinned entrypoints from the image, including their pinned script bodies.
        private bool HasProtectedChecks() => Verification.Checks is { Count: > 0 } checks &&
            checks.Values.All(command => IsProtectedPythonCheck(command) ||
                command is ["/bin/sh", "-eu", "-c", { Length: > 0 }, ..]);

        internal bool ValidPaths() => Version switch
        {
            1 => WritablePaths is null && ParallelAuthorPaths is null && GeneratedBuildPolicy.IsSourcePath(WritablePath),
            2 or 3 => WritablePath is null && WritablePaths is { Length: > 0 and <= 32 } paths &&
                paths.All(Version == 3 && ReviewImportedBuild ? GeneratedBuildPolicy.IsRemoteDeliveryPath :
                    GeneratedBuildPolicy.IsRemoteWorkspacePath) &&
                paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() == paths.Length &&
                (ParallelAuthorPaths is null || ParallelAuthorPaths is { Length: > 0 } partition &&
                    partition.Length < paths.Length && partition.Distinct(StringComparer.Ordinal).Count() == partition.Length &&
                    partition.All(path => paths.Contains(path, StringComparer.Ordinal))),
            _ => false
        };

        internal bool ValidVerification() => Verification is not null && (Version == 1 || HasProtectedChecks());
    }
    private sealed record ImportedReviewer(string Recipient, string Model, string QualifiedEvidence);

    private sealed record LocalExecution(string ConfigurationPath, string Pin, Guid Workspace, LocalBuildConfiguration Configuration,
        IEngineeringBuildBackend Backend, LocalDirectorySourceCapture Capture, IEngineeringRunSourceStore Sources,
        IEngineeringSchedulingReads Runs, EngineeringProfilePolicies Policies, ProviderRegistry Registry,
        FileEngineeringCandidateStore Artifacts, AcceptedIntentExecutionRenewal? Renewal = null);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(LocalBuildConfiguration))]
    [JsonSerializable(typeof(LocalBuildInventory))]
    private sealed partial class LocalBuildWire : JsonSerializerContext;

    internal IEngineeringExecutionRecovery ConfigureLocalBuild(string path, string pin, LocalDirectorySourceCapture capture,
        IEngineeringRunSourceStore sources, IEngineeringSchedulingReads runs, EngineeringProfilePolicies policies,
        ProviderRegistry registry, bool allowLocal = true, bool allowRemote = false, string? personalProfileDirectory = null, bool isolatedPractice = false)
    {
        if ((!IsOfflineRehearsal && gateways is null) || !Path.IsPathFullyQualified(path) ||
            !EngineeringGenerationInventory.Digest(pin) || OperatingSystem.IsWindows())
            throw new InvalidOperationException("Build requires an explicitly pinned rehearsal or qualified deployment.");
        if (gateways is { PersonalInstallation: true } &&
            runs is Confluxor.Persistence.PostgreSql.PostgreSqlOrchestrationPersistence postgres)
            postgres.BindHeldComputationReader((binding, token) =>
                gateways?.FindService(binding.Provider) is { ModelQualificationCurrent: true } route &&
                route.EvidenceDigest == binding.Qualification &&
                registry.ListEnabled().SingleOrDefault(provider => provider.Capabilities.ProviderId == binding.Provider)?.OutcomeAuthority is IPendingMeteredComputationAuthority reader
                    ? reader.ReadPendingComputationAsync(binding, token)
                    : Task.FromResult<PendingMeteredComputation?>(null));
        var bytes = ReadLocalPolicy(path, pin);
        using var root = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var executions = ImmutableDictionary.CreateBuilder<string, LocalExecution>(StringComparer.Ordinal);
        (string File, string Pin)? verifiedInventory = null;
        if (root.RootElement.ValueKind == JsonValueKind.Object && root.RootElement.TryGetProperty("policies", out _))
        {
            var inventory = root.RootElement.Deserialize(LocalBuildWire.Default.LocalBuildInventory);
            if (inventory is not { Version: 1, Policies.Length: > 0 and <= 32 })
                throw new InvalidDataException("Invalid local Build policy inventory.");
            foreach (var entry in inventory.Policies)
            {
                if (entry is not { File.Length: > 0 } || !Path.IsPathFullyQualified(entry.File) || !EngineeringGenerationInventory.Digest(entry.Sha256) ||
                    entry.Workspace == Guid.Empty || executions.ContainsKey(entry.Sha256))
                    throw new InvalidDataException("Invalid or duplicate local Build policy pin.");
                Add(entry.File, entry.Sha256, entry.Workspace ?? Workspace, ReadLocalPolicy(entry.File, entry.Sha256),
                    inventory.ExecutionRenewal is { } selected && selected.ExecutionPolicy == entry.Sha256 ? selected : null);
            }
            if (inventory.ExecutionRenewal is { } renewal)
            {
                if (personalProfileDirectory is null || !allowRemote || gateways is not { PersonalInstallation: true } ||
                    !renewal.Valid || !executions.TryGetValue(renewal.ExecutionPolicy, out var original) ||
                    original.Workspace != renewal.Workspace || original.Configuration is not
                        { Version: 3, ReviewImportedBuild: true, Reviewer: null, MaximumUsd: 0, GrantExpiresAt: { } expiry } ||
                    !renewal.Replaces(expiry) ||
                    gateways.FindService(original.Configuration.Recipient) is not
                        { InstallationCatalogueQualification: true, UsesPersonalSubscription: true } service ||
                    renewal.Qualification != service.EvidenceDigest || renewal.ExpiresAt > service.ExpiresAt)
                    throw new InvalidDataException("Invalid personal accepted-intent execution renewal.");
                if (renewal.Projection is { } projection)
                {
                    if (sources is not Confluxor.Persistence.PostgreSql.PostgreSqlOrchestrationPersistence persistence)
                        throw new InvalidDataException("A renewed task projection requires durable source authority.");
                    persistence.BindAcceptedTaskProjection((intent, source) =>
                        EngineeringGenerations.FileMatches(path, pin, 65536) && renewal.Matches(intent, source)
                            ? projection : null);
                }
                executions[original.Pin] = original with { Renewal = renewal };
            }
            verifiedInventory = (path, pin);
        }
        else Add(path, pin, Workspace, bytes);
        var verification = executions.Values.Select(selected => selected.Configuration.Verification);
        if (settings.DockerExecutableBuild is { } supplemental)
            verification = verification.Append(supplemental);
        if (verification.GroupBy(backend => backend.EngineId, StringComparer.Ordinal).Any(group =>
                group.Select(backend => (backend.DockerExecutable, backend.DockerSocket, Custody(backend))).Distinct().Count() != 1) ||
            verification.GroupBy(Custody, StringComparer.Ordinal).Any(group =>
                group.Select(backend => backend.EngineId).Distinct(StringComparer.Ordinal).Count() != 1))
            throw new InvalidDataException("Local Build policies on one Docker engine need one dedicated ownership scope.");
        local = executions.ToImmutable();
        localInventory = verifiedInventory;
        allowLocalSources = allowLocal;
        allowRemoteSources = allowRemote;
        return this;

        static string Custody(BuildBackendConfiguration backend) =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(backend.OwnershipDirectory!));

        void Add(string file, string digest, Guid workspace, byte[] content, AcceptedIntentExecutionRenewal? renewal = null)
        {
            var config = JsonSerializer.Deserialize(content, LocalBuildWire.Default.LocalBuildConfiguration);
            if (renewal?.Continuity is { } continuity)
            {
                if (!renewal.Valid || personalProfileDirectory is null || OperatingSystem.IsWindows() || !allowRemote ||
                    gateways is not { PersonalInstallation: true } || config is not
                        { Version: 3, ReviewImportedBuild: true, Reviewer: null, MaximumUsd: 0, QualifiedEvidence: { } predecessor } ||
                    gateways.FindService(config.Recipient) is not { InstallationCatalogueQualification: true,
                        UsesPersonalSubscription: true, MatchesPersonalCredentialPredecessor: { } matches } service ||
                    service.EvidenceDigest != renewal.Qualification ||
                    !matches(predecessor, continuity.PreviousCredentialSha256) ||
                    renewal.AuthorRecovery is { } recovery && !service.ConfirmsConsumedAuthorPermit(recovery) ||
                    !EquivalentPersonalCatalogue(ReadLocalPolicy(continuity.PreviousCatalogueFile, config.Catalog),
                        predecessor, renewal.Qualification))
                    throw new InvalidDataException("The accepted intent's personal credential continuity could not be verified.");
                config = config with { Catalog = RunningFileDigest, QualifiedEvidence = renewal.Qualification };
            }
            if (personalProfileDirectory is not null && config?.Verification is { Backend: null or "docker" } docker)
                VerifyPersonalBuildStorage(personalProfileDirectory, docker);
            if (config is null || config.Catalog != RunningFileDigest ||
                config.Reviewer is not null && config is not { Version: 3, ReviewImportedBuild: true } ||
                config.WritableExcerpts is { } excerpts && (!allowRemote ||
                    config is not { Version: 2 or 3, ParallelAuthorPaths: null, WritablePaths: { } paths } ||
                    excerpts.Count is < 1 or > 32 || excerpts.Keys.Any(path => !paths.Contains(path, StringComparer.Ordinal))) ||
                config.ReviewImportedBuild && (!allowRemote || config.ParallelAuthorPaths is not null ||
                    (IsOfflineRehearsal ? config.Version != 2 : config.Version != 3)) ||
                (IsOfflineRehearsal ? config is not { Version: 1 or 2, Recipient: RehearsalProvider,
                    Model: OfflineEngineeringProvider.Model, Funding: "local", MaximumUsd: 0, QualifiedEvidence: null, GrantExpiresAt: null } :
                    settings.Gateways?.DirectIntents != true ||
                    config is not { Version: 3, ParallelAuthorPaths: null, QualifiedEvidence: not null } ||
                    !(config.ReviewImportedBuild ? ImportedPolicyMatches(config, renewal is not null) :
                        QualifiedPolicyMatches(config, gateways?.FindService(config.Recipient)))) ||
                !config.ValidPaths() || !config.ValidVerification() ||
                config.Verification.CreateBackend(allowLocalImageId: OperatingSystem.IsMacOS() && allowRemote &&
                    config.ReviewImportedBuild && gateways?.PersonalInstallation == true &&
                    gateways.FindService(config.Recipient) is { InstallationCatalogueQualification: true,
                        UsesPersonalSubscription: true },
                    isolatedPractice: isolatedPractice && IsDeterministicRehearsal && gateways is null && !allowRemote) is not IEngineeringBuildBackend
                    { ContainmentApproved: true } backend || backend is not IEngineeringExecutionRecovery)
                throw new InvalidDataException("Invalid local Build recipient, funding or verification policy.");
            if (OperatingSystem.IsMacOS() && config is { Version: 3, ReviewImportedBuild: true } &&
                gateways?.FindService(config.Recipient) is { RequiresHybrid: false,
                    Funding: ExecutionFunding.Subscription or ExecutionFunding.MeteredMonetary } &&
                !PendingTlsRecordsStream.UsesMacNetworkFramework())
                throw new InvalidDataException("Funded imported Builds on macOS require the default Network.framework TLS backend.");
            executions.Add(digest, new(file, digest, workspace, config, backend, capture, sources, runs, policies, registry,
                new FileEngineeringCandidateStore(OutputDirectory, workspace)));
        }
    }

    private bool EquivalentPersonalCatalogue(byte[] bytes, string previousEpoch, string currentEpoch)
    {
        var previous = JsonSerializer.Deserialize(bytes, StockEngineeringJson.Default.StockEngineeringSettings);
        return previous?.Gateways is { PersonalCatalogueEpoch: { } epoch } gateways && epoch == previousEpoch &&
            settings.Gateways?.PersonalCatalogueEpoch == currentEpoch &&
            JsonSerializer.SerializeToUtf8Bytes(previous with { Gateways = gateways with { PersonalCatalogueEpoch = currentEpoch } },
                StockEngineeringJson.Default.StockEngineeringSettings).AsSpan().SequenceEqual(
                JsonSerializer.SerializeToUtf8Bytes(settings, StockEngineeringJson.Default.StockEngineeringSettings));
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void VerifyPersonalBuildStorage(string profile, BuildBackendConfiguration verifier)
    {
        // A launchd Worker cannot depend on the invoking client's access to guarded user folders.
        // Reject out-of-profile paths before opening them or starting the verifier.
        var prefix = Path.TrimEndingDirectorySeparator(profile) + Path.DirectorySeparatorChar;
        var directories = new[] { verifier.DockerConfigDirectory, verifier.OwnershipDirectory };
        if (directories.Any(directory => directory is null || !Path.IsPathFullyQualified(directory) ||
            !directory.StartsWith(prefix, StringComparison.Ordinal) ||
            Path.GetFullPath(directory) != Path.TrimEndingDirectorySeparator(directory)))
        {
            Console.Error.WriteLine("Personal Build verifier configuration and ownership directories must be inside the enrolled profile.");
            throw new InvalidDataException("Invalid personal Build verifier storage.");
        }
        foreach (var directory in directories)
        {
            using var handle = PosixPrivateStorage.OpenDirectory(directory!);
            PosixPrivateStorage.RequireExclusiveAcl(handle);
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static byte[] ReadLocalPolicy(string path, string pin)
    {
        using var input = PosixPrivateStorage.OpenDeploymentFile(path);
        if (input.Length is < 1 or > 65536) throw new InvalidDataException("Invalid local Build policy length.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
            throw new InvalidDataException("Local Build policy differs from its approved pin.");
        return bytes;
    }

    public async Task<bool> ReconcileExecutionAsync(CancellationToken token)
    {
        foreach (var selected in local.Values.DistinctBy(entry => entry.Configuration.Verification.EngineId, StringComparer.Ordinal))
            if (selected.Backend is not IEngineeringExecutionRecovery recovery ||
                !await recovery.ReconcileExecutionAsync(token)) return false;
        return true;
    }

    public IEngineeringBuildBackend? IntentBuildBackend(EngineeringRunIntent intent) =>
        SelectLocal(intent, historicalActivity: intent.Policy.BuildPolicy is not null)?.Backend;

    private LocalExecution? SelectLocal(EngineeringRunIntent intent, bool historicalActivity = false) =>
        local.TryGetValue(intent.Policy.ExecutionPolicy, out var configured) && Current(configured, intent, historicalActivity)
            ? configured : null;

    public bool IsIntentCurrent(EngineeringIntentExecution admission) =>
        SelectLocal(admission.Intent) is { } configured && ExactIntentGrant(configured, admission);

    public bool IsIntentInvocationCurrent(EngineeringIntentExecution admission) =>
        SelectLocal(admission.Intent, historicalActivity: admission.Intent is { Imported: true, Policy.BuildPolicy: not null })
            is { } configured && ExactIntentGrant(configured, admission, alreadyInvoking: true);

    public async Task<bool> CheckIntentSourceAuthorityAsync(EngineeringIntentExecution admission, CancellationToken token)
    {
        if (SelectLocal(admission.Intent) is not { } configured || !ExactIntentGrant(configured, admission)) return false;
        if (admission.Intent.Policy.SourceKind != "remote-git") return true;
        return await CheckCapturedRemoteSourceAsync(configured, admission, token);
    }

    private async Task<bool> CheckCapturedRemoteSourceAsync(LocalExecution configured,
        EngineeringIntentExecution admission, CancellationToken token) =>
        !OperatingSystem.IsWindows() &&
            await configured.Capture.ReadAsync(admission.Source, token) is { } snapshot &&
            await configured.Capture.RemoteSourceCurrentAsync(admission.Intent, snapshot, AllowsLoopbackSourceFixture, token) &&
            SelectLocal(admission.Intent) == configured;

    private bool ExactIntentGrant(LocalExecution configured, EngineeringIntentExecution admission, bool alreadyInvoking = false) =>
        MatchesRecordedIntentGrant(configured, admission) && (configured.Configuration.Version != 3 ||
            (configured.Configuration.ReviewImportedBuild
                ? ImportedAuthorityCurrent(configured, admission, alreadyInvoking)
                : IssueQualifiedIntent(configured, admission.Intent, admission.Source, clock.GetUtcNow()) is not null));

    private bool MatchesRecordedIntentGrant(LocalExecution configured, EngineeringIntentExecution admission)
    {
        if (!ExactIntentSource(admission.Intent, admission.Source) ||
            admission.AuthorRecovery != RenewalFor(configured, admission.Intent, admission.Source)?.AuthorRecovery)
            return false;
        if (configured.Configuration.Version != 3)
            return admission.GrantRevision == configured.Pin && admission.MaximumAllowanceUsd == 0 &&
                admission.Route == new RouteIdentity(RehearsalProvider, OfflineEngineeringProvider.Model) &&
                admission.RouteVersion == configured.Pin;
        return gateways?.FindService(configured.Configuration.Recipient) is { } gateway &&
            (configured.Configuration.ReviewImportedBuild ? ImportedPolicyMatches(configured.Configuration,
                RenewalFor(configured, admission.Intent, admission.Source) is not null) :
                QualifiedPolicyMatches(configured.Configuration, gateway)) && admission.GrantRevision ==
                ImportedOrOriginalGrantRevision(configured, admission.Intent, admission.Source, gateway) &&
            gateway.Route == admission.Route &&
            (admission.StableRouteVersion is { } stable
                ? admission.Intent.Policy.BuildPolicy is not null &&
                    (StableBuildRouteSelected(configured.Configuration, gateway) ||
                        RenewalFor(configured, admission.Intent, admission.Source)?.AdmittedGrantRevision == admission.GrantRevision) &&
                    gateway.StableBuildRoute == stable
                : !StableBuildRouteSelected(configured.Configuration, gateway) && gateway.EvidenceDigest == admission.RouteVersion) &&
            configured.Configuration.MaximumUsd == admission.MaximumAllowanceUsd;
    }

    internal bool LocalBuildPolicyCurrent(EngineeringRunIntent intent) => SelectLocal(intent) is not null;

    private bool Current(LocalExecution configured, EngineeringRunIntent intent, bool historicalActivity)
    {
        if (intent.AcceptedProjection != configured.Renewal?.Projection ||
            configured.Renewal is { } renewal && (renewal.Continuity is not null || renewal.Projection is not null) &&
                !renewal.MatchesIntent(intent) ||
            intent.Mode != WorkflowMode.Build || !intent.MatchesProfileTask() ||
            configured.Configuration.ReviewImportedBuild && !intent.Imported || intent.Imported &&
            (intent.Policy.SourceKind != "remote-git" || configured.Configuration is { Version: 3, ReviewImportedBuild: false }) ||
            !SupportsEngineeringSource(configured, intent, historicalActivity) ||
            intent.Workspace != configured.Workspace || intent.Policy.ExecutionPolicy != configured.Pin ||
            configured.Policies.ResolvePolicy(intent.Workspace, intent.Project, intent.Principal, intent.Policy.Binding.Policy) != intent.Policy)
            return false;
        return LocalPolicyFilesCurrent(configured);
    }

    private bool SupportsEngineeringSource(LocalExecution configured, EngineeringRunIntent intent, bool historicalActivity) =>
        intent.Policy.SourceKind == "remote-git"
            ? allowRemoteSources && !OperatingSystem.IsWindows() && (historicalActivity
                ? configured.Capture.MatchesRecordedRemotePolicy(intent, allowLoopbackFixture: AllowsLoopbackSourceFixture)
                : configured.Capture.RemotePolicyCurrent(intent, allowLoopbackFixture: AllowsLoopbackSourceFixture))
            : allowLocalSources && LocalDirectorySourceCapture.Supports(intent.Policy.SourceKind);

    private bool LocalPolicyFilesCurrent(LocalExecution configured)
    {
        try
        {
            return (localInventory is not { } inventory || EngineeringGenerations.FileMatches(inventory.File, inventory.Pin, 65536)) &&
                EngineeringGenerations.FileMatches(configured.ConfigurationPath, configured.Pin, 65536);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    public async Task<EngineeringIntentPlan?> PrepareIntentAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source,
        StepInputAuthority authority, CancellationToken token)
    {
        var scope = intent.DirectAuthority().Scope;
        if (SelectLocal(intent) is not { } selected || authority.Scope != scope || authority.Requester != intent.Principal ||
            (intent.Imported ? !authority.MayAnswer(scope, intent.Principal)
                : authority.Owner != intent.Principal || !authority.Delegates.IsEmpty) ||
            intent.Imported && await ReadIntentInstructionAsync(selected, intent, source, token) is null ||
            await PlanLocalAsync(selected, intent, source, token) is not { } build) return null;
        if (selected.Configuration.Version == 3)
            return selected.Configuration.ReviewImportedBuild
                ? await PrepareQualifiedImportedIntentAsync(selected, intent, source, authority, build, token)
                : await PrepareQualifiedIntentAsync(selected, intent, source, authority, build, token);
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
        ImmutableArray<WorkflowBoundary> boundaries =
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry, WorkflowBoundary.Resume];
        if (!intent.Imported && intent.Policy.SourceKind == "remote-git" && RemoteDraftsEnabled && DraftTarget!.Reviewers.Contains(intent.Principal))
            boundaries = boundaries.Add(WorkflowBoundary.PreparePublication);
        var definition = new StepInputDefinition(1, selected.Pin, "local-author", WorkflowMode.Build, boundaries, [requirement]);
        var checks = build.Policy.Baseline.Checks;
        var parallel = !build.Policy.ParallelAuthorPaths.IsEmpty;
        var step = new EngineeringWorkflowStep(definition, [sourceId], [], [RehearsalProvider],
            [ToolIsolationGuarantee.BlocksAllToolExecution, ToolIsolationGuarantee.BlocksExternalDataDisclosure,
                ToolIsolationGuarantee.BlocksExternalSideEffects], LocalOutputLimit, 0, checks)
            {
                RoutingEvidence = decision,
                StageGraph = parallel || selected.Configuration.ReviewImportedBuild ? new(1, parallel,
                    [.. EngineeringStageGraph.Roles(parallel).Select(role => new EngineeringStageGrant(role, RehearsalProvider,
                        OfflineEngineeringProvider.Model, ExecutionFunding.Local, 0, LocalOutputLimit))]) : null
            };
        var action = new EngineeringWorkflowAction(WorkflowMode.Build, RehearsalProvider, ExecutionMode.PureInference,
            [sourceId], [], checks, LocalOutputLimit, true, false) { BuildInputDigest = build.Policy.Digest() };
        var evidence = new StepInputEvidence(authority.Scope, requirement.Key, source.Digest,
            new(ContextOrigin.Repository, sourceId, build.CapturedAt, source.Digest));
        return new(new(work, step, action, [evidence]), selected.Pin, 0);
    }

    public async Task<EngineeringInferencePlan?> ResolveIntentAsync(EngineeringIntentExecution admission,
        ScheduledWork work, ScheduledStepInputs inputs, CancellationToken token)
    {
        if (SelectLocal(admission.Intent) is not { } selected || !ExactIntentGrant(selected, admission) ||
            await PrepareIntentAsync(admission.Intent, admission.Source, inputs.Authority, token) is not { Plan: var plan } ||
            plan.Work.Id != work.Id || plan.Work.WorkReference != work.WorkReference ||
            await PlanLocalAsync(selected, admission.Intent, admission.Source, token) is not { } build ||
            await ReadIntentInstructionAsync(selected, admission.Intent, admission.Source, token) is not { } instruction)
            return null;

        if (selected.Configuration.Version == 3)
            return ResolveQualifiedIntent(selected, admission, work, plan, build.Policy, instruction);

        string prompt;
        try { prompt = BuildIntentPrompt(build.Policy, admission.Source, instruction); }
        catch (DecoderFallbackException) { return null; }
        var budget = new ExecutionContextBudget(65536, 65536, LocalOutputLimit, 0);
        if (Encoding.UTF8.GetByteCount(prompt) > 65536) return null;
        var route = RouteLocal(selected, work, clock.GetUtcNow());
        return new(plan.Step, plan.Action, route.Routing, route.Execution with
        {
            Execution = ExecutionRequest.ForPureInference(prompt, OfflineEngineeringProvider.Model, TimeSpan.FromSeconds(25))
                with { ContextBudget = budget, ContextReceipt = IntentReceipt(admission, plan, prompt, budget) }
        });
    }

    private static string BuildIntentPrompt(GeneratedBuildPolicy policy, EngineeringSourceBaseline source, string instruction,
        string? responseContract = null)
    {
        var files = new JsonArray();
        foreach (var entry in policy.Baseline.BaseFiles.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            files.Add(new JsonObject { ["path"] = entry.Key, ["text"] = policy.ReadAuthorText(entry.Key) });

        var writable = new JsonArray();
        foreach (var path in policy.WritablePaths.Order(StringComparer.Ordinal))
            writable.Add(policy.DescribeWriteGrant(path));
        var payload = new JsonObject
        {
            ["stage"] = policy.ProposalVersion == 2 ? "author-v2" : "author-v3",
            ["policy"] = policy.Digest(), ["baseRevision"] = source.Digest,
            ["writable"] = writable,
            ["task"] = new JsonObject { ["description"] = instruction, ["files"] = files }
        };
        if (!policy.WritableExcerpts.IsEmpty)
            responseContract = responseContract is null ? GeneratedBuildPolicy.ExcerptResponseContract :
                responseContract + "\n" + GeneratedBuildPolicy.ExcerptResponseContract;
        if (responseContract is not null) payload["responseContract"] = responseContract;
        return payload.ToJsonString();
    }

    private static ExecutionContextReceipt IntentReceipt(EngineeringIntentExecution admission, EngineeringSubmissionPlan plan,
        string prompt, ExecutionContextBudget budget) =>
        new(1, admission.Source.Digest, plan.ComputePolicyDigest(), admission.Route.Model, admission.Route.ProviderId,
            plan.Step.Inputs.Step, budget,
            [new(nameof(ContextOrigin.Repository), admission.Source.Repository.ToString("D"), admission.Source.Digest)],
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prompt))));

    private static async Task<string?> ReadIntentInstructionAsync(LocalExecution selected, EngineeringRunIntent intent,
        EngineeringSourceBaseline source, CancellationToken token)
    {
        string? instruction;
        if (intent is { Imported: true, Mode: WorkflowMode.Build, Policy.BuildPolicy: not null })
        {
            if (await selected.Capture.ReadAsync(source, token) is not { Instruction: { Valid: true } admitted } ||
                admitted.ContentRevision != intent.TaskContentRevision) return null;
            instruction = admitted.Text;
        }
        else instruction = await selected.Sources.ReadEngineeringIntentPromptAsync(intent, source, token);
        return intent.Imported && ContextDisclosure.ContainsCredential(instruction) ? null : instruction;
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

    private async Task<(GeneratedBuildPolicy Policy, DateTimeOffset CapturedAt)?> PlanLocalAsync(LocalExecution local,
        EngineeringRunIntent intent, EngineeringSourceBaseline source, CancellationToken token, bool useSealedSource = false,
        AdmittedBuildInputs? admittedInputs = null)
    {
        var snapshot = await local.Capture.ReadAsync(source, token);
        var configuration = local.Configuration;
        var remotePaths = configuration.Version != 1 && snapshot?.Remote is not null &&
            (configuration.WritableExcerpts is not null ||
                snapshot.Files.Any(file => !GeneratedBuildPolicy.IsWorkspacePath(file.Path)) ||
                configuration.WritablePaths!.Any(path => !GeneratedBuildPolicy.IsWorkspacePath(path)));
        if (snapshot is null || (snapshot.Git is not null) != (intent.Policy.SourceKind == "local-git") ||
            (snapshot.Remote is not null) != (intent.Policy.SourceKind == "remote-git") ||
            snapshot.Remote is not null && !useSealedSource && (OperatingSystem.IsWindows() ||
                !await local.Capture.RemoteSourceCurrentAsync(intent, snapshot, AllowsLoopbackSourceFixture, token)) ||
            snapshot.Files.Any(file => file.Executable || !AllowedPath(file.Path)))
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
        if (configuration.Version != 1 &&
            paths.Any(path => !AllowedPath(path) ||
                !files.ContainsKey(path) && !(snapshot.AbsentPaths?.Contains(path, StringComparer.Ordinal) ?? false)))
            return null;
        var personalRoute = admittedInputs is null && configuration.ReviewImportedBuild ? gateways?.FindService(configuration.Recipient) : null;
        var personalBudget = personalRoute?.PersonalBuildBudget;
        var scopeBudget = configuration.PersonalBudget;
        if (admittedInputs is null && scopeBudget is not null && (personalBudget is null ||
            scopeBudget.Input is { ValidPersonalWire: false } ||
            scopeBudget.FinalUtf8Bytes is <= 0 || scopeBudget.FinalUtf8Bytes > personalBudget.FinalUtf8Bytes ||
            scopeBudget.WritableExcerptBytes is <= 0 || scopeBudget.WritableExcerptBytes > personalBudget.WritableExcerptBytes))
            return null;
        int finalBytes = admittedInputs?.MaximumResponseBytes ?? scopeBudget?.FinalUtf8Bytes ?? personalBudget?.FinalUtf8Bytes ??
            GeneratedBuildPolicy.DefaultResponseBytes;
        if (admittedInputs is null && scopeBudget?.WritableExcerptBytes > finalBytes) return null;
        int excerptBytes = admittedInputs?.MaximumExcerptBytes ?? Math.Min(finalBytes, scopeBudget?.WritableExcerptBytes ??
            personalBudget?.WritableExcerptBytes ?? GeneratedBuildPolicy.DefaultExcerptBytes);
        var effectiveInput = admittedInputs?.EffectiveSubscriptionInputLimits;
        if (personalBudget is not null)
        {
            if (personalRoute is not { LocalSubscriptionLimits: { } baselineLimits } ||
                local.Sources is not ISubscriptionInputLimitConfiguration inputConfiguration)
                return null;
            try
            {
                effectiveInput = baselineLimits.Tighten(await inputConfiguration.ResolveSubscriptionInputLimitsAsync(
                    personalRoute.PersonalCatalogueDeployment, intent.Workspace, configuration.Recipient, baselineLimits, token));
                if (scopeBudget?.Input is { } scopedInput)
                {
                    if (baselineLimits.Tighten(scopedInput) != scopedInput) return null;
                    effectiveInput = effectiveInput.Tighten(scopedInput);
                }
            }
            catch (Confluxor.Persistence.PostgreSql.PostgreSqlPersistenceException) { return null; }
        }
        var policy = new GeneratedBuildPolicy(baseline, paths)
            {
                ProposalVersion = configuration.ProposalVersion, VerificationPolicyDigest = local.Pin,
                EffectiveSubscriptionInputLimits = effectiveInput,
                MaximumExcerptBytes = excerptBytes,
                MaximumResponseBytes = finalBytes,
                RemoteWorkspacePaths = remotePaths,
                WritableExcerpts = configuration.WritableExcerpts ?? ImmutableDictionary<string, BuildTextExcerpt>.Empty,
                ParallelAuthorPaths = (configuration.ParallelAuthorPaths ?? []).ToImmutableHashSet(StringComparer.Ordinal)
            };
        return policy.Valid ? (policy, snapshot.CapturedAt) : null;

        bool AllowedPath(string path) => configuration.Version == 1 ? GeneratedBuildPolicy.IsSourcePath(path) :
            remotePaths ? GeneratedBuildPolicy.IsRemoteWorkspacePath(path) : GeneratedBuildPolicy.IsWorkspacePath(path);
    }

    public Task<bool> IsIntentBuildReadyAsync(EngineeringRunIntent intent, CancellationToken token) =>
        IntentBuildBackend(intent) is DockerBuildBackend docker ? docker.ReadyForBuildAsync(token) : Task.FromResult(false);

    public async Task<GeneratedBuildPolicy?> ResolveIntentBuildPolicyAsync(EngineeringIntentExecution binding, CancellationToken token)
    {
        var sealedBuild = binding.Intent is { Imported: true, Policy.BuildPolicy: not null };
        if (SelectLocal(binding.Intent, historicalActivity: sealedBuild) is not { } selected ||
            !(sealedBuild && selected.Configuration.ReviewImportedBuild
                ? MatchesRecordedIntentGrant(selected, binding) : ExactIntentGrant(selected, binding))) return null;
        return (await PlanLocalAsync(selected, binding.Intent, binding.Source, token,
            useSealedSource: sealedBuild && selected.Configuration.ReviewImportedBuild))?.Policy;
    }

    public async Task<string?> StageIntentBuildReviewAsync(EngineeringIntentExecution binding, ReviewedBuild review, CancellationToken token) =>
        SelectLocal(binding.Intent, historicalActivity: binding.Intent.Policy.BuildPolicy is not null) is { } selected &&
            (binding.Intent.Policy.BuildPolicy is not null && selected.Configuration.ReviewImportedBuild
                ? ExactIntentSource(binding.Intent, binding.Source) : ExactIntentGrant(selected, binding)) &&
            review.Candidate.Run == binding.Intent.Run && review.Candidate.TaskRevision == binding.Intent.TaskRevision &&
            review.Candidate.BaseRevisions.GetValueOrDefault(binding.Source.Repository.ToString("D")) == binding.Source.Digest &&
            HasReviewDispatches(review.Candidate, selected.Configuration.ParallelAuthorPaths is { Length: > 0 }) &&
            (selected.Configuration.ReviewImportedBuild || review.Candidate.CoauthorDispatch is not null)
            ? await selected.Artifacts.StageReviewAsync(review, token) : null;

    public async Task<EngineeringIntentVerification> VerifyIntentBuildAsync(EngineeringIntentExecution binding, Guid dispatch, string response,
        Func<Task<bool>> currentAuthority, CancellationToken token)
    {
        var remote = binding.Intent.Policy.SourceKind == "remote-git";
        var unavailable = remote ? new SchedulingResult(SchedulingStatus.Deferred, SchedulingReason.PolicyDeferred)
            : new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
        if (SelectLocal(binding.Intent) is not { } selected || !ExactIntentGrant(selected, binding) ||
            await PlanLocalAsync(selected, binding.Intent, binding.Source, token) is not { } plan ||
            !await currentAuthority()) return new(unavailable);
        var denied = new EngineeringIntentVerification(new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable));
        if (plan.Policy.Apply(response) is not { } candidate) return denied;
        using var verificationLease = selected.Artifacts.TryHoldLocalVerification(binding.Intent.Run);
        if (verificationLease is null) return new(new(SchedulingStatus.Deferred, SchedulingReason.PolicyDeferred));
        // A remote Build is claimed before this call. A local one is recorded here, under its verification lock.
        var queue = remote ? null : selected.Runs as IBuildVerificationQueue;
        if (await selected.Artifacts.ReadLocalReviewReceiptAsync(binding.Intent.Run, dispatch, remote, token) is { } existing)
        {
            var accepted = existing.Review.Candidate.RequiredChecksPassed(candidate.Checks);
            if (queue is not null)
                await queue.CompleteLocalBuildVerificationAsync(binding, dispatch, accepted ? existing.Reference : null, token);
            if (accepted) return new(new(SchedulingStatus.AlreadyApplied), existing.Reference);
            if (!remote || !existing.Review.Candidate.Checks.Any(check => check.Outcome == EngineeringCheckOutcome.Incomplete))
                return denied;
        }
        // While the checks of another Build are running, this response waits and a worker verifies it later. The record is
        // made before the checks start, so that a worker also continues them after this process stopped in between.
        using var checkReservation = selected.Backend.TryReserveCheck();
        if (queue is not null && !await queue.QueueLocalBuildVerificationAsync(binding, dispatch,
                checkReservation is null ? CheckCapacityRetry : candidate.Timeout + TimeSpan.FromSeconds(30), token)) return denied;
        if (checkReservation is null) return new(new(SchedulingStatus.Deferred, SchedulingReason.CapacityExhausted));
        // The engine never starts the same attempt twice. A recorded Build can come here again after an interrupted attempt,
        // so each of its attempts is a separate one.
        var reviewed = await EngineeringBuild.RunVerifiedReviewAsync(selected.Backend, candidate with
            { CheckReservation = checkReservation, VerificationAttempt = queue is null ? null : Guid.NewGuid() },
            _ => currentAuthority(), token);
        checkReservation.Dispose();
        if (reviewed is null || !await currentAuthority() ||
            remote && reviewed.Candidate.Checks.Any(check => check.Outcome == EngineeringCheckOutcome.Incomplete))
        {
            // The caller is told that this local Build was refused. Only a new request may try it again.
            if (queue is not null) await queue.QueueLocalBuildVerificationAsync(binding, dispatch, null, token);
            return new(unavailable);
        }
        var reference = await selected.Artifacts.StageLocalReviewAsync(reviewed, dispatch, remote, token);
        var passed = reviewed.Candidate.RequiredChecksPassed(candidate.Checks);
        if (queue is not null)
            await queue.CompleteLocalBuildVerificationAsync(binding, dispatch, passed ? reference : null, token);
        return passed ? new(new(SchedulingStatus.Applied), reference) : denied;
    }

    public async Task<SchedulingStatus?> CancelIntentBuildChecksAsync(EngineeringIntentExecution binding, Guid dispatch,
        CancellationToken token)
    {
        // This does not need the current Build policy: a Build that waited while its policy changed can still be cancelled.
        if (storage is not IBuildVerificationQueue queue) return null;
        var artifacts = new FileEngineeringCandidateStore(OutputDirectory, binding.Intent.Workspace);
        // A worker holds this lock for a moment whenever it asks for the check capacity, and for as long as the checks run.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var verificationLease = artifacts.TryHoldLocalVerification(binding.Intent.Run);
            if (verificationLease is null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), token);
                continue;
            }
            if (await artifacts.ReadLocalReviewReceiptAsync(binding.Intent.Run, dispatch,
                    binding.Intent.Policy.SourceKind == "remote-git", token) is not null) return null;
            var cancelled = await queue.CancelBuildVerificationAsync(binding, dispatch, token);
            return cancelled is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied ? cancelled : null;
        }
        return null;
    }

    internal async Task<EngineeringCandidate?> ReadBuildActivityReviewAsync(
        EngineeringIntentExecution binding, Guid dispatch, CancellationToken token)
    {
        // Activity reads validate the recorded grant without treating source credential expiry as a lost outcome.
        if (SelectLocal(binding.Intent, historicalActivity: true) is not { } selected || !MatchesRecordedIntentGrant(selected, binding) ||
            selected.Configuration.Verification.Checks is not { Count: > 0 } required)
            return null;
        if (selected.Configuration.ReviewImportedBuild || selected.Configuration.ParallelAuthorPaths is { Length: > 0 })
        {
            var state = await selected.Runs.ReadEngineeringRunAsync(binding.Intent.Run, token);
            if (state.Job?.DispatchId != dispatch || state.Current?.Inputs.EngineeringIntent != binding) return null;
            var reviewed = await ReadIntegratedIntentReviewAsync(selected, binding, state, null, token);
            return reviewed is not null && MatchesVerifiedIntentBuild(selected, binding, reviewed) &&
                LocalPolicyFilesCurrent(selected) ? reviewed.Candidate : null;
        }

        var remote = binding.Intent.Policy.SourceKind == "remote-git";
        if (await selected.Artifacts.ReadActivityReviewAsync(binding.Intent.Run, dispatch, remote, required.Keys, token) is not { } receipt ||
            remote && (selected.Runs is not IRemoteBuildVerification verification ||
                await verification.ReadRemoteBuildVerificationAsync(binding.Intent.Run, dispatch, token) != receipt.Reference) ||
            !LocalPolicyFilesCurrent(selected))
            return null;
        return receipt.Candidate;
    }

    internal Task<ReviewedBuild?> ReadLocalVerifiedBuildAsync(EngineeringRunIntent intent, CancellationToken token) =>
        ReadIntentVerifiedBuildAsync(intent, verifyCurrentRemoteSource: true, token);

    public async Task<EngineeringCandidate?> ReadAcceptedIntentCandidateAsync(EngineeringRunIntent intent, string reference,
        CancellationToken token) => (await ReadIntentVerifiedBuildAsync(intent, verifyCurrentRemoteSource: false,
            token, expectedReference: reference))?.Candidate;

    private async Task<ReviewedBuild?> ReadIntentVerifiedBuildAsync(EngineeringRunIntent intent,
        bool verifyCurrentRemoteSource, CancellationToken token, string? expectedReference = null,
        bool requireIntactCandidate = false, bool forPublication = false)
    {
        if (SelectLocal(intent) is not { } selected) return null;
        var remote = intent.Policy.SourceKind == "remote-git";
        var state = await selected.Runs.ReadEngineeringRunAsync(intent.Run, token);
        if (state.Current?.Inputs.EngineeringIntent is not { } binding || binding.Intent != intent ||
            !(forPublication ? RemoteDraftGrantCurrent(binding) : intent.Policy.BuildPolicy is not null
                ? ExactIntentSource(intent, binding.Source) : MatchesRecordedIntentGrant(selected, binding)) ||
            state.Job is not { State: ScheduledState.Completed, TerminalConfirmed: true, DispatchId: { } dispatch } ||
            state.HasConflictingReceipt) return null;

        ReviewedBuild? review;
        if (state.Current.Inputs.StageGraph is not null)
            review = await ReadIntegratedIntentReviewAsync(selected, binding, state, expectedReference, token, requireIntactCandidate);
        else
        {
            if (!state.HasExactReceipt ||
                await selected.Artifacts.ReadLocalReviewReceiptAsync(intent.Run, dispatch, remote, token) is not { } receipt ||
                expectedReference is not null && receipt.Reference != expectedReference ||
                remote && (selected.Runs is not IRemoteBuildVerification verification ||
                    await verification.ReadRemoteBuildVerificationAsync(intent.Run, dispatch, token) != receipt.Reference)) return null;
            review = receipt.Review;
        }
        if (review is null || !MatchesVerifiedIntentBuild(selected, binding, review) ||
            remote && verifyCurrentRemoteSource && !await CheckCapturedRemoteSourceAsync(selected, binding, token)) return null;
        return review;
    }

    private static async Task<ReviewedBuild?> ReadIntegratedIntentReviewAsync(LocalExecution selected,
        EngineeringIntentExecution binding, EngineeringRunEvidence state, string? expectedReference, CancellationToken token,
        bool requireIntactCandidate = false)
    {
        if (state.AcceptedIntegratedCandidate is not { } reference ||
            expectedReference is not null && reference != expectedReference ||
            state.Current?.Inputs.StageGraph is not { } graph)
            return null;
        var intact = requireIntactCandidate ? await selected.Artifacts.ReadVerifiedReviewAsync(binding.Intent.Run, reference, token) : null;
        var candidate = intact?.Candidate ?? await selected.Artifacts.ReadCandidateAsync(binding.Intent.Run, reference, token);
        if (candidate is null) return null;
        if (!HasReviewDispatches(candidate, graph.ParallelAuthors) ||
            binding.Intent.Imported && !await selected.Runs.HasAcceptedImportedReviewAsync(binding, reference, candidate, token))
            return null;
        var review = intact ?? await selected.Artifacts.ReadReviewAsync(candidate, token);
        return review is null ? null : review with { CandidateReference = reference };
    }

    private static bool MatchesVerifiedIntentBuild(LocalExecution selected, EngineeringIntentExecution binding, ReviewedBuild review) =>
        LocalEngineeringDelivery.MatchesBuild(binding.Intent, binding.Source, review) &&
        review.Candidate.RequiredChecksPassed(selected.Configuration.Verification.Checks.Keys.ToImmutableHashSet(StringComparer.Ordinal));

    private static bool HasReviewDispatches(EngineeringCandidate candidate, bool parallel) =>
        candidate.HasSeparateReview() && parallel == candidate.CoauthorDispatch.HasValue;
}
