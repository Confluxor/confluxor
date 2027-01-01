using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Inference;

namespace Confluxor.Worker.Management;

public enum BedrockReadinessAccessStatus
{
    Ok = 200,
    Unauthorized = 401,
    Forbidden = 403,
    NotFound = 404,
    ServiceUnavailable = 503
}

/// <summary>Exact binding tuple for invalidating persisted Bedrock readiness snapshots.</summary>
public sealed record BedrockSnapshotBinding(
    string CredentialVersion,
    string Route,
    string AccountId,
    string Region,
    string Endpoint = "",
    string Protocol = NativeInferenceRoute.Converse,
    string RouteFingerprint = "",
    TimeSpan? MaxCallDuration = null);

/// <summary>Thread-safe, in-process persisted snapshot store projecting Bedrock readiness into #47 without outbound calls.</summary>
public sealed class BedrockPersistedReadinessStore : IProviderPersistedReadinessSource
{
    private static readonly TimeSpan DefaultSenderDeadlineWindow = TimeSpan.FromSeconds(PersonalBuildLimits.Compatibility.ExecutionSeconds);
    private sealed record StoredSnapshot(BedrockSnapshotBinding Binding, IReadOnlyList<PersistedProviderCheck> Checks);

    private readonly Func<string, BedrockSnapshotBinding?> currentBindingResolver;
    private readonly TimeSpan? configuredMaxCallDuration;
    private readonly ConcurrentDictionary<(Guid WorkspaceId, string ProviderId), StoredSnapshot> snapshots = new();

    public BedrockPersistedReadinessStore(
        Func<string, BedrockSnapshotBinding?> currentBindingResolver,
        TimeSpan? senderRefusalMargin = null)
    {
        ArgumentNullException.ThrowIfNull(currentBindingResolver);
        this.currentBindingResolver = currentBindingResolver;
        if (senderRefusalMargin is { } margin && margin < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(senderRefusalMargin), "Sender refusal margin cannot be negative.");
        this.configuredMaxCallDuration = senderRefusalMargin;
    }

    public void Record(string providerId, BedrockSnapshotBinding binding, BedrockReadinessReport report) =>
        Record(Guid.Empty, providerId, binding, report);

    public void Record(Guid workspaceId, string providerId, BedrockSnapshotBinding binding, BedrockReadinessReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(report);

        var current = currentBindingResolver(providerId);
        if (current is null || !Equals(binding, current))
            return;

        var routeDuration = binding.MaxCallDuration ?? configuredMaxCallDuration;
        if (routeDuration is { } checkDuration && checkDuration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(binding), "Route maxCallDuration cannot be negative.");

        bool qualificationExceedsSts = report.StsExpiresAtUtc is { } stsExp &&
            report.QualificationExpiresAtUtc is { } qualExp &&
            qualExp > stsExp;

        DateTimeOffset? lastUsableAtUtc;
        if ((report.StsExpiresAtUtc is null && report.QualificationExpiresAtUtc is not null) ||
            (report.RemainingSessionTtl is null && report.ExpiresAtUtc is null))
        {
            lastUsableAtUtc = null;
        }
        else if (report.EffectiveExpiresAtUtc is { } effectiveExpiry)
        {
            var cappedEffective = effectiveExpiry;
            if (report.StsExpiresAtUtc is { } sts && sts < cappedEffective)
                cappedEffective = sts;
            if (report.QualificationExpiresAtUtc is { } qual && qual < cappedEffective)
                cappedEffective = qual;
            var duration = routeDuration ?? DefaultSenderDeadlineWindow;
            var fromEffective = cappedEffective - duration;
            lastUsableAtUtc = report.ExpiresAtUtc is { } reportExp && reportExp < fromEffective
                ? reportExp
                : fromEffective;
        }
        else if (report.RemainingSessionTtl is { } ttl)
        {
            if (routeDuration is { } duration)
            {
                var fromDuration = report.EvaluatedAtUtc + ttl - duration;
                lastUsableAtUtc = report.ExpiresAtUtc is { } reportExp && reportExp < fromDuration
                    ? reportExp
                    : fromDuration;
            }
            else
            {
                lastUsableAtUtc = report.ExpiresAtUtc ?? (report.EvaluatedAtUtc + ttl - DefaultSenderDeadlineWindow);
            }
        }
        else
        {
            lastUsableAtUtc = report.ExpiresAtUtc;
        }

        var checks = new List<PersistedProviderCheck>();

        bool hasCustodyConfigInvalid = qualificationExceedsSts ||
            report.ObsoleteCounterConfigDetected ||
            report.Findings.Any(f => f.Code is
                BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration or
                BedrockReadinessFailureCode.ReconcilerKeySharesPermitAuthority or
                BedrockReadinessFailureCode.CustodyTrustSeparationInvalid or
                BedrockReadinessFailureCode.ReconcilerCustodyInvalid or
                BedrockReadinessFailureCode.UnsafeCustodyPermissions or
                BedrockReadinessFailureCode.AccountMismatch or
                BedrockReadinessFailureCode.RegionMismatch or
                BedrockReadinessFailureCode.UnsupportedRegionPartition);

        bool hasSessionRevokedOrDenied = report.SessionState == BedrockSessionState.RevokedOrDenied ||
            report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.SessionRevokedOrDenied);

