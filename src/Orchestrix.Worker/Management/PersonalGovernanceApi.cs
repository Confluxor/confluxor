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
    private sealed record RunCase(Guid Job,Guid Dispatch,long Version,string Reason,DateTimeOffset OpenedAtUtc);
    private sealed record CasePage(Guid Workspace,Guid Task,Guid Run,RunCase[] Rows,string Coverage,string Suppression,DateTimeOffset Watermark,Guid? NextAfter);
    private sealed record ProviderEvidence(Guid Job, Guid Dispatch, string? Provider, string? Model, string? ModelRevision,
        string? ProviderOutcome, DateTimeOffset ObservedAtUtc);
    private sealed record ProviderEvidencePage(Guid Workspace, Guid Task, Guid Run, ProviderEvidence[] Rows,
        string Coverage, string Suppression, DateTimeOffset Watermark, Guid? NextAfter);
    private sealed record IncidentPage(Guid Workspace, Guid Task, Guid Run, PersonalIncident[] Rows,
        string Coverage, string Suppression, DateTimeOffset Watermark, bool Truncated);
    private enum View { Governance, Unresolved, ProviderEvidence, Incidents }
    private sealed record Prepared(OperationalDisclosure Scope,byte[] Bytes);
    [JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Page))]
    [JsonSerializable(typeof(CasePage))]
    [JsonSerializable(typeof(ProviderEvidencePage))]
    [JsonSerializable(typeof(IncidentPage))]
    private sealed partial class PersonalGovernanceWire:JsonSerializerContext;

    internal static void Map(WebApplication app, IPersonalGovernanceReader store, Func<HttpContext,ApiActor?> identify, Func<IDisposable>? holdEpoch = null)
    {
        var slots = new SemaphoreSlim(4);
        const string prefix="/api/v1/workspaces/{workspace:guid}/self/";
        app.MapGet(prefix+"governance",(HttpContext context,Guid workspace)=>Read(context,workspace,View.Governance));
        if(store is IPersonalRunCaseReader)
            app.MapGet(prefix+"unresolved",(HttpContext context,Guid workspace)=>Read(context,workspace,View.Unresolved));

        if (store is IPersonalProviderEvidenceReader)
            app.MapGet(prefix+"provider-evidence",(HttpContext context,Guid workspace)=>Read(context,workspace,View.ProviderEvidence));

        if (store is IPersonalIncidentReader)
            app.MapGet(prefix+"incidents", (HttpContext context, Guid workspace) => Read(context, workspace, View.Incidents));

        async Task<IResult> Read(HttpContext context,Guid workspace,View view)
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
            if (view != View.Governance && (q.ContainsKey("after") || q.ContainsKey("limit"))) return Results.BadRequest();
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
                var prepared = view switch
                {
                    View.Incidents => await PrepareIncidents((IPersonalIncidentReader)store, workspace, actor.PrincipalId, task, run, deadline.Token),
                    View.Unresolved => await PrepareCases((IPersonalRunCaseReader)store,workspace,actor.PrincipalId,task,run,deadline.Token),
                    View.ProviderEvidence => await PrepareProviderEvidence((IPersonalProviderEvidenceReader)store,workspace,actor.PrincipalId,task,run,deadline.Token),
                    _ => await PrepareGovernance(store,workspace,actor.PrincipalId,task,run,after,limit,deadline.Token)
                };
                if (prepared==null || !CurrentIdentity())
                {
                    await store.RecordGovernanceDecisionAsync(new(GovernanceRule.EngineeringDisclosure,GovernanceOutcome.Denied,
                        Guid.NewGuid(),actor.PrincipalId),SecurityDecision.AuthorizationDenied,app.Lifetime.ApplicationStopping);
                    ManagementGovernanceHttp.AlreadyRecorded(context);
                    return Results.NotFound();
                }
                IDisposable? epochLease;
                try { epochLease = view == View.Incidents ? holdEpoch?.Invoke() : null; }
                catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
                { return Results.StatusCode(503); }
                using var retainedEpoch = epochLease;
                var sent=await store.DeliverWithCurrentAuthorityAsync(prepared.Scope,prepared.Bytes,CurrentIdentity,(current,authority)=>{
                    began=true;
                    return BoundedResponseHandoff.WriteAsync(context,prepared.Bytes,current,authority);
                },deadline.Token);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                return sent ? Results.Empty : Results.NotFound();
            }
            catch (OperationalQueryCapacityException) { return Results.StatusCode(429); }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException or UnauthorizedAccessException or Orchestrix.Persistence.PostgreSql.PostgreSqlPersistenceException)
            {
                if (began) {context.Abort();return Results.Empty;}
                return Results.StatusCode(503);
            }
            finally {slots.Release();}
        }
    }

    private static async Task<Prepared?> PrepareGovernance(IPersonalGovernanceReader store,Guid workspace,Guid actor,
        Guid task,Guid run,Guid after,int limit,CancellationToken token)
    {
        var page=await store.ReadPersonalGovernanceAsync(workspace,actor,task,run,after,limit,token);
        if(page==null || page.Target.Task!=task || page.Target.Run!=run) return null;
        var response=new Page(workspace,task,run,[..page.Rows.Select(row=>new Decision(row.Request,row.Rule.ToString(),row.Outcome.ToString(),row.ObservedAtUtc))],
            "operational-window-personal-run-decisions","unattributed-and-other-recipients-excluded",page.Watermark,page.NextAfter);
        var scope=new OperationalDisclosure(workspace,actor,"self-governance",
            FormattableString.Invariant($"task={task:D}&run={run:D}&after={after:D}&limit={limit}"),[page.Target]);
        return new(scope,JsonSerializer.SerializeToUtf8Bytes(response,PersonalGovernanceWire.Default.Page));
    }

    private static async Task<Prepared?> PrepareCases(IPersonalRunCaseReader store,Guid workspace,Guid actor,
        Guid task,Guid run,CancellationToken token)
    {
        var page=await store.ReadPersonalRunCasesAsync(workspace,actor,task,run,token);
        if(page==null || page.Target.Task!=task || page.Target.Run!=run)return null;
        var response=new CasePage(workspace,task,run,[..page.Rows.Select(row=>new RunCase(row.Job,row.Dispatch,row.Version,row.Reason.ToString(),row.OpenedAtUtc))],
            "current-personal-run-dispatches","unattributed-and-other-recipients-excluded",page.Watermark,null);
        var scope=new OperationalDisclosure(workspace,actor,"self-unresolved",FormattableString.Invariant($"task={task:D}&run={run:D}"),[page.Target])
            {ExpectedRunCases=page.Rows};
        return new(scope,JsonSerializer.SerializeToUtf8Bytes(response,PersonalGovernanceWire.Default.CasePage));
    }

    private static async Task<Prepared?> PrepareProviderEvidence(IPersonalProviderEvidenceReader store, Guid workspace,
        Guid actor, Guid task, Guid run, CancellationToken token)
    {
        var page = await store.ReadPersonalProviderEvidenceAsync(workspace, actor, task, run, token);
        if (page is null || page.Target.Task != task || page.Target.Run != run) return null;
        var response = new ProviderEvidencePage(workspace, task, run,
            [.. page.Rows.Select(row => new ProviderEvidence(row.Job, row.Dispatch, row.Provider, row.Model, row.ModelRevision,
                row.ProviderOutcome?.ToString(), row.ObservedAtUtc))],
            "operational-window-personal-run-provider-evidence", "unattributed-and-other-recipients-excluded", page.Watermark, null);
        var scope = new OperationalDisclosure(workspace, actor, "self-provider-evidence",
            FormattableString.Invariant($"task={task:D}&run={run:D}"), [page.Target])
            { ExpectedProviderEvidence = page.Rows };
        return new(scope, JsonSerializer.SerializeToUtf8Bytes(response, PersonalGovernanceWire.Default.ProviderEvidencePage));
    }

    private static async Task<Prepared?> PrepareIncidents(IPersonalIncidentReader store, Guid workspace, Guid actor,
        Guid task, Guid run, CancellationToken token)
    {
        var page = await store.ReadPersonalIncidentsAsync(workspace, actor, task, run, token);
        if (page is null || page.Target.Task != task || page.Target.Run != run) return null;
        var response = new IncidentPage(workspace, task, run, [..page.Rows], "retained-attributed-build-verification",
            "other-events-and-unattributed-incidents-excluded", page.Watermark, page.Truncated);
        var scope = new OperationalDisclosure(workspace, actor, "self-incidents",
            FormattableString.Invariant($"task={task:D}&run={run:D}"), [page.Target])
            { ExpectedIncidents = page.Rows, IncidentsTruncated = page.Truncated };
        return new(scope, JsonSerializer.SerializeToUtf8Bytes(response, PersonalGovernanceWire.Default.IncidentPage));
    }

}
