using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

public static class OutcomeReportingApi
{
    public static void Map(WebApplication app, OutcomeReportingService service, ManagementIdentity identity,
        Func<HttpContext,CryptoEvidence> transport, bool requireDurable = false)
    {
        const string root="/api/v1/workspaces/{workspace:guid}/reports";
        var routes=app.MapGroup(root).AddEndpointFilter(async (context,next)=>
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(context.HttpContext.RequestAborted);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            var original=context.HttpContext.RequestAborted;
            context.HttpContext.RequestAborted=deadline.Token;
            try { return await next(context); }
            catch(OperationCanceledException) when(deadline.IsCancellationRequested) { return Results.StatusCode(503); }
            catch(InvalidOperationException) { return Results.StatusCode(503); }
            catch(ArgumentException) { return Results.StatusCode(503); }
            finally { context.HttpContext.RequestAborted=original; }
        });
        routes.MapGet("/self",(HttpContext c,Guid workspace)=>Read(c,workspace,"self",null));
        routes.MapGet("/self/financial",async (HttpContext c,Guid workspace) =>
        {
            if(Actor(c) is not {} actor) return Results.Unauthorized();
            if(!Week(c,out var week)) return Results.BadRequest();
            try
            {
                return await service.DeliverReportAsync(c, workspace, actor.PrincipalId, "financial", actor.PrincipalId, week,
                    requireDurable, () => Actor(c) == actor, async () =>
                    await service.ReadSelfCostAsync(workspace, actor.PrincipalId, week, c.RequestAborted, () => Actor(c) == actor)
                        is { } value ? JsonSerializer.SerializeToUtf8Bytes(value, SelfCostJson.Default.SelfOutcomeCost) : null);
            }
            catch(Orchestrix.Core.Observability.OperationalQueryCapacityException) {return Results.StatusCode(429);}
        });
        routes.MapGet("/aggregate",(HttpContext c,Guid workspace)=>Read(c,workspace,"aggregate",null));
        routes.MapGet("/members/{principal:guid}",(HttpContext c,Guid workspace,Guid principal)=>Read(c,workspace,"member",principal));
        routes.MapGet("/tasks/{task:guid}",async(HttpContext c,Guid workspace,Guid task)=>
        {
            if(Actor(c) is not {} actor) return Results.Unauthorized();
            if(c.Request.Query.Count!=0) return Results.BadRequest();
            return await service.DeliverReportAsync(c, workspace, actor.PrincipalId, "task", task, null,
                requireDurable, () => Actor(c) == actor, async () =>
                await service.TaskAsync(workspace, actor.PrincipalId, task, c.RequestAborted, () => Actor(c) == actor)
                    is { } value ? JsonSerializer.SerializeToUtf8Bytes(value, ReportingJson.Default.ReportingTaskResponse) : null);
        });
        routes.MapPost("/tasks/{task:guid}/outcomes",async(HttpContext c,Guid workspace,Guid task)=>
        {
            if(Actor(c) is not {} actor) return Results.Unauthorized();
            if(!Body(c)) return Results.BadRequest();
            try
            {
                var request=await JsonSerializer.DeserializeAsync(c.Request.Body,ReportingJson.Default.ReportingOutcomeRequest,c.RequestAborted);
                if(request is null) return Results.BadRequest();
                return await Mutate(c, actor, () =>
                    service.ConfirmMutationAsync(workspace, actor.PrincipalId, task, request, c.RequestAborted, () => Actor(c) == actor));
            }
            catch(JsonException) { return Results.BadRequest(); }
        });
        routes.MapPost("/tasks/{task:guid}/signals",async(HttpContext c,Guid workspace,Guid task)=>
        {
            if(Actor(c) is not {} actor) return Results.Unauthorized();
            if(!Body(c)) return Results.BadRequest();
            try
            {
                var request=await JsonSerializer.DeserializeAsync(c.Request.Body,ReportingJson.Default.ReportingSignalRequest,c.RequestAborted);
                if(request is null) return Results.BadRequest();
                return await Mutate(c, actor, () =>
                    service.SignalMutationAsync(workspace, actor.PrincipalId, task, request, c.RequestAborted, () => Actor(c) == actor));
            }
            catch(JsonException) { return Results.BadRequest(); }
        });
        routes.MapPost("/tasks/{task:guid}/redactions/{operation:guid}",async(HttpContext c,Guid workspace,Guid task,Guid operation)=>
        {
            if(Actor(c) is not {} actor) return Results.Unauthorized();
            if(c.Request.Query.Count!=0 || c.Request.ContentLength is >0 || c.Request.Headers.ContainsKey("Transfer-Encoding")) return Results.BadRequest();
            return await Mutate(c, actor, () =>
                service.RedactMutationAsync(workspace, actor.PrincipalId, task, operation, c.RequestAborted, () => Actor(c) == actor));
        });
        routes.MapGet("/export",async(HttpContext c,Guid workspace)=>
        {
            if(Actor(c) is not {} actor) return Results.Unauthorized();
            if(!Week(c,out var week)) return Results.BadRequest();
            return await service.DeliverReportAsync(c, workspace, actor.PrincipalId, "export", null, week,
                requireDurable, () => Actor(c) == actor, async () =>
                await service.ExportAsync(workspace, actor.PrincipalId, week, c.RequestAborted, () => Actor(c) == actor)
                    is { } value ? JsonSerializer.SerializeToUtf8Bytes(value, ReportingJson.Default.OutcomeAggregateExport) : null);
        });
        async Task<IResult> Mutate(HttpContext context, ApiActor actor, Func<Task<ReportingMutationResult>> apply)
        {
            if (requireDurable && !service.HasDurableMutationReceipts()) return Results.StatusCode(503);
            try
            {
                var result = await apply();
                return await service.DeliverMutationReceiptAsync(context, actor.PrincipalId, result, requireDurable, () => Actor(context) == actor);
            }
            catch (Exception error) when (error is IOException or Orchestrix.Persistence.PostgreSql.PostgreSqlPersistenceException)
            {
                // An unacknowledged commit never authorizes disclosure. Exact retry inspects the original operation.
                return Results.StatusCode(503);
            }
        }
        async Task<IResult> Read(HttpContext c,Guid workspace,string scope,Guid? subject)
        {
            if(Actor(c) is not {} actor) return Results.Unauthorized();
            if(!Week(c,out var week)) return Results.BadRequest();
            return await service.DeliverReportAsync(c, workspace, actor.PrincipalId, scope, subject, week,
                requireDurable, () => Actor(c) == actor, async () =>
                await service.ReadAsync(workspace, actor.PrincipalId, scope, subject, week, c.RequestAborted, () => Actor(c) == actor)
                    is { } value ? ReportBytes(value) : null);
        }
        ApiActor? Actor(HttpContext c)
        {
            if (!c.Response.HasStarted) c.Response.Headers.CacheControl="no-store";
            var actor=identity.Authorize(c.Request.Headers.Authorization,HttpMethods.IsGet(c.Request.Method)?"report:read":"report:write",ApiIdentityKind.User,transport(c)) ??
                identity.Authorize(c.Request.Headers.Authorization,"workflow:run",ApiIdentityKind.User,transport(c));
            if(actor is null && !c.Response.HasStarted && c.Request.ContentLength is >0 && c.Request.Protocol.StartsWith("HTTP/1.",StringComparison.Ordinal))
                c.Response.Headers.Connection="close";
            return service.DeclarationCurrent() ? actor : null;
        }
    }
    private static bool Week(HttpContext c,out DateOnly date)
    {
        date=default;
        return c.Request.Query.Count==1 && c.Request.Query.TryGetValue("week",out var values) && values.Count==1 &&
            DateOnly.TryParseExact(values[0],"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date) && date.DayOfWeek==DayOfWeek.Monday;
    }
    private static bool Body(HttpContext c)
    {
        const int maximum=16384;
        if(c.Request.Query.Count!=0 || c.Request.ContentLength is null or <=0 or >maximum ||
            c.Request.Headers.ContainsKey("Transfer-Encoding") || !c.Request.HasJsonContentType()) return false;
        if(c.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly:false } feature) feature.MaxRequestBodySize=maximum;
        return true;
    }
    private static byte[] ReportBytes(ReportingResponse response)
    {
        if(response.Scope!="aggregate") return JsonSerializer.SerializeToUtf8Bytes(response,ReportingJson.Default.ReportingResponse);
        var json=JsonNode.Parse(JsonSerializer.Serialize(response,ReportingJson.Default.ReportingResponse))!;
        if(json["report"] is JsonObject report)
        {
            report.Remove("tasks"); report.Remove("templates");
            if(report["metering"] is JsonObject metering) metering.Remove("regimes");
            if(report["suggestions"] is JsonArray suggestions)
                foreach(var row in suggestions.OfType<JsonObject>())
                { row.Remove("tasks"); row.Remove("evidence"); row.Remove("regime"); }
        }
        return JsonSerializer.SerializeToUtf8Bytes(json, ReportingJson.Default.JsonNode);
    }
}
