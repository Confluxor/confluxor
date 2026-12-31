using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Inference;

namespace Confluxor.Worker.Management;

/// <summary>Provider-agnostic persisted readiness check supplied to workspace provider readiness.</summary>
public sealed record PersistedProviderCheck(
    string Check,
    string Status,
    string? Reason,
    DateTimeOffset ObservedAtUtc,
    DateTimeOffset? ExpiresAtUtc);

/// <summary>Supplies retained, provider-agnostic readiness checks without outbound calls or spending.</summary>
public interface IProviderPersistedReadinessSource
{
    IReadOnlyList<PersistedProviderCheck> ReadPersistedChecks(Guid workspaceId, string providerId, DateTimeOffset now);
}

/// <summary>
/// Explains the retained state behind each installed provider for one workspace. The read is advisory:
/// it acquires no provider, contacts no endpoint and grants nothing to admission or dispatch.
/// </summary>
internal static partial class ProviderReadinessApi
{
    internal const string Route = "/api/v1/configuration/workspaces/{workspace:guid}/providers/readiness";

    internal const string Configured = "configured";
    internal const string Verified = "verified";
    internal const string Stale = "stale";
    internal const string Unavailable = "unavailable";
    internal const string LivePending = "live-qualification-pending";
    internal const string NotRequired = "not-required";

    internal enum CredentialState { Missing, Withdrawn, Failed, Selected, Verified }

    /// <param name="ExpiresAtUtc">The recorded upstream expiry. Null means that custody records none, not that it never expires.</param>
    internal sealed record CredentialFacts(CredentialState State, DateTimeOffset? ExpiresAtUtc = null);

    /// <param name="Reference">Matches the workspace routing limit. It is never returned.</param>
    internal sealed record RouteFacts(bool Current, bool QualificationCurrent, bool TransportCurrent, string Reference,
        DateTimeOffset ObservedAtUtc, DateTimeOffset StatusExpiresAtUtc, DateTimeOffset ExpiresAtUtc);

    /// <param name="InProcess">The provider runs inside the Worker, so it has no endpoint, credential or external run.</param>
    internal sealed record ProviderFacts(string Provider, ExecutionFunding Funding, bool Available, bool Stopped,
        string? Model, RouteFacts? Route, bool InProcess = false);
    internal sealed record InstallationFacts(bool DispatchEnabled, ImmutableArray<ProviderFacts> Providers);

    internal sealed record Check([property: JsonPropertyName("check")] string Name, string Status, string? Reason,
        DateTimeOffset ObservedAtUtc, DateTimeOffset? ExpiresAtUtc);
    internal sealed record ProviderView(string Provider, string? Model, string Funding, string Status, ImmutableArray<Check> Checks);
    internal sealed record View(int Version, Guid Workspace, DateTimeOffset ObservedAtUtc, ImmutableArray<Check> Installation,
        ImmutableArray<ProviderView> Providers);

