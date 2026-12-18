using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;

namespace Confluxor.Worker.Management;

internal static partial class WorkspaceProviderPolicyApi
{
    internal const string Grant = "installation.workspace-providers.manage";
    internal const string Scope = "platform:workspace-providers:manage";
    internal const string PersonalReadScope = "platform:providers:read";
    internal const string Route = "/api/v1/configuration/workspaces/{workspace:guid}/providers/eligibility";
    private const string RoutingRoute = "/api/v1/configuration/workspaces/{workspace:guid}/providers/routing";
    internal const string RoutingScope = "workspace:routing:manage";
    private const int MaximumBody = 12 * 1024;

    internal static bool HasReadOrManagementGrant(InstallationManagementApi.Current current, Guid principal,
        Guid workspace, bool personalRead, DateTimeOffset now) => current.Grants.Any(entry =>
        entry.Principal == principal && (entry.ExpiresAtUtc is null || entry.ExpiresAtUtc > now) &&
        (personalRead
            ? entry.Operation == InstallationManagementApi.Providers && entry.Workspace is null
            : entry.Operation == Grant && entry.Workspace == workspace));

    internal sealed record SubscriptionInputCeiling(string Provider, SubscriptionInputLimits Limits, string Source);
    private sealed record SubscriptionInputLimitView(string Provider, int MaximumWords, int MaximumSerializedBytes,
        string Source, int CeilingWords, int CeilingSerializedBytes);