        bool hasSessionExpired = report.SessionState == BedrockSessionState.Expired ||
            report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.SessionExpired);

        bool hasSenderMissingOrDenied = report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.SenderRoleMissingOrDenied);
        bool hasStsUpstreamUnavailable = report.Findings.Any(f =>
            f.Code == BedrockReadinessFailureCode.UpstreamVerificationUnavailable &&
            string.Equals(f.Component, "sts", StringComparison.Ordinal));

        if (hasCustodyConfigInvalid)
        {
            checks.Add(new("credential-custody", ProviderReadinessApi.Unavailable, "custody-configuration-invalid",
                report.EvaluatedAtUtc, lastUsableAtUtc));
        }
        else if (hasSessionRevokedOrDenied || hasSenderMissingOrDenied || hasStsUpstreamUnavailable)
        {
            checks.Add(new("credential-custody", ProviderReadinessApi.Unavailable, "custody-check-failed",
                report.EvaluatedAtUtc, lastUsableAtUtc));
        }
        else if (hasSessionExpired)
        {
            checks.Add(new("credential-custody", ProviderReadinessApi.Stale, "credential-expired",
                report.EvaluatedAtUtc, lastUsableAtUtc));
        }
        else if (report.CustodyVerified && report.SessionState is BedrockSessionState.Active or BedrockSessionState.ExpiringSoon)
        {
            checks.Add(new("credential-custody", ProviderReadinessApi.Verified, null,
                report.EvaluatedAtUtc, lastUsableAtUtc));
        }

        bool missingLocalBound = !report.LocalAccountingVerified ||
            report.Findings.Any(f => f.Code is
                BedrockReadinessFailureCode.MissingLocalAccountingBound or
                BedrockReadinessFailureCode.MissingCostBound);

        bool hasUnsupportedModel = report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.UnsupportedModel);
        bool hasModelUpstreamUnavailable = report.Findings.Any(f =>
            f.Code == BedrockReadinessFailureCode.UpstreamVerificationUnavailable &&
            !string.Equals(f.Component, "sts", StringComparison.Ordinal));

        if (missingLocalBound)
        {
            checks.Add(new("registration", ProviderReadinessApi.Unavailable, "cost-bound-missing",
                report.EvaluatedAtUtc, null));
        }
        else if (hasUnsupportedModel || hasModelUpstreamUnavailable)
        {
            checks.Add(new("registration", ProviderReadinessApi.Unavailable, "route-unavailable",
                report.EvaluatedAtUtc, null));
        }

        // STS and model-access checks never satisfy live-provider-run.
        snapshots[(workspaceId, providerId)] = new(binding, checks);
    }

    public void Invalidate(string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
            return;
        foreach (var key in snapshots.Keys.Where(k => string.Equals(k.ProviderId, providerId, StringComparison.Ordinal)).ToArray())
            snapshots.TryRemove(key, out _);
    }

    public void Invalidate(Guid workspaceId, string providerId)
    {
        if (!string.IsNullOrWhiteSpace(providerId))
            snapshots.TryRemove((workspaceId, providerId), out _);
    }

    public IReadOnlyList<PersistedProviderCheck> ReadPersistedChecks(string providerId, DateTimeOffset now) =>
        ReadPersistedChecks(Guid.Empty, providerId, now);

    public IReadOnlyList<PersistedProviderCheck> ReadPersistedChecks(Guid workspaceId, string providerId, DateTimeOffset now)
    {
        _ = now;
        if (string.IsNullOrWhiteSpace(providerId))
            return [];
        var key = (workspaceId, providerId);
        if (!snapshots.TryGetValue(key, out var stored))
            return [];
        var current = currentBindingResolver(providerId);
        if (current is null || !Equals(stored.Binding, current))
        {
            snapshots.TryRemove(key, out _);
            return [];
        }
        return stored.Checks;
    }
}

public sealed record BedrockSharedReadinessSnapshot(
    string Status,
    IReadOnlyList<PersistedProviderCheck> Checks);

public sealed record BedrockReadinessCaller(
    Guid PrincipalId,
    Guid WorkspaceId,
    IReadOnlySet<string> Scopes,
    bool IsVerifiedMember);

public sealed record BedrockReadinessApiResponse(
    BedrockReadinessAccessStatus Status,
    Guid WorkspaceId,
    BedrockReadinessReport? Report,
    string? DenialReason = null);

/// <summary>Read-only management API and atomic renewal endpoints for workspace-scoped AWS Bedrock setup with zero secret disclosure.</summary>
public sealed partial class BedrockReadinessEndpoint
{
    public const string ReadinessRoute = "/api/v1/configuration/workspaces/{workspace:guid}/providers/bedrock/readiness";
    public const string PreflightRoute = "/api/v1/configuration/workspaces/{workspace:guid}/providers/bedrock/preflight";
    public const string StageRoute = "/api/v1/configuration/workspaces/{workspace:guid}/providers/bedrock/stage";
    public const string RenewRoute = "/api/v1/configuration/workspaces/{workspace:guid}/providers/bedrock/renew";
    public const string ReadScope = "platform:providers:read";
    private const int MaxPreflightBodyBytes = 4096;
    private const int MaxStageBodyBytes = 8192;
    private const int MaxRenewBodyBytes = 1024;

    private sealed record PreflightHttpBody(string AccountId, string Region, string ModelId);
    private sealed record StageHttpBody(string AccessKeyId, string SecretAccessKey, string SessionToken, DateTimeOffset ExpirationUtc);
    private sealed record RenewHttpBody(string ExpectedConfigurationSha256);

