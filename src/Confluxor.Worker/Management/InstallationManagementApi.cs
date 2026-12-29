using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Workflows;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Observability;
using Confluxor.Worker.Inference;

namespace Confluxor.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string QueueRead = "installation.queue.read";
    internal const string Observe = "installation.observability.read";
    internal const string Configuration = "installation.configuration.read";
    internal const string Audit = "installation.governance.read";
    internal const string DiscoverModels = "installation.providers.discover";
    internal const string Providers = "installation.providers.read";
    private static readonly IReadOnlyDictionary<string, string> Scopes = new Dictionary<string, string>
    {
        [EngineeringRead] = "platform:engineering:read", [EngineeringStage] = "platform:engineering:stage",
        [EngineeringActivate] = "platform:engineering:activate", [EngineeringRollback] = "platform:engineering:rollback",
        [Stage] = "platform:configuration:stage", [Activate] = "platform:configuration:activate", [Rollback] = "platform:configuration:rollback",
        [Audit] = "platform:governance:read",
        [ReconcileBilling] = "platform:finance:reconcile", [Finance] = "platform:finance:read", [ManageFunding] = "platform:finance:manage",
        [PlanConfiguration] = "platform:configuration:plan",
        [QueueRead] = "platform:queue:read",
        [TrustRead] = "platform:trust:read",
        [IncidentsRead] = IncidentsScope,
        [DeliveryRead] = DeliveryScope, [ExceptionsRead] = ExceptionsScope,
        [QualityRead] = QualityScope, [DriftRead] = DriftScope,
        [TelemetryProfileRead] = TelemetryProfileReadScope, [TelemetryProfileManage] = TelemetryProfileManageScope,
        [AllocationRead] = AllocationReadScope, [AllocationManage] = AllocationManageScope,
        [InfrastructureRead] = "platform:infrastructure:read", [RuntimeRead] = "platform:observe", [Observe] = "platform:observe", [Configuration] = "platform:configuration:read", [Providers] = "platform:providers:read",
        [DiscoverModels] = "platform:providers:discover",
        [ProviderConfigurationRead] = "platform:providers:configure",
        [ProviderRegistrationRead] = "platform:providers:registration:read",
        [ProviderRegistrationManage] = "platform:providers:registration:manage",
        [ProviderSignInRead] = ProviderSignInReadScope, [ProviderSignInManage] = ProviderSignInManageScope,
        [RoutingRead] = RoutingReadScope,
        [RoutingManage] = RoutingManageScope,
        [ExecutionRead] = ExecutionReadScope,
        [ExecutionManage] = ExecutionManageScope,
        [RecoveryRead] = RecoveryScope,
        [WorkspaceProviderPolicyApi.Grant] = WorkspaceProviderPolicyApi.Scope,
        [WorkspaceGovernanceDelegationApi.Grant] = WorkspaceGovernanceDelegationApi.Scope,
        [TeamWorkspaceApi.Grant] = TeamWorkspaceApi.Scope,
        [ReadCredentials] = "platform:credentials:read", [ValidateCredentials] = "platform:credentials:validate",
        [VerifyCredentialCustody] = "platform:credentials:verify-custody"
    };
    internal sealed record Provider(string Id, bool Enabled, string? ConfiguredModel, string ModelDiscovery, string Funding,
        string Location, bool DiscoveryEnabled,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DiscoveryReceiptVersion = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ModelQualificationAvailable = null);
    internal sealed record ProviderModelQualification(int Version, string Provider, string Model, string? ModelRevision,
        string Requirement, string Status, DateTimeOffset ObservedAtUtc, DateTimeOffset RouteStatusExpiresAtUtc);
    internal sealed record DiscoveredModels(string Provider, PublicModelIdentifier[] Models, bool HasMore);
    internal sealed record VersionedDiscovery(int Version, string Provider, PublicModelIdentifier[] Models, bool HasMore,
        string Source, DateTimeOffset ObservedAtUtc, DateTimeOffset? ExpiresAtUtc, Guid? SourceRevision, string PageSha256, string Receipt);
    internal sealed record ProviderList(Provider[] Providers);
    internal sealed record Entry(Guid Principal, string Operation, Guid? Workspace = null, DateTimeOffset? ExpiresAtUtc = null);
    internal sealed record Manifest(int Version, Guid Deployment, Entry[] Grants);
    internal sealed record Current(string Revision, IReadOnlySet<Entry> Grants, Guid Activation = default);
    internal sealed record Decision(Guid Request, string Rule, string Outcome, DateTimeOffset ObservedAtUtc, string? PolicyDigest, string? ArtifactDigest);
    internal sealed record FoundationalRules(int PolicyVersion, GuardrailInfo[] Rules);
    internal sealed record RecentDecisions(Decision[] Decisions, bool HasMore, string Source,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NextBefore = null);
    internal sealed record Grant(string Operation, string Scope, string Revision);
    internal sealed record Capabilities(Guid Principal, string IdentityKind, int AuthorizationVersion, Grant[] InstallationGrants, Guid? Workspace);
    internal sealed record StopPolicy(string Owner, string Revision, bool AdmissionEnabled, bool DispatchEnabled, bool PublicationEnabled,
        IReadOnlyList<string> DisabledProviders, bool RestartRequired);
    internal sealed record Measurement(DateTimeOffset ObservedAt, long? ResidentBytes, double? ProcessCpuCores, int ReadyWorkers, int BusyWorkers, string DatabaseHealth);
    internal sealed record Telemetry(DateTimeOffset ObservedAtUtc, bool Ready, Measurement? Measurement);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
    [JsonSerializable(typeof(PlanRequest))]
    [JsonSerializable(typeof(PlanResponse))]
    [JsonSerializable(typeof(FoundationalRules))]
    [JsonSerializable(typeof(RecentDecisions))]
    [JsonSerializable(typeof(CeilingRequest))]
    [JsonSerializable(typeof(CeilingReceipt))]
    [JsonSerializable(typeof(FundingPage))]
    [JsonSerializable(typeof(PersonalCapacityPage))]
    [JsonSerializable(typeof(DiscoveredModels))]
    [JsonSerializable(typeof(VersionedDiscovery))]
    [JsonSerializable(typeof(ProviderModelQualification))]
    [JsonSerializable(typeof(ProviderList))]
    [JsonSerializable(typeof(Manifest))]
    [JsonSerializable(typeof(Capabilities))]
    [JsonSerializable(typeof(StopPolicy))]
    [JsonSerializable(typeof(QueueObservation))]
    [JsonSerializable(typeof(IncidentPage))]
    [JsonSerializable(typeof(TrustPage))]
    [JsonSerializable(typeof(RuntimePage))]
    [JsonSerializable(typeof(Telemetry))]
    internal sealed partial class Wire : JsonSerializerContext;

    internal static Current Parse(byte[] bytes, Guid deployment)
    {
        var manifest = JsonSerializer.Deserialize(bytes, Wire.Default.Manifest);
        if (manifest is not { Version: 1, Grants.Length: <= 512 } || deployment == Guid.Empty ||
            manifest.Deployment != deployment || manifest.Grants.Any(entry => entry is null ||
                entry.Principal == Guid.Empty || (entry.Operation == null || !Scopes.ContainsKey(entry.Operation)) ||
                (entry.Operation is WorkspaceProviderPolicyApi.Grant or WorkspaceGovernanceDelegationApi.Grant
                    ? entry.Workspace is null || entry.Workspace == Guid.Empty || entry.ExpiresAtUtc is { Offset: var offset } && offset != TimeSpan.Zero
                    : entry.Workspace is not null || entry.ExpiresAtUtc is not null)) ||
            manifest.Grants.DistinctBy(entry => (entry.Principal, entry.Operation, entry.Workspace)).Count() != manifest.Grants.Length)
            throw new InvalidDataException("Installation grants are invalid for this deployment.");
        return new(Convert.ToHexStringLower(SHA256.HashData(bytes)), manifest.Grants.ToHashSet());
    }

    internal static string[] PersonalManagedScopes(string path, Guid deployment, Guid principal)
    {
        using var lease = InstallationGrantActivation.Hold(path, writer: false);
        var operations = InstallationGrantActivation.Read(path, deployment).Grants
            .Where(grant => grant.Principal == principal && (grant.ExpiresAtUtc is null || grant.ExpiresAtUtc > DateTimeOffset.UtcNow))
            .Select(grant => grant.Operation).ToHashSet(StringComparer.Ordinal);
        var scopes = operations.Select(operation => Scopes[operation]).ToHashSet(StringComparer.Ordinal);
        if (operations.Contains(WorkspaceProviderPolicyApi.Grant))
            scopes.Add(WorkspaceProviderPolicyApi.RoutingScope);
        return [.. scopes];
    }

    internal static Current ReadDeclaration(string path, Guid deployment)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("An absolute installation grant path is required.");
        using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) : PosixPrivateStorage.OpenDeploymentFile(path);
        if (input.Length is < 1 or > 128 * 1024) throw new InvalidDataException("Invalid installation grant file size.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Installation grants changed during admission.");
        return Parse(bytes, deployment);
    }

    internal static void Map(WebApplication app, ManagementIdentity identity, IGovernanceDecisionJournal? journal,
        ManagementOperationalConfiguration config, RuntimeTelemetry? telemetry, Func<CancellationToken, Task<bool>> ready, Func<HttpContext, CryptoEvidence> transport,
        ProviderRegistry? providers, Func<string, string?> model) =>
        MapWithGenerations(app, identity, journal, config, telemetry, ready, transport, providers, model, null);

    internal static void MapWithGenerations(WebApplication app, ManagementIdentity identity, IGovernanceDecisionJournal? journal,
        ManagementOperationalConfiguration config, RuntimeTelemetry? telemetry, Func<CancellationToken, Task<bool>> ready, Func<HttpContext, CryptoEvidence> transport,
        ProviderRegistry? providers, Func<string, string?> model, EngineeringGenerations? generations) =>
        MapWithCredentialReferences(app,identity,journal,config,telemetry,ready,transport,providers,model,generations,null);

    internal static void MapWithCredentialReferences(WebApplication app, ManagementIdentity identity, IGovernanceDecisionJournal? journal,
        ManagementOperationalConfiguration config, RuntimeTelemetry? telemetry, Func<CancellationToken,Task<bool>> ready, Func<HttpContext,CryptoEvidence> transport,
        ProviderRegistry? providers, Func<string,string?> model, EngineeringGenerations? generations, InstalledCredentialReferences? credentials) =>
        MapIntegrated(app, identity, journal, config, telemetry, ready, transport, providers, model, generations, credentials, null);

    internal static void MapIntegrated(WebApplication app, ManagementIdentity identity, IGovernanceDecisionJournal? journal,
        ManagementOperationalConfiguration config, RuntimeTelemetry? telemetry, Func<CancellationToken,Task<bool>> ready, Func<HttpContext,CryptoEvidence> transport,
        ProviderRegistry? providers, Func<string,string?> model, EngineeringGenerations? generations, InstalledCredentialReferences? credentials,
        WorkspaceReconciliation? billing) =>
        MapWithInfrastructure(app,identity,journal,config,telemetry,ready,transport,providers,model,generations,credentials,billing,null);

    internal static void MapWithInfrastructure(WebApplication app, ManagementIdentity identity, IGovernanceDecisionJournal? journal,
        ManagementOperationalConfiguration config, RuntimeTelemetry? telemetry, Func<CancellationToken,Task<bool>> ready, Func<HttpContext,CryptoEvidence> transport,
        ProviderRegistry? providers, Func<string,string?> model, EngineeringGenerations? generations, InstalledCredentialReferences? credentials,
        WorkspaceReconciliation? billing, InstallationInfrastructure? infrastructure, QueueState? queue = null,
        Func<bool>? currentEpoch = null, ITeamWorkspaceCreation? teamWorkspaces = null,
        Func<IDisposable>? holdRegistrationEpoch = null, OperationExceptionRegistry? exceptionRegistry = null,
        TelemetryProfiles? telemetryProfiles = null, InstalledModelCatalogue? modelCatalogue = null,
        Func<string, QualifiedGateway?>? qualifiedRoute = null, IProviderSignInGuard? signInGuard = null)
    {
        var path = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE");
        var fundingManaged = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_FUNDING_CEILINGS") switch
        {
            null or "deployment" => false, "managed" => true,
            _ => throw new InvalidOperationException("Invalid financial ceiling ownership.")
        };
        if (fundingManaged && (path == null || journal is not IGlobalFundingCeilings))
            throw new InvalidOperationException("Managed financial ceilings require installation grants and durable accounting.");
        var allocationPath = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_FUNDING_ALLOCATIONS_FILE");
        var allocationPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_FUNDING_ALLOCATIONS_SHA256");
        if ((allocationPath is null) != (allocationPin is null) || allocationPath != null &&
            (path == null || config.Deployment == null || journal is not (IFundingAllocations and IWorkspaceResponseDelivery)))
            throw new InvalidOperationException("Funding allocations require a pinned inventory and durable workspace authority.");
        var allocations = allocationPath == null ? null : new FundingAllocationEnrollment(allocationPath, allocationPin!, config.Deployment!.Value);
        var evaluationPath = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_EVALUATION_FILE");
        var evaluationPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_EVALUATION_SHA256");
        InstallationEvaluationEnrollment? evaluation = null;
        if (evaluationPath != null || evaluationPin != null)
        {
            if (evaluationPath == null || evaluationPin == null || path == null || config.Deployment is not { } evaluationDeployment ||
                telemetry?.OperationsWorkspace is not { } evaluationWorkspace || journal is not IInstallationEvaluationReader)
                throw new InvalidOperationException("Installation evaluation requires operations workspace, grants and durable policy evidence.");
            evaluation = new(evaluationPath, evaluationPin, evaluationDeployment, evaluationWorkspace);
        }
        var discovery = ModelDiscoveryEnrollment.Read(Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_MODEL_DISCOVERY"));
        if (discovery.Any(id => path == null || modelCatalogue?.Contains(id) != true && providers?.HasModelDiscovery(id) != true))
            throw new InvalidOperationException("Model discovery requires a registered metadata adapter and installation grants.");
        bool CanDiscover(string id) => discovery.Contains(id) && !config.DisabledProviders.Contains(id);
        if (path != null)
        {
            if (config.Deployment == null || journal == null || !identity.SupportsWorkspaceClients ||
                telemetry != null && telemetry.Deployment != config.Deployment)
                throw new InvalidOperationException("Installation grants require a deployment identity, client-bound tokens and governance evidence.");
            using var gate = InstallationGrantActivation.Hold(path, writer:false);
            InstallationGrantActivation.Read(path, config.Deployment.Value);
        }

        // A TLS-only epoch can be withdrawn after an authenticated connection was admitted.
        // Use current transport authority wherever this installation request checks its bearer.
        bool EpochCurrent() => currentEpoch?.Invoke() != false;
        CryptoEvidence CurrentTransport(HttpContext context) =>
            EpochCurrent() ? transport(context) : CryptoEvidence.Unverified;

        bool PurposeCurrent(string? operation) => operation switch
        {
            DeliveryRead => telemetry?.ObservationPolicyCurrent() != false,
            QualityRead or DriftRead => evaluation?.Current() == true && telemetry?.ObservationPolicyCurrent() == true,
            ExceptionsRead => exceptionRegistry?.Current() != false,
            TelemetryProfileRead or TelemetryProfileManage => telemetry?.ObservationPolicyCurrent() != false &&
                telemetryProfiles?.Current() != false,
            _ => true
        };

        async Task<IResult> Handle(HttpContext context, string? operation, bool lifecycle = false, string? provider = null, bool foundational = false,
            string? providerAction = null, bool discoveryReceipt = false, bool readModelQualification = false, bool maintenance = false)
        {
            context.Response.Headers.CacheControl = "no-store";
            var verifiesCustody = operation == VerifyCredentialCustody;
            var personalCapacity = operation == Finance && providerAction == "personal-capacity";
            if (personalCapacity && (context.Request.Query.Count != 0 ||
                context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true))
                return Results.BadRequest();
            var namesCredential = operation is ReadCredentials or ValidateCredentials or VerifyCredentialCustody;
            var providerRegistration = operation is ProviderRegistrationRead or ProviderRegistrationManage;
            var providerSignIn = operation is ProviderSignInRead or ProviderSignInManage;
            var engineeringRouting = operation is RoutingRead or RoutingManage;
            var engineeringExecution = operation is ExecutionRead or ExecutionManage;
            var telemetryConfiguration = operation is TelemetryProfileRead or TelemetryProfileManage;
            var providerEffect = ProviderConfigurationEffect(providerAction);
            if ((lifecycle && (ChangeOperation(operation) || EngineeringMutation(operation)) ||
                operation is ManageFunding or ValidateCredentials or VerifyCredentialCustody || providerAction != null) && context.Request.ContentLength is > 0 &&
                context.Request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode >= 400 &&
                        context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize == 0)
                        context.Response.Headers.Connection = "close";
                    return Task.CompletedTask;
                });
            var scope = operation == null ? "identity:read" : Scopes[operation];
            ApiActor? Authorize(string permission) => identity.Authorize(context.Request.Headers.Authorization,
                permission, ApiIdentityKind.User, CurrentTransport(context));
            var actor = Authorize(scope);
            if (actor == null) return Results.Unauthorized();
            if ((operation is InfrastructureRead or QueueRead or TrustRead or IncidentsRead or ProviderRegistrationRead or ProviderSignInRead or RoutingRead or ExecutionRead ||
                operation == ProviderConfigurationRead && providerAction == null) && context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                return Results.BadRequest();
            if (operation is DeliveryRead or ExceptionsRead or TelemetryProfileRead && (context.Request.Query.Count != 0 ||
                context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true))
                return Results.BadRequest();
            if (operation == DiscoverModels && (!ModelDiscoveryEnrollment.ProviderId(provider) ||
                context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true))
                return Results.BadRequest();
            if (namesCredential && provider != null && !InstalledCredentialReferences.IsDigest(provider) ||
                operation == ReadCredentials && context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                return Results.BadRequest();
            if (readModelQualification)
            {
                var query = context.Request.Query;
                if (query.Count != 1 || !query.TryGetValue("provider", out var values) || values.Count != 1 ||
                    !QualifiedGateway.Identifier(values[0]) ||
                    context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                    return Results.BadRequest();
                provider = values[0];
            }
            var after = Guid.Empty;
            var limit = 50;
            long? beforeAudit = null;
            if (operation == Audit && !foundational && context.Request.Query.Count != 0)
            {
                if (context.Request.Query.Count != 1 || !context.Request.Query.TryGetValue("before", out var cursor) ||
                    cursor.Count != 1 || !long.TryParse(cursor[0], System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var before) || before <= 0)
                    return Results.BadRequest();
                beforeAudit = before;
            }
            if (operation == Finance ? !FundingPageParameters(context.Request.Query, out after, out limit) :
                !readModelQualification && beforeAudit is null && context.Request.Query.Count != 0)
                return Results.BadRequest();
            var deployment = config.Deployment.GetValueOrDefault();
            try
            {
                if (path != null && deployment != Guid.Empty && journal != null)
                    return await Disclose();
                if (operation != null) return Results.StatusCode(403);
                var capabilities = new Capabilities(actor.PrincipalId, "user", 1, [], null);
                if (currentEpoch is null) return Results.Json(capabilities, Wire.Default.Capabilities);
                var payload = JsonSerializer.SerializeToUtf8Bytes(capabilities, Wire.Default.Capabilities);
                await BoundedResponseHandoff.WriteAsync(context, payload, () => Authorize(scope) == actor && EpochCurrent());
                return Results.Empty;
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
                InvalidOperationException or Confluxor.Persistence.PostgreSql.PostgreSqlPersistenceException))
            {
                return Results.StatusCode(503);
            }

            async Task<IResult> Disclose()
            {
                Current current;
                using (InstallationGrantActivation.Hold(path, writer:false))
                    current = InstallationGrantActivation.Read(path, deployment);
                bool CanReadPlanInputs() => current.Grants.Contains(new(actor.PrincipalId, Configuration)) &&
                    Authorize(Scopes[Configuration]) == actor;
                bool CanReadFunding() => current.Grants.Contains(new(actor.PrincipalId,Finance)) && Authorize(Scopes[Finance]) == actor;
                bool CanReadEngineering() => current.Grants.Contains(new(actor.PrincipalId, EngineeringRead)) &&
                    Authorize(Scopes[EngineeringRead]) == actor;
                bool CanReadProviders() => current.Grants.Contains(new(actor.PrincipalId, Providers)) && Authorize(Scopes[Providers]) == actor;
                bool CanManageProviderConfiguration() => CanReadEngineering() && CanReadProviders() &&
                    (providerEffect == null || current.Grants.Contains(new(actor.PrincipalId, providerEffect)) && Authorize(Scopes[providerEffect]) == actor);
                bool CanReadCredentials() => current.Grants.Contains(new(actor.PrincipalId,ReadCredentials)) &&
                    Authorize(Scopes[ReadCredentials]) == actor && CanReadProviders();
                bool CanReadRegistrations() => generations != null && journal is IProviderRegistrationChangeStore &&
                    current.Grants.Contains(new(actor.PrincipalId, ProviderRegistrationRead)) &&
                    Authorize(Scopes[ProviderRegistrationRead]) == actor;
                // The guard holds the installation owner's personal grant. No other principal can use it.
                bool CanReadSignIn() => signInGuard != null && actor.PrincipalId == deployment &&
                    current.Grants.Contains(new(actor.PrincipalId, ProviderSignInRead)) && Authorize(ProviderSignInReadScope) == actor;
                bool CanReadRouting() => generations != null && journal is IEngineeringRoutingChangeStore &&
                    current.Grants.Contains(new(actor.PrincipalId, RoutingRead)) && Authorize(RoutingReadScope) == actor;
                bool CanReadExecution() => generations != null && journal is IEngineeringExecutionChangeStore &&
                    current.Grants.Contains(new(actor.PrincipalId, ExecutionRead)) && Authorize(ExecutionReadScope) == actor;
                bool CanReadRecovery() => billing != null && journal is IRecoveryReceiptReader &&
                    Authorize("workspace:admin") == actor;
                bool CanManageTelemetry() => telemetryProfiles != null && journal is ITelemetryProfileStore &&
                    current.Grants.Contains(new(actor.PrincipalId, TelemetryProfileRead)) && Authorize(TelemetryProfileReadScope) == actor;
                bool Permits(string op) => PurposeCurrent(op) && current.Grants.Contains(new(actor.PrincipalId, op)) &&
                    (op != InfrastructureRead || infrastructure != null) &&
                    (op != QueueRead || queue != null) &&
                    (op != TelemetryProfileManage || CanManageTelemetry()) &&
                    (op is not (AllocationRead or AllocationManage) || allocations?.Current() == true && Authorize("workspace:admin") == actor) &&
                    (op != AllocationManage || current.Grants.Contains(new(actor.PrincipalId, AllocationRead)) && Authorize(AllocationReadScope) == actor) &&
                    (op != RecoveryRead || CanReadRecovery()) &&
                    (op is not (QualityRead or DriftRead) || evaluation!.Rules(op == DriftRead).Length != 0 && Authorize("workspace:admin") == actor) &&
                    (op != IncidentsRead || journal is IInstallationIncidentReader && telemetry?.ObservationPolicyCurrent() != false) &&
                    (op != ProviderConfigurationRead || CanManageProviderConfiguration()) &&
                    (op is not (ProviderRegistrationRead or ProviderRegistrationManage) || CanReadRegistrations()) &&
                    (op is not (ProviderSignInRead or ProviderSignInManage) || CanReadSignIn()) &&
                    (op is not (RoutingRead or RoutingManage) || CanReadRouting()) &&
                    (op is not (ExecutionRead or ExecutionManage) || CanReadExecution()) &&
                    (op != TeamWorkspaceApi.Grant || teamWorkspaces is IWorkspaceResponseDelivery) &&
                    (op != PlanConfiguration && !ChangeOperation(op) || CanReadPlanInputs()) && (!EngineeringMutation(op) || CanReadEngineering()) &&
                    (op != RuntimeRead || current.Grants.Contains(new(actor.PrincipalId, Observe))) &&
                    (op is not (ManageFunding or ReconcileBilling) || CanReadFunding()) && (op != ReconcileBilling || billing?.ResponseDelivery != null) && (op != DiscoverModels || CanReadProviders()) &&
                    (op is not (ReadCredentials or ValidateCredentials or VerifyCredentialCustody) || credentials != null && CanReadCredentials());
                var permits = operation == null || (!personalCapacity || actor.PrincipalId == deployment) && Permits(operation);
                var target = readModelQualification ? $"{Providers}/model-qualification/{provider}" : foundational ? "installation.governance.read/foundational-rules" : namesCredential ? $"{operation}/{provider ?? "list"}" : operation == DiscoverModels ? $"{DiscoverModels}/{provider}{(discoveryReceipt ? "/receipt" : null)}" : personalCapacity ? "installation.finance.read/personal-capacity" : operation == Finance ? FormattableString.Invariant($"{Finance}/{after:D}/{limit}") : operation ?? "session.capabilities";
                var resource = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(target)));
                if (operation == ProviderConfigurationRead && providerAction != null)
                    resource = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{ProviderConfigurationRead}/{providerAction}")));
                if (providerRegistration && providerAction != null)
                    resource = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{ProviderRegistrationManage}/{providerAction}")));
                if (providerSignIn && providerAction != null)
                    resource = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{ProviderSignInManage}/{providerAction}")));
                if (engineeringRouting && providerAction != null)
                    resource = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{RoutingManage}/{providerAction}")));
                if (engineeringExecution && providerAction != null)
                    resource = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{ExecutionManage}/{providerAction}")));
                if (lifecycle && operation == Configuration) resource = Convert.ToHexStringLower(SHA256.HashData("installation.configuration.lifecycle"u8));
                if (telemetryConfiguration && providerAction != null)
                    resource = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{TelemetryProfileManage}/{providerAction}")));
                var rule = operation switch { Observe or RuntimeRead or QueueRead or TrustRead or IncidentsRead or DeliveryRead or QualityRead or DriftRead => GovernanceRule.OperationalMonitoring, ExceptionsRead => GovernanceRule.GuardrailEligibility, TelemetryProfileRead or TelemetryProfileManage => GovernanceRule.TelemetryConfigurationAuthority, Finance or ManageFunding => GovernanceRule.FinancialAuthority, ProviderRegistrationRead or ProviderRegistrationManage => GovernanceRule.ProviderRegistrationAuthority,
                    RoutingRead or RoutingManage => GovernanceRule.EngineeringRoutingAuthority,
                    ExecutionRead or ExecutionManage => GovernanceRule.EngineeringExecutionAuthority,
                    _ => GovernanceRule.DeploymentControls };
                var decision = new GovernanceAttribution(rule,
                    permits ? GovernanceOutcome.Allowed : GovernanceOutcome.Denied, Guid.NewGuid(), actor.PrincipalId, resource,
                    current.Revision, Deployment: deployment, Adapter: namesCredential || providerSignIn ? GovernanceAdapter.Credentials : null);
                Task Record(GovernanceAttribution entry, bool allowed) => journal.RecordGovernanceDecisionAsync(entry,
                    allowed ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorityDenied, context.RequestAborted);
                async Task RecordCompleted(GovernanceAttribution entry, bool allowed)
                {
                    // The local write or the guard's answer has already completed. A disconnect can no longer undo it.
                    using var completion = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await journal.RecordGovernanceDecisionAsync(entry,
                        allowed ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorityDenied, completion.Token);
                }
                Task RecordCompletedHandoff(GovernanceAttribution disclosure) =>
                    RecordCompleted(disclosure with { Outcome = GovernanceOutcome.Resolved }, true);
                if (!personalCapacity || !permits) await Record(decision, permits);
                if (!permits)
                {
                    ManagementGovernanceHttp.AlreadyRecorded(context);
                    return Results.StatusCode(403);
                }
                if (operation is QualityRead or DriftRead)
                    return await DeliverEvaluationAsync(context, operation == DriftRead, actor.PrincipalId, evaluation!,
                        (IInstallationEvaluationReader)journal, path, deployment, current, decision,
                        () => Authorize(scope) == actor && Authorize("workspace:admin") == actor && EpochCurrent() && PurposeCurrent(operation),
                        holdRegistrationEpoch, Record, RecordCompletedHandoff);
                if (operation == IncidentsRead)
                {
                    var reader = (IInstallationIncidentReader)journal;
                    var workspace = telemetry?.OperationsWorkspace;
                    var aggregate = workspace is not { } configured
                        ? new InstallationIncidentAggregate(DateTimeOffset.UtcNow, InstallationIncidentCoverage.Unavailable, null, "", null)
                        : await reader.ReadInstallationIncidentsAsync(configured, context.RequestAborted);
                    var body = JsonSerializer.SerializeToUtf8Bytes(ProjectIncidents(aggregate), Wire.Default.IncidentPage);
                    var incidentDisclosure = decision with
                    {
                        Recipient = actor.PrincipalId,
                        ArtifactDigest = Convert.ToHexStringLower(SHA256.HashData(body))
                    };
                    await Record(incidentDisclosure with { Outcome = GovernanceOutcome.Unconfirmed }, true);
                    using (InstallationGrantActivation.Hold(path, writer:false))
                    {
                        bool CurrentGrant() => Authorize(scope) == actor && EpochCurrent() &&
                            telemetry?.ObservationPolicyCurrent() != false &&
                            InstallationGrantActivation.Read(path, deployment).Activation == current.Activation;
                        if (!CurrentGrant())
                        {
                            await Record(incidentDisclosure with { Outcome = GovernanceOutcome.Denied }, false);
                            ManagementGovernanceHttp.AlreadyRecorded(context);
                            return Results.StatusCode(403);
                        }
                        if (workspace is { } source)
                        {
                            if (!await reader.DeliverInstallationIncidentsAsync(source, aggregate, Write, context.RequestAborted))
                            {
                                await Record(incidentDisclosure with { Outcome = GovernanceOutcome.Conflict }, false);
                                ManagementGovernanceHttp.AlreadyRecorded(context);
                                return Results.Conflict();
                            }
                        }
                        else await Write(() => true, context.RequestAborted);

                        Task Write(Func<bool> sourceCurrent, CancellationToken token) =>
                            BoundedResponseHandoff.WriteAsync(context, body, () => CurrentGrant() && sourceCurrent(), token);
                    }
                    await RecordCompletedHandoff(incidentDisclosure);
                    return Results.Empty;
                }
                PlanResponse? plan = null;
                if (operation == PlanConfiguration)
                {
                    var validation = await ReadPlan(context.Request, config, context.RequestAborted);
                    if (validation.Plan is null)
                    {
                        await Record(decision with { Outcome = validation.Status == 409 ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied }, false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.StatusCode(validation.Status);
                    }
                    plan = validation.Plan;
                }
                PersonalCapacityPage? capacity = null;
                if (personalCapacity)
                {
                    if (journal is not IPersonalCapacityReader reader) return Results.StatusCode(503);
                    capacity = await reader.ReadPersonalCapacityAsync(deployment, actor.PrincipalId, context.RequestAborted);
                    await Record(decision with { Outcome = capacity is null ? GovernanceOutcome.Denied : GovernanceOutcome.Allowed },
                        capacity is not null);
                    if (capacity is null)
                    {
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.StatusCode(403);
                    }
                }
                else if (operation == Finance && journal is not IGlobalFundingReader)
                    return Results.StatusCode(503);
                RecentDecisions? audit = null;
                if (operation == Audit && !foundational)
                {
                    if (journal is not IInstallationAuditReader reader) return Results.StatusCode(503);
                    if (beforeAudit is not null && reader is not IInstallationAuditTimelineReader) return Results.StatusCode(503);
                    IReadOnlyList<InstallationAuditEvent> records;
                    string? next = null;
                    if (reader is IInstallationAuditTimelineReader timeline)
                    {
                        var page = await timeline.ReadInstallationTimelineAsync(deployment, beforeAudit, context.RequestAborted);
                        records = page.Rows;
                        next = page.NextBefore?.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else
                        records = await reader.ReadInstallationAuditAsync(deployment, 101, context.RequestAborted);
                    audit = new(records.Take(100).Select(row => new Decision(row.Request, row.Rule.ToString(), row.Outcome.ToString(),
                        row.ObservedAtUtc, row.PolicyDigest, row.ArtifactDigest)).ToArray(), records.Count > 100, "retained-operational-events", next);
                }
                var status = 200;
                byte[]? lifecyclePayload = null;
                // The same shared provider epoch remains held through final grant and identity checks and body handoff.
                // Parsing a validation request cannot reserve that credential authority while a client is still sending bytes.
                CredentialCheck? check = null;
                InstalledCredentialReferences.View? verifiedCustody = null;
                ModelDiscoveryEnrollment.Observation? modelObservation = null;
                QualifiedGateway? qualificationRoute = null;
                bool selectedQualificationCurrent = false;
                if (readModelQualification)
                {
                    qualificationRoute = qualifiedRoute?.Invoke(provider!);
                    if (qualificationRoute is null || qualificationRoute.Route.ProviderId != provider)
                    {
                        await Record(decision with { Outcome = GovernanceOutcome.Denied }, false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.NotFound();
                    }
                    var at = qualificationRoute.Clock.GetUtcNow();
                    selectedQualificationCurrent = qualificationRoute.ModelQualificationCurrent;
                    var qualification = new ProviderModelQualification(1, qualificationRoute.Route.ProviderId,
                        qualificationRoute.Route.Model, qualificationRoute.Evidence.ModelRevision,
                        qualificationRoute.InstallationCatalogueQualification ? "personal-installed-subscription-catalogue-v1" :
                            qualificationRoute.RequiresIndependentReview ? "independent-review" : "signed-route",
                        selectedQualificationCurrent ? "current" : "unavailable", at, qualificationRoute.StatusExpiresAt);
                    lifecyclePayload = JsonSerializer.SerializeToUtf8Bytes(qualification, Wire.Default.ProviderModelQualification);
                }
                if (operation is ValidateCredentials or VerifyCredentialCustody)
                {
                    check = await ReadCredentialCheck(context, verifiesCustody ? "validate-custody" : "validate-selection");
                    if (check == null)
                    {
                        await Record(decision with {Outcome=GovernanceOutcome.Denied},false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.BadRequest();
                    }
                    decision = decision with { Request = check.Operation, ArtifactDigest = verifiesCustody ?
                        PinnedProviderEvidence.Digest(Encoding.UTF8.GetBytes($"{target}/{check.Action}/{check.ExpectedVersion:D}/{check.ExpectedReceipt}")) :
                        decision.ArtifactDigest };
                }
                using var credentialEpoch = namesCredential ? credentials!.TryHold() : null;
                if (namesCredential)
                {
                    if (credentialEpoch == null)
                    {
                        await Record(decision with { Outcome=GovernanceOutcome.Unavailable },false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.StatusCode(503);
                    }
                    using var readLease = InstallationGrantActivation.Hold(path, writer:false);
                    if (!CanReadCredentials() || Authorize(scope) != actor || !credentials!.Current ||
                        InstallationGrantActivation.Read(path,deployment).Activation != current.Activation)
                    {
                        await Record(decision with {Outcome=GovernanceOutcome.Denied},false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.StatusCode(403);
                    }
                    if (provider == null)
                        lifecyclePayload = JsonSerializer.SerializeToUtf8Bytes(credentials.List(),CredentialWire.Default.Page);
                    else if (credentials.Find(provider) is not {} selected)
                    {
                        await Record(decision with {Outcome=GovernanceOutcome.Denied},false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.NotFound();
                    }
                    else if (check == null)
                        lifecyclePayload = JsonSerializer.SerializeToUtf8Bytes(selected,CredentialWire.Default.View);
                    else if (selected.Version != check.ExpectedVersion || selected.Receipt != check.ExpectedReceipt)
                    {
                        await Record(decision with {Outcome=GovernanceOutcome.Conflict},false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.Conflict();
                    }
                    else if (verifiesCustody)
                    {
                        await Record(decision with { Outcome = GovernanceOutcome.Unconfirmed }, true);
                        if (!CanReadCredentials() || Authorize(scope) != actor ||
                            InstallationGrantActivation.Read(path, deployment).Activation != current.Activation)
                        {
                            await Record(decision with { Outcome = GovernanceOutcome.Denied }, false);
                            ManagementGovernanceHttp.AlreadyRecorded(context);
                            return Results.StatusCode(403);
                        }
                        if (!credentials.VerifyCurrentCustody(selected))
                        {
                            await Record(decision with { Outcome = GovernanceOutcome.Unavailable }, false);
                            ManagementGovernanceHttp.AlreadyRecorded(context);
                            return Results.StatusCode(503);
                        }
                        verifiedCustody = selected;
                        lifecyclePayload = JsonSerializer.SerializeToUtf8Bytes(new CredentialResult(check.Operation, selected.Reference,
                            selected.Version, selected.Receipt, "custody-verified", "unknown"), CredentialWire.Default.CredentialResult);
                    }
                    else
                        lifecyclePayload = JsonSerializer.SerializeToUtf8Bytes(new CredentialResult(check.Operation,selected.Reference,
                            selected.Version,selected.Receipt,"selection-validated"),CredentialWire.Default.CredentialResult);
                }
                if (operation == DiscoverModels)
                {
                    bool Recipient() => CanDiscover(provider!) && CanReadProviders() && Authorize(scope) == actor &&
                        InstallationGrantActivation.Read(path, deployment).Activation == current.Activation;
                    using var lease = InstallationGrantActivation.Hold(path, writer:false);
                    if (!Recipient() || !CanDiscover(provider!))
                    {
                        await Record(decision with { Outcome = GovernanceOutcome.Denied }, false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.StatusCode(403);
                    }
                    await Record(decision with { Outcome = GovernanceOutcome.Unconfirmed }, true);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                    deadline.CancelAfter(TimeSpan.FromSeconds(12));
                    if (!Recipient())
                    {
                        await Record(decision with { Outcome = GovernanceOutcome.Denied }, false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.StatusCode(403);
                    }
                    try
                    {
                        if (modelCatalogue?.Contains(provider!) == true)
                            modelObservation = modelCatalogue.Observe(provider!);
                        else
                        {
                            var page = await providers!.DiscoverModelsAsync(provider!, 64, Recipient, deadline.Token);
                            var visible = ModelDiscoveryEnrollment.PublicPage(provider!, page);
                            var observed = TimeProvider.System.GetUtcNow();
                            modelObservation = new(visible, "registered-adapter", observed, null, null,
                                () => TimeProvider.System.GetUtcNow() < observed.AddSeconds(12));
                        }
                        await Record(decision with { Outcome = GovernanceOutcome.Resolved }, true);
                        lifecyclePayload = discoveryReceipt ?
                            JsonSerializer.SerializeToUtf8Bytes(modelObservation.Receipt(deployment), Wire.Default.VersionedDiscovery) :
                            JsonSerializer.SerializeToUtf8Bytes(modelObservation.Page, Wire.Default.DiscoveredModels);
                    }
                    catch (ModelDiscoveryBusyException)
                    {
                        await Record(decision with { Outcome = GovernanceOutcome.Conflict }, false);
                        return Results.StatusCode(409);
                    }
                    catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
                    {
                        return Results.StatusCode(503);
                    }
                    catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                    {
                        // An interrupted adapter can already have sent its request. Retain the uncertain intent.
                        return Results.StatusCode(503);
                    }
                }
                if (providerSignIn)
                {
                    var signIn = await ProviderSignInLifecycle(context, providerAction, signInGuard!, decision, Record, RecordCompleted,
                        () => Authorize(scope) == actor && CanReadSignIn() && EpochCurrent() &&
                            InstallationGrantActivation.Read(path, deployment).Activation == current.Activation,
                        () => InstallationGrantActivation.Hold(path, writer:false));
                    if (signIn.Payload is null)
                    {
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.StatusCode(signIn.Status);
                    }
                    lifecyclePayload = signIn.Payload;
                    if (signIn.Operation is { } requested) decision = decision with { Request = requested };
                }
                if (lifecycle || operation is ManageFunding or ProviderConfigurationRead || providerRegistration || engineeringRouting || engineeringExecution || telemetryConfiguration)
                {
                    bool Current()
                    {
                        var receipt = InstallationGrantActivation.Read(path, deployment);
                        return receipt.Activation == current.Activation && receipt.Revision == current.Revision &&
                            Authorize(scope) == actor && (!ChangeOperation(operation) || CanReadPlanInputs()) &&
                            (!EngineeringMutation(operation) || CanReadEngineering()) && (operation != ManageFunding || CanReadFunding()) &&
                            (operation != ProviderConfigurationRead || CanManageProviderConfiguration()) &&
                            (!providerRegistration || CanReadRegistrations()) && (!engineeringRouting || CanReadRouting()) &&
                            (!engineeringExecution || CanReadExecution()) && (operation != TelemetryProfileManage || CanManageTelemetry()) && PurposeCurrent(operation);
                    }
                    var activeGrant = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                        $"installation-grant-activation-v1\n{current.Activation:D}\n{current.Revision}")));
                    if (maintenance)
                        (status, lifecyclePayload) = await BuildMaintenanceLifecycle(context, deployment, actor.PrincipalId, config,
                            journal as IBuildMaintenanceStore, Current, () => InstallationGrantActivation.Hold(path, writer:false));
                    else if (telemetryConfiguration || engineeringExecution || engineeringRouting || providerRegistration ||
                        operation is ProviderConfigurationRead or EngineeringRead || EngineeringMutation(operation))
                    {
                        var generation = telemetryConfiguration
                            ? await TelemetryProfileLifecycle(context,providerAction,deployment,actor.PrincipalId,activeGrant,telemetry,telemetryProfiles,
                                journal as ITelemetryProfileStore,Current,() => InstallationGrantActivation.Hold(path,writer:false),holdRegistrationEpoch)
                            : engineeringExecution
                            ? await EngineeringExecutionLifecycle(context,providerAction,deployment,actor.PrincipalId,activeGrant,generations,
                                journal as IEngineeringExecutionChangeStore,Current,() => InstallationGrantActivation.Hold(path,writer:false), holdRegistrationEpoch, ready)
                            : engineeringRouting
                            ? await EngineeringRoutingLifecycle(context,providerAction,deployment,actor.PrincipalId,activeGrant,generations,
                                journal as IEngineeringRoutingChangeStore,Current,() => InstallationGrantActivation.Hold(path,writer:false), holdRegistrationEpoch)
                            : providerRegistration
                            ? await ProviderRegistrationLifecycle(context,providerAction,deployment,actor.PrincipalId,activeGrant,generations,
                                journal as IProviderRegistrationChangeStore,Current,() => InstallationGrantActivation.Hold(path,writer:false), holdRegistrationEpoch)
                            : operation == ProviderConfigurationRead && providerAction == "input-limits"
                            ? await ProviderInputLimitsLifecycle(context, HttpMethods.IsPost(context.Request.Method), deployment, actor.PrincipalId,
                                activeGrant, providers, qualifiedRoute, journal as ISubscriptionInputLimitConfiguration,
                                () => Current() && infrastructure?.Current() != false && generations?.CurrentFiles() != false,
                                () => InstallationGrantActivation.Hold(path,writer:false))
                            : operation == ProviderConfigurationRead
                            ? await ProviderConfigurationLifecycle(context,providerAction,deployment,actor.PrincipalId,activeGrant,config,generations,
                                journal as IEngineeringGenerationStore,Current,() => InstallationGrantActivation.Hold(path,writer:false))
                            : await GenerationLifecycle(context,operation!,deployment,actor.PrincipalId,activeGrant,generations,
                                journal as IEngineeringGenerationStore,Current,() => InstallationGrantActivation.Hold(path,writer:false));
                        (status, lifecyclePayload) = (generation.Status, generation.Payload);
                        if (generation.Operation is { } operationId)
                            decision = decision with
                            {
                                Request = operationId,
                                ArtifactDigest = generation.RefusedCommandDigest ?? decision.ArtifactDigest,
                                PolicyDigest = generation.RefusedCommandDigest is null ? decision.PolicyDigest : activeGrant
                            };
                    }
                    else
                        (status, lifecyclePayload) = operation == ManageFunding
                            ? await FundingChange(context,fundingManaged,journal as IGlobalFundingCeilings,
                                deployment,actor.PrincipalId,activeGrant,Current,() => InstallationGrantActivation.Hold(path,writer:false))
                            : await Lifecycle(context,operation,actor.PrincipalId,activeGrant,config,
                                journal as IInstallationStopPolicyStore,Current,() => InstallationGrantActivation.Hold(path,writer:false));
                    if (lifecyclePayload == null)
                    {
                        await Record(decision with { Outcome = status == 409 ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied },false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.StatusCode(status);
                    }
                }
                if (operation == InfrastructureRead && !infrastructure!.Current())
                {
                    await Record(decision with { Outcome = GovernanceOutcome.Conflict },false);
                    ManagementGovernanceHttp.AlreadyRecorded(context);
                    return Results.Conflict();
                }
                var payload = lifecyclePayload ?? (operation switch
                {
                    Audit when foundational => JsonSerializer.SerializeToUtf8Bytes(new FoundationalRules(GuardrailExceptionApi.PolicyVersion,
                        GuardrailExceptionApi.FoundationalRules()), Wire.Default.FoundationalRules),
                    Audit => JsonSerializer.SerializeToUtf8Bytes(audit!, Wire.Default.RecentDecisions),
                    Finance when personalCapacity => JsonSerializer.SerializeToUtf8Bytes(capacity!, Wire.Default.PersonalCapacityPage),
                    Finance => JsonSerializer.SerializeToUtf8Bytes(await FundingProjection((IGlobalFundingReader)journal, after, limit, fundingManaged, deployment, context.RequestAborted), Wire.Default.FundingPage),
                    DeliveryRead => JsonSerializer.SerializeToUtf8Bytes(await DeliveryObservation(telemetry, context.RequestAborted),
                        PurposeBoundWire.Default.DeliveryPage),
                    ExceptionsRead => JsonSerializer.SerializeToUtf8Bytes(
                        new StockExceptionPage(1, "installation", exceptionRegistry is null ? "stock" : "pinned-stock",
                            exceptionRegistry?.EligibleCount ?? 0), PurposeBoundWire.Default.StockExceptionPage),
                    InfrastructureRead => JsonSerializer.SerializeToUtf8Bytes(infrastructure!.Read(), InfrastructureWire.Default.Inventory),
                    QueueRead => JsonSerializer.SerializeToUtf8Bytes(queue!.Observe(), Wire.Default.QueueObservation),
                    TrustRead => JsonSerializer.SerializeToUtf8Bytes(ProjectTrust(identity, context, transport(context), telemetry), Wire.Default.TrustPage),
                    RuntimeRead => JsonSerializer.SerializeToUtf8Bytes(ProjectRuntime(telemetry), Wire.Default.RuntimePage),
                    Observe => JsonSerializer.SerializeToUtf8Bytes(new Telemetry(DateTimeOffset.UtcNow, await ready(context.RequestAborted), telemetry?.Read() is {} sample
                        ? new(sample.ObservedAt, sample.ResidentBytes, sample.ProcessCpuCores, sample.ReadyWorkers, sample.BusyWorkers, sample.DatabaseHealth)
                        : null), Wire.Default.Telemetry),
                    Providers => JsonSerializer.SerializeToUtf8Bytes(new ProviderList((providers?.ListRegistered() ?? [])
                        .Select(r => new Provider(r.Capabilities.ProviderId, r.Enabled && !config.DisabledProviders.Contains(r.Capabilities.ProviderId),
                            model(r.Capabilities.ProviderId), r.Capabilities.ModelDiscovery.ToString(), r.Capabilities.Funding.ToString(),
                            r.Capabilities.InferenceLocation.ToString(), CanDiscover(r.Capabilities.ProviderId),
                            CanDiscover(r.Capabilities.ProviderId) ? 1 : null,
                            qualifiedRoute?.Invoke(r.Capabilities.ProviderId) is null ? null : true)).OrderBy(r => r.Id, StringComparer.Ordinal).ToArray()), Wire.Default.ProviderList),
                    PlanConfiguration => JsonSerializer.SerializeToUtf8Bytes(plan!, Wire.Default.PlanResponse),
                    Configuration => JsonSerializer.SerializeToUtf8Bytes(new StopPolicy("deployment", config.PolicyDigest(), config.AdmissionEnabled,
                        config.DispatchEnabled, config.PublicationEnabled, config.DisabledProviders, true), Wire.Default.StopPolicy),
                    _ => JsonSerializer.SerializeToUtf8Bytes(new Capabilities(actor.PrincipalId, "user", 1, Scopes.Keys.Where(op =>
                        (op != ManageFunding || fundingManaged) && Permits(op) && Authorize(Scopes[op]) == actor).Select(op => new Grant(op, "installation",
                        op == TeamWorkspaceApi.Grant ? TeamWorkspaceApi.GrantRevision(current) : current.Revision)).ToArray(), null),
                        Wire.Default.Capabilities)
                });
                var disclosure = decision with { ArtifactDigest = Convert.ToHexStringLower(SHA256.HashData(payload)) };
                await Record(disclosure with { Outcome = GovernanceOutcome.Unconfirmed }, true);
                using (InstallationGrantActivation.Hold(path, writer:false))
                {
                    IDisposable? lease;
                    try { lease = operation is DeliveryRead or ExceptionsRead or TelemetryProfileRead or TelemetryProfileManage ? holdRegistrationEpoch?.Invoke() : null; }
                    catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
                    {
                        await Record(disclosure with { Outcome = GovernanceOutcome.Unavailable }, false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.StatusCode(503);
                    }
                    using var epochLease = lease;
                    bool CurrentRecipient() => Authorize(scope) == actor && PurposeCurrent(operation) &&
                        (operation != InfrastructureRead || infrastructure!.Current()) &&
                        (operation != ManageFunding || CanReadFunding()) &&
                        (operation != DiscoverModels || CanReadProviders() && CanDiscover(provider!) && modelObservation?.Current() == true) &&
                        (!readModelQualification || ReferenceEquals(qualificationRoute, qualifiedRoute?.Invoke(provider!)) &&
                            qualificationRoute!.ModelQualificationCurrent == selectedQualificationCurrent) &&
                        (operation != ProviderConfigurationRead || CanManageProviderConfiguration() && generations?.CurrentFiles() != false) &&
                        (!providerRegistration || CanReadRegistrations() && generations?.CurrentFiles() == true) &&
                        (!providerSignIn || CanReadSignIn()) &&
                        (!engineeringRouting || CanReadRouting() && generations?.CurrentFiles() == true) &&
                        (!engineeringExecution || CanReadExecution() && generations?.CurrentFiles() == true) &&
                        (operation != TelemetryProfileManage || CanManageTelemetry()) &&
                        (!namesCredential || CanReadCredentials() && credentials!.Current &&
                            (verifiedCustody == null || credentials.VerifyCurrentCustody(verifiedCustody))) &&
                        (!EngineeringMutation(operation) || CanReadEngineering()) &&
                        (operation != PlanConfiguration && !ChangeOperation(operation) || CanReadPlanInputs()) &&
                        InstallationGrantActivation.Read(path, deployment).Activation == current.Activation && EpochCurrent();
                    if (!CurrentRecipient())
                    {
                        await Record(disclosure with { Outcome = GovernanceOutcome.Denied }, false);
                        ManagementGovernanceHttp.AlreadyRecorded(context);
                        return Results.StatusCode(403);
                    }
                    context.Response.StatusCode = status;
                    await BoundedResponseHandoff.WriteAsync(context,payload,CurrentRecipient,
                        maximumDuration:TimeSpan.FromSeconds(5));
                }
                await RecordCompletedHandoff(disclosure);
                return Results.Empty;
            }
        }

        if (allocations != null)
            MapFundingAllocations(app, identity, CurrentTransport, config.Deployment!.Value, path!, allocations,
                (IFundingAllocations)journal!, (IWorkspaceResponseDelivery)journal!, journal!, holdRegistrationEpoch);
        if (path != null && config.Deployment is {} teamDeployment && teamWorkspaces != null)
            TeamWorkspaceApi.Map(app, teamWorkspaces, identity, path, teamDeployment, CurrentTransport);
        if (path != null && billing?.ResponseDelivery is {} billingDelivery && journal != null && config.Deployment is {} billingDeployment)
            MapBilling(app, identity, CurrentTransport, journal, path, billingDeployment, billing, billingDelivery);
        if (path != null && billing != null && journal is IRecoveryReceiptReader recovery && config.Deployment is {} recoveryDeployment)
            MapRecoveryReceipts(app, identity, CurrentTransport, journal, recovery, path, recoveryDeployment, holdRegistrationEpoch);
        app.MapGet("/api/v1/platform/configuration/lifecycle", (Func<HttpContext,Task<IResult>>)(c => Handle(c,Configuration,true)));
        app.MapGet("/api/v1/platform/configuration/maintenance", (Func<HttpContext,Task<IResult>>)(c => Handle(c,Configuration,true,maintenance:true)));
        app.MapPost("/api/v1/platform/configuration/maintenance", (Func<HttpContext,Task<IResult>>)(c => Handle(c,Activate,true,maintenance:true)));
        app.MapPost("/api/v1/platform/configuration/stage", (Func<HttpContext,Task<IResult>>)(c => Handle(c,Stage,true)));
        app.MapPost("/api/v1/platform/configuration/activate", (Func<HttpContext,Task<IResult>>)(c => Handle(c,Activate,true)));
        app.MapPost("/api/v1/platform/configuration/rollback", (Func<HttpContext,Task<IResult>>)(c => Handle(c,Rollback,true)));
        app.MapGet(ExecutionPath, (Func<HttpContext, Task<IResult>>)(c => Handle(c, ExecutionRead)));
        foreach (var effect in new[] { "declare", "activate" })
            app.MapPost(ExecutionPath + "/" + effect, (Func<HttpContext, Task<IResult>>)
                (context => Handle(context, ExecutionManage, providerAction: effect)));
        app.MapGet(RoutingPath, (Func<HttpContext, Task<IResult>>)(c => Handle(c, RoutingRead)));
        foreach (var effect in new[] { "declare", "activate" })
            app.MapPost(RoutingPath + "/" + effect, (Func<HttpContext, Task<IResult>>)
                (context => Handle(context, RoutingManage, providerAction: effect)));
        app.MapGet(ProviderRegistrationPath, (Func<HttpContext, Task<IResult>>)(c => Handle(c, ProviderRegistrationRead)));
        foreach (var effect in new[] { "declare", "activate" })
            app.MapPost(ProviderRegistrationPath + "/" + effect, (Func<HttpContext, Task<IResult>>)
                (context => Handle(context, ProviderRegistrationManage, providerAction: effect)));
        if (signInGuard != null)
        {
            app.MapGet(ProviderSignInPath, (Func<HttpContext, Task<IResult>>)(c => Handle(c, ProviderSignInRead)));
            foreach (var effect in new[] { "start", "confirm", "cancel", "sign-out" })
                app.MapPost(ProviderSignInPath + "/" + effect, (Func<HttpContext, Task<IResult>>)
                    (context => Handle(context, ProviderSignInManage, providerAction: effect)));
        }
        app.MapGet(ProviderConfigurationPath, (Func<HttpContext, Task<IResult>>)(c => Handle(c, ProviderConfigurationRead)));
        app.MapMethods(ProviderConfigurationPath + "/input-limits", [HttpMethods.Get, HttpMethods.Post],
            (Func<HttpContext, Task<IResult>>)(c => Handle(c, ProviderConfigurationRead, providerAction: "input-limits")));
        foreach (var action in new[] { "plan", "stage", "activate", "rollback" })
            app.MapPost(ProviderConfigurationPath + "/" + action, (Func<HttpContext, Task<IResult>>)
                (c => Handle(c, ProviderConfigurationRead, providerAction: action)));
        app.MapGet("/api/v1/platform/engineering/generations", (Func<HttpContext, Task<IResult>>)(c => Handle(c,EngineeringRead,true)));
        app.MapPost("/api/v1/platform/engineering/stage", (Func<HttpContext, Task<IResult>>)(c => Handle(c,EngineeringStage,true)));
        app.MapPost("/api/v1/platform/engineering/activate", (Func<HttpContext, Task<IResult>>)(c => Handle(c,EngineeringActivate,true)));
        app.MapPost("/api/v1/platform/engineering/rollback", (Func<HttpContext, Task<IResult>>)(c => Handle(c,EngineeringRollback,true)));
        app.MapGet("/api/v1/session/capabilities", (Func<HttpContext, Task<IResult>>)(c => Handle(c, null)));
        app.MapGet("/api/v1/platform/infrastructure", (Func<HttpContext, Task<IResult>>)(c => Handle(c, InfrastructureRead)));
        app.MapGet("/api/v1/platform/trust", (Func<HttpContext, Task<IResult>>)(c => Handle(c, TrustRead)));
        app.MapGet("/api/v1/platform/queue", (Func<HttpContext, Task<IResult>>)(c => Handle(c, QueueRead)));
        app.MapGet(EvaluationPath + "quality", (Func<HttpContext, Task<IResult>>)(c => Handle(c, QualityRead)));
        app.MapGet(EvaluationPath + "drift", (Func<HttpContext, Task<IResult>>)(c => Handle(c, DriftRead)));
        app.MapGet(IncidentsPath, (Func<HttpContext, Task<IResult>>)(c => Handle(c, IncidentsRead)));
        app.MapGet("/api/v1/platform/runtime", (Func<HttpContext, Task<IResult>>)(c => Handle(c, RuntimeRead)));
        app.MapGet("/api/v1/platform/observability", (Func<HttpContext, Task<IResult>>)(c => Handle(c, Observe)));
        app.MapPost("/api/v1/platform/providers/{provider}/models", (Func<HttpContext, Task<IResult>>)
            (context => Handle(context, DiscoverModels, provider: context.Request.RouteValues["provider"] as string)));
        app.MapPost("/api/v1/platform/providers/{provider}/models/receipt", (Func<HttpContext, Task<IResult>>)
            (context => Handle(context, DiscoverModels, provider: context.Request.RouteValues["provider"] as string, discoveryReceipt: true)));
        const string referenceRoute = "/api/v1/platform/credential-references";
        app.MapGet(referenceRoute,(Func<HttpContext,Task<IResult>>)(c=>Handle(c,ReadCredentials)));
        app.MapGet(referenceRoute+"/{reference}",(Func<HttpContext,string,Task<IResult>>)((c,reference)=>Handle(c,ReadCredentials,provider:reference)));
        app.MapPost(referenceRoute+"/{reference}/operations",(Func<HttpContext,string,Task<IResult>>)((c,reference)=>Handle(c,ValidateCredentials,provider:reference)));
        app.MapPost(referenceRoute+"/{reference}/custody-verification",(Func<HttpContext,string,Task<IResult>>)
            ((c,reference)=>Handle(c,VerifyCredentialCustody,provider:reference)));
        app.MapGet("/api/v1/platform/providers", (Func<HttpContext, Task<IResult>>)(c => Handle(c, Providers)));
        app.MapGet("/api/v1/platform/providers/model-qualification", (Func<HttpContext, Task<IResult>>)
            (c => Handle(c, Providers, readModelQualification: true)));
        app.MapGet(TelemetryProfilePath, (Func<HttpContext, Task<IResult>>)(c => Handle(c, TelemetryProfileRead)));
        foreach (var effect in new[] { "stage", "activate", "rollback" })
            app.MapPost(TelemetryProfilePath + "/" + effect, (Func<HttpContext, Task<IResult>>)
                (context => Handle(context, TelemetryProfileManage, providerAction: effect)));
        app.MapGet(DeliveryPath, (Func<HttpContext, Task<IResult>>)(c => Handle(c, DeliveryRead)));
        app.MapGet("/api/v1/platform/observability/health", (Func<HttpContext, Task<IResult>>)(c => Handle(c, Observe)));
        app.MapGet("/api/v1/platform/observability/security", (Func<HttpContext, Task<IResult>>)(c => Handle(c, TrustRead)));
        app.MapGet("/api/v1/platform/observability/financial", (Func<HttpContext, Task<IResult>>)(c => Handle(c, Finance)));
        app.MapGet("/api/v1/platform/governance/decisions", (Func<HttpContext, Task<IResult>>)(c => Handle(c, Audit)));
        app.MapGet("/api/v1/platform/governance/exceptions", (Func<HttpContext, Task<IResult>>)(c => Handle(c, ExceptionsRead)));
        app.MapGet("/api/v1/platform/governance/rules", (Func<HttpContext, Task<IResult>>)(c => Handle(c, Audit, foundational: true)));
        app.MapGet("/api/v1/platform/governance", (Func<HttpContext, Task<IResult>>)(c => Handle(c, Audit)));
        app.MapPost("/api/v1/platform/finance/ceiling", (Func<HttpContext,Task<IResult>>)(c => Handle(c,ManageFunding)));
        app.MapGet("/api/v1/platform/finance/personal-capacity",
            (Func<HttpContext, Task<IResult>>)(c => Handle(c, Finance, providerAction: "personal-capacity")));
        app.MapGet("/api/v1/platform/finance", (Func<HttpContext, Task<IResult>>)(c => Handle(c, Finance)));
        app.MapPost("/api/v1/platform/configuration/plan", (Func<HttpContext, Task<IResult>>)(c => Handle(c, PlanConfiguration)));
        app.MapGet("/api/v1/platform/configuration", (Func<HttpContext, Task<IResult>>)(c => Handle(c, Configuration)));
    }
}
