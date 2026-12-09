using Orchestrix.Core.Observability;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

/// <summary>Scoped, payload-minimal projections for independently deployed clients.</summary>
public static class WorkspaceClientApi
{
    public static void Map(WebApplication app, IAtomicSchedulingStorage storage, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport)
    {
        const string root = "/api/v1/workspaces/{workspace:guid}";
        var memberships = new WorkspaceMembershipReads(storage);
        app.MapGet(root + "/members", async (HttpContext context, Guid workspace, Guid? after, int? limit) =>
        {
            if (Actor(context, "workspace:admin") is not { } actor) return Results.Unauthorized();
            if (!ValidPage(limit)) return Results.BadRequest();
            context.Response.Headers.CacheControl = "no-store";
            if (storage is IWorkspaceMembersPageReader scoped)
            {
                if (workspace == Guid.Empty) return Results.NotFound();
                var cursor = after ?? Guid.Empty;
                var pageSize = limit ?? 50;
                var page = await scoped.ReadMembersPageAsync(workspace, actor.PrincipalId, cursor, pageSize, context.RequestAborted);
                if (page is null) return Results.NotFound();
                return await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                    new WorkspaceProjection.Members(workspace, cursor, pageSize, page.Value),
                    () => CurrentActor(context, "workspace:admin") == actor, page.Value, ClientApiJson.Default.ImmutableArrayWorkspaceMembership);
            }
            var events = await memberships.ReadMembershipHistoryAsync(workspace, actor.PrincipalId, context.RequestAborted);
            return events is { } history
                ? Results.Json(history.GroupBy(e => e.Membership.Principal).Select(g => g.MaxBy(e => e.Membership.Revision)!.Membership)
                    .Where(m => m.Principal.CompareTo(after ?? Guid.Empty) > 0).OrderBy(m => m.Principal)
                    .Take(limit ?? 50).ToImmutableArray(), ClientApiJson.Default.ImmutableArrayWorkspaceMembership)
                : Results.NotFound();
        });
        app.MapGet(root + "/balance", (HttpContext context, Guid workspace) => Balance(context, workspace, null));
        app.MapGet(root + "/members/{principal:guid}/balance",
            (HttpContext context, Guid workspace, Guid principal) => Balance(context, workspace, principal));
        app.MapGet(root + "/work-sources", async (HttpContext context, Guid workspace,
            Guid? afterConnection, string? afterContainer, int? limit) =>
        {
            if (Actor(context, "workspace:admin") is not { } actor) return Results.Unauthorized();
            var tx = await Read(context);
            if (tx.ReadMembershipHistory(workspace, actor.PrincipalId) is null) return Results.NotFound();
            if (!ValidPage(limit) || afterConnection.HasValue != (afterContainer is not null) || afterContainer?.Length > 512)
                return Results.BadRequest();
            return Results.Json(tx.Snapshot.WorkSources.Where(s => s.Registration.Key.Workspace == workspace)
                .Where(s => afterConnection is null || s.Registration.Key.Connection.CompareTo(afterConnection.Value) > 0 ||
                    s.Registration.Key.Connection == afterConnection &&
                    StringComparer.Ordinal.Compare(s.Registration.Key.Container, afterContainer) > 0)
                .OrderBy(s => s.Registration.Key.Connection).ThenBy(s => s.Registration.Key.Container, StringComparer.Ordinal)
                .Take(limit ?? 50)
                .Select(s => new ClientSource(s.Registration.Key.Connection, s.Registration.Key.Container, s.Enabled,
                    s.Checkpoint.Version, s.MappingVersion, s.Checkpoint.Availability.ToString(), s.Checkpoint.FreshUntil,
                    s.Mappings.OrderBy(m => m.Account, StringComparer.Ordinal).Take(50).ToImmutableArray(), s.Mappings.Length > 50))
                .ToImmutableArray(), ClientApiJson.Default.ImmutableArrayClientSource);
        });
        app.MapGet(root + "/work-sources/{connection:guid}/mappings", async (HttpContext context, Guid workspace,
            Guid connection, string container, string? afterAccount, int? limit) =>
        {
            if (Actor(context, "workspace:admin") is not { } actor) return Results.Unauthorized();
            var tx = await Read(context);
            if (tx.ReadMembershipHistory(workspace, actor.PrincipalId) is null) return Results.NotFound();
            if (!ValidPage(limit) || container.Length > 512 || afterAccount?.Length > 512) return Results.BadRequest();
            var source = tx.Snapshot.WorkSources.FirstOrDefault(s => s.Registration.Key == new WorkSourceKey(workspace, connection, container));
            return source is null ? Results.NotFound() : Results.Json(source.Mappings
                .Where(m => afterAccount is null || StringComparer.Ordinal.Compare(m.Account, afterAccount) > 0)
                .OrderBy(m => m.Account, StringComparer.Ordinal).Take(limit ?? 50).ToImmutableArray(),
                ClientApiJson.Default.ImmutableArraySourceAccountMapping);
        });
        app.MapGet(root + "/runs", (HttpContext context, Guid workspace, Guid? after, int? limit) =>
            Runs(context, workspace, null, after, limit));
        app.MapGet(root + "/backlog/{task:guid}/runs",
            (HttpContext context, Guid workspace, Guid task, Guid? after, int? limit) =>
                Runs(context, workspace, task, after, limit));
        app.MapGet(root + "/backlog/{task:guid}/runs/{run:guid}",
            (HttpContext context,Guid workspace,Guid task,Guid run) => RegisteredRun(context,workspace,task,run,false));
        app.MapGet(root + "/backlog/{task:guid}/runs/{run:guid}/history",
            (HttpContext context,Guid workspace,Guid task,Guid run) => RegisteredRun(context,workspace,task,run,true));
        app.MapGet(root + "/questions", async (HttpContext context, Guid workspace, Guid? after, int? limit) =>
        {
            if (Actor(context, "question:read") is not { } actor) return Results.Unauthorized();
            if (storage is IWorkspaceRunReader reader)
            {
                var page = await reader.ReadQuestionsAsync(workspace, actor.PrincipalId, after ?? Guid.Empty,
                    ValidPage(limit) ? limit ?? 50 : 0, context.RequestAborted);
                if (page is null) return Results.NotFound();
                if (!ValidPage(limit)) return Results.BadRequest();
                return Results.Json(page.Value.Select(q => new ClientQuestion(q.JobId, Guid.Parse(q.Inputs.Authority.Scope.Task),
                    q.Inputs.Authority.Scope, q.Id, q.Version, q.Gaps)).ToImmutableArray(),
                    ClientApiJson.Default.ImmutableArrayClientQuestion);
            }
            var tx = await Read(context);
            if (!tx.IsActiveMember(workspace, actor.PrincipalId)) return Results.NotFound();
            if (!ValidPage(limit)) return Results.BadRequest();
            var questions = VisibleRuns(tx, workspace, actor.PrincipalId, null)
                .Where(r => r.Id.CompareTo(after ?? Guid.Empty) > 0)
                .Select(r => (Run: r, Question: tx.ReadQuestion(r.Id,
                    new(workspace.ToString("D"), r.Task.ToString("D"), r.Revision), actor.PrincipalId)))
                .Where(row => row.Question is not null).OrderBy(row => row.Run.Id).Take(limit ?? 50)
                .Select(row => new ClientQuestion(row.Run.Id, row.Run.Task, row.Question!.Inputs.Authority.Scope,
                    row.Question.Id, row.Question.Version, row.Question.Gaps)).ToImmutableArray();
            return Results.Json(questions, ClientApiJson.Default.ImmutableArrayClientQuestion);
        });
        app.MapPost(root + "/members/{principal:guid}/credit-adjustments",
            async (HttpContext context, Guid workspace, Guid principal) =>
            {
                if (Actor(context, "workspace:admin") is not { } actor) return Results.Unauthorized();
                const int maximumBody = 4096;
                if (context.Request.ContentLength is null or <= 0 or > maximumBody ||
                    context.Request.Headers.ContainsKey("Transfer-Encoding") || !context.Request.HasJsonContentType())
                {
                    // The listener's zero-byte default cannot drain rejected content for reuse.
                    if (context.Request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
                        context.Response.Headers.Connection = "close";
                    return Results.BadRequest();
                }
                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } bodyLimit)
                    return Results.StatusCode(503);
                bodyLimit.MaxRequestBodySize = maximumBody;
                ClientCreditAdjustment? command;
                try
                {
                    command = await context.Request.ReadFromJsonAsync(ClientApiJson.Default.ClientCreditAdjustment,
                        context.RequestAborted);
                }
                catch (JsonException) { return Results.BadRequest(); }
                if (command is null || command.Version < 0) return Results.BadRequest();
                var result = await WorkspaceApi.CommitMutationAsync(storage,
                    tx => Adjust(tx, workspace, actor.PrincipalId, principal, command),
                    () => CurrentActor(context, "workspace:admin") == actor,
                    (Status: SchedulingStatus.NotFound, Receipt: (ClientCreditReceipt?)null), context.RequestAborted);
                await ManagementGovernanceHttp.RecordRejectedMutationAsync(context, storage, GovernanceRule.FinancialAuthority,
                    actor.PrincipalId, command.Operation, result.Status, app.Lifetime.ApplicationStopping);
                return result.Status switch
                {
                    SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied => Results.Json(result.Receipt,
                        ClientApiJson.Default.ClientCreditReceipt),
                    SchedulingStatus.Conflict => Results.Conflict(),
                    _ => Results.NotFound()
                };
            });

        ApiActor? Actor(HttpContext context, string scope)
        {
            context.Response.Headers.CacheControl = "no-store";
            return CurrentActor(context,scope);
        }
        ApiActor? CurrentActor(HttpContext context, string scope) =>
            identity.Authorize(context.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context));
        async Task<SchedulingTransaction> Read(HttpContext context) =>
            SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(context.RequestAborted), TimeProvider.System);
        async Task<IResult> RegisteredRun(HttpContext context,Guid workspace,Guid task,Guid run,bool history)
        {
            if (Actor(context,"workflow:run") is not { } actor) return Results.Unauthorized();
            if (storage is not IWorkspaceRunPresentationReader reader) return Results.StatusCode(503);
            WorkspaceRunPresentation? observed;
            try
            {
                var query=context.Request.Query;
                if (history && query.Count>0)
                {
                    var after=0L;
                    var limit=50;
                    if (query.Any(p=>p.Key is not ("afterVersion" or "limit") || p.Value.Count!=1) ||
                        query.TryGetValue("afterVersion",out var a) && !long.TryParse(a,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out after) ||
                        query.TryGetValue("limit",out var n) && !int.TryParse(n,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out limit) ||
                        limit is <1 or >100) return Results.BadRequest();
                    if (reader is not IWorkspaceRunHistoryPageReader pages) return Results.StatusCode(503);
                    observed=await pages.ReadWorkspaceRunPageAsync(workspace,task,actor.PrincipalId,run,new(after,limit),context.RequestAborted);
                }
                else observed=await reader.ReadWorkspaceRunPresentationAsync(workspace,task,actor.PrincipalId,run,history,context.RequestAborted);
            }
            catch (OperationalQueryCapacityException) { return Results.StatusCode(429); }
            if (observed==null) return Results.NotFound();
            var scope=new WorkspaceProjection.RegisteredRun(observed.Grant);
            bool Current()=>CurrentActor(context,"workflow:run")==actor;
            if (!history)
                return Project(observed.Status) is { } row
                    ? await WorkspaceResponse.Write(context,storage,actor.PrincipalId,scope,Current,row,ClientApiJson.Default.ClientRun)
                    : Results.NotFound();
            var events=observed.Events.Select(e=>new ClientRunEvent(e.Id,e.Version,e.Kind.ToString(),e.RecordedAt,e.Actor,e.Revision)).ToImmutableArray();
            return await WorkspaceResponse.Write(context,storage,actor.PrincipalId,scope,Current,events,ClientApiJson.Default.ImmutableArrayClientRunEvent);
        }

        async Task<IResult> Runs(HttpContext context, Guid workspace, Guid? task, Guid? after, int? limit)
        {
            if (Actor(context, "workflow:run") is not { } actor) return Results.Unauthorized();
            var tx = await Read(context);
            if (!tx.IsActiveMember(workspace, actor.PrincipalId) ||
                task.HasValue && tx.ReadBacklogItem(workspace, actor.PrincipalId, task.Value) is null)
                return Results.NotFound();
            if (!ValidPage(limit)) return Results.BadRequest();
            return Results.Json(VisibleRuns(tx, workspace, actor.PrincipalId, task)
                .Where(r => r.Id.CompareTo(after ?? Guid.Empty) > 0).OrderBy(r => r.Id).Take(limit ?? 50)
                .ToImmutableArray(), ClientApiJson.Default.ImmutableArrayClientRun);
        }
        async Task<IResult> Balance(HttpContext context, Guid workspace, Guid? target)
        {
            if (Actor(context, target.HasValue ? "workspace:admin" : "workspace:read") is not { } actor)
                return Results.Unauthorized();
            var tx = await Read(context);
            var member = target ?? actor.PrincipalId;
            if (target.HasValue ? tx.ReadMembershipHistory(workspace, actor.PrincipalId) is null :
                    !tx.IsActiveMember(workspace, actor.PrincipalId)) return Results.NotFound();
            if (tx.FindMembership(workspace, member) is null) return Results.NotFound();
            return Results.Json(new ClientBalance(CreditVersion(tx, workspace, member),
                tx.ReadMemberCredit(workspace, actor.PrincipalId, member)), ClientApiJson.Default.ClientBalance);
        }
    }

    private static bool ValidPage(int? limit) => limit is null or >= 1 and <= 100;

    private static IEnumerable<ClientRun> VisibleRuns(SchedulingTransaction tx, Guid workspace, Guid actor, Guid? task, Guid? exactRun = null)
    {
        if (!tx.IsActiveMember(workspace, actor)) yield break;
        var snapshot = tx.Snapshot;
        var histories = exactRun.HasValue
            ? snapshot.Clarifications.Where(e => e.JobId == exactRun.Value).ToLookup(e => e.JobId)
            : snapshot.Clarifications.ToLookup(e => e.JobId);
        foreach (var job in snapshot.Jobs)
        {
            if (exactRun.HasValue && job.Work.Id != exactRun.Value) continue;
            var input = histories[job.Work.Id].FirstOrDefault()?.Inputs;
            if (input?.Definition is null || !Guid.TryParse(input.Authority.Scope.Workspace, out var scope) || scope != workspace ||
                !Guid.TryParse(input.Authority.Scope.Task, out var taskId) || task.HasValue && taskId != task.Value ||
                tx.ReadBacklogItem(workspace, actor, taskId) is not { Issue: not null } item)
                continue;
            if (job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)) continue;
            var invalidOutput = job.State == ScheduledState.Completed && snapshot.Settlements.Any(s =>
                s.Evidence.JobId == job.Work.Id && s.Evidence.EvidenceReference.StartsWith("v02-invalid-output:", StringComparison.Ordinal));
            var failedVerification = job.State == ScheduledState.Completed && job.Reason == SchedulingReason.WorkUnavailable &&
                snapshot.Settlements.Any(s => s.Evidence.JobId == job.Work.Id &&
                    s.Evidence.EvidenceReference.StartsWith("v02-verification-failed:", StringComparison.Ordinal));
            if (Project(new(job, input, item, invalidOutput, failedVerification)) is { } row)
                yield return row;
        }
    }

    private static ClientRun? Project(WorkspaceRunEvidence? evidence)
    {
        if (evidence?.Inputs.Definition is not { } definition) return null;
        var (job, inputs, item, invalidOutput, failedVerification) = evidence;
        var failed = invalidOutput || failedVerification;
        return new(job.Work.Id, item.Id, inputs.Authority.Scope.Revision, inputs.Authority.Requester,
            definition.Mode.ToString(), failed ? "Failed" : job.State.ToString(),
            invalidOutput ? "InvalidEngineeringOutput" : failedVerification ? "VerificationFailed" : job.Reason.ToString(),
            job.Version, job.EnqueuedAt, item.Revision != inputs.Authority.Scope.Revision ||
                item.Ownership is not (TaskOwnerState.Verified or TaskOwnerState.Assigned));
    }

    private static long CreditVersion(SchedulingTransaction tx, Guid workspace, Guid member) =>
        tx.Snapshot.MemberCreditEvents.LongCount(e => e.Workspace == workspace && e.Member == member);

    private static (SchedulingStatus Status, ClientCreditReceipt? Receipt) Adjust(SchedulingTransaction tx,
        Guid workspace, Guid actor, Guid member, ClientCreditAdjustment request)
    {
        if (tx.ReadMembershipHistory(workspace, actor) is null || !tx.IsActiveMember(workspace, member))
            return (SchedulingStatus.Denied, null);
        var history = tx.Snapshot.MemberCreditEvents.Where(e => e.Workspace == workspace && e.Member == member).ToArray();
        var command = new MemberCreditCommand(request.Operation, request.Change, request.Usd, request.Reason);
        var before = tx.ReadMemberCredit(workspace, actor, member);
        var prior = Array.FindIndex(history, e => e.Command.Operation == request.Operation);
        if (prior >= 0)
        {
            if (request.Version != prior) return (SchedulingStatus.Conflict, null);
            var replay = tx.ChangeMemberCredit(workspace, actor, member, command);
            return (replay, replay == SchedulingStatus.AlreadyApplied
                ? new(history.LongLength, before, before, true) : null);
        }
        if (request.Version != history.LongLength) return (SchedulingStatus.Conflict, null);
        var status = tx.ChangeMemberCredit(workspace, actor, member, command);
        return (status, status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied
            ? new(CreditVersion(tx, workspace, member), before, tx.ReadMemberCredit(workspace, actor, member),
                status == SchedulingStatus.AlreadyApplied) : null);
    }

}

