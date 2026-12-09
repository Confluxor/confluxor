using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string Stage = "installation.configuration.stage";
    internal const string Activate = "installation.configuration.activate";
    internal const string Rollback = "installation.configuration.rollback";
    internal sealed record LifecycleRequest([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedVersion, [property: JsonRequired] string ExpectedBase,
        [property: JsonRequired] long SourceVersion, [property: JsonRequired] ProposedStopPolicy? Proposed);
    internal sealed record LifecycleValue(bool AdmissionEnabled, bool DispatchEnabled, bool PublicationEnabled, string[] DisabledProviders, string Revision);
    internal sealed record LifecycleEvent(long Version, Guid Operation, Guid Actor, string Action, long SourceVersion, string BaseRevision, LifecycleValue Value);
    internal sealed record LifecycleState(string Owner, long Version, string BaseRevision, string RunningRevision, long LoadedVersion,
        LifecycleEvent? Selected, LifecycleEvent? Latest, long[] RollbackVersions);
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(LifecycleRequest))]
    [JsonSerializable(typeof(LifecycleEvent))]
    [JsonSerializable(typeof(LifecycleState))]
    private sealed partial class LifecycleJson : JsonSerializerContext;

    private static bool ChangeOperation(string? op) => op is Stage or Activate or Rollback;
    private static LifecycleEvent? ToWire(InstallationControlEvent? value) => value is null ? null :
        new(value.Version, value.Operation, value.Actor, value.Action.ToString().ToLowerInvariant(), value.SourceVersion, value.BaseRevision,
            new(value.Value.AdmissionEnabled, value.Value.DispatchEnabled, value.Value.PublicationEnabled,
                value.Value.DisabledProviders, value.Value.Revision));

    private static async Task<(int Status, byte[]? Payload)> Lifecycle(HttpContext context, string? operation, Guid actor,
        string revision, ManagementOperationalConfiguration running, IInstallationStopPolicyStore? store, Func<bool> current, Func<IDisposable> holdGrant)
    {
        var token = context.RequestAborted;
        if (operation == Configuration)
        {
            if (context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding")) return (400, null);
            var enabled = running.ManagedBaseline != null;
            if (enabled && store == null) return (503, null);
            var state = enabled ? await store!.ReadStopPolicyAsync(running.Deployment!.Value, token) : new InstallationControlState(0, null, null);
            return (200, JsonSerializer.SerializeToUtf8Bytes(new LifecycleState(enabled ? "managed" : "deployment", state.Version,
                (running.ManagedBaseline ?? running.Values).Revision, running.PolicyDigest(), running.LoadedVersion,
                ToWire(state.Selected), ToWire(state.Latest), state.RollbackVersions), LifecycleJson.Default.LifecycleState));
        }
        if (running.ManagedBaseline is not { } baseline) return (409, null);
        if (store == null) return (503, null);
        var request = context.Request;
        if (!request.HasJsonContentType() || request.ContentLength is not (> 0 and <= 16384) || request.Headers.ContainsKey("Transfer-Encoding") ||
            request.Headers.ContainsKey("Content-Encoding") ||
            context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } limit) return (400, null);
        limit.MaxRequestBodySize = 16384;
        var bytes = new byte[(int)request.ContentLength];
        LifecycleRequest? body;
        try
        {
            await request.Body.ReadExactlyAsync(bytes, token);
            if (await request.Body.ReadAsync(new byte[1], token) != 0) return (400, null);
            body = JsonSerializer.Deserialize(bytes, LifecycleJson.Default.LifecycleRequest);
        }
        catch (Exception e) when (e is JsonException or EndOfStreamException) { return (400, null); }
        if (body is not { Version: 1 } || body.Operation == Guid.Empty || body.ExpectedBase == null) return (400, null);
        var action = operation switch
        {
            Stage => InstallationControlAction.Stage,
            Activate => InstallationControlAction.Activate,
            Rollback => InstallationControlAction.Rollback,
            _ => throw new InvalidOperationException("Unknown stop operation.")
        };
        var proposal = body.Proposed is { } p ? new InstallationStopPolicy(p.AdmissionEnabled, p.DispatchEnabled, p.PublicationEnabled, p.DisabledProviders) : null;
        using var lease = holdGrant();
        if (!current()) return (403, null);
        var result = await store.ChangeStopPolicyAsync(running.Deployment!.Value, actor, revision, baseline,
            new(body.Operation, body.ExpectedVersion, body.ExpectedBase, action, body.SourceVersion, proposal), current, token);
        return (result.Status, result.Event == null ? null : JsonSerializer.SerializeToUtf8Bytes(ToWire(result.Event)!, LifecycleJson.Default.LifecycleEvent));
    }
}