    /// <summary>Installation grants. Hold keeps the activation stable across a read and its protected use.</summary>
    internal sealed record GrantAuthority(Func<IDisposable> Hold, Func<InstallationManagementApi.Current> Read)
    {
        internal static GrantAuthority? ForInstallation(string? grants, Guid? deployment) =>
            grants is null || deployment is not { } installation ? null :
                new(() => InstallationGrantActivation.Hold(grants, writer: false), () => InstallationGrantActivation.Read(grants, installation));
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(View))]
    private sealed partial class ProviderReadinessWire : JsonSerializerContext;

    /// <summary>Reads the running installation. Every fact comes from declared capability or retained evidence.</summary>
    internal static InstallationFacts FromInstallation(ProviderRegistry? registry, bool dispatchEnabled, Func<string, bool> stopped,
        Func<string, string?> model, Func<string, bool> inProcess, Func<string, QualifiedGateway?> gateway) =>
        new(dispatchEnabled, [.. (registry?.ListRegistered() ?? []).Select(registration =>
        {
            var provider = registration.Capabilities.ProviderId;
            var route = gateway(provider);
            return new ProviderFacts(provider, registration.Capabilities.Funding, registration.Enabled, stopped(provider), model(provider),
                route is null ? null : new(route.ReconciliationCurrent, route.ModelQualificationCurrent, route.TransportEvidenceCurrent,
                    route.EvidenceDigest, route.VerifiedAt, route.StatusExpiresAt, route.ExpiresAt), route is null && inProcess(provider));
        })]);

    /// <param name="inventoryConfigured">True when custody is configured, so an environment binding is not its substitute.</param>
    internal static CredentialFacts ReadCredential(InstalledCredentialReferences? references, bool inventoryConfigured,
        QualifiedGateway? route, string provider, bool verify)
    {
        // Without a custody inventory, only the presence of the exact route binding is observable.
        if (references is null)
            return new(!inventoryConfigured && route is not null && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(route.CredentialVariable))
                ? CredentialState.Selected : CredentialState.Missing);
        if (references.List().References.SingleOrDefault(item => item.Provider == provider) is not { } selected) return new(CredentialState.Missing);
        // Verification also needs a current route. An expired route is not a credential fault.
        return new(!references.Current ? CredentialState.Withdrawn :
            !verify || route?.ModelQualificationCurrent != true ? CredentialState.Selected :
            references.VerifyCurrentCustody(selected) ? CredentialState.Verified : CredentialState.Failed, selected.ExpiresAtUtc);
    }

    /// <param name="policy">The workspace policy, or null when the workspace inherits installed eligibility.</param>
    /// <param name="allowanceUsd">The caller's available allowance. Null means that none is recorded, never zero.</param>
    internal static ProviderView Evaluate(ProviderFacts facts, bool dispatchEnabled, WorkspaceProviderPolicy? policy,
        CredentialFacts credential, ReservationLimits limits, decimal? allowanceUsd, DateTimeOffset now,
        IReadOnlyList<PersistedProviderCheck>? persistedChecks = null)
    {
        Check Now(string name, string status, string? reason = null) => new(name, status, reason, now, null);
        Check Evidence(string name, bool current, DateTimeOffset expires, string missing, string expired) =>
            facts.Route is not { } route ? Now(name, Unavailable, missing) :
            new(name, now >= expires ? Stale : current ? Verified : Unavailable,
                now >= expires ? expired : current ? null : missing, route.ObservedAtUtc, expires);
        Check Limit(string name, ReservationLimitState state, string prefix) => state switch
        {
            ReservationLimitState.NotRequired => Now(name, NotRequired),
            ReservationLimitState.Current => Now(name, Verified),
            ReservationLimitState.WorkspaceMissing => Now(name, Unavailable, "workspace-" + prefix + "-missing"),
            ReservationLimitState.Exhausted => Now(name, Unavailable, prefix + "-exhausted"),
            _ => Now(name, Unavailable, "installation-" + prefix + "-missing")
        };

        var routeExpires = facts.Route?.ExpiresAtUtc ?? now;
        var statusExpires = facts.Route?.StatusExpiresAtUtc ?? now;
        var monetary = MonetaryExecutionPolicy.IsMonetary(facts.Funding);
        var undeclared = facts.Funding == ExecutionFunding.Unknown;
        var custody = credential.State switch
        {
            _ when facts.InProcess => Now("credential-custody", NotRequired),
            CredentialState.Missing => Now("credential-custody", Unavailable, "credential-not-enrolled"),
            CredentialState.Withdrawn => Now("credential-custody", Unavailable, "credential-withdrawn"),
            CredentialState.Failed => Now("credential-custody", Unavailable, "custody-check-failed"),
            _ when credential.ExpiresAtUtc <= now => Now("credential-custody", Stale, "credential-expired"),
            CredentialState.Verified => Now("credential-custody", Verified),
            CredentialState.Selected => Now("credential-custody", Configured, "custody-not-verified"),
            _ => Now("credential-custody", Unavailable, "custody-check-failed")
        };
        var checks = ImmutableArray.Create(
            facts.Available ? Now("registration", Verified) : Now("registration", Unavailable, "route-unavailable"),
            !dispatchEnabled ? Now("dispatch-control", Unavailable, "dispatch-stopped") :
                facts.Stopped ? Now("dispatch-control", Unavailable, "provider-stopped") : Now("dispatch-control", Verified),
            Restriction() is { } restriction ? Now("workspace-policy", Unavailable, restriction) : Now("workspace-policy", Verified),
            facts.Model is null ? Now("model-route", Unavailable, "model-not-configured") :
                facts.InProcess ? Now("model-route", NotRequired) :
                Evidence("model-route", facts.Route?.Current == true, routeExpires, "route-not-qualified", "route-expired"),
            facts.InProcess && facts.Available ? Now("model-qualification", NotRequired) :
                Evidence("model-qualification", facts.Route?.QualificationCurrent == true, statusExpires,
                    "qualification-missing", "qualification-expired"),
            custody with { ExpiresAtUtc = facts.InProcess ? null : credential.ExpiresAtUtc },
            facts.InProcess ? Now("transport", NotRequired) :
                Evidence("transport", facts.Route?.TransportCurrent == true, routeExpires, "transport-not-verified", "route-expired"),
            Limit("execution-capacity", limits.Capacity, "capacity"),
            undeclared ? Now("spending-limit", Unavailable, "funding-not-declared") : Limit("spending-limit", limits.Spending, "spending-limit"),
            // Engineering admission requires an enrolled allowance for every funding source. Only monetary funding debits it.
            undeclared ? Now("member-allowance", Unavailable, "funding-not-declared") :
                allowanceUsd is null ? Now("member-allowance", Unavailable, "allowance-not-recorded") :
                monetary && allowanceUsd <= 0 ? Now("member-allowance", Unavailable, "allowance-exhausted") : Now("member-allowance", Verified),
            // The only check with an external effect. This read never performs it, and no retained record can satisfy it.
            facts.InProcess ? Now("live-provider-run", NotRequired) : Now("live-provider-run", LivePending, "external-run-required"));
        if (!facts.InProcess && persistedChecks is { Count: > 0 })
        {
            checks = ApplyPersistedChecks(checks, credential, now, persistedChecks);
        }
        var status = new[] { Unavailable, Stale, Configured, LivePending }
            .FirstOrDefault(candidate => checks.Any(check => check.Status == candidate)) ?? Verified;
        return new(facts.Provider, facts.Model, facts.Funding.ToString(), status, checks);

        static ImmutableArray<Check> ApplyPersistedChecks(
            ImmutableArray<Check> current,
            CredentialFacts liveCredential,
            DateTimeOffset evaluatedAt,
            IReadOnlyList<PersistedProviderCheck> persisted)
        {
            var builder = current.ToBuilder();
            foreach (var item in persisted)
            {
                if (item.Check == "registration" && item.Status == Unavailable &&
                    item.Reason is "cost-bound-missing" or "route-unavailable")
                {
                    var index = IndexOf(builder, "registration");
                    if (index >= 0)
                        builder[index] = new("registration", Unavailable, item.Reason, item.ObservedAtUtc, null);
                }
                else if (item.Check == "credential-custody")
                {
                    var index = IndexOf(builder, "credential-custody");
                    if (index < 0) continue;
                    var effectiveExpiry = EarlierExpiry(builder[index].ExpiresAtUtc, item.ExpiresAtUtc);
                    if (item.Status == Unavailable &&
                        item.Reason is "custody-configuration-invalid" or "custody-check-failed" or "credential-not-enrolled" or "credential-withdrawn")
                    {
                        builder[index] = new("credential-custody", Unavailable, item.Reason, item.ObservedAtUtc, effectiveExpiry);
                    }
                    else if (item.Status == Stale && item.Reason == "credential-expired" &&
                        liveCredential.State is not (CredentialState.Missing or CredentialState.Withdrawn or CredentialState.Failed))
                    {
                        builder[index] = new("credential-custody", Stale, "credential-expired", item.ObservedAtUtc, effectiveExpiry);
                    }
                    else if (item.Status == Verified && item.Reason is null &&
                        liveCredential.State is not (CredentialState.Missing or CredentialState.Withdrawn or CredentialState.Failed))
                    {
                        // Exact-time expiry boundary: no renewal margin inside the shared readiness evaluator.
                        if (effectiveExpiry is { } exp && exp <= evaluatedAt)
                            builder[index] = new("credential-custody", Stale, "credential-expired", item.ObservedAtUtc, exp);
                        else
                            builder[index] = new("credential-custody", Verified, null, item.ObservedAtUtc, effectiveExpiry);
                    }
                }
            }
            return builder.ToImmutable();

            static DateTimeOffset? EarlierExpiry(DateTimeOffset? a, DateTimeOffset? b) => (a, b) switch
            {
                (null, var right) => right,
                (var left, null) => left,
                (var left, var right) => left <= right ? left : right
            };

            static int IndexOf(ImmutableArray<Check>.Builder list, string name)
            {
                for (var i = 0; i < list.Count; i++)
                    if (list[i].Name == name) return i;
                return -1;
            }
        }

        string? Restriction()
        {
            if (policy is null) return null;
            if (!policy.InheritsProviderEligibility && !policy.AllowedProviderRefs.Contains(facts.Provider, StringComparer.Ordinal))
                return "restricted-by-workspace";
            if (policy.RoutingLimit is not { } limit) return null;
            if (!limit.FundingClasses.Contains(facts.Funding.ToString(), StringComparer.Ordinal)) return "funding-restricted";
            return facts.Route is { } route && limit.ModelRevisionRefs.Contains(route.Reference, StringComparer.OrdinalIgnoreCase)
                ? null : "model-restricted";
        }
    }

    /// <param name="installation">Returns null when the running installation cannot be established.</param>
    /// <param name="credential">Reads local custody. Its second argument permits envelope verification.</param>
    internal static void Map(WebApplication app, ManagementIdentity identity, object storage, GrantAuthority? grants,
        Func<InstallationFacts?> installation, Func<string, bool, CredentialFacts> credential,
        Func<HttpContext, CryptoEvidence> transport, TimeProvider clock, Guid? personalOwner = null,
        IProviderPersistedReadinessSource? persistedEvidence = null)
    {
        app.MapGet(Route, (Func<HttpContext, Guid, Task<IResult>>)Handle);

        async Task<IResult> Handle(HttpContext context, Guid workspace)
        {
            context.Response.Headers.CacheControl = "no-store";
            var request = context.Request;
            if (workspace == Guid.Empty || request.Query.Count != 0 ||
                context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true) return Results.BadRequest();
            ApiActor? Actor(string scope) => identity.Authorize(request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context));
            var permission = WorkspaceProviderPolicyApi.Scope;
            var actor = Actor(permission);
            var personalRead = actor is null && personalOwner is { } owner &&
                Actor(WorkspaceProviderPolicyApi.PersonalReadScope) is { } reader && reader.PrincipalId == owner;
            if (personalRead)
            {
                permission = WorkspaceProviderPolicyApi.PersonalReadScope;
                actor = Actor(permission);
            }
            bool SameActor() => Actor(permission) == actor && Actor("workspace:admin") == actor && Actor("workspace:read") == actor;
            if (actor is null || !SameActor())
                return identity.AuthenticateForAudit(request.Headers.Authorization, transport(context)) is null
                    ? Results.Unauthorized() : Results.StatusCode(403);
            if (grants is null) return Results.NotFound();
            if (storage is not IWorkspaceProviderPolicies policies || storage is not IWorkspaceResponseDelivery ||
                storage is not IAtomicSchedulingStorage scheduling) return Results.StatusCode(503);
            try
            {
                using var held = grants.Hold();
                var active = grants.Read();
                bool Permitted(InstallationManagementApi.Current grant) => WorkspaceProviderPolicyApi.HasReadOrManagementGrant(
                    grant, actor.PrincipalId, workspace, personalRead, DateTimeOffset.UtcNow);
                if (!Permitted(active)) return Results.NotFound();
                bool Current()
                {
                    if (!SameActor()) return false;
                    var received = grants.Read();
                    return received.Activation == active.Activation && received.Revision == active.Revision && Permitted(received);
                }

                var read = await policies.ReadWorkspaceProviderPolicyAsync(workspace, actor.PrincipalId, Current, context.RequestAborted);
                if (read.Status != 200) return Results.StatusCode(read.Status);
                if (installation() is not { } installed) return Results.StatusCode(503);
                var schedule = SchedulingTransaction.ReadAtCurrentTime(await scheduling.ReadAsync(context.RequestAborted), clock);
                var allowance = schedule.ReadMemberCredit(workspace, actor.PrincipalId, actor.PrincipalId)?.AvailableUsd;
                // Opening a custody envelope keeps every scope and installation grant of the custody operation.
                bool Holds(string operation) => Actor(InstallationManagementApi.Scopes[operation]) == actor && active.Grants.Any(entry =>
                    entry.Principal == actor.PrincipalId && entry.Operation == operation && entry.Workspace is null &&
                    (entry.ExpiresAtUtc is null || entry.ExpiresAtUtc > DateTimeOffset.UtcNow));
                var verifyCustody = Holds(InstallationManagementApi.Providers) && Holds(InstallationManagementApi.ReadCredentials) &&
                    Holds(InstallationManagementApi.VerifyCredentialCustody);
                var now = clock.GetUtcNow();
                var payload = new View(1, workspace, now,
                    [new("providers-installed", installed.Providers.IsEmpty ? Unavailable : Configured,
                        installed.Providers.IsEmpty ? "no-provider-installed" : null, now, null)],
                    [.. installed.Providers.OrderBy(item => item.Provider, StringComparer.Ordinal).Select(item =>
                        Evaluate(item, installed.DispatchEnabled, read.Policy, credential(item.Provider, verifyCustody),
                            schedule.ReadReservationLimits(workspace, item.Provider, item.Funding), allowance, now,
                            persistedEvidence?.ReadPersistedChecks(workspace, item.Provider, now)))]);
                return await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                    new WorkspaceProjection.ProviderPolicy(workspace, read.Policy?.Revision ?? 0, null), Current, payload,
                    ProviderReadinessWire.Default.View);
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (IOException or InvalidDataException or
                UnauthorizedAccessException or InvalidOperationException or PostgreSqlPersistenceException or JsonException))
            {
                return Results.StatusCode(503);
            }
        }
    }
}