public sealed record ClientBalance(long Version, MemberCreditBalance? Balance);
public sealed record ClientRun(Guid Id, Guid Task, string Revision, Guid Requester, string Mode, string State,
    string Reason, long Version, DateTimeOffset EnqueuedAt, bool Stale);
public sealed record ClientRunEvent(Guid Id, long Version, string Kind, DateTimeOffset RecordedAt, Guid? Actor, string Revision);
public sealed record ClientQuestion(Guid Run, Guid Task, StepInputScope Scope, Guid Id, long Version, ImmutableArray<StepInputGap> Gaps);
public sealed record ClientSource(Guid Connection, string Container, bool Enabled, long Version, long MappingVersion,
    string Availability, DateTimeOffset? FreshUntil, ImmutableArray<SourceAccountMapping> Mappings, bool MoreMappings);
public sealed record ClientCreditAdjustment(long Version, Guid Operation, MemberCreditChange Change, decimal? Usd, string Reason);
public sealed record ClientCreditReceipt(long Version, MemberCreditBalance? Before, MemberCreditBalance? After, bool Replayed);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ImmutableArray<WorkspaceMembership>))]
[JsonSerializable(typeof(ClientBalance))]
[JsonSerializable(typeof(ClientRun))]
[JsonSerializable(typeof(ImmutableArray<ClientRun>))]
[JsonSerializable(typeof(ImmutableArray<ClientRunEvent>))]
[JsonSerializable(typeof(ImmutableArray<ClientQuestion>))]
[JsonSerializable(typeof(ImmutableArray<ClientSource>))]
[JsonSerializable(typeof(ImmutableArray<SourceAccountMapping>))]
[JsonSerializable(typeof(ClientCreditAdjustment))]
[JsonSerializable(typeof(ClientCreditReceipt))]
internal partial class ClientApiJson : JsonSerializerContext;
