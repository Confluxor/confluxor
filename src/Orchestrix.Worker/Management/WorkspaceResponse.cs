using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static class WorkspaceResponse
{
    internal static async Task<IResult> Write<T>(HttpContext context, object storage, Guid actor, WorkspaceProjection projection,
        Func<bool> currentIdentity, T payload, JsonTypeInfo<T> wire)
    {
        if (storage is not IWorkspaceResponseDelivery delivery) return Results.StatusCode(503);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, wire);
        var began = false;
        try
        {
            var status = await delivery.DeliverWorkspaceResponseAsync(actor, projection, bytes, currentIdentity, BeginWrite, context.RequestAborted);
            return status switch { SchedulingStatus.Applied => Results.Empty, SchedulingStatus.Conflict => Results.Conflict(), _ => Results.NotFound() };
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or PostgreSqlPersistenceException)
        {
            if (began) { context.Abort(); return Results.Empty; }
            return Results.StatusCode(503);
        }
        async Task BeginWrite()
        {
            began = true;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength = bytes.Length;
            var result = await context.Response.BodyWriter.WriteAsync(bytes, context.RequestAborted);
            if (result.IsCanceled || result.IsCompleted) throw new IOException("Workspace response delivery is uncertain.");
        }
    }
}
