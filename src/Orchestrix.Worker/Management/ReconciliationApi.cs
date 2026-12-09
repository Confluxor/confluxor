using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

public static class ReconciliationApi
{
    public static void Map(WebApplication app, WorkspaceReconciliation service, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport) => MapAuthenticated(app, service, identity, transport);

    private static void MapAuthenticated(WebApplication app, IAuthenticatedWorkspaceReconciliation service,
        ManagementIdentity identity, Func<HttpContext, CryptoEvidence> transport)
    {
        const string route = "/api/v1/workspaces/{workspace:guid}/reconciliation";
        app.MapGet(route, async (HttpContext ctx, Guid workspace, Guid? after, int? limit) =>
        {
            var actor = Actor(ctx);
            if (actor is null) return Results.Unauthorized();
            if (limit is < 1 or > 100) return Results.BadRequest();
            var cases = await service.ListAsync(workspace, actor.PrincipalId, after ?? Guid.Empty, limit ?? 100, () => Actor(ctx) == actor, ctx.RequestAborted);
            if (Actor(ctx) != actor) return Results.Unauthorized();
            return cases.HasValue ? Results.Json(cases.Value, ResolutionJson.Default.ImmutableArrayReconciliationCase) : Results.NotFound();
        });
        app.MapPost(route + "/{job:guid}/receipts/{dispatch:guid}", async (HttpContext ctx, Guid workspace, Guid job, Guid dispatch, long version) =>
        {
            var actor = Actor(ctx);
            if (actor is null) return Results.Unauthorized();
            if (version < 1 || ctx.Request.Query.Count != 1 || ctx.Request.Query["version"].Count != 1 ||
                ctx.Request.ContentLength is > 0 || ctx.Request.Headers.ContainsKey("Transfer-Encoding"))
                return Results.BadRequest();
            var resolution = await service.ResolveAsync(workspace, actor.PrincipalId, job, dispatch, version,
                () => Actor(ctx) == actor, ctx.RequestAborted);
            if (Actor(ctx) != actor) return Results.Unauthorized();
            return resolution.Status switch
            {
                SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied =>
                    Results.Json(new ResolutionResponse(resolution.Status.ToString(), resolution.State?.ToString()), ResolutionJson.Default.ResolutionResponse),
                SchedulingStatus.Conflict => Results.Conflict(),
                _ => Results.NotFound()
            };
        });
        ApiActor? Actor(HttpContext ctx)
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return identity.Authorize(ctx.Request.Headers.Authorization, "workspace:admin", ApiIdentityKind.User, transport(ctx));
        }
    }
}

internal sealed record ResolutionResponse(string Status, string? State);
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ImmutableArray<ReconciliationCase>))]
[JsonSerializable(typeof(ResolutionResponse))]
internal partial class ResolutionJson : JsonSerializerContext;
