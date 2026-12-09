using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

internal static partial class PersonalGovernanceApi
{
    private sealed record Decision(Guid Request,string Rule,string Outcome,DateTimeOffset ObservedAtUtc);
    private sealed record Page(Guid Workspace,Guid Task,Guid Run,Decision[] Rows,string Coverage,string Suppression,DateTimeOffset Watermark,Guid? NextAfter);
    [JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Page))]
    private sealed partial class PersonalGovernanceWire:JsonSerializerContext;

    internal static void Map(WebApplication app, IPersonalGovernanceReader store, Func<HttpContext,ApiActor?> identify)
    {
        var slots = new SemaphoreSlim(4);
        app.MapGet("/api/v1/workspaces/{workspace:guid}/self/governance",async (HttpContext context,Guid workspace) =>
        {
            context.Response.Headers.CacheControl="no-store";
            var actor=identify(context);
            if (actor==null) return Results.Unauthorized();
            var q=context.Request.Query;
            if (workspace==Guid.Empty || q.Any(item=>item.Value.Count!=1 || item.Key is not ("task" or "run" or "after" or "limit")) ||
                !Guid.TryParseExact(q["task"],"D",out var task) || task==Guid.Empty ||
                !Guid.TryParseExact(q["run"],"D",out var run) || run==Guid.Empty ||
                context.Request.ContentLength is >0 || context.Request.Headers.ContainsKey("Transfer-Encoding")) return Results.BadRequest();
            var after=Guid.Empty;
            var limit=25;
            if (q.ContainsKey("after") && (!Guid.TryParseExact(q["after"],"D",out after) || after==Guid.Empty) ||
                q.ContainsKey("limit") && (!int.TryParse(q["limit"],NumberStyles.None,CultureInfo.InvariantCulture,out limit) || limit is <1 or >25))
                return Results.BadRequest();
            if (!slots.Wait(0)) return Results.StatusCode(429);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            bool CurrentIdentity() => identify(context)==actor;
            var began=false;
            try
            {
                var page=await store.ReadPersonalGovernanceAsync(workspace,actor.PrincipalId,task,run,after,limit,deadline.Token);
                if (page==null || !CurrentIdentity() || page.Target.Task!=task || page.Target.Run!=run)
                {
                    await store.RecordGovernanceDecisionAsync(new(GovernanceRule.EngineeringDisclosure,GovernanceOutcome.Denied,
                        Guid.NewGuid(),actor.PrincipalId),SecurityDecision.AuthorizationDenied,app.Lifetime.ApplicationStopping);
                    ManagementGovernanceHttp.AlreadyRecorded(context);
                    return Results.NotFound();
                }
                var result=new Page(workspace,task,run,[..page.Rows.Select(row=>new Decision(row.Request,row.Rule.ToString(),row.Outcome.ToString(),row.ObservedAtUtc))],
                    "operational-window-personal-run-decisions","unattributed-and-other-recipients-excluded",page.Watermark,page.NextAfter);
                var bytes=JsonSerializer.SerializeToUtf8Bytes(result,PersonalGovernanceWire.Default.Page);
                var scope=new OperationalDisclosure(workspace,actor.PrincipalId,"self-governance",
                    FormattableString.Invariant($"task={task:D}&run={run:D}&after={after:D}&limit={limit}"),[page.Target]);
                var sent=await store.DeliverOperationalResponseAsync(scope,bytes,CurrentIdentity,authority=>{
                    began=true;
                    return BoundedResponseHandoff.WriteAsync(context,bytes,CurrentIdentity,authority);
                },deadline.Token);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                return sent ? Results.Empty : Results.NotFound();
            }
            catch (OperationalQueryCapacityException) { return Results.StatusCode(429); }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException or Orchestrix.Persistence.PostgreSql.PostgreSqlPersistenceException)
            {
                if (began) {context.Abort();return Results.Empty;}
                return Results.StatusCode(503);
            }
            finally {slots.Release();}
        });
    }
}
