using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string EngineeringRead = "installation.engineering.read", EngineeringStage = "installation.engineering.stage",
        EngineeringActivate = "installation.engineering.activate", EngineeringRollback = "installation.engineering.rollback";
    private static bool EngineeringMutation(string? operation) => operation is EngineeringStage or EngineeringActivate or EngineeringRollback;
    private sealed record GenerationRequest([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedVersion, [property: JsonRequired] string ExpectedInventory,
        [property: JsonRequired] long SourceVersion, [property: JsonRequired] Guid? Generation);
    internal sealed record GenerationEvent(long Version, Guid Operation, Guid Actor, string Action, long SourceVersion,
        string Inventory, Guid Generation, string Revision);
    internal sealed record GenerationState(string Owner, long Version, string? Inventory, Guid? DefaultGeneration, Guid? RunningGeneration,
        long LoadedVersion, GenerationEvent? Selected, GenerationEvent? Latest, long[] RollbackVersions, EngineeringGenerations.View[] Generations);
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(GenerationRequest))]
    [JsonSerializable(typeof(GenerationState))]
    [JsonSerializable(typeof(GenerationEvent))]
    private sealed partial class GenerationWire : JsonSerializerContext;

    private static GenerationEvent? GenerationResponse(EngineeringGenerationEvent? item) => item == null ? null :
        new(item.Version, item.Operation, item.Actor, item.Action.ToString().ToLowerInvariant(), item.SourceVersion, item.Inventory, item.Generation.Id, item.Generation.Revision);

    private sealed record GenerationReply(int Status, byte[]? Payload = null, Guid? Operation = null)
    {
        internal string? RefusedCommandDigest { get; init; }

        internal static GenerationReply Complete((int Status, EngineeringGenerationEvent? Event) result, Guid operation,
            Func<EngineeringGenerationEvent, byte[]> serialize) => result.Event switch
        {
            null => new(result.Status, Operation: operation),
            { } saved when saved.Operation == operation => new(result.Status, serialize(saved), operation),
            _ => new(StatusCodes.Status503ServiceUnavailable, Operation: operation)
        };
    }

    private static async Task<GenerationReply> GenerationLifecycle(HttpContext context, string operation, Guid deployment,
        Guid actor, string grant, EngineeringGenerations? configured, IEngineeringGenerationStore? store, Func<bool> current, Func<IDisposable> hold)
    {
        var request = context.Request;
        var token = context.RequestAborted;
        if (operation == EngineeringRead)
        {
            if (request.ContentLength is > 0 || request.Headers.ContainsKey("Transfer-Encoding")) return new(400, null);
            if (configured != null && store == null) return new(503, null);
            var state = configured == null ? new EngineeringGenerationState(0, null, null, []) : await store!.ReadEngineeringGenerationsAsync(deployment, token);
            if (configured != null && (!configured.CurrentFiles() || !configured.Approved.CanFollow(state.Latest?.Inventory) ||
                state.Selected != null && !configured.Approved.Approved(state.Selected.Generation))) return new(409, null);
            long[] rollback = state.Selected == null || configured == null ? [] :
                [.. state.PriorSelections.Where(e => configured.Approved.Approved(e.Generation)).Select(e => e.Version), 0];
            var result = new GenerationState(configured == null ? "deployment" : "managed", state.Version, configured?.Approved.Revision,
                configured?.Approved.Default.Id, configured?.RunningGeneration, configured?.LoadedVersion ?? 0, GenerationResponse(state.Selected),
                GenerationResponse(state.Latest), rollback, configured?.Views ?? []);
            return new(200, JsonSerializer.SerializeToUtf8Bytes(result, GenerationWire.Default.GenerationState));
        }
        if (configured == null) return new(409, null);
        if (store == null) return new(503, null);
        if (!request.HasJsonContentType() || request.ContentLength is not (> 0 and <= 2048) || request.Headers.ContainsKey("Transfer-Encoding") ||
            request.Headers.ContainsKey("Content-Encoding") || context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } limit)
            return new(400, null);
        limit.MaxRequestBodySize = 2048;
        GenerationRequest? body;
        try
        {
            var bytes = new byte[(int)request.ContentLength];
            await request.Body.ReadExactlyAsync(bytes, token);
            if (await request.Body.ReadAsync(new byte[1], token) != 0) return new(400, null);
            body = JsonSerializer.Deserialize(bytes, GenerationWire.Default.GenerationRequest);
        }
        catch (Exception error) when (error is JsonException or EndOfStreamException) { return new(400, null); }
        if (body is not { Version: 1 } || body.Operation == Guid.Empty) return new(400, null);
        var action = operation switch
        {
            EngineeringStage => InstallationControlAction.Stage,
            EngineeringActivate => InstallationControlAction.Activate,
            EngineeringRollback => InstallationControlAction.Rollback,
            _ => throw new InvalidOperationException("Unknown generation operation.")
        };
        using var lease = hold();
        if (!current()) return new(403, null);
        if (!configured.CurrentFiles()) return new(409, null);
        var qualified = configured.Approved.WithSelectionCheck(value => CurrentProviderSelection(configured, value));
        var resultChange = await store.ChangeEngineeringGenerationAsync(deployment, actor, grant, qualified,
            new(body.Operation, body.ExpectedVersion, body.ExpectedInventory, action, body.SourceVersion, body.Generation), () => configured.CurrentFiles() && current(), token);
        return GenerationReply.Complete(resultChange, body.Operation,
            saved => JsonSerializer.SerializeToUtf8Bytes(GenerationResponse(saved)!, GenerationWire.Default.GenerationEvent));
    }
}
