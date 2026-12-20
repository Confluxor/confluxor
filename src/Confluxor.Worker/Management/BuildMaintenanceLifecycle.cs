using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Confluxor.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal sealed record MaintenanceRequest([property: JsonRequired] int Version,
        [property: JsonRequired] Guid Operation, [property: JsonRequired] long ExpectedEpoch, [property: JsonRequired] bool Enabled);

    internal sealed record MaintenanceResponse(string Status, BuildMaintenanceState State, string? Reason);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(MaintenanceRequest))]
    [JsonSerializable(typeof(MaintenanceResponse))]
    private sealed partial class MaintenanceJson : JsonSerializerContext;

    private static async Task<(int Status, byte[]? Payload)> BuildMaintenanceLifecycle(HttpContext context, Guid deployment,
        Guid actor, ManagementOperationalConfiguration running, IBuildMaintenanceStore? store, Func<bool> current, Func<IDisposable> holdGrant)
    {
        const int commandBytes = 1024;
        var request = context.Request;
        var token = context.RequestAborted;
        if (request.Query.Count != 0 || request.Headers.ContainsKey("Transfer-Encoding")) return (400, null);
        if (store is null) return (503, null);
        if (HttpMethods.IsGet(request.Method))
        {
            if (request.ContentLength is > 0) return (400, null);
            return await store.ReadBuildMaintenanceAsync(token) is { } state && current()
                ? Reply(200, "Read", state, null) : (503, null);
        }

        if (!request.HasJsonContentType() || request.ContentLength is not (> 0 and <= commandBytes) ||
            request.Headers.ContainsKey("Content-Encoding") ||
            context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } limit)
            return (400, null);
        limit.MaxRequestBodySize = commandBytes;
        var bytes = new byte[(int)request.ContentLength];
        MaintenanceRequest? command;
        try
        {
            await request.Body.ReadExactlyAsync(bytes, token);
            if (await request.Body.ReadAsync(new byte[1], token) != 0) return (400, null);
            command = JsonSerializer.Deserialize(bytes, MaintenanceJson.Default.MaintenanceRequest);
        }
        catch (Exception error) when (error is JsonException or EndOfStreamException) { return (400, null); }
        if (command is not { Version: 1, ExpectedEpoch: >= 0 } || command.Operation == Guid.Empty) return (400, null);

        using var grant = holdGrant();
        if (!current()) return (403, null);
        if (running.AdmissionEnabled || running.DispatchEnabled || running.PublicationEnabled)
            return await store.ReadBuildMaintenanceAsync(token) is { } state && current()
                ? Reply(409, "Conflict", state, BuildReasonCode.ResourceBusy) : (409, null);
        var result = await store.ChangeBuildMaintenanceAsync(deployment, actor, command.Operation,
            command.ExpectedEpoch, command.Enabled, current, token);
        if (result.State is null || !current()) return (403, null);
        return Reply(result.Status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied ? 200 : 409,
            result.Status.ToString(), result.State, result.Reason);

        static (int, byte[]?) Reply(int code, string status, BuildMaintenanceState state, BuildReasonCode? reason) =>
            (code, JsonSerializer.SerializeToUtf8Bytes(new MaintenanceResponse(status, state, reason?.ToString()),
                MaintenanceJson.Default.MaintenanceResponse));
    }
}