    internal sealed record Baseline(string Revision, ImmutableArray<string> Eligible)
    {
        public ImmutableArray<SubscriptionInputCeiling> SubscriptionInputCeilings { get; init; } = [];
        public ImmutableArray<WorkspaceModelRevision> Models { get; init; } = [];
        public string RoutingRevision => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"workspace-routing-baseline-v1\n{Revision}\n{string.Join('\n', Models.Select(model => model.Reference))}")));
    }
    private sealed record PolicyView(int Version, Guid Workspace, long Revision, string InstallationRevision,
        Guid? Operation, ImmutableArray<string>? AllowedProviderRefs, ImmutableArray<string> EligibleProviderRefs,
        ImmutableArray<string> EffectiveProviderRefs)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ImmutableArray<SubscriptionInputLimitView> SubscriptionInputLimits { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ImmutableArray<WorkspaceSubscriptionInputLimit> SubscriptionInputLimitOverrides { get; init; }
    }
    private sealed record PolicyReceipt(int Version, Guid Workspace, long Revision, string InstallationRevision,
        Guid Operation, ImmutableArray<string>? AllowedProviderRefs)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ImmutableArray<SubscriptionInputLimitView> SubscriptionInputLimits { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ImmutableArray<WorkspaceSubscriptionInputLimit> SubscriptionInputLimitOverrides { get; init; }
    }
    private sealed record Request([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedRevision, [property: JsonRequired] string ExpectedInstallationRevision,
        [property: JsonRequired] ImmutableArray<string> AllowedProviderRefs)
    {
        public ImmutableArray<WorkspaceSubscriptionInputLimit> SubscriptionInputLimitOverrides { get; init; }
        public bool PreserveProviderEligibility { get; init; }
    }
    private sealed record RoutingRequest([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedRevision, [property: JsonRequired] string ExpectedInstallationRevision,
        [property: JsonRequired] ImmutableArray<string> AllowedProviderRefs, [property: JsonRequired] WorkspaceRoutingLimit RoutingLimit);
    private sealed record RoutingView(int Version, Guid Workspace, long Revision, string InstallationRevision, Guid? Operation,
        ImmutableArray<string>? AllowedProviderRefs, ImmutableArray<string> EligibleProviderRefs,
        ImmutableArray<WorkspaceModelRevision> EligibleModels, WorkspaceRoutingLimit? RoutingLimit);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Request))]
    [JsonSerializable(typeof(PolicyView))]
    [JsonSerializable(typeof(PolicyReceipt))]
    [JsonSerializable(typeof(RoutingRequest))]
    [JsonSerializable(typeof(RoutingView))]
    private sealed partial class WorkspaceProviderPolicyWire : JsonSerializerContext;

    internal static Baseline FromInstallation(ProviderRegistry registry, string catalogRevision,
        ManagementOperationalConfiguration configuration, EngineeringOperationalControls? controls,
        Func<string, WorkspaceModelRevision?>? model = null,
        Func<string, SubscriptionInputCeiling?>? subscriptionInput = null)
    {
        var eligible = registry.ListEnabled().Select(registration => registration.Capabilities.ProviderId)
            .Where(provider => !configuration.DisabledProviders.Contains(provider))
            .Where(provider => controls?.MayDispatch(provider) ?? configuration.DispatchEnabled)
            .Order(StringComparer.Ordinal).ToImmutableArray();
        if (eligible.Any(provider => !WorkspaceProviderPolicy.ValidProvider(provider)))
            throw new InvalidOperationException("Invalid installed provider eligibility.");
        var ceilings = eligible.Select(provider => subscriptionInput?.Invoke(provider)).OfType<SubscriptionInputCeiling>()
            .OrderBy(item => item.Provider, StringComparer.Ordinal).ToImmutableArray();
        if (ceilings.Any(item => !eligible.Contains(item.Provider, StringComparer.Ordinal) || !item.Limits.ValidPersonalWire ||
            item.Source is not ("default" or "route")) ||
            ceilings.Select(item => item.Provider).Distinct(StringComparer.Ordinal).Count() != ceilings.Length)
            throw new InvalidOperationException("Invalid installed subscription input limits.");
        var canonical = $"workspace-provider-baseline-v1\n{catalogRevision}\n{configuration.PolicyDigest()}\n{string.Join('\n', eligible)}";
        if (!ceilings.IsEmpty)
            canonical += "\nsubscription-input-limits-v1\n" + string.Join('\n', ceilings.Select(item =>
                FormattableString.Invariant($"{item.Provider},{item.Limits.MaximumWords},{item.Limits.MaximumSerializedBytes},{item.Source}")));
        var revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return new(revision, eligible)
        {
            Models = eligible.Select(provider => model?.Invoke(provider)).OfType<WorkspaceModelRevision>()
                .OrderBy(item => item.Reference, StringComparer.Ordinal).ToImmutableArray(),
            SubscriptionInputCeilings = ceilings
        };
    }

    internal static void Map(WebApplication app, ManagementIdentity identity, object storage,
        string? grants, Guid? deployment, Func<Baseline?> installation, Func<HttpContext, CryptoEvidence> transport,
        Func<IDisposable>? holdEpoch = null, Guid? personalOwner = null)
    {
        app.MapGet(Route, (Func<HttpContext, Guid, Task<IResult>>)((context, workspace) => Handle(context, workspace, change: false)));
        app.MapPost(Route, (Func<HttpContext, Guid, Task<IResult>>)((context, workspace) => Handle(context, workspace, change: true)));
        app.MapGet(RoutingRoute, (Func<HttpContext, Guid, Task<IResult>>)((context, workspace) => Handle(context, workspace, change: false, routing: true)));
        app.MapPost(RoutingRoute, (Func<HttpContext, Guid, Task<IResult>>)((context, workspace) => Handle(context, workspace, change: true, routing: true)));

        async Task<IResult> Handle(HttpContext context, Guid workspace, bool change, bool routing = false)
        {
            context.Response.Headers.CacheControl = "no-store";
            var request = context.Request;
            if (workspace == Guid.Empty || request.Query.Count != 0) return Results.BadRequest();
            if (change && request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode >= 400 &&
                        context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize == 0)
                        context.Response.Headers.Connection = "close";
                    return Task.CompletedTask;
                });
            ApiActor? Actor(string permission) => identity.Authorize(request.Headers.Authorization,
                permission, ApiIdentityKind.User, transport(context));
            var actor = Actor(Scope);
            var permission = Scope;
            var personalRead = actor is null && !change && !routing && personalOwner is { } owner &&
                Actor(PersonalReadScope) is { } reader && reader.PrincipalId == owner;
            if (personalRead)
            {
                permission = PersonalReadScope;
                actor = Actor(permission);
            }
            if (actor is null || !SameActor())
                return routing && Actor("workspace:read") is not null ? Results.NotFound() : Results.Unauthorized();
            bool SameActor() => Actor("workspace:admin") == actor && Actor("workspace:read") == actor &&
                (!routing || Actor(RoutingScope) == actor);
            if (grants == null || deployment is not { } installationId) return Results.NotFound();
            if (storage is not IWorkspaceProviderPolicies policies || storage is not IWorkspaceResponseDelivery)
                return Results.StatusCode(503);
            try
            {
                InstallationManagementApi.Current active;
                using (InstallationGrantActivation.Hold(grants, writer: false))
                    active = InstallationGrantActivation.Read(grants, installationId);
                bool Permitted(InstallationManagementApi.Current grant) =>
                    HasReadOrManagementGrant(grant, actor.PrincipalId, workspace, personalRead, DateTimeOffset.UtcNow);
                if (!Permitted(active)) return Results.NotFound();
                var baseline = installation();
                if (baseline is null) return Results.StatusCode(503);
                string? Revision(Baseline? candidate) => routing ? candidate?.RoutingRevision : candidate?.Revision;
                var baselineRevision = Revision(baseline)!;
                var grantRevision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"installation-grant-activation-v1\n{active.Activation:D}\n{active.Revision}")));
                bool Current()
                {
                    if (Actor(permission) != actor || !SameActor() || Revision(installation()) != baselineRevision) return false;
                    var received = InstallationGrantActivation.Read(grants, installationId);
                    return received.Activation == active.Activation && received.Revision == active.Revision && Permitted(received);
                }

                if (!change)
                {
                    if (context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                        return Results.BadRequest();
                    using var readGrant = InstallationGrantActivation.Hold(grants, writer: false);
                    using var readEpoch = routing ? holdEpoch?.Invoke() : null;
                    var read = await policies.ReadWorkspaceProviderPolicyAsync(workspace, actor.PrincipalId, Current,
                        context.RequestAborted);
                    if (read.Status != 200) return Results.StatusCode(read.Status);
                    var selection = read.Policy;
                    if (routing)
                        return await WriteRouting(selection, null);
                    var payload = new PolicyView(1, workspace, selection?.Revision ?? 0, baseline.Revision,
                        selection?.Operation, ExplicitProviders(selection), baseline.Eligible, EffectiveProviders(selection))
                    {
                        SubscriptionInputLimits = EffectiveLimits(selection),
                        SubscriptionInputLimitOverrides = Overrides(selection)
                    };
                    return await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                        new WorkspaceProjection.ProviderPolicy(workspace, payload.Revision, null), Current, payload, WorkspaceProviderPolicyWire.Default.PolicyView);
                }

                // Reject cross-workspace actors before consuming a mutation body.
                if ((await policies.ReadWorkspaceProviderPolicyAsync(workspace, actor.PrincipalId, Current,
                    context.RequestAborted)).Status != 200) return Results.NotFound();
                if (!request.HasJsonContentType() || request.ContentLength is not (> 0 and <= MaximumBody) ||
                    request.Headers.ContainsKey("Transfer-Encoding") || request.Headers.ContainsKey("Content-Encoding") ||
                    context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } limit)
                    return Results.BadRequest();
                limit.MaxRequestBodySize = MaximumBody;
                var bytes = new byte[(int)request.ContentLength];
                await request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
                if (await request.Body.ReadAsync(new byte[1], context.RequestAborted) != 0) return Results.BadRequest();
                WorkspaceProviderChange? body;
                if (routing)
                {
                    var input = JsonSerializer.Deserialize(bytes, WorkspaceProviderPolicyWire.Default.RoutingRequest);
                    body = input is { Version: 2, RoutingLimit.Valid: true } ? new(input.Operation, input.ExpectedRevision,
                        input.ExpectedInstallationRevision, input.AllowedProviderRefs)
                        { RoutingLimit = input.RoutingLimit, InstallationModels = baseline.Models } : null;
                }
                else
                {
                    var input = JsonSerializer.Deserialize(bytes, WorkspaceProviderPolicyWire.Default.Request);
                    body = input is { Version: 1 } ? new(input.Operation, input.ExpectedRevision,
                        input.ExpectedInstallationRevision, input.AllowedProviderRefs)
                    {
                        PreserveProviderEligibility = input.PreserveProviderEligibility,
                        SubscriptionInputLimitOverrides = input.SubscriptionInputLimitOverrides,
                        InstallationSubscriptionInputCeilings = baseline.SubscriptionInputCeilings.Select(item =>
                            new WorkspaceSubscriptionInputLimit(item.Provider, item.Limits.MaximumWords, item.Limits.MaximumSerializedBytes)).ToImmutableArray()
                    } : null;
                }
                if (body is null || body.Operation == Guid.Empty || body.ExpectedRevision is < 0 or long.MaxValue ||
                    !WorkspaceProviderPolicy.ValidRevision(body.ExpectedInstallationRevision) || !WorkspaceProviderPolicy.ValidProviders(body.AllowedProviderRefs) ||
                    body.PreserveProviderEligibility && body.SubscriptionInputLimitOverrides.IsDefault ||
                    !body.SubscriptionInputLimitOverrides.IsDefault && !WorkspaceSubscriptionInputLimit.ValidOverrides(body.SubscriptionInputLimitOverrides))
                    return Results.BadRequest();
                using var writeGrant = InstallationGrantActivation.Hold(grants, writer: false);
                using var writeEpoch = routing ? holdEpoch?.Invoke() : null;
                var result = await policies.SetWorkspaceProviderPolicyAsync(workspace, actor.PrincipalId, installationId,
                    grantRevision, baselineRevision, baseline.Eligible, body,
                    Current, context.RequestAborted);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                if (result.Policy is not { } receipt) return Results.StatusCode(result.Status);
                if (routing) return await WriteRouting(receipt, receipt.Operation);
                var response = new PolicyReceipt(1, workspace, receipt.Revision, receipt.InstallationRevision,
                    receipt.Operation, ExplicitProviders(receipt))
                {
                    SubscriptionInputLimits = EffectiveLimits(receipt),
                    SubscriptionInputLimitOverrides = body.SubscriptionInputLimitOverrides.IsDefault ? Overrides(receipt) : receipt.SubscriptionInputLimitOverrides
                };
                return await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                    new WorkspaceProjection.ProviderPolicy(workspace, receipt.Revision, receipt.Operation),
                    Current, response, WorkspaceProviderPolicyWire.Default.PolicyReceipt);

                ImmutableArray<string>? ExplicitProviders(WorkspaceProviderPolicy? selected) =>
                    selected is { InheritsProviderEligibility: false } ? selected.AllowedProviderRefs : null;

                ImmutableArray<string> EffectiveProviders(WorkspaceProviderPolicy? selected) =>
                    ExplicitProviders(selected) is { } allowed
                        ? baseline.Eligible.Intersect(allowed, StringComparer.Ordinal).ToImmutableArray() : baseline.Eligible;

                ImmutableArray<WorkspaceSubscriptionInputLimit> Overrides(WorkspaceProviderPolicy? selected) =>
                    baseline.SubscriptionInputCeilings.IsEmpty && selected?.SubscriptionInputLimitOverrides.IsEmpty != false
                        ? default : selected?.SubscriptionInputLimitOverrides ?? [];

                ImmutableArray<SubscriptionInputLimitView> EffectiveLimits(WorkspaceProviderPolicy? selected)
                {
                    if (baseline.SubscriptionInputCeilings.IsEmpty) return default;
                    var effective = EffectiveProviders(selected);
                    return baseline.SubscriptionInputCeilings.Where(item => effective.Contains(item.Provider, StringComparer.Ordinal))
                        .Select(item =>
                        {
                            var limits = selected?.EffectiveSubscriptionInputLimits(item.Provider, item.Limits) ?? item.Limits;
                            var source = selected?.SubscriptionInputLimitOverrides.Any(value => value.Provider == item.Provider) == true
                                ? "workspace" : item.Source;
                            return new SubscriptionInputLimitView(item.Provider, limits.MaximumWords, limits.MaximumSerializedBytes,
                                source, item.Limits.MaximumWords, item.Limits.MaximumSerializedBytes);
                        }).ToImmutableArray();
                }

                Task<IResult> WriteRouting(WorkspaceProviderPolicy? selected, Guid? receipt)
                {
                    var payload = new RoutingView(2, workspace, selected?.Revision ?? 0,
                        receipt.HasValue ? selected!.InstallationRevision : baselineRevision, selected?.Operation,
                        ExplicitProviders(selected), baseline.Eligible, baseline.Models, selected?.RoutingLimit);
                    return WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                        new WorkspaceProjection.ProviderPolicy(workspace, payload.Revision, receipt),
                        Current, payload, WorkspaceProviderPolicyWire.Default.RoutingView);
                }
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (EndOfStreamException or JsonException))
            {
                return Results.BadRequest();
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (IOException or InvalidDataException or
                UnauthorizedAccessException or InvalidOperationException or PostgreSqlPersistenceException))
            {
                return Results.StatusCode(503);
            }
        }
    }
}
