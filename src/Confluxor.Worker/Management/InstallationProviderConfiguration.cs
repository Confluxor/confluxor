using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string ProviderConfigurationRead = "installation.providers.configure";
    private const string ProviderConfigurationPath = "/api/v1/platform/provider-configuration";
    private sealed record ProviderInputLimitRequest(
        [property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedRevision, [property: JsonRequired] string Provider,
        [property: JsonRequired] int MaximumWords, [property: JsonRequired] int MaximumSerializedBytes);
    private sealed record ProviderInputLimitView(string Provider, int MaximumWords, int MaximumSerializedBytes, string Source)
    {
        public SubscriptionInputLimits? StoredOverride { get; init; }
        public PersonalBuildLimits? QualifiedBuildBudget { get; init; }
    }
    private sealed record ProviderInputLimitResponse(int Version, long Revision, ProviderInputLimitView[] Routes);

    private static async Task<GenerationReply> ProviderInputLimitsLifecycle(HttpContext context, bool change,
        Guid deployment, Guid actor, string grant, ProviderRegistry? registry,
        Func<string, Confluxor.Worker.Inference.QualifiedGateway?>? qualifiedRoute,
        ISubscriptionInputLimitConfiguration? store, Func<bool> current, Func<IDisposable> hold)
    {
        if (context.Request.Query.Count != 0 || !change &&
            context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true) return new(400);
        if (registry is null || qualifiedRoute is null || store is null) return new(409);
        var providers = registry.ListRegistered().Select(provider => qualifiedRoute(provider.Capabilities.ProviderId))
            .OfType<Confluxor.Worker.Inference.QualifiedGateway>()
            .Where(route => route.LocalSubscriptionLimits is not null)
            .ToDictionary(route => route.Route.ProviderId, StringComparer.Ordinal);
        var input = change ? await ReadProviderChange(context, ProviderConfigWire.Default.ProviderInputLimitRequest) : null;
        using var grantLease = hold();
        bool Current() => current();
        if (!Current()) return new(403);
        var ct = context.RequestAborted;
        if (change)
        {
            if (input is not { Version: 1, ExpectedRevision: >= 0 and < long.MaxValue } || input.Operation == Guid.Empty ||
                !WorkspaceProviderPolicy.ValidProvider(input.Provider))
                return new(400);
            var limits = new SubscriptionInputLimits(input.MaximumWords, input.MaximumSerializedBytes);
            if (!limits.ValidStoredOverride) return new(400);
            if (!providers.TryGetValue(input.Provider, out var route)) return new(422);
            if (route.PersonalBuildBudget is not null
                ? !limits.Within(route.LocalSubscriptionLimits!)
                : !limits.Valid)
                return new(422);
            var status = await store.ChangeSubscriptionInputLimitsAsync(deployment, actor, grant,
                new(input.Operation, input.ExpectedRevision, input.Provider, limits), Current, ct);
            if (status != 200) return new(status);
        }
        var state = await store.ReadSubscriptionInputLimitsAsync(deployment, ct, input is null ? null : input.ExpectedRevision + 1);
        var routes = providers.Values.OrderBy(route => route.Route.ProviderId, StringComparer.Ordinal).Select(route =>
        {
            var stored = state.Ceilings.SingleOrDefault(entry => entry.Provider == route.Route.ProviderId);
            var limits = route.EffectiveDeploymentInput(stored?.Limits);
            return new ProviderInputLimitView(route.Route.ProviderId, limits.MaximumWords, limits.MaximumSerializedBytes,
                stored is null && route.Evidence.SubscriptionInputLimits is null ? "default" : "route")
            {
                StoredOverride = stored?.Limits,
                QualifiedBuildBudget = route.PersonalBuildBudget is { } budget
                    ? budget.Resolve(route.DedicatedSubscriptionRoute) with { Input = limits } : null
            };
        }).ToArray();
        return Current() ? new(200, JsonSerializer.SerializeToUtf8Bytes(new ProviderInputLimitResponse(1, state.Revision, routes),
            ProviderConfigWire.Default.ProviderInputLimitResponse)) : new(403);
    }

    private sealed record ProviderPlanRequest([property: JsonRequired] int Version, [property: JsonRequired] long ExpectedVersion,
        [property: JsonRequired] string ExpectedInventory, [property: JsonRequired] Guid Generation);
    private sealed record ProviderStageRequest([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedVersion, [property: JsonRequired] string ExpectedInventory,
        [property: JsonRequired] Guid Generation, [property: JsonRequired] string PlanDigest);
    internal sealed record ConfiguredRoute(string? Provider, string? Model, string? ModelRevision, bool Enabled, string Funding,
        string Location, string? Adapter, string? CredentialMechanism, string? EvidenceRevision, DateTimeOffset? QualifiedAtUtc,
        DateTimeOffset? StatusExpiresAtUtc, int? InputTokens, int? OutputTokens, string Qualification,
        string? ExecutionMode, string[] EnrolledRoles);
    internal sealed record ProviderProfile(Guid Generation, string Revision, string Profile, string Routing,
        bool HasEnrolledFallback, string[] Roles, ConfiguredRoute[] Providers);
    private sealed record ProviderRollback(long Version, Guid Generation, string Revision);
    private sealed record ProviderSelection(long Version, Guid Generation, string Inventory, string Action);
    private sealed record ProviderConfigurationState(int Version, string Owner, long ExpectedVersion, string? Inventory,
        Guid? DefaultGeneration, Guid? RunningGeneration, long LoadedVersion, ProviderSelection? Selected, ProviderSelection? Latest,
        ProviderRollback[] RollbackTargets, ProviderProfile[] Generations, bool DispatchEnabled, string[] StoppedProviders);
    private sealed record ProviderPlan(int Version, long ExpectedVersion, string Inventory, Guid Generation,
        string Revision, string PlanDigest, bool RestartRequired);
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(ProviderInputLimitRequest))]
    [JsonSerializable(typeof(ProviderInputLimitResponse))]
    [JsonSerializable(typeof(ProviderPlanRequest))]
    [JsonSerializable(typeof(ProviderStageRequest))]
    [JsonSerializable(typeof(ProviderConfigurationState))]
    [JsonSerializable(typeof(ProviderPlan))]
    private sealed partial class ProviderConfigWire : JsonSerializerContext;

    private static string PlanSeal(long version, string inventory, Guid generation, string revision) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            FormattableString.Invariant($"orchestrix-provider-plan-v1\n{version}\n{inventory}\n{generation:D}\n{revision}"))));

    private static bool CurrentProviderSelection(EngineeringGenerations enrollment, EngineeringGeneration generation)
    {
        var view = enrollment.Views.Single(item => item.Generation == generation.Id);
        var catalog = enrollment.Catalogs[generation.Id];
        return view.Providers.All(provider => !provider.Enabled || catalog.QualifiedRegistrationCurrent(provider.Id));
    }

    private static string? PublicProvider(string? value) =>
        Confluxor.Core.Scheduling.WorkspaceProviderPolicy.ValidProvider(value) &&
        !Confluxor.Core.Context.ContextDisclosure.ContainsCredential(value) ? value : null;

    private static string? PublicLabel(string? value) =>
        value is { Length: >= 1 and <= 128 } && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_') &&
        !Confluxor.Core.Context.ContextDisclosure.ContainsCredential(value) ? value : null;

    private static ProviderProfile ProjectProviderProfile(EngineeringGenerations enrollment, EngineeringGenerations.View view)
    {
        var catalog = enrollment.Catalogs[view.Generation];
        return new(view.Generation, view.Revision, view.Profile, view.Routing, catalog.ConfiguredFallback, view.Roles,
            view.Providers.Select(provider =>
            {
                var evidence = catalog.CredentialRoute(provider.Id);
                return new ConfiguredRoute(PublicProvider(provider.Id), PublicLabel(provider.Model), PublicLabel(evidence?.Evidence.ModelRevision),
                    provider.Enabled, provider.Funding, provider.Location,
                    evidence is null ? null : evidence.Evidence.Native != null ? "qualified-native" : evidence.NativeChat ? "qualified-isolated-chat" : "qualified-gateway",
                    evidence is null ? null : evidence.Evidence.Native != null ? "instrument-issuer-bearer" : "gateway-bearer",
                    evidence?.EvidenceDigest.ToLowerInvariant(), evidence?.VerifiedAt, evidence?.StatusExpiresAt,
                    evidence?.InputTokens, evidence?.OutputTokens,
                    !provider.Enabled ? "disabled" : evidence is null ? catalog.IsOfflineRehearsal ? "rehearsal" : "unknown" :
                    evidence.Current && evidence.Clock.GetUtcNow() < evidence.StatusExpiresAt ? "retained-qualified" : "stale",
                    evidence is null ? null : "PureInference", catalog.ConfiguredRoles(provider.Id));
            }).ToArray());
    }

    private static ProviderSelection? ProjectSelection(EngineeringGenerationEvent? record) => record == null ? null :
        new(record.Version, record.Generation.Id, record.Inventory, record.Action.ToString().ToLowerInvariant());

    private static async Task<T?> ReadProviderChange<T>(HttpContext context, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> json)
        where T : class
    {
        var request = context.Request;
        if (!request.HasJsonContentType() || request.ContentLength is not (> 0 and <= 2048) || request.Headers.ContainsKey("Transfer-Encoding") ||
            request.Headers.ContainsKey("Content-Encoding") || context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } limit)
            return null;
        limit.MaxRequestBodySize = 2048;
        try
        {
            var bytes = new byte[(int)request.ContentLength];
            await request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
            if (await request.Body.ReadAsync(new byte[1], context.RequestAborted) != 0) return null;
            return JsonSerializer.Deserialize(bytes, json);
        }
        catch (Exception error) when (error is JsonException or EndOfStreamException) { return null; }
    }

    private static async Task<GenerationReply> ProviderConfigurationLifecycle(HttpContext context,
        string? action, Guid deployment, Guid actor, string grant, ManagementOperationalConfiguration config,
        EngineeringGenerations? enrolled, IEngineeringGenerationStore? store, Func<bool> current, Func<IDisposable> hold)
    {
        var ct = context.RequestAborted;
        if (enrolled == null)
            return action == null
                ? new(200, JsonSerializer.SerializeToUtf8Bytes(new ProviderConfigurationState(1, "deployment", 0, null,
                    null, null, 0, null, null, [], [], config.DispatchEnabled, []), ProviderConfigWire.Default.ProviderConfigurationState))
                : new(409);
        if (store == null) return new(503, null);
        if (!enrolled.CurrentFiles()) return new(409, null);
        if (action is null or "plan")
        {
            var plan = action == "plan" ? await ReadProviderChange(context, ProviderConfigWire.Default.ProviderPlanRequest) : null;
            if (action == "plan" && (plan is not { Version: 1, ExpectedVersion: >= 0 } || plan.Generation == Guid.Empty ||
                !EngineeringGenerationInventory.Digest(plan.ExpectedInventory))) return new(400, null);
            var state = await store.ReadEngineeringGenerationsAsync(deployment, ct);
            if (!enrolled.Approved.CanFollow(state.Latest?.Inventory) ||
                state.Selected is { } selected && !enrolled.Approved.Approved(selected.Generation)) return new(409, null);
            if (plan != null)
            {
                if (plan.ExpectedVersion != state.Version || plan.ExpectedInventory != enrolled.Approved.Revision) return new(409, null);
                var target = enrolled.Views.SingleOrDefault(view => view.Generation == plan.Generation);
                if (target == null || !CurrentProviderSelection(enrolled, new(target.Generation, target.Revision))) return new(422, null);
                return new(200, JsonSerializer.SerializeToUtf8Bytes(new ProviderPlan(1, state.Version, plan.ExpectedInventory,
                    target.Generation, target.Revision, PlanSeal(state.Version, plan.ExpectedInventory, target.Generation, target.Revision), true),
                    ProviderConfigWire.Default.ProviderPlan));
            }
            ProviderRollback[] rollback = state.Selected == null ? [] :
                [.. state.PriorSelections.Where(e => enrolled.Approved.Approved(e.Generation))
                    .Select(e => new ProviderRollback(e.Version, e.Generation.Id, e.Generation.Revision)),
                    new(0, enrolled.Approved.Default.Id, enrolled.Approved.Default.Revision)];
            var view = new ProviderConfigurationState(1, "managed", state.Version, enrolled.Approved.Revision,
                enrolled.Approved.Default.Id, enrolled.RunningGeneration, enrolled.LoadedVersion, ProjectSelection(state.Selected),
                ProjectSelection(state.Latest), rollback, enrolled.Views.Select(v => ProjectProviderProfile(enrolled, v)).ToArray(),
                config.DispatchEnabled, config.DisabledProviders.Where(provider => PublicProvider(provider) != null).ToArray());
            return new(200, JsonSerializer.SerializeToUtf8Bytes(view, ProviderConfigWire.Default.ProviderConfigurationState));
        }

        EngineeringGenerationCommand command;
        if (action == "stage")
        {
            var stage = await ReadProviderChange(context, ProviderConfigWire.Default.ProviderStageRequest);
            if (stage is not { Version: 1, ExpectedVersion: >= 0 } || stage.Operation == Guid.Empty || stage.Generation == Guid.Empty ||
                !EngineeringGenerationInventory.Digest(stage.ExpectedInventory) || !EngineeringGenerationInventory.Digest(stage.PlanDigest)) return new(400, null);
            var target = enrolled.Views.SingleOrDefault(view => view.Generation == stage.Generation);
            if (target == null) return new(422, null);
            if (stage.PlanDigest != PlanSeal(stage.ExpectedVersion, stage.ExpectedInventory, stage.Generation, target.Revision)) return new(409, null);
            command = new(stage.Operation, stage.ExpectedVersion, stage.ExpectedInventory, InstallationControlAction.Stage, 0, stage.Generation);
        }
        else if (action is "activate" or "rollback")
        {
            var transition = await ReadProviderChange(context, GenerationWire.Default.GenerationRequest);
            if (transition is not { Version: 1, Generation: null } || transition.Operation == Guid.Empty) return new(400, null);
            command = new(transition.Operation, transition.ExpectedVersion, transition.ExpectedInventory,
                action == "activate" ? InstallationControlAction.Activate : InstallationControlAction.Rollback, transition.SourceVersion, null);
        }
        else return new(400, null);
        using var authority = hold();
        if (!current()) return new(403, null);
        if (!enrolled.CurrentFiles()) return new(409, null);
        var qualified = enrolled.Approved.WithSelectionCheck(value => CurrentProviderSelection(enrolled, value));
        var result = await store.ChangeEngineeringGenerationAsync(deployment, actor, grant, qualified, command,
            () => enrolled.CurrentFiles() && current(), ct);
        return GenerationReply.Complete(result, command.Operation,
            saved => JsonSerializer.SerializeToUtf8Bytes(GenerationResponse(saved)!, GenerationWire.Default.GenerationEvent));
    }

    private static string? ProviderConfigurationEffect(string? action) => action switch
    {
        "stage" => EngineeringStage,
        "activate" => EngineeringActivate,
        "rollback" => EngineeringRollback,
        _ => null,
    };
}
