using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string ProviderConfigurationRead = "installation.providers.configure";
    private const string ProviderConfigurationPath = "/api/v1/platform/provider-configuration";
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
        Orchestrix.Core.Scheduling.WorkspaceProviderPolicy.ValidProvider(value) &&
        !Orchestrix.Core.Context.ContextDisclosure.ContainsCredential(value) ? value : null;

    private static string? PublicLabel(string? value) =>
        value is { Length: >= 1 and <= 128 } && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_') &&
        !Orchestrix.Core.Context.ContextDisclosure.ContainsCredential(value) ? value : null;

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
