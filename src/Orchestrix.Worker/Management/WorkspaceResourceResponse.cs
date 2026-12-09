using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static class WorkspaceResourceResponse
{
    private const int MaximumBytes = 1024 * 1024;

    internal static async Task<IResult> Read<T>(HttpContext context, IAtomicSchedulingStorage storage, Guid actor,
        bool requireDurable, TimeProvider clock, Func<bool> current,
        Func<SchedulingTransaction, WorkspaceResourceValue<T>?> project,
        Func<long, DateTimeOffset?, WorkspaceProjection.SchedulerResource> binding, JsonTypeInfo<T> wire)
    {
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            if (storage is IWorkspaceResourceObservations observations && storage is IWorkspaceResponseDelivery delivery)
            {
                var observed = await observations.ObserveWorkspaceResourceAsync(project, context.RequestAborted);
                if (observed.Value is not { } value || !current()) return Results.NotFound();
                var bytes = JsonSerializer.SerializeToUtf8Bytes(value.Data, wire);
                if (bytes.Length > MaximumBytes) return Results.StatusCode(503);
                var status = await delivery.DeliverCheckedResponseAsync(actor, binding(observed.SchedulerVersion, value.ExpiresAt),
                    bytes, current, (allowed, token) => BoundedResponseHandoff.WriteAsync(context, bytes, allowed, token),
                    context.RequestAborted);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                return status switch
                {
                    SchedulingStatus.Applied => Results.Empty,
                    SchedulingStatus.Conflict => Results.Conflict(),
                    SchedulingStatus.Deferred => Results.StatusCode(503),
                    _ => Results.NotFound()
                };
            }
            if (requireDurable || storage is IWorkspaceResponseDelivery || storage is IWorkspaceResourceObservations)
                return Results.StatusCode(503);

            // Direct/in-memory API integrations have no durable scheduler revision or production handoff.
            // Retain their wire contract and verify the current resource again before the bounded write.
            var initial = await ReadCurrent();
            if (initial == null || !current()) return Results.NotFound();
            var payload = JsonSerializer.SerializeToUtf8Bytes(initial.Data, wire);
            if (payload.Length > MaximumBytes) return Results.StatusCode(503);
            var latest = await ReadCurrent();
            if (latest == null || !current()) return Results.NotFound();
            if (!payload.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(latest.Data, wire))) return Results.Conflict();
            return await WriteCurrent(context, payload, () => current() &&
                (latest.ExpiresAt is not { } until || clock.GetUtcNow() < until));

            async Task<WorkspaceResourceValue<T>?> ReadCurrent() =>
                project(SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(context.RequestAborted), clock));
        }
        catch (Exception error) when (error is IOException or PostgreSqlPersistenceException or OperationCanceledException)
        {
            if (!context.Response.HasStarted) return Results.StatusCode(503);
            context.Abort();
            return Results.Empty;
        }
    }

    private static async Task<IResult> WriteCurrent(HttpContext context, byte[] payload, Func<bool> current)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!current()) return Results.NotFound();
        try
        {
            await BoundedResponseHandoff.WriteAsync(context, payload, current, context.RequestAborted);
            return Results.Empty;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            if (!context.Response.HasStarted) return Results.StatusCode(503);
            context.Abort();
            return Results.Empty;
        }
    }
}