    private static readonly JsonSerializerOptions WireJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly JsonSerializerOptions RequestJsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 3
    };

    private readonly BedrockSetupReadinessEvaluator evaluator;
    private readonly Func<Guid, BedrockReadinessRequest?> workspaceRequestResolver;
    private readonly Func<Guid, Guid, bool> isAuthorizedWorkspaceMember;

    public BedrockReadinessEndpoint(
        BedrockSetupReadinessEvaluator evaluator,
        Func<Guid, BedrockReadinessRequest?> workspaceRequestResolver,
        Func<Guid, Guid, bool> isAuthorizedWorkspaceMember)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        ArgumentNullException.ThrowIfNull(workspaceRequestResolver);
        ArgumentNullException.ThrowIfNull(isAuthorizedWorkspaceMember);
        this.evaluator = evaluator;
        this.workspaceRequestResolver = workspaceRequestResolver;
        this.isAuthorizedWorkspaceMember = isAuthorizedWorkspaceMember;
    }

    public async Task<BedrockReadinessApiResponse> GetReadinessAsync(
        BedrockReadinessCaller? caller,
        Guid targetWorkspaceId,
        CancellationToken cancellationToken = default)
    {
        if (caller is null || caller.PrincipalId == Guid.Empty)
            return new(BedrockReadinessAccessStatus.Unauthorized, targetWorkspaceId, Report: null,
                DenialReason: "Authentication is required.");

        if (caller.Scopes is null || !caller.Scopes.Contains(ReadScope))
            return new(BedrockReadinessAccessStatus.Forbidden, targetWorkspaceId, Report: null,
                DenialReason: "Missing required provider read scope.");

        if (targetWorkspaceId == Guid.Empty ||
            !caller.IsVerifiedMember ||
            caller.WorkspaceId != targetWorkspaceId ||
            !isAuthorizedWorkspaceMember(caller.PrincipalId, targetWorkspaceId))
            return new(BedrockReadinessAccessStatus.NotFound, targetWorkspaceId, Report: null,
                DenialReason: "Workspace is unknown, foreign, or lacks an active grant.");

        var request = workspaceRequestResolver(targetWorkspaceId);
        if (request is null)
            return new(BedrockReadinessAccessStatus.Ok, targetWorkspaceId, NotConfiguredReport(DateTimeOffset.UtcNow));

        var report = await evaluator.EvaluateAsync(request, cancellationToken).ConfigureAwait(false);
        return new(BedrockReadinessAccessStatus.Ok, targetWorkspaceId, report);
    }

    public static string SerializeSanitizedJson(BedrockReadinessApiResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var json = JsonSerializer.Serialize(response, WireJsonOptions);
        return ScrubSecrets(json);
    }

    public static string SerializeSanitizedRenewalJson(BedrockCredentialRenewalResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var json = JsonSerializer.Serialize(result, WireJsonOptions);
        return ScrubSecrets(json);
    }

    public static string SerializeSanitizedStageJson(BedrockCredentialStageResult result, params string?[] extraSecrets)
    {
        ArgumentNullException.ThrowIfNull(result);
        var json = JsonSerializer.Serialize(result, WireJsonOptions);
        return ScrubExactSecrets(ScrubSecrets(json), extraSecrets);
    }

    public static BedrockSharedReadinessSnapshot EvaluateSharedReadiness(
        string providerId,
        string? model,
        ExecutionFunding funding,
        bool available,
        bool hasRoute,
        DateTimeOffset observedAtUtc,
        DateTimeOffset routeExpiresAtUtc,
        DateTimeOffset statusExpiresAtUtc,
        bool credentialVerified,
        DateTimeOffset? credentialExpiresAtUtc,
        IProviderPersistedReadinessSource persistedEvidence,
        DateTimeOffset now,
        bool credentialFailed = false,
        Guid workspaceId = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(persistedEvidence);

        var route = hasRoute
            ? new ProviderReadinessApi.RouteFacts(true, true, true, new string('c', 64),
                observedAtUtc, statusExpiresAtUtc, routeExpiresAtUtc)
            : null;
        var facts = new ProviderReadinessApi.ProviderFacts(providerId, funding, available, Stopped: false, model, route);
        var credentialState = credentialFailed
            ? ProviderReadinessApi.CredentialState.Failed
            : credentialVerified
                ? ProviderReadinessApi.CredentialState.Verified
                : ProviderReadinessApi.CredentialState.Selected;
        var credential = new ProviderReadinessApi.CredentialFacts(credentialState, credentialExpiresAtUtc);
        var limits = new ReservationLimits(ReservationLimitState.Current, ReservationLimitState.Current);
        var view = ProviderReadinessApi.Evaluate(
            facts, dispatchEnabled: true, policy: null, credential, limits, allowanceUsd: 5m, now,
            persistedEvidence.ReadPersistedChecks(workspaceId, providerId, now));
        return new(view.Status, [.. view.Checks.Select(c =>
            new PersistedProviderCheck(c.Name, c.Status, c.Reason, c.ObservedAtUtc, c.ExpiresAtUtc))]);
    }

    public static void MapRoutesForTesting(
        WebApplication app,
        ManagementIdentity identity,
        Func<Guid, Guid, bool> isAuthorizedAdmin,
        Func<Guid, BedrockReadinessRequest?> requestResolver,
        Func<Guid, BedrockCredentialRenewalRequest, BedrockCredentialRenewalResult>? renewalExecutor,
        BedrockSetupReadinessEvaluator evaluator,
        BedrockPersistedReadinessStore? snapshotStore,
        string providerId,
        Func<string, BedrockSnapshotBinding?> bindingResolver,
        Func<HttpContext, CryptoEvidence> transport,
        TimeProvider clock,
        Func<bool>? authorityStillCurrent = null,
        bool mapSharedProviderReadiness = false,
        Guid? sharedWorkspace = null,
        Guid? sharedAdmin = null,
        Func<Guid, string, string, string, BedrockReadinessRequest?>? preflightRequestResolver = null,
        Func<Guid, BedrockCredentialStageRequest, BedrockCredentialStageResult>? stageExecutor = null,
        Func<Guid, string, BedrockCredentialRenewalRequest?>? renewalRequestFactory = null,
        object? policyStorage = null,
        Func<Guid, CancellationToken, Task<BedrockReadinessReport?>>? asyncReadinessEvaluator = null,
        Func<Guid, string, string, string, CancellationToken, Task<BedrockReadinessReport?>>? asyncPreflightEvaluator = null,
        Func<Guid, BedrockCredentialStageRequest, CancellationToken, Task<BedrockCredentialStageResult>>? asyncStageExecutor = null,
        Func<Guid, BedrockCredentialRenewalRequest, CancellationToken, Task<BedrockCredentialRenewalResult>>? asyncRenewalExecutor = null,
        Action<string, string?>? onObservedConfigurationSha = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(isAuthorizedAdmin);
        ArgumentNullException.ThrowIfNull(requestResolver);
        ArgumentNullException.ThrowIfNull(evaluator);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(clock);

        MapCore(app, identity, storage: policyStorage, grants: null, isAuthorizedAdmin,
            requestResolver, renewalExecutor, evaluator, snapshotStore, providerId, bindingResolver,
            transport, clock, personalOwner: null, authorityStillCurrent,
            preflightRequestResolver, stageExecutor, renewalRequestFactory,
            asyncReadinessEvaluator, asyncPreflightEvaluator, asyncStageExecutor, asyncRenewalExecutor,
            onObservedConfigurationSha);

        if (mapSharedProviderReadiness)
        {
            var observedAt = clock.GetUtcNow();
            var sharedStore = new SharedReadinessTestStore(
                providerId, sharedWorkspace, sharedAdmin, isAuthorizedAdmin, clock);
            var activeActivation = Guid.NewGuid();
            const string activeRevision = "test-grant-active";
            var activeGrants = sharedWorkspace is { } ws && sharedAdmin is { } admin
                ? new HashSet<InstallationManagementApi.Entry>
                {
                    new(admin, WorkspaceProviderPolicyApi.Grant, ws, ExpiresAtUtc: null)
                }
                : [];
            var emptyGrants = new HashSet<InstallationManagementApi.Entry>();
            var sharedAuthority = new ProviderReadinessApi.GrantAuthority(
                Hold: () => new MemoryStream(),
                Read: () => (authorityStillCurrent?.Invoke() ?? true) &&
                    sharedWorkspace is { } w && sharedAdmin is { } a &&
                    isAuthorizedAdmin(a, w)
                        ? new InstallationManagementApi.Current(activeRevision, activeGrants, activeActivation)
                        : new InstallationManagementApi.Current("revoked", emptyGrants, Guid.Empty));

            ProviderReadinessApi.Map(
                app,
                identity,
                sharedStore,
                sharedAuthority,
                installation: () => new ProviderReadinessApi.InstallationFacts(
                    DispatchEnabled: true,
                    [
                        new ProviderReadinessApi.ProviderFacts(
                            providerId,
                            ExecutionFunding.MeteredMonetary,
                            Available: true,
                            Stopped: false,
                            Model: sharedWorkspace is { } w ? requestResolver(w)?.Model.ModelId : null,
                            Route: new ProviderReadinessApi.RouteFacts(
                                Current: true,
                                QualificationCurrent: true,
                                TransportCurrent: true,
                                Reference: new string('c', 64),
                                ObservedAtUtc: observedAt,
                                StatusExpiresAtUtc: observedAt.AddHours(2),
                                ExpiresAtUtc: observedAt.AddHours(2)))
                    ]),
                credential: (_, _) => new ProviderReadinessApi.CredentialFacts(ProviderReadinessApi.CredentialState.Selected, null),
                transport,
                clock,
                personalOwner: null,
                persistedEvidence: snapshotStore);
        }
    }

    internal static void Map(
        WebApplication app,
        ManagementIdentity identity,
        object storage,
        ProviderReadinessApi.GrantAuthority? grants,
        Func<Guid, BedrockReadinessRequest?> requestResolver,
        Func<Guid, BedrockCredentialRenewalRequest, BedrockCredentialRenewalResult>? renewalExecutor,
        BedrockSetupReadinessEvaluator evaluator,
        BedrockPersistedReadinessStore? snapshotStore,
        string providerId,
        Func<string, BedrockSnapshotBinding?> bindingResolver,
        Func<HttpContext, CryptoEvidence> transport,
        TimeProvider clock,
        Guid? personalOwner = null,
        Func<Guid, string, string, string, BedrockReadinessRequest?>? preflightRequestResolver = null,
        Func<Guid, BedrockCredentialStageRequest, BedrockCredentialStageResult>? stageExecutor = null,
        Func<Guid, string, BedrockCredentialRenewalRequest?>? renewalRequestFactory = null,
        Func<Guid, CancellationToken, Task<BedrockReadinessReport?>>? asyncReadinessEvaluator = null,
        Func<Guid, string, string, string, CancellationToken, Task<BedrockReadinessReport?>>? asyncPreflightEvaluator = null,
        Func<Guid, BedrockCredentialStageRequest, CancellationToken, Task<BedrockCredentialStageResult>>? asyncStageExecutor = null,
        Func<Guid, BedrockCredentialRenewalRequest, CancellationToken, Task<BedrockCredentialRenewalResult>>? asyncRenewalExecutor = null,
        Action<string, string?>? onObservedConfigurationSha = null) =>
        MapCore(app, identity, storage, grants, isAuthorizedAdmin: null,
            requestResolver, renewalExecutor, evaluator, snapshotStore, providerId, bindingResolver,
            transport, clock, personalOwner, authorityStillCurrent: null,
            preflightRequestResolver, stageExecutor, renewalRequestFactory,
            asyncReadinessEvaluator, asyncPreflightEvaluator, asyncStageExecutor, asyncRenewalExecutor,
            onObservedConfigurationSha);

    private static void MapCore(
        WebApplication app,
        ManagementIdentity identity,
        object? storage,
        ProviderReadinessApi.GrantAuthority? grants,
        Func<Guid, Guid, bool>? isAuthorizedAdmin,
        Func<Guid, BedrockReadinessRequest?> requestResolver,
        Func<Guid, BedrockCredentialRenewalRequest, BedrockCredentialRenewalResult>? renewalExecutor,
        BedrockSetupReadinessEvaluator evaluator,
        BedrockPersistedReadinessStore? snapshotStore,
        string providerId,
        Func<string, BedrockSnapshotBinding?> bindingResolver,
        Func<HttpContext, CryptoEvidence> transport,
        TimeProvider clock,
        Guid? personalOwner,
        Func<bool>? authorityStillCurrent,
        Func<Guid, string, string, string, BedrockReadinessRequest?>? preflightRequestResolver,
        Func<Guid, BedrockCredentialStageRequest, BedrockCredentialStageResult>? stageExecutor,
        Func<Guid, string, BedrockCredentialRenewalRequest?>? renewalRequestFactory,
        Func<Guid, CancellationToken, Task<BedrockReadinessReport?>>? asyncReadinessEvaluator,
        Func<Guid, string, string, string, CancellationToken, Task<BedrockReadinessReport?>>? asyncPreflightEvaluator,
        Func<Guid, BedrockCredentialStageRequest, CancellationToken, Task<BedrockCredentialStageResult>>? asyncStageExecutor,
        Func<Guid, BedrockCredentialRenewalRequest, CancellationToken, Task<BedrockCredentialRenewalResult>>? asyncRenewalExecutor,
        Action<string, string?>? onObservedConfigurationSha)
    {
        app.MapGet(ReadinessRoute, (Func<HttpContext, Guid, Task<IResult>>)HandleReadiness);
        app.MapPost(PreflightRoute, (Func<HttpContext, Guid, Task<IResult>>)HandlePreflight);
        app.MapPost(StageRoute, (Func<HttpContext, Guid, Task<IResult>>)HandleStage);
        app.MapPost(RenewRoute, (Func<HttpContext, Guid, Task<IResult>>)HandleRenew);

        async Task<int?> CheckWorkspaceMembershipAsync(
            Guid workspace, ApiActor actor, Func<bool> currentCheck, CancellationToken ct)
        {
            if (storage is IWorkspaceProviderPolicies policies)
            {
                var read = await policies.ReadWorkspaceProviderPolicyAsync(workspace, actor.PrincipalId, currentCheck, ct)
                    .ConfigureAwait(false);
                if (read.Status != 200)
                    return read.Status;
            }
            return null;
        }

        async Task<IResult> HandleReadiness(HttpContext context, Guid workspace)
        {
            context.Response.Headers.CacheControl = "no-store";
            var request = context.Request;
            if (workspace == Guid.Empty || request.Query.Count != 0 ||
                context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                return Results.BadRequest();

            var auth = Authorize(context, workspace, allowPersonalRead: true);
            if (auth.ErrorStatus is { } status) return Results.StatusCode(status);

            try
            {
                using var held = grants?.Hold();
                if (!CheckGrantAndMembership(workspace, auth.Actor!, auth.Permission!, auth.PersonalRead, out var currentCheck))
                    return Results.NotFound();

                var membershipError = await CheckWorkspaceMembershipAsync(workspace, auth.Actor!, currentCheck, context.RequestAborted)
                    .ConfigureAwait(false);
                if (membershipError is { } errorStatus)
                    return Results.StatusCode(errorStatus);

                var capturedBinding = snapshotStore is not null ? bindingResolver(providerId) : null;
                BedrockReadinessReport? report;
                bool hasEvaluation;
                if (asyncReadinessEvaluator is not null)
                {
                    report = await asyncReadinessEvaluator(workspace, context.RequestAborted).ConfigureAwait(false);
                    hasEvaluation = report is not null;
                    report ??= NotConfiguredReport(clock.GetUtcNow());
                }
                else
                {
                    var evalRequest = requestResolver(workspace);
                    hasEvaluation = evalRequest is not null;
                    report = evalRequest is null
                        ? NotConfiguredReport(clock.GetUtcNow())
                        : await evaluator.EvaluateAsync(evalRequest, context.RequestAborted).ConfigureAwait(false);
                }

                if (!currentCheck())
                    return Results.NotFound();

                if (hasEvaluation && onObservedConfigurationSha is not null)
                {
                    onObservedConfigurationSha(providerId, report.CurrentConfigurationSha256);
                    capturedBinding = snapshotStore is not null ? bindingResolver(providerId) : null;
                }

                if (snapshotStore is not null && hasEvaluation &&
                    capturedBinding is not null &&
                    bindingResolver(providerId) is { } currentBinding &&
                    Equals(capturedBinding, currentBinding))
                {
                    snapshotStore.Record(workspace, providerId, capturedBinding, report);
                }

                var response = new BedrockReadinessApiResponse(BedrockReadinessAccessStatus.Ok, workspace, report);
                var payload = System.Text.Encoding.UTF8.GetBytes(SerializeSanitizedJson(response));

                if (storage is IWorkspaceResponseDelivery delivery)
                {
                    var began = false;
                    var delivered = await delivery.DeliverCheckedResponseAsync(
                        auth.Actor!.PrincipalId,
                        new WorkspaceProjection.ProviderPolicy(workspace, 0, null),
                        payload,
                        currentCheck,
                        (stillAuthorized, authority) =>
                        {
                            began = true;
                            return BoundedResponseHandoff.WriteAsync(context, payload, stillAuthorized, authority);
                        },
                        context.RequestAborted).ConfigureAwait(false);
                    if (began && delivered == SchedulingStatus.Applied) return Results.Empty;
                    return delivered switch
                    {
                        SchedulingStatus.Applied => Results.Empty,
                        SchedulingStatus.Conflict => Results.Conflict(),
                        SchedulingStatus.Deferred => Results.StatusCode(503),
                        _ => Results.NotFound()
                    };
                }

                if (!currentCheck())
                    return Results.NotFound();

                context.Response.StatusCode = StatusCodes.Status200OK;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.Body.WriteAsync(payload, context.RequestAborted).ConfigureAwait(false);
                return Results.Empty;
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (IOException or InvalidDataException or
                UnauthorizedAccessException or InvalidOperationException or PostgreSqlPersistenceException or JsonException))
            {
                return Results.StatusCode(503);
            }
        }

        async Task<IResult> HandlePreflight(HttpContext context, Guid workspace)
        {
            CloseHttp1OnRefusal(context);
            context.Response.Headers.CacheControl = "no-store";
            var request = context.Request;
            if (workspace == Guid.Empty || request.Query.Count != 0)
                return Results.BadRequest();

            var auth = Authorize(context, workspace, allowPersonalRead: true);
            if (auth.ErrorStatus is { } status) return Results.StatusCode(status);

            var limitStatus = ApplyPerRequestBodyLimit(context, MaxPreflightBodyBytes);
            if (limitStatus is { } ls) return Results.StatusCode(ls);

            var (ok, tooLarge, body) = await ReadBoundedJsonAsync<PreflightHttpBody>(
                request, MaxPreflightBodyBytes, context.RequestAborted).ConfigureAwait(false);
            if (tooLarge)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (!ok || body is null ||
                string.IsNullOrWhiteSpace(body.AccountId) ||
                string.IsNullOrWhiteSpace(body.Region) ||
                string.IsNullOrWhiteSpace(body.ModelId))
                return Results.BadRequest();

            try
            {
                using var held = grants?.Hold();
                if (!CheckGrantAndMembership(workspace, auth.Actor!, auth.Permission!, auth.PersonalRead, out var currentCheck))
                    return Results.NotFound();

                var membershipError = await CheckWorkspaceMembershipAsync(workspace, auth.Actor!, currentCheck, context.RequestAborted)
                    .ConfigureAwait(false);
                if (membershipError is { } errorStatus)
                    return Results.StatusCode(errorStatus);

                BedrockReadinessReport report;
                if (asyncPreflightEvaluator is not null)
                {
                    report = await asyncPreflightEvaluator(
                        workspace, body.AccountId, body.Region, body.ModelId, context.RequestAborted).ConfigureAwait(false)
                        ?? NotConfiguredReport(clock.GetUtcNow());
                }
                else
                {
                    BedrockReadinessRequest? evalRequest = preflightRequestResolver?.Invoke(
                        workspace, body.AccountId, body.Region, body.ModelId);
                    if (evalRequest is null && requestResolver(workspace) is { } baseRequest)
                    {
                        evalRequest = baseRequest with
                        {
                            ExpectedAccountId = body.AccountId,
                            ExpectedRegion = body.Region,
                            Model = baseRequest.Model with { ModelId = body.ModelId, Region = body.Region }
                        };
                    }

                    // Even without an enrolled Bedrock route, run read-only preflight validation on account/region/model.
                    evalRequest ??= new BedrockReadinessRequest(
                        body.AccountId,
                        body.Region,
                        new BedrockModelSelectionInput(
                            body.ModelId, ModelRevision: null, body.Region,
                            InputBytes: 4096, InputTokens: 4096, OutputTokens: 1024,
                            PriceVersion: string.Empty, MaximumUsd: 0m,
                            LocalInputAccounting: null, Tariff: null),
                        new BedrockCustodyInput(
                            SenderCustodyDirectory: string.Empty,
                            ExpectedSenderRoleArn: string.Empty,
                            ExpectedReconcilerRoleArn: string.Empty,
                            PermitAuthorityKeyPath: string.Empty,
                            ReconcilerPublicKeyPath: string.Empty));

                    report = await evaluator.EvaluateAsync(evalRequest, context.RequestAborted).ConfigureAwait(false);
                }
                if (!currentCheck())
                    return Results.NotFound();

                var response = new BedrockReadinessApiResponse(BedrockReadinessAccessStatus.Ok, workspace, report);
                var payload = System.Text.Encoding.UTF8.GetBytes(SerializeSanitizedJson(response));

                if (storage is IWorkspaceResponseDelivery delivery)
                {
                    var began = false;
                    var delivered = await delivery.DeliverCheckedResponseAsync(
                        auth.Actor!.PrincipalId,
                        new WorkspaceProjection.ProviderPolicy(workspace, 0, null),
                        payload,
                        currentCheck,
                        (stillAuthorized, authority) =>
                        {
                            began = true;
                            return BoundedResponseHandoff.WriteAsync(context, payload, stillAuthorized, authority);
                        },
                        context.RequestAborted).ConfigureAwait(false);
                    if (began && delivered == SchedulingStatus.Applied) return Results.Empty;
                    return delivered switch
                    {
                        SchedulingStatus.Applied => Results.Empty,
                        SchedulingStatus.Conflict => Results.Conflict(),
                        SchedulingStatus.Deferred => Results.StatusCode(503),
                        _ => Results.NotFound()
                    };
                }

                context.Response.StatusCode = StatusCodes.Status200OK;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.Body.WriteAsync(payload, context.RequestAborted).ConfigureAwait(false);
                return Results.Empty;
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (IOException or InvalidDataException or
                UnauthorizedAccessException or InvalidOperationException or PostgreSqlPersistenceException or JsonException))
            {
                return Results.StatusCode(503);
            }
        }

        async Task<IResult> HandleStage(HttpContext context, Guid workspace)
        {
            CloseHttp1OnRefusal(context);
            context.Response.Headers.CacheControl = "no-store";
            var request = context.Request;
            if (workspace == Guid.Empty || request.Query.Count != 0)
                return Results.BadRequest();

            var auth = Authorize(context, workspace, allowPersonalRead: false);
            if (auth.ErrorStatus is { } status) return Results.StatusCode(status);

            var limitStatus = ApplyPerRequestBodyLimit(context, MaxStageBodyBytes);
            if (limitStatus is { } ls) return Results.StatusCode(ls);

            var (ok, tooLarge, body) = await ReadBoundedJsonAsync<StageHttpBody>(
                request, MaxStageBodyBytes, context.RequestAborted).ConfigureAwait(false);
            if (tooLarge)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (!ok || body is null)
                return Results.BadRequest();

            if (stageExecutor is null && asyncStageExecutor is null)
                return Results.StatusCode(503);

            try
            {
                using var held = grants?.Hold();
                if (!CheckGrantAndMembership(workspace, auth.Actor!, auth.Permission!, personalRead: false, out var currentCheck))
                    return Results.NotFound();

                var membershipError = await CheckWorkspaceMembershipAsync(workspace, auth.Actor!, currentCheck, context.RequestAborted)
                    .ConfigureAwait(false);
                if (membershipError is { } errorStatus)
                    return Results.StatusCode(errorStatus);

                var stageRequest = new BedrockCredentialStageRequest(
                    StagingDirectory: string.Empty,
                    AccessKeyId: body.AccessKeyId,
                    SecretAccessKey: body.SecretAccessKey,
                    SessionToken: body.SessionToken,
                    ExpirationUtc: body.ExpirationUtc);

                var result = asyncStageExecutor is not null
                    ? await asyncStageExecutor(workspace, stageRequest, context.RequestAborted).ConfigureAwait(false)
                    : stageExecutor!(workspace, stageRequest);
                if (!currentCheck())
                    return Results.NotFound();

                var json = SerializeSanitizedStageJson(result, body.AccessKeyId, body.SecretAccessKey, body.SessionToken);
                context.Response.StatusCode = result.Staged
                    ? StatusCodes.Status200OK
                    : result.FailureCode == BedrockReadinessFailureCode.SenderRoleMissingOrDenied
                        ? StatusCodes.Status400BadRequest
                        : StatusCodes.Status409Conflict;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.Body.WriteAsync(System.Text.Encoding.UTF8.GetBytes(json), context.RequestAborted).ConfigureAwait(false);
                return Results.Empty;
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (IOException or InvalidDataException or
                UnauthorizedAccessException or InvalidOperationException or PostgreSqlPersistenceException or JsonException))
            {
                return Results.StatusCode(503);
            }
        }

        async Task<IResult> HandleRenew(HttpContext context, Guid workspace)
        {
            CloseHttp1OnRefusal(context);
            context.Response.Headers.CacheControl = "no-store";
            var request = context.Request;
            if (workspace == Guid.Empty || request.Query.Count != 0)
                return Results.BadRequest();

            var auth = Authorize(context, workspace, allowPersonalRead: false);
            if (auth.ErrorStatus is { } status) return Results.StatusCode(status);

            var limitStatus = ApplyPerRequestBodyLimit(context, MaxRenewBodyBytes);
            if (limitStatus is { } ls) return Results.StatusCode(ls);

            var (ok, tooLarge, body) = await ReadBoundedJsonAsync<RenewHttpBody>(
                request, MaxRenewBodyBytes, context.RequestAborted).ConfigureAwait(false);
            if (tooLarge)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (!ok || body is null || string.IsNullOrWhiteSpace(body.ExpectedConfigurationSha256) ||
                body.ExpectedConfigurationSha256.Length != 64 ||
                !body.ExpectedConfigurationSha256.All(char.IsAsciiHexDigit))
                return Results.BadRequest();

            if (renewalExecutor is null && asyncRenewalExecutor is null)
                return Results.StatusCode(503);

            try
            {
                using var held = grants?.Hold();
                if (!CheckGrantAndMembership(workspace, auth.Actor!, auth.Permission!, personalRead: false, out var currentCheck))
                    return Results.NotFound();

                var membershipError = await CheckWorkspaceMembershipAsync(workspace, auth.Actor!, currentCheck, context.RequestAborted)
                    .ConfigureAwait(false);
                if (membershipError is { } errorStatus)
                    return Results.StatusCode(errorStatus);

                BedrockCredentialRenewalRequest renewalRequest;
                if (renewalRequestFactory is not null)
                {
                    var resolved = renewalRequestFactory(workspace, body.ExpectedConfigurationSha256);
                    if (resolved is null)
                        return Results.NotFound();
                    renewalRequest = resolved;
                }
                else
                {
                    renewalRequest = new BedrockCredentialRenewalRequest(
                        SenderDirectory: string.Empty,
                        StagingDirectory: string.Empty,
                        PermitLedgerDirectory: string.Empty,
                        ExpectedConfigurationSha256: body.ExpectedConfigurationSha256,
                        ExpectedAccountId: string.Empty,
                        ExpectedSenderRoleArn: string.Empty);
                }

                var result = asyncRenewalExecutor is not null
                    ? await asyncRenewalExecutor(workspace, renewalRequest, context.RequestAborted).ConfigureAwait(false)
                    : renewalExecutor!(workspace, renewalRequest);
                if (result.Activated)
                {
                    onObservedConfigurationSha?.Invoke(providerId, result.NextConfigurationSha256);
                    snapshotStore?.Invalidate(workspace, providerId);
                }

                if (!currentCheck())
                    return Results.NotFound();

                var json = SerializeSanitizedRenewalJson(result);
                context.Response.StatusCode = result.Activated ? StatusCodes.Status200OK : StatusCodes.Status409Conflict;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.Body.WriteAsync(System.Text.Encoding.UTF8.GetBytes(json), context.RequestAborted).ConfigureAwait(false);
                return Results.Empty;
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (IOException or InvalidDataException or
                UnauthorizedAccessException or InvalidOperationException or PostgreSqlPersistenceException or JsonException))
            {
                return Results.StatusCode(503);
            }
        }

        (int? ErrorStatus, ApiActor? Actor, string? Permission, bool PersonalRead) Authorize(
            HttpContext context, Guid workspace, bool allowPersonalRead)
        {
            _ = workspace;
            var header = context.Request.Headers.Authorization;
            var evidence = transport(context);
            ApiActor? Actor(string scope) => identity.Authorize(header, scope, ApiIdentityKind.User, evidence);

            var permission = WorkspaceProviderPolicyApi.Scope;
            var actor = Actor(permission);
            var personalRead = false;
            if (actor is null && allowPersonalRead && personalOwner is { } owner &&
                Actor(WorkspaceProviderPolicyApi.PersonalReadScope) is { } reader && reader.PrincipalId == owner)
            {
                permission = WorkspaceProviderPolicyApi.PersonalReadScope;
                actor = Actor(permission);
                personalRead = true;
            }

            bool SameActor() => actor is not null &&
                Actor(permission) == actor &&
                Actor("workspace:admin") == actor &&
                Actor("workspace:read") == actor;

            if (actor is null || !SameActor())
            {
                return identity.AuthenticateForAudit(header, evidence) is null
                    ? (StatusCodes.Status401Unauthorized, null, null, false)
                    : (StatusCodes.Status403Forbidden, null, null, false);
            }

            return (null, actor, permission, personalRead);
        }

        bool CheckGrantAndMembership(Guid workspace, ApiActor actor, string permission, bool personalRead, out Func<bool> stillCurrent)
        {
            _ = permission;
            if (authorityStillCurrent is not null && !authorityStillCurrent())
            {
                stillCurrent = () => false;
                return false;
            }

            if (isAuthorizedAdmin is not null)
            {
                if (!isAuthorizedAdmin(actor.PrincipalId, workspace))
                {
                    stillCurrent = () => false;
                    return false;
                }
                stillCurrent = () => (authorityStillCurrent?.Invoke() ?? true) && isAuthorizedAdmin(actor.PrincipalId, workspace);
                return true;
            }

            if (grants is null)
            {
                stillCurrent = () => false;
                return false;
            }

            var active = grants.Read();
            bool Permitted(InstallationManagementApi.Current grant) =>
                WorkspaceProviderPolicyApi.HasReadOrManagementGrant(grant, actor.PrincipalId, workspace, personalRead, DateTimeOffset.UtcNow);
            if (!Permitted(active))
            {
                stillCurrent = () => false;
                return false;
            }

            stillCurrent = () =>
            {
                if (authorityStillCurrent is not null && !authorityStillCurrent()) return false;
                var received = grants.Read();
                return received.Activation == active.Activation && received.Revision == active.Revision && Permitted(received);
            };
            return true;
        }
    }

    private static BedrockReadinessReport NotConfiguredReport(DateTimeOffset now) =>
        new(BedrockSetupState.NotConfigured,
            BedrockSessionState.Missing,
            VerifiedAccountId: null,
            VerifiedRegion: null,
            VerifiedModelId: null,
            RemainingSessionTtl: null,
            LocalAccountingVerified: false,
            CustodyVerified: false,
            ObsoleteCounterConfigDetected: false,
            NonAwsProvidersUnaffected: true,
            Findings: [],
            Guidance:
            [
                new(BedrockActionScope.ReadOnlyReadiness,
                    "AWS Bedrock is not configured for this workspace; non-AWS providers remain unaffected.",
                    "Configure an eligible Bedrock deployment profile to begin read-only readiness checks.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false)
            ],
            EvaluatedAtUtc: now,
            ExpiresAtUtc: null);

    private sealed class SharedReadinessTestStore : IWorkspaceProviderPolicies, IWorkspaceResponseDelivery, IAtomicSchedulingStorage
    {
        private readonly Func<Guid, Guid, bool> isAuthorizedAdmin;
        private readonly SchedulingSnapshot snapshot;

        internal SharedReadinessTestStore(
            string providerId,
            Guid? workspace,
            Guid? admin,
            Func<Guid, Guid, bool> isAuthorizedAdmin,
            TimeProvider clock)
        {
            this.isAuthorizedAdmin = isAuthorizedAdmin;
            var current = SchedulingSnapshot.Empty;
            if (workspace is { } ws && admin is { } owner)
            {
                void Change(Func<SchedulingTransaction, SchedulingStatus> transition)
                {
                    var tx = SchedulingTransaction.ReadAtCurrentTime(current, clock);
                    if (transition(tx) != SchedulingStatus.Applied)
                        throw new InvalidOperationException("Shared readiness test fixture setup was refused.");
                    current = tx.Snapshot;
                }

                Change(tx => tx.BootstrapWorkspace(ws, owner));
                var money = new ResourceKey(ResourceKind.MonetarySpend, "USD");
                Change(tx =>
                {
                    foreach (var resource in new[] { new ResourceKey(ResourceKind.ConcurrentExecutions), new ResourceKey(ResourceKind.OutputTokens), money })
                    {
                        tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, resource, 20));
                        tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, providerId, resource, 20));
                    }
                    tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), ws, money, 20));
                    return SchedulingStatus.Applied;
                });
                Change(tx => tx.ChangeMemberCredit(ws, owner, owner,
                    new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 5m, "fixture")));
            }
            snapshot = current;
        }

        public Task<WorkspaceProviderPolicyResult> ReadWorkspaceProviderPolicyAsync(
            Guid workspace, Guid actor, Func<bool> current, CancellationToken token) =>
            Task.FromResult<WorkspaceProviderPolicyResult>(
                isAuthorizedAdmin(actor, workspace) && current() ? new(200, null) : new(404));

        public Task<WorkspaceProviderPolicyResult> SetWorkspaceProviderPolicyAsync(
            Guid workspace, Guid actor, Guid deployment, string grantRevision, string installationRevision,
            ImmutableArray<string> installationProviders, WorkspaceProviderChange change,
            Func<bool> current, CancellationToken token) =>
            throw new InvalidOperationException("Readiness must not change policy.");

        public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
            throw new InvalidOperationException("Readiness must not open a scheduling transaction.");

        public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) =>
            Task.FromResult(snapshot);

        public async Task<SchedulingStatus> DeliverCheckedResponseAsync(
            Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
            Func<bool> current, Func<Func<bool>, CancellationToken, Task> begin, CancellationToken token)
        {
            if (projection is not WorkspaceProjection.ProviderPolicy policy ||
                !isAuthorizedAdmin(actor, policy.Workspace) ||
                !current())
            {
                return SchedulingStatus.Denied;
            }
            await begin(() => isAuthorizedAdmin(actor, policy.Workspace) && current(), token);
            return SchedulingStatus.Applied;
        }

        public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(
            Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
            Func<bool> current, Func<CancellationToken, Task> begin, CancellationToken token) =>
            DeliverCheckedResponseAsync(actor, projection, payload, current, (_, ct) => begin(ct), token);
    }

    private static void CloseHttp1OnRefusal(HttpContext context)
    {
        if (context.Request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            context.Response.OnStarting(() =>
            {
                if (context.Response.StatusCode >= 400 &&
                    context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize == 0)
                    context.Response.Headers.Connection = "close";
                return Task.CompletedTask;
            });
        }
    }

    private static int? ApplyPerRequestBodyLimit(HttpContext context, int maxBytes)
    {
        var request = context.Request;
        if (request.Headers.ContainsKey("Content-Encoding"))
            return StatusCodes.Status400BadRequest;
        if (request.ContentLength is > 0 && request.ContentLength > maxBytes)
            return StatusCodes.Status413PayloadTooLarge;
        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is not null)
        {
            if (feature.IsReadOnly)
                return feature.MaxRequestBodySize == 0 ? StatusCodes.Status503ServiceUnavailable : null;
            feature.MaxRequestBodySize = maxBytes;
        }
        return null;
    }

    private static async Task<(bool Ok, bool TooLarge, T? Value)> ReadBoundedJsonAsync<T>(
        HttpRequest request, int maxBytes, CancellationToken ct)
    {
        if (request.ContentLength is > 0 && request.ContentLength > maxBytes)
            return (false, true, default);
        var buffer = new byte[maxBytes + 1];
        int read;
        try
        {
            read = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (false, true, default);
        }
        if (read == 0 || read > maxBytes)
            return (false, read > maxBytes, default);
        try
        {
            var value = JsonSerializer.Deserialize<T>(buffer.AsSpan(0, read), RequestJsonOptions);
            return (value is not null, false, value);
        }
        catch (JsonException)
        {
            return (false, false, default);
        }
    }

    private static string ScrubExactSecrets(string json, params string?[] extraSecrets)
    {
        foreach (var secret in extraSecrets)
        {
            if (!string.IsNullOrEmpty(secret))
                json = json.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        }
        return json;
    }

    private static string ScrubSecrets(string json)
    {
        json = AwsAccessKeyPattern().Replace(json, "[REDACTED]");
        json = AwsSessionTokenPattern().Replace(json, "[REDACTED]");
        return json;
    }

    [GeneratedRegex(@"\b(?:AKIA|ASIA)[A-Z0-9_]{12,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex AwsAccessKeyPattern();

    [GeneratedRegex(@"FwoGZXIvYXdz[A-Za-z0-9/+=_\-]+", RegexOptions.CultureInvariant)]
    private static partial Regex AwsSessionTokenPattern();
}
