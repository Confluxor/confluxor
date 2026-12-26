using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Observability;
using Confluxor.Core.Workflows;
using Confluxor.Providers.Codex;
using Confluxor.Worker.Inference;

namespace Confluxor.Worker.Workflows;

// Operator deployment settings. Supplemental checks are fixed by the protected catalog.
public sealed record StockDraftTarget(string RepositoryId, string Repository, string TargetBranch, Guid[] Reviewers);
public sealed record StockEngineeringSettings(int Version, string Profile, Guid Workspace, Guid Connection,
    string Container, string Repository, string BareRepository, string GitExecutable, string BaseRevision,
    string[] ReadPaths, string[] WritablePaths, string[] Checks, string OutputDirectory,
    string? JsonCheckPath = null, string? JsonCheckProperty = null, string? JsonCheckExpected = null, StockDraftTarget? DraftTarget = null, bool IncludePriorDraftEvidence = false,
    Dictionary<string, string>? ExpectedSourceSha256 = null, PythonRangeCheck? PythonRangeCheck = null, EngineeringGatewaySettings? Gateways = null)
{
    public string[]? ParallelAuthorPaths { get; init; }
    public NativeInferenceRoute[]? NativeRoutes { get; init; }
    public EngineeringContextSettings? Context { get; init; }
    public WindowsIsolatedBuildSettings? WindowsExecutableBuild { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BuildBackendConfiguration? DockerExecutableBuild { get; init; }
}

internal sealed record EngineeringSourceText(string Path, string Revision, string Text);
internal sealed record PriorDraftEvidence(string ApprovalDigest, string DiffDigest, string ReportDigest, DateTimeOffset ApprovedAt);
internal sealed record EngineeringPrompt(string Mode, string Title, string Description, string Revision,
    string Decision, ImmutableArray<EngineeringSourceText> Files, PriorDraftEvidence[]? PriorDrafts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ResponseContract = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EngineeringExecutionContext? Context = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(StockEngineeringSettings))]
[JsonSerializable(typeof(EngineeringPrompt))]
internal partial class StockEngineeringJson : JsonSerializerContext;

public sealed partial class StockEngineeringCatalog : IEngineeringWorkflowPlans, IEngineeringWorkflowEstimate, IGeneratedEngineeringCatalog, IEngineeringStagePlans, IDraftPublicationPlans
{
    private readonly StockEngineeringSettings settings;
    public EngineeringOperationalControls Controls { get; } = new();
    private readonly IAtomicSchedulingStorage storage;
    private readonly TimeProvider clock;
    private Confluxor.Core.Persistence.IOrchestrationPersistence? executionHistory;
    private readonly string revision;
    private readonly EngineeringGatewayRoutes? gateways;
    public const string QualifiedProfile = "qualified-inference";
    public const string RehearsalProvider = "offline-rehearsal";
    public const string SubscriptionProfile = "subscription-first";
    public bool IsOfflineRehearsal => settings.Profile == RehearsalProvider;
    internal bool IsDeterministicRehearsal => IsOfflineRehearsal && settings.NativeRoutes is not { Length: > 0 };
    internal bool AllowsSyntheticPublisher => IsOfflineRehearsal || isolatedPersonalSourceFixture ||
        (gateways is { HasOnlyLoopbackTransports: true } && settings.NativeRoutes is not { Length: > 0 } &&
            settings.WindowsExecutableBuild is null);
    public string ProviderId => settings.Profile switch
    {
        RehearsalProvider => RehearsalProvider,
        QualifiedProfile => QualifiedProfile,
        AppleFoundationModelsProvider.ProviderId => AppleFoundationModelsProvider.ProviderId,
        _ => CodexProvider.Descriptor.ProviderId
    };

    internal string RunningFileDigest => revision.ToLowerInvariant();
    internal string BuildMechanism => settings.DockerExecutableBuild is not null ? "docker-isolated" :
        settings.WindowsExecutableBuild is not null ? "windows-isolated" : "declarative";
    internal bool ParallelAuthorEnabled => settings.ParallelAuthorPaths != null;

    internal QualifiedGateway? CredentialRoute(string provider) => gateways?.FindService(provider);

    /// <summary>The provider that Register adds without a gateway or native route and that runs inside the deployment host.</summary>
    internal bool RunsInProcess(string provider) => gateways is null && provider == ProviderId &&
        (IsOfflineRehearsal || provider == AppleFoundationModelsProvider.ProviderId);

    internal bool RetainsProviderProvisioningMetadata(string provider) => gateways?.RetainsProvisioningMetadata(provider) == true;

    internal bool HasQualifiedGateway => gateways is not null;
    internal bool HasCatalogDraftChecks => settings.Checks.Length > 0;

    internal void RequireModelQualifications(Management.ProviderModelQualifications qualifications) =>
        gateways?.RequireModelQualifications(qualifications);


    internal bool QualifiedRegistrationCurrent(string provider) =>
        IsOfflineRehearsal && provider == ProviderId || gateways?.RegistrationCurrent(provider, clock.GetUtcNow(), local.Values.Any(entry =>
            entry.Configuration.Version == 3 && (entry.Configuration.Recipient == provider ||
            entry.Configuration.Reviewer?.Recipient == provider) && LocalPolicyFilesCurrent(entry))) == true;

    internal string[] ConfiguredRoles(string provider) => (settings.Gateways?.Runs ?? [])
        .Where(grant => grant.Provider == provider).Select(grant => grant.Role ?? "Default")
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    internal bool ConfiguredFallback => settings.Gateways?.Runs.Any(grant => grant.FallbackFrom != null) == true;

