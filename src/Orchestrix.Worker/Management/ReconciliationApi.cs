using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

public static class ReconciliationApi
{
    public static void Map(WebApplication app, WorkspaceReconciliation service, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport) => MapAuthenticated(app, service, service.ResponseDelivery, identity, transport);

    private static void MapAuthenticated(WebApplication app, IAuthenticatedWorkspaceReconciliation service,
        IWorkspaceResponseDelivery? delivery, ManagementIdentity identity, Func<HttpContext, CryptoEvidence> transport)
    {
        const string route = "/api/v1/workspaces/{workspace:guid}/reconciliation";
        app.MapGet(route, async (HttpContext ctx, Guid workspace, Guid? after, int? limit) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var actor = Actor(ctx);
            if (actor is null) return Results.Unauthorized();
            if (limit is < 1 or > 100) return Results.BadRequest();
            if (delivery is null) return Results.StatusCode(503);
            ImmutableArray<ReconciliationCase>? cases;
            try { cases = await service.ListAsync(workspace, actor.PrincipalId, after ?? Guid.Empty, limit ?? 100, () => Actor(ctx) == actor, ctx.RequestAborted); }
            catch (OperationalQueryCapacityException) { return Results.StatusCode(503); }
            if (Actor(ctx) != actor) return Results.Unauthorized();
            if (cases is null) return Results.NotFound();
            return await WorkspaceResponse.Write(ctx, delivery, actor.PrincipalId,
                new WorkspaceProjection.ReconciliationPage(workspace, after ?? Guid.Empty, limit ?? 100, cases.Value),
                () => Actor(ctx) == actor, cases.Value, ResolutionJson.Default.ImmutableArrayReconciliationCase);
        });
        app.MapPost(route + "/{job:guid}/receipts/{dispatch:guid}", async (HttpContext ctx, Guid workspace, Guid job, Guid dispatch, long version) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var actor = Actor(ctx);
            if (actor is null) return Results.Unauthorized();
            if (version < 1 || ctx.Request.Query.Count != 1 || ctx.Request.Query["version"].Count != 1 ||
                ctx.Request.ContentLength is > 0 || ctx.Request.Headers.ContainsKey("Transfer-Encoding"))
                return Results.BadRequest();
            if (delivery is null) return Results.StatusCode(503);
            bool Current() => Actor(ctx) == actor;
            var resolution = await service.ResolveAsync(workspace, actor.PrincipalId, job, dispatch, version, Current, ctx.RequestAborted);
            return await Disclose(ctx, resolution, delivery, actor.PrincipalId, workspace, job, dispatch, version, Current);
        });
        ApiActor? Actor(HttpContext ctx) =>
            identity.Authorize(ctx.Request.Headers.Authorization, "workspace:admin", ApiIdentityKind.User, transport(ctx));
    }

    internal static async Task<IResult> Disclose(HttpContext ctx, ReceiptResolution resolution,
        IWorkspaceResponseDelivery delivery, Guid actor, Guid workspace, Guid job, Guid dispatch, long version, Func<bool> current)
    {
        if (!current()) return Results.Unauthorized();
        if (resolution.Status == SchedulingStatus.Conflict) return Results.Conflict();
        if (resolution.Status is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied)) return Results.NotFound();
        if (resolution.State is not { } state) return Results.StatusCode(503);
        return await WorkspaceResponse.Write(ctx, delivery, actor,
            new WorkspaceProjection.ReconciliationReceipt(workspace, job, dispatch, version, state),
            current, new ResolutionResponse(resolution.Status.ToString(), state.ToString()),
            ResolutionJson.Default.ResolutionResponse);
    }
}

internal sealed record ResolutionResponse(string Status, string? State);
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ImmutableArray<ReconciliationCase>))]
[JsonSerializable(typeof(ResolutionResponse))]
internal partial class ResolutionJson : JsonSerializerContext;
