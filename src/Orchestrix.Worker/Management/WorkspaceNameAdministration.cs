using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Builder;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

internal static partial class WorkspaceApi
{
    private sealed record NameRequest([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedRevision, [property: JsonRequired] string ExpectedPolicy, [property: JsonRequired] string DisplayName);
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(NameRequest))]
    [JsonSerializable(typeof(WorkspaceNameReceipt))]
    private sealed partial class WorkspaceNameWire : JsonSerializerContext;

    private static void MapWorkspaceNames(WebApplication app, IAtomicSchedulingStorage storage, ManagementIdentity identity, Func<HttpContext, CryptoEvidence> transport)
    {
        app.MapPost("/api/v1/workspaces/{workspace:guid}/settings/display-name", async (HttpContext context, Guid workspace) =>
        {
            var request = context.Request;
            var token = context.RequestAborted;
            context.Response.Headers.CacheControl = "no-store";
            if (request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode >= 400 && context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize == 0)
                        context.Response.Headers.Connection = "close";
                    return Task.CompletedTask;
                });
            ApiActor? Actor(string scope) => identity.Authorize(request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context));
            var actor = Actor("workspace:admin");
            if (actor == null || Actor("workspace:read") != actor) return Results.Unauthorized();
            if (storage is not IWorkspaceNameAdministration names || storage is not IWorkspaceResponseDelivery) return Results.StatusCode(503);
            if (workspace == Guid.Empty || request.Query.Count != 0 || !request.HasJsonContentType() || request.ContentLength is not (> 0 and <= 2048) ||
                request.Headers.ContainsKey("Transfer-Encoding") || request.Headers.ContainsKey("Content-Encoding") ||
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } limit) return Results.BadRequest();
            limit.MaxRequestBodySize = 2048;
            NameRequest? body;
            try
            {
                var bytes = new byte[(int)request.ContentLength]; await request.Body.ReadExactlyAsync(bytes, token);
                if (await request.Body.ReadAsync(new byte[1], token) != 0) return Results.BadRequest();
                body = JsonSerializer.Deserialize(bytes, WorkspaceNameWire.Default.NameRequest);
            }
            catch (Exception e) when (e is JsonException or EndOfStreamException) { return Results.BadRequest(); }
            if (body is not { Version: 1 } || body.Operation == Guid.Empty || body.ExpectedRevision is < 0 or long.MaxValue ||
                !WorkspaceNamePolicy.IsDigest(body.ExpectedPolicy) || !PersonalWorkspaceCommand.ValidName(body.DisplayName))
                return Results.BadRequest();
            bool Current() => Actor("workspace:admin") == actor && Actor("workspace:read") == actor;
            var result = await names.RenameWorkspaceAsync(workspace, actor.PrincipalId, new(body.Operation, body.ExpectedRevision, body.ExpectedPolicy, body.DisplayName),
                Current, token);
            ManagementGovernanceHttp.AlreadyRecorded(context);
            if (result.Receipt == null) return Results.StatusCode(result.Status);
            context.Response.StatusCode = result.Status;
            return await WorkspaceResponse.Write(context, storage, actor.PrincipalId, new WorkspaceProjection.NameChange(result.Receipt, body.ExpectedPolicy),
                () => Current() && names.CurrentNameAuthority(), result.Receipt, WorkspaceNameWire.Default.WorkspaceNameReceipt);
        });
    }
}