    internal string? ConfiguredModel(string provider)
    {
        var configured = (settings.NativeRoutes ?? []).FirstOrDefault(route => route.Id == provider)?.Model ??
            gateways?.FindService(provider)?.Route.Model;
        if (configured != null) return configured;
        if (IsOfflineRehearsal && provider == ProviderId) return OfflineEngineeringProvider.Model;
        return provider == AppleFoundationModelsProvider.ProviderId ? AppleFoundationModelsProvider.Model : null;
    }

    // Report only public static capabilities. No connection, account inspection or model discovery.
    internal Management.ProviderObservation ObserveQualification(string provider)
    {
        var route = gateways?.FindService(provider);
        if (route is null) return new(provider, "unknown", null, null);
        var now = clock.GetUtcNow();
        return new(provider, route.Current && now < route.StatusExpiresAt ? "qualified" : "stale",
            route.VerifiedAt, route.StatusExpiresAt)
        {
            RouteCapacity = gateways!.Capacity(provider).RouteLimit,
            EntitlementUsedPercent = route.Evidence.Entitlement?.UsedPercent,
            EntitlementWindowMinutes = route.Evidence.Entitlement?.DurationMinutes,
            EntitlementResetsAt = route.Evidence.Entitlement?.ResetsAt,
            IncludedUsageAllowed = route.Current && now < route.StatusExpiresAt ? route.Evidence.Entitlement?.OrdinaryUsageAllowed : null
        };
    }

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
    // All settings except the operator-approved provider and routing composition stay identical.
    internal string ManagedScope => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        settings with { Profile = "", Gateways = null, NativeRoutes = null, ParallelAuthorPaths = null }, StockEngineeringJson.Default.StockEngineeringSettings)));

    // A provider-only change cannot alter any other registration, root setting, route
    // preference, authorization, fallback policy, capacity or execution boundary.
    internal string RegistrationScope(string provider)
    {
        var capacity = settings.Gateways?.Capacity?.Where(item => item.Key != provider)
            .OrderBy(item => item.Key, StringComparer.Ordinal).ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        var other = settings.Gateways is { } configured ? configured with
        {
            EvidenceFiles = gateways!.EvidenceExcept(provider),
            Runs = configured.Runs.Where(grant => grant.Provider != provider).ToArray(),
            Capacity = capacity is { Count: > 0 } ? capacity : null
        } : null;
        using var seal = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        seal.AppendData(JsonSerializer.SerializeToUtf8Bytes(settings with { Gateways = other }, StockEngineeringJson.Default.StockEngineeringSettings));
        foreach (var evidence in gateways?.EvidenceSealsExcept(provider) ?? [])
            seal.AppendData(Convert.FromHexString(evidence));
        return Convert.ToHexStringLower(seal.GetHashAndReset());
    }

    internal int ExecutionPartitionSize => settings.ParallelAuthorPaths?.Length ?? 0;

    internal bool IsExecutionVariantOf(StockEngineeringCatalog baseline)
    {
        if (ParallelAuthorEnabled == baseline.ParallelAuthorEnabled) return false;
        bool SameSettings() => JsonSerializer.SerializeToUtf8Bytes(settings with { ParallelAuthorPaths = null },
                StockEngineeringJson.Default.StockEngineeringSettings).AsSpan().SequenceEqual(
            JsonSerializer.SerializeToUtf8Bytes(baseline.settings with { ParallelAuthorPaths = null }, StockEngineeringJson.Default.StockEngineeringSettings));
        return SameSettings() && (gateways?.RouteEvidenceSeals() ?? []).SequenceEqual(baseline.gateways?.RouteEvidenceSeals() ?? []);
    }

    internal EngineeringRoutePreference? RoutingPreference => settings.Gateways?.Routing;
    internal IReadOnlyList<EngineeringRunGrant> RoutingGrants => settings.Gateways?.Runs ?? [];
    internal bool HasQualifiedRouting => gateways != null;

    internal string RoutingScope()
    {
        // Named roles may be rebound within their exact run grant. Default-role eligibility,
        // predecessor/funding authority and all non-routing evidence remain unchanged.
        var bounded = settings.Gateways is { } configured ? configured with
        {
            Routing = null,
            Runs = configured.Runs.Select(grant => grant.Role == null ? grant : grant with { Role = "named-role" }).ToArray()
        } : null;
        using var seal = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        seal.AppendData(JsonSerializer.SerializeToUtf8Bytes(settings with { Gateways = bounded }, StockEngineeringJson.Default.StockEngineeringSettings));
        foreach (var evidence in gateways?.RouteEvidenceSeals() ?? [])
            seal.AppendData(Convert.FromHexString(evidence));
        return Convert.ToHexStringLower(seal.GetHashAndReset());
    }

    internal bool SameRouting(StockEngineeringCatalog other) => RoutingPreference == other.RoutingPreference &&
        RoutingGrants.Select(grant => grant.Role).SequenceEqual(other.RoutingGrants.Select(grant => grant.Role));

    internal Management.EngineeringGenerations.View GenerationView(EngineeringGeneration item, ProviderRegistry registry) =>
        new(item.Id, item.Revision, settings.Profile, settings.Gateways?.Routing?.Priority.ToString() ?? "deployment-default",
            BuildMechanism + (ParallelAuthorEnabled ? "-parallel-author" : ""),
            (settings.Gateways?.Runs ?? []).Select(r => r.Role).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            registry.ListRegistered().OrderBy(r => r.Capabilities.ProviderId, StringComparer.Ordinal).Select(r =>
                new Management.EngineeringGenerations.ProviderView(r.Capabilities.ProviderId, ConfiguredModel(r.Capabilities.ProviderId),
                    r.Enabled, r.Capabilities.Funding.ToString(), r.Capabilities.InferenceLocation.ToString())).ToArray());

    public IGeneratedBuildVerifier? Verifier { get; }
    internal IEngineeringExecutableCheck? ExecutableCheck { get; }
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
        if (settings.WindowsExecutableBuild is { } isolated)
        {
            if (!OperatingSystem.IsWindows() || Verifier is null)
                throw new InvalidOperationException("The configured Windows check requires Windows and a declarative check.");
            ExecutableCheck = new WindowsIsolatedBuildVerifier(isolated);
        }
        if (settings.DockerExecutableBuild is { } docker)
            ExecutableCheck = new DockerSupplementalCheck(docker);
    }

    public static StockEngineeringCatalog Load(string path, IAtomicSchedulingStorage storage, TimeProvider clock, string? gatewayTrustKey = null,
        Confluxor.Core.Persistence.IOrchestrationPersistence? executionHistory = null, Func<bool>? credentialEpoch = null, string? expectedRevision = null,
        string? gatewayTrustKeyDigest = null, bool personalInstallation = false) =>
        LoadForInstallation(path, storage, clock, gatewayTrustKey, executionHistory, credentialEpoch,
            expectedRevision, gatewayTrustKeyDigest, personalInstallation);

    internal static StockEngineeringCatalog LoadForInstallation(string path, IAtomicSchedulingStorage storage, TimeProvider clock,
        string? gatewayTrustKey = null, Confluxor.Core.Persistence.IOrchestrationPersistence? executionHistory = null,
        Func<bool>? credentialEpoch = null, string? expectedRevision = null, string? gatewayTrustKeyDigest = null,
        bool personalInstallation = false, PersonalCatalogueSelection? personalCatalogue = null,
        bool personalPreSubmit = false, bool retainExpiredGatewayMetadata = false)
    {
        if (!Path.IsPathFullyQualified(path) || !OperatingSystem.IsWindows() && (!TrustedParents(path) ||
            !File.Exists(path) || new FileInfo(path) is { Length: > 65536 } or { LinkTarget: not null }))
            throw new InvalidDataException("Invalid engineering catalog path.");
        byte[] bytes;
        if (OperatingSystem.IsWindows() || expectedRevision != null)
        {
            using var stream = OperatingSystem.IsWindows() ? Management.WindowsManagementStorage.OpenPrivateFile(path) : Management.PosixPrivateStorage.OpenDeploymentFile(path);
            if (stream.Length is <= 0 or > 65536) throw new InvalidDataException("Invalid engineering catalog size.");
            bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Engineering catalog changed during read.");
        }
        else bytes = File.ReadAllBytes(path);
        var digest = SHA256.HashData(bytes);
        if (expectedRevision != null && Convert.ToHexStringLower(digest) != expectedRevision)
            throw new InvalidDataException("Engineering catalog differs from the approved generation.");
        var settings = JsonSerializer.Deserialize(bytes, StockEngineeringJson.Default.StockEngineeringSettings)
            ?? throw new InvalidDataException("Missing engineering catalog.");
        if (settings.Version is not (1 or 2) || settings.Profile is not (RehearsalProvider or SubscriptionProfile or AppleFoundationModelsProvider.ProviderId or QualifiedProfile) ||
            (settings.Gateways is not null) != (settings.Profile == QualifiedProfile) ||
            (settings.Profile == QualifiedProfile && settings.Version != 2) ||
            settings.Workspace == Guid.Empty || settings.Connection == Guid.Empty ||
            string.IsNullOrWhiteSpace(settings.Container) || settings.Container.Length > 256 ||
            !Segment(settings.Repository) || !FullPath(settings.BareRepository) ||
            !FullPath(settings.GitExecutable) || !FullPath(settings.OutputDirectory) ||
            !OperatingSystem.IsWindows() && (!File.Exists(settings.GitExecutable) || !Directory.Exists(settings.BareRepository) ||
                !TrustedParents(settings.BareRepository) || !TrustedParents(settings.OutputDirectory)) ||
            Overlaps(settings.BareRepository, settings.OutputDirectory) ||
            settings.BaseRevision is not { Length: 40 or 64 } || !settings.BaseRevision.All(c => char.IsAsciiHexDigit(c) && !char.IsUpper(c)) ||
            settings.ReadPaths is not { Length: > 0 and <= 32 } || !Paths(settings.ReadPaths) ||
            settings.WritablePaths is null || !Paths(settings.WritablePaths) ||
            settings.WritablePaths.Except(settings.ReadPaths, StringComparer.Ordinal).Any() ||
            settings.Checks is null || settings.Checks.Length > 16 || !settings.Checks.All(Segment) ||
            !(personalPreSubmit
                ? personalInstallation && personalCatalogue is not null && ValidPersonalPreSubmitPaths(settings)
                : ValidChecks(settings)) || !ValidContextSettings(settings))
            throw new InvalidDataException("Invalid engineering catalog configuration.");
        if (settings.DockerExecutableBuild is { } docker)
        {
            if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) || settings.WindowsExecutableBuild is not null ||
                settings.Checks.Length == 0 || docker is not { Backend: "docker", Checks.Count: 1 } ||
                !docker.Checks.All(check => Segment(check.Key) && IsProtectedPythonCheck(check.Value)))
                throw new InvalidDataException("An isolated Docker check requires one protected command, a declarative check and no other executable backend.");
            if (expectedRevision is null)
            {
                using var trusted = Management.PosixPrivateStorage.OpenDeploymentFile(path);
                if (trusted.Length != bytes.Length || !SHA256.HashData(trusted).AsSpan().SequenceEqual(digest))
                    throw new InvalidDataException("The trusted engineering catalog changed during read.");
            }
        }
        if (OperatingSystem.IsWindows())
        {
            using var source = Management.WindowsManagementStorage.HoldPrivateDirectory(settings.BareRepository);
            using var output = Management.WindowsManagementStorage.HoldPrivateDirectory(settings.OutputDirectory);
            using var git = Management.WindowsManagementStorage.OpenPrivateFile(settings.GitExecutable);
        }
        if (settings.NativeRoutes is { } native)
        {
            if (native.Length > 32 || native.Any(route => route is null) ||
                native.Select(route => route.Id).Distinct(StringComparer.Ordinal).Count() != native.Length)
                throw new InvalidDataException("Native inference registrations must be bounded and distinct.");
            foreach (var route in native) route.Validate();
        }
        if (settings.IncludePriorDraftEvidence && settings.DraftTarget is null)
            throw new InvalidDataException("History retrieval requires a scoped draft target.");
        if (settings.DraftTarget is { } target &&
            (settings.Checks.Length == 0 && settings.Gateways is not { DirectIntents: true } ||
            !Segment(target.RepositoryId) || target.Repository is null ||
            target.Repository.Split('/') is not [var owner, var name] || !Segment(owner) || !Segment(name) ||
            target.TargetBranch is null || target.TargetBranch.Length > 128 ||
            !target.TargetBranch.Split('/').All(part => Segment(part) &&
                !part.Contains("..", StringComparison.Ordinal) && !part.EndsWith(".lock", StringComparison.Ordinal)) ||
            target.Reviewers is not { Length: > 0 and <= 64 } || target.Reviewers.Contains(Guid.Empty) ||
            target.Reviewers.Distinct().Count() != target.Reviewers.Length))
            throw new InvalidDataException("Invalid engineering draft preparation target.");
        if (settings.ParallelAuthorPaths is { } partition &&
            (settings.Version != 2 || partition.Length == 0 || !Paths(partition) ||
             !partition.ToHashSet(StringComparer.Ordinal).IsProperSubsetOf(settings.WritablePaths)))
            throw new InvalidDataException("Parallel author paths must be a nonempty proper subset of approved v2 writable paths.");
        var gateways = settings.Gateways is null ? null : new EngineeringGatewayRoutes(settings.Gateways,
            gatewayTrustKey, clock, settings.ParallelAuthorPaths is not null, credentialEpoch,
            gatewayTrustKeyDigest, personalInstallation, personalCatalogue, retainExpiredGatewayMetadata);
        if (personalCatalogue is not null && gateways is null)
            throw new InvalidDataException("The selected personal receiver requires its exact engineering gateway catalog.");
        ValidateReviewedAuthorFixtures(settings, gateways);
        return new(settings, Convert.ToHexString(digest), storage, clock, gateways)
            { executionHistory = executionHistory ?? storage as Confluxor.Core.Persistence.IOrchestrationPersistence };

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

    internal static bool ValidPersonalPreSubmitPaths(StockEngineeringSettings settings) =>
        settings is { Version: 2, Profile: QualifiedProfile, WritablePaths.Length: 0, Checks.Length: 0,
            DockerExecutableBuild: null, WindowsExecutableBuild: null, ExpectedSourceSha256: null,
            PythonRangeCheck: null, JsonCheckPath: null, JsonCheckProperty: null, JsonCheckExpected: null,
            ParallelAuthorPaths: null, NativeRoutes: null,
            Gateways: { PersonalCatalogueEpoch: not null } or { PersonalBuildRoute: not null } } &&
        settings.ReadPaths.All(GeneratedBuildPolicy.IsRemoteWorkspacePath);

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

    private static bool IsProtectedPythonCheck(ImmutableArray<string> command) =>
        !command.IsDefault && command is ["/usr/bin/python3", "-I", "-B", "-c", { Length: > 0 }, ..];

    private sealed class DockerSupplementalCheck : IEngineeringExecutableCheck
    {
        private readonly DockerBuildBackend backend;
        private readonly string name;

        internal DockerSupplementalCheck(BuildBackendConfiguration configuration)
        {
            backend = configuration.CreateBackend() is DockerBuildBackend { ContainmentApproved: true } approved
                ? approved : throw new InvalidDataException("The supplemental Docker backend must have approved containment.");
            name = configuration.Checks.Keys.Single();
            PolicyDigest = Convert.ToHexString(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(configuration, StockEngineeringJson.Default.BuildBackendConfiguration)));
        }

        public string PolicyDigest { get; }

        public Task<bool> ReadyAsync(CancellationToken token) => backend.ReconcileExecutionAsync(token);

        public async Task<int?> ExecuteAsync(EngineeringBuildJob job, Func<CancellationToken, Task<bool>> checkpoint,
            CancellationToken token)
        {
            var results = await backend.ExecuteAsync(job with { Checks = [name] }, checkpoint, token);
            return results is [{ } check] && check.Name == name ? check.ExitCode : null;
        }
    }

    private static bool TrustedParents(string path)
    {
        for (var dir = new DirectoryInfo(path); dir is not null; dir = dir.Parent)
            if (dir.LinkTarget is not null) return false;
        return true;
    }

    public void Register(ProviderRegistry registry) => Register(registry, null);

    internal void Register(ProviderRegistry registry, ProviderEpochCredentials? custody,
        FileEngineeringCandidateStore? artifacts = null, ISubscriptionInputLimitConfiguration? inputLimits = null, Guid deployment = default)
    {
        if (custody != null && (gateways == null || settings.NativeRoutes is { Length: > 0 }))
            throw new InvalidDataException("A provider epoch requires qualified gateway custody for all configured inference routes.");
        foreach (var route in settings.NativeRoutes ?? []) route.Register(registry);
        if (gateways is not null) gateways.Register(registry, custody, artifacts, inputLimits, deployment);
        else if (IsOfflineRehearsal) OfflineEngineeringProvider.Register(registry);
        else if (ProviderId == AppleFoundationModelsProvider.ProviderId) AppleFoundationModelsProvider.RegisterDisabled(registry);
        else CodexProvider.Register(registry, enabled: false);
    }

    public MemberUsageQuote? Find(ScheduledWork work) =>
        work.ProviderId == RehearsalProvider && work.Funding == ExecutionFunding.Local &&
        work.WorkReference.StartsWith(LocalBuildReference, StringComparison.Ordinal) &&
        local.TryGetValue(work.WorkReference[LocalBuildReference.Length..], out var current) && LocalPolicyFilesCurrent(current)
            ? new(current.Pin, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(500), 0, true) :
        gateways is not null ? (work.WorkReference.StartsWith("v02:" + revision + ":", StringComparison.Ordinal) ||
            work.WorkReference.StartsWith(QualifiedIntentReference, StringComparison.Ordinal)
            ? gateways.Quote(work, clock.GetUtcNow()) : null) :
        IsOfflineRehearsal && work.ProviderId == ProviderId && work.Funding == ExecutionFunding.Local &&
        work.WorkReference.StartsWith("v02:" + revision + ":", StringComparison.Ordinal)
            ? new("offline-v1", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(500), 0, true) : null;

    internal GrantedEngineeringGateway? ResolveRoutingChoice(StepInputAuthority authority, WorkflowMode mode,
        Guid run, Guid? parent, DateTimeOffset now, string? role = null, int mandatoryBytes = 0,
        IReadOnlySet<string>? available = null, RouteComparison? reviewed = null) =>
        gateways?.Resolve(authority, mode, run, parent, now, role, mandatoryBytes, available, Controls, reviewed);

    public Task<EngineeringSubmissionPlan?> PrepareAsync(StepInputAuthority requester, WorkflowMode mode,
        Guid run, CancellationToken token) => PrepareAsync(requester, mode, run, null, token);

    public Task<EngineeringSubmissionPlan?> PrepareStageAsync(StepInputAuthority authority, Guid child, Guid parent,
        CancellationToken token) => PrepareAsync(authority, WorkflowMode.Analyze, child, parent, token);

    public Task<EngineeringSubmissionPlan?> PrepareStageAsync(StepInputAuthority authority, Guid child, Guid parent,
        CancellationToken token, string? role) => PrepareAsync(authority, WorkflowMode.Analyze, child, parent, token, role);

    public async Task<DraftPublicationPlan?> PrepareDraftPublicationAsync(StepInputAuthority authority, Guid run, CancellationToken token)
    {
        var item = await CurrentItemAsync(authority, token);
        if (item is null) return null;
        // A changed issue or assignment has a different task revision. Keep the
        // exact issue and verified blob bytes for this request while each check
        // supplies current authority and recalculates routing decisions.
        ImmutableArray<EngineeringSourceText> sources = default;
        string? sourceConfig = null;
        async Task<ImmutableArray<EngineeringSourceText>> ReadSources(CancellationToken ct)
        {
            var currentConfig = await SourceConfigDigest(ct);
            if (currentConfig is null)
                return sources.IsDefault ? await ReadSourcesAsync(authority, run, null, null, ct) : [];
            if (sourceConfig is not null && sourceConfig != currentConfig) return [];
            if (sources.IsDefault)
            {
                var verified = await ReadSourcesAsync(authority, run, null, null, ct);
                if (verified.IsDefaultOrEmpty || await SourceConfigDigest(ct) != currentConfig) return [];
                sources = verified;
                sourceConfig = currentConfig;
            }
            return sources;
        }

        async Task<string?> SourceConfigDigest(CancellationToken ct)
        {
            var path = Path.Combine(settings.BareRepository, "config");
            try
            {
                using var file = OperatingSystem.IsWindows() ? Management.WindowsManagementStorage.OpenPrivateFile(path) :
                    Management.PosixPrivateStorage.OpenDeploymentFile(path);
                var length = file.Length;
                if (length is not (> 0 and <= 64 * 1024)) return null;
                var bytes = new byte[(int)length];
                await file.ReadExactlyAsync(bytes, ct);
                return file.ReadByte() == -1 ? Convert.ToHexString(SHA256.HashData(bytes)) : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException ||
                OperatingSystem.IsWindows() && error is InvalidOperationException)
            {
                return null;
            }
        }

        Task<EngineeringSubmissionPlan?> Check(StepInputAuthority current, CancellationToken ct) =>
            current.Scope == authority.Scope && current.Requester == authority.Requester && current.Owner == authority.Owner &&
                current.Delegates.SequenceEqual(authority.Delegates)
                ? PrepareAsync(current, WorkflowMode.Build, run, null, ct, publicationSources: ReadSources, publicationItem: item)
                : Task.FromResult<EngineeringSubmissionPlan?>(null);

        return await Check(authority, token) is { } initial ? new(initial, Check) : null;
    }

    private async Task<EngineeringSubmissionPlan?> PrepareAsync(StepInputAuthority requester, WorkflowMode mode,
        Guid run, Guid? parent, CancellationToken token, string? role = null,
        Func<CancellationToken, Task<ImmutableArray<EngineeringSourceText>>>? publicationSources = null,
        BacklogItem? publicationItem = null)
    {
        var item = publicationItem ?? await CurrentItemAsync(requester, token);
        if (item?.Issue is not { } issue || !Enum.IsDefined(mode) || run == Guid.Empty) return null;
        int mandatoryBytes = 0;
        IReadOnlySet<string>? available = null;
        IReadOnlySet<string>? freeSlots = null;
        EngineeringStageGraph? existingGraph = null;
        if (gateways?.RanksAlternatives == true)
        {
            var files = publicationSources is null ? await ReadSourcesAsync(requester, run, parent, null, token) :
                await publicationSources(token);
            if (files.IsDefaultOrEmpty) return null;
            // Necessary lower bound before selection. Dispatch checks the entire serialized envelope, including stage handoffs.
            var checkpoint = await storage.TransactAsync(tx =>
            {
                var state = tx.Snapshot;
                var bound = state.Clarifications.LastOrDefault(e => e.JobId == (parent ?? run))?.Inputs;
                var selected = parent.HasValue && role is not null ? bound?.StageGraph?.Find(role)?.Provider
                    : state.Jobs.FirstOrDefault(j => j.Work.Id == run)?.Work.ProviderId;
                return (selected, slots: gateways.Available(tx, requester, Controls), graph: bound?.StageGraph);
            }, token);
            freeSlots = checkpoint.slots;
            existingGraph = checkpoint.graph;
            available = checkpoint.selected is null ? freeSlots : new HashSet<string>([checkpoint.selected], StringComparer.Ordinal);
            mandatoryBytes = JsonEncodedText.Encode(issue.Title).EncodedUtf8Bytes.Length +
                JsonEncodedText.Encode(issue.Description ?? "").EncodedUtf8Bytes.Length +
                files.Sum(f => JsonEncodedText.Encode(f.Text).EncodedUtf8Bytes.Length + Encoding.UTF8.GetByteCount(f.Path));
        }
        RouteComparison? reviewedAuthors = null;
        if (settings.Gateways?.ReviewedAuthorFixtures is { } cohort && (mode == WorkflowMode.Build || role == "author"))
        {
            reviewedAuthors = await ReadAuthorComparisonAsync(requester, cohort, token);
            if (reviewedAuthors is null) return null;
        }
        var granted = ResolveRoutingChoice(requester, mode, run, parent, clock.GetUtcNow(), role, mandatoryBytes, available, role == "author" ? reviewedAuthors : null);
        if (!IsOfflineRehearsal && granted is null) return null;
        var provider = granted?.Service.Route.ProviderId ?? ProviderId;
        var funding = granted?.Service.Funding ?? ExecutionFunding.Local;
        var tokens = granted?.Service.OutputTokens ?? OutputLimit;
        ImmutableHashSet<string> egress = granted?.Service.Location == InferenceLocation.OutsideDeployment ? [provider] : [];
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
            { AllowedEgress = egress, RoutingEvidence = granted?.Decision, FallbackFrom = parent is null ? granted?.Grant.FallbackFrom : null, Capacity = granted is null || mode == WorkflowMode.Build ? null : gateways!.Capacity(provider) };
        var action = new EngineeringWorkflowAction(mode, provider, ExecutionMode.PureInference,
            repositories, [], checks, tokens, mode == WorkflowMode.Build, false) { Egress = egress,
                InferenceFunding = granted?.Service.Funding };
        if (mode == WorkflowMode.Build)
        {
            var policy = await ResolveBuildPolicyAsync(requester, run, token, publicationSources, publicationItem is not null);
            if (policy is null) return null;
            if (reviewedAuthors is not null || settings.ParallelAuthorPaths is not null || gateways?.HasStageGrants(run) == true)
            {
                var parallel = settings.ParallelAuthorPaths is not null;
                var grants = ImmutableArray.CreateBuilder<EngineeringStageGrant>();
                foreach (var stageRole in EngineeringStageGraph.Roles(parallel))
                {
                    var previous = existingGraph?.Find(stageRole);
                    var roleSlots = previous is null ? freeSlots : new HashSet<string>([previous.Provider], StringComparer.Ordinal);
                    var selected = gateways?.Resolve(requester, WorkflowMode.Analyze, run, run, clock.GetUtcNow(), stageRole, mandatoryBytes, roleSlots, Controls, stageRole == "author" ? reviewedAuthors : null);
                    if (selected is null && !IsOfflineRehearsal) return null;
                    grants.Add(new(stageRole, selected?.Service.Route.ProviderId ?? provider,
                        selected?.Service.Route.Model ?? OfflineEngineeringProvider.Model,
                        selected?.Service.Funding ?? ExecutionFunding.Local, selected?.Service.MaximumUsd ?? 0,
                        selected?.Service.OutputTokens ?? OutputLimit));
                }
                var graph = new EngineeringStageGraph(1, parallel, grants.ToImmutable());
                if (!graph.Within(step.MaximumAllowanceUsd)) return null;
                step = step with { StageGraph = graph,
                    MaximumOutputTokens = Math.Max(step.MaximumOutputTokens, graph.Grants.Max(g => g.MaximumOutputTokens)),
                    InferenceRecipients = graph.Grants.Select(g => g.Provider).Append(provider).ToImmutableHashSet(StringComparer.Ordinal),
                    AllowedEgress = gateways?.AllowedEgress(requester, mode, run, clock.GetUtcNow()) ?? egress };
            }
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

    public Task<EngineeringInferencePlan?> ResolveStageAsync(ScheduledWork child, ScheduledStepInputs inputs,
        Guid parent, CancellationToken token, string? role) => ResolveAsync(child, inputs, parent, token, role);

    private async Task<EngineeringInferencePlan?> ResolveAsync(ScheduledWork work, ScheduledStepInputs current, Guid? parent, CancellationToken token, string? role = null)
    {
        if (current.Definition?.Mode is not (WorkflowMode.Analyze or WorkflowMode.Assist)) return null;
        var mode = current.Definition.Mode;
        var plan = await PrepareAsync(current.Authority, mode, work.Id, parent, token, role);
        if (plan is null || work.WorkReference != plan.Work.WorkReference || work.WorkVersion != plan.Work.WorkVersion ||
            work.TaskId != plan.Work.TaskId || work.ProviderId != plan.Work.ProviderId || work.Funding != plan.Work.Funding ||
            work.ProjectId is not null || !work.Resources.SequenceEqual(plan.Work.Resources)) return null;
        var granted = gateways?.Bound(current.Authority, mode, work.Id, parent, role, work.ProviderId, clock.GetUtcNow());
        if (!IsOfflineRehearsal && granted is null) return null;
        var files = await ReadSourcesAsync(current.Authority, work.Id, parent, current.EngineeringPolicyDigest, token);
        if (files.IsDefaultOrEmpty) return null;
        var evaluation = StepInputGate.Evaluate(plan.Step.Inputs, current.Authority,
            new(revision, mode.ToString(), mode, WorkflowBoundary.Dispatch), current.Evidence, clock.GetUtcNow());
        var item = await CurrentItemAsync(current.Authority, token);
        if (!evaluation.Covered || item?.Issue is not { } issue) return null;
        var priorDrafts = await ReadPriorDraftsAsync(current.Authority, work.Id, token);
        var responseContract = granted is null || parent is not null ? null : mode == WorkflowMode.Analyze
            ? "Return only JSON with arrays of strings findings, breakdown, reproduction, acceptance, risks, and a string automationVersusAssistance."
            : "Return only JSON with a nextAction string and a risks array of strings.";
        var selected = granted?.Service;
        var localInput = selected?.LocalSubscriptionLimits is not null && selected.LegacySubscriptionBound is null;
        var localMaximum = SubscriptionInputLimits.MaximumSupportedSerializedBytes;
        var budgetLimit = new ExecutionContextBudget(Math.Min(localInput ? localMaximum : selected?.InputBytes ?? PromptLimit,
            settings.Context?.MaximumInputBytes ?? (localInput ? localMaximum : PromptLimit)),
            localInput ? localMaximum : selected?.InputTokens ?? PromptLimit,
            selected?.OutputTokens ?? OutputLimit, granted is null || localInput ? 0 : 256);
        var assembled = await AssembleContextAsync(plan, current.Authority, issue, evaluation, files, priorDrafts,
            responseContract, granted?.Service.Route.Model ?? OfflineEngineeringProvider.Model,
            granted?.Service.Recipient ?? ProviderId, role ?? mode.ToString(), budgetLimit, parent, token);
        if (assembled is null) return null;
        var prompt = assembled.Prompt;
        if (granted is not null)
        {
            var qualified = granted.Plan(plan, work, prompt, settings.Workspace, clock.GetUtcNow());
            return qualified with { Execution = qualified.Execution with
                { Execution = qualified.Execution.Execution with { ContextBudget = budgetLimit, ContextReceipt = assembled.Receipt with
                    { ModelRevision = granted.Service.Evidence.ModelRevision, QualifiedRuntimeVersion = granted.Service.ReviewedRuntimeVersion,
                      ModelRevisionReference = granted.Service.Evidence.ModelRevision is null ? null : granted.Service.EvidenceDigest.ToLowerInvariant() } } } };
        }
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
            ExecutionRequest.ForPureInference(prompt, route.Model, Duration) with { ContextBudget = budgetLimit, ContextReceipt = assembled.Receipt }, requirements, authorization, budget,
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

    public Task<GeneratedBuildPolicy?> ResolveBuildPolicyAsync(StepInputAuthority authority, Guid run, CancellationToken token) =>
        ResolveBuildPolicyAsync(authority, run, token, null, false);

    private async Task<GeneratedBuildPolicy?> ResolveBuildPolicyAsync(StepInputAuthority authority, Guid run, CancellationToken token,
        Func<CancellationToken, Task<ImmutableArray<EngineeringSourceText>>>? publicationSources, bool exactItemRead)
    {
        if ((!IsOfflineRehearsal && gateways?.Resolve(authority, WorkflowMode.Build, run, null, clock.GetUtcNow()) is null) ||
            Verifier is null || run == Guid.Empty || !exactItemRead && await CurrentItemAsync(authority, token) is null) return null;
        var sources = publicationSources is null ? await ReadSourcesAsync(authority, run, null, null, token) :
            await publicationSources(token);
        if (sources.IsDefaultOrEmpty) return null;
        var files = sources.ToImmutableDictionary(f => f.Path, f => Encoding.UTF8.GetBytes(f.Text).ToImmutableArray(),
            StringComparer.Ordinal);
        var job = new EngineeringBuildJob(run, authority.Scope.Revision,
            ImmutableDictionary<string,string>.Empty.Add(settings.Repository, settings.BaseRevision),
            files, files, settings.Checks.ToImmutableHashSet(StringComparer.Ordinal), Duration);
        return new GeneratedBuildPolicy(job, settings.WritablePaths.ToImmutableHashSet(StringComparer.Ordinal))
            { VerificationPolicyDigest = Verifier.PolicyDigest, ProposalVersion = settings.Version,
                ExecutableCheckPolicyDigest = ExecutableCheck?.PolicyDigest,
                ParallelAuthorPaths = (settings.ParallelAuthorPaths ?? []).ToImmutableHashSet(StringComparer.Ordinal) };
    }

    // Read committed regular blobs only. A working tree, symbolic link, gitlink, or local repository config
    // never participates in selecting the bytes. The configured bare object store must be engine-owned.
    private async Task<ImmutableArray<EngineeringSourceText>> ReadSourcesAsync(StepInputAuthority authority, Guid job,
        Guid? parent, string? policyDigest, CancellationToken token, string[]? paths = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Duration);
        var ct = deadline.Token;
        (ImmutableArray<EngineeringSourceText> Files, GovernanceAdapter? Adapter, GovernanceOutcome Outcome) result;
        try { result = await ReadAsync(); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { result = Refused(GovernanceAdapter.Git, GovernanceOutcome.Unavailable); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IsolatedGitRepository.ExecutableUnavailableException)
        { result = Refused(GovernanceAdapter.Process, GovernanceOutcome.Unavailable); }
        catch (Exception error) when (error is UnauthorizedAccessException ||
            OperatingSystem.IsWindows() && error is InvalidOperationException)
        { result = Refused(GovernanceAdapter.Filesystem); }
        catch (IOException)
        { result = Refused(GovernanceAdapter.Git, GovernanceOutcome.Unavailable); }
        if (result.Adapter is { } adapter) await RecordRefusalAsync(adapter, result.Outcome);
        return result.Files;

        async Task<(ImmutableArray<EngineeringSourceText>, GovernanceAdapter?, GovernanceOutcome)> ReadAsync()
        {
            if (!TrustedParents(settings.BareRepository)) return Refused(GovernanceAdapter.Filesystem);
            var info = Path.Combine(settings.BareRepository, "objects", "info");
            if (!TrustedParents(info) || File.Exists(Path.Combine(info, "alternates")) ||
                File.Exists(Path.Combine(info, "http-alternates"))) return Refused(GovernanceAdapter.Git);
            using var git = await IsolatedGitRepository.OpenAsync(settings.GitExecutable, settings.BareRepository,
                settings.BaseRevision.Length, ct, new(settings.Workspace, job, "inspect-source", settings.BaseRevision),
                OperatingSystem.IsWindows() || Directory.Exists(settings.OutputDirectory) ? settings.OutputDirectory : null);
            if (!await git.SourceIsBareAsync(ct) || await git.RunAsync(ct, "cat-file", "-t", settings.BaseRevision) != "commit\n")
                return Refused(GovernanceAdapter.Git);
            var result = ImmutableArray.CreateBuilder<EngineeringSourceText>();
            var total = 0;
            foreach (var path in (paths ?? settings.ReadPaths).Order(StringComparer.Ordinal))
            {
                if (await git.ReadOrdinaryTextBlobAsync(settings.BaseRevision, path, 1, Math.Min(32768, 65536 - total), ct)
                    is not { } blob) return Refused(GovernanceAdapter.Git);
                total += Encoding.UTF8.GetByteCount(blob.Text);
                result.Add(new(path, blob.ObjectId, blob.Text));
            }
            return (result.ToImmutable(), null, GovernanceOutcome.Allowed);
        }
        static (ImmutableArray<EngineeringSourceText>, GovernanceAdapter?, GovernanceOutcome) Refused(
            GovernanceAdapter adapter, GovernanceOutcome outcome = GovernanceOutcome.Denied) => ([], adapter, outcome);

        async Task RecordRefusalAsync(GovernanceAdapter adapter, GovernanceOutcome outcome)
        {
            if (storage is IScopedGovernanceJournal journal)
            {
                Guid? task = Guid.TryParse(authority.Scope.Task, out var id) ? id : null;
                await journal.AppendGovernanceAsync(new OperationalEvent(0, 1, "security-decision", settings.Workspace,
                    task, parent ?? job, job, null, null, null, null, (int)SecurityDecision.ContainmentDenied,
                    null, clock.GetUtcNow(), default, null, null)
                {
                    Governance = new(GovernanceRule.ManagedTool, outcome, Guid.NewGuid(), authority.Requester,
                        PolicyDigest: policyDigest, Adapter: adapter)
                }, token);
            }
        }
    }
}
