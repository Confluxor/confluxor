using Confluxor.Core.Observability;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Management;

/// <summary>Scoped, payload-minimal projections for independently deployed clients.</summary>
public static class WorkspaceClientApi
{
    public static void Map(WebApplication app, IAtomicSchedulingStorage storage, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport) => MapCore(app, storage, identity, transport, requireDurableMembership: false);

    internal static void MapHosted(WebApplication app, IAtomicSchedulingStorage storage, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, bool workSources = true, bool telemetry = true) =>
        MapCore(app, storage, identity, transport, requireDurableMembership: true, workSources, telemetry);

    private static void MapCore(WebApplication app, IAtomicSchedulingStorage storage, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, bool requireDurableMembership, bool workSources = true, bool telemetry = true)
    {
        const string root = "/api/v1/workspaces/{workspace:guid}";
        var memberships = new WorkspaceMembershipReads(storage);
        var requireDurable = storage is IWorkspaceMembersPageReader;
        app.MapGet(root + "/engineering-features", async (HttpContext context, Guid workspace) =>
        {
            const string scope = "workspace:read";
            if (Actor(context, scope) is not { } actor) return Results.Unauthorized();
            var member = await memberships.ReadMembershipAsync(workspace, actor.PrincipalId, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return member is { Status: MembershipStatus.Active } && CurrentActor(context, scope) == actor
                ? Results.Json(new ClientEngineeringFeatures(workSources, telemetry), ClientApiJson.Default.ClientEngineeringFeatures)
                : Results.NotFound();
        });
        app.MapGet(root + "/members", async (HttpContext context, Guid workspace, Guid? after, int? limit) =>
        {
            if (Actor(context, "workspace:admin") is not { } actor) return Results.Unauthorized();
            if (!ValidPage(limit)) return Results.BadRequest();
            context.Response.Headers.CacheControl = "no-store";
            if (requireDurableMembership && !WorkspaceApi.SupportsHostedMembership(storage)) return Results.StatusCode(503);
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
            const string scope = "workspace:admin";
            if (Actor(context, scope) is not { } actor) return Results.Unauthorized();
            var pageSize = limit ?? 50;
            if (!ValidPage(limit) || afterConnection.HasValue != (afterContainer is not null) || afterContainer?.Length > 512)
                return Administrator(await Read(context), workspace, actor.PrincipalId) ? Results.BadRequest() : Results.NotFound();
            return await WorkspaceResourceResponse.Read(context, storage, actor.PrincipalId, requireDurable, TimeProvider.System,
                () => CurrentActor(context, scope) == actor,
                tx => Administrator(tx, workspace, actor.PrincipalId) ? new WorkspaceResourceValue<ImmutableArray<ClientSource>>(
                    tx.Snapshot.WorkSources.Where(source => source.Registration.Key.Workspace == workspace)
                        .Where(source => afterConnection is null || source.Registration.Key.Connection.CompareTo(afterConnection.Value) > 0 ||
                            source.Registration.Key.Connection == afterConnection &&
                            StringComparer.Ordinal.Compare(source.Registration.Key.Container, afterContainer) > 0)
                        .OrderBy(source => source.Registration.Key.Connection).ThenBy(source => source.Registration.Key.Container, StringComparer.Ordinal)
                        .Take(pageSize)
                        .Select(source => new ClientSource(source.Registration.Key.Connection, source.Registration.Key.Container, source.Enabled,
                            source.Checkpoint.Version, source.MappingVersion, source.Checkpoint.Availability.ToString(), source.Checkpoint.FreshUntil,
                            source.Mappings.OrderBy(mapping => mapping.Account, StringComparer.Ordinal).Take(50).ToImmutableArray(),
                            source.Mappings.Length > 50)).ToImmutableArray()) : null,
                (version, _) => new WorkspaceProjection.SchedulerResource.Sources(workspace, afterConnection, afterContainer, pageSize, version),
                ClientApiJson.Default.ImmutableArrayClientSource);
        });
        app.MapGet(root + "/work-sources/{connection:guid}/mappings", async (HttpContext context, Guid workspace,
            Guid connection, string container, string? afterAccount, int? limit) =>
        {
            const string scope = "workspace:admin";
            if (Actor(context, scope) is not { } actor) return Results.Unauthorized();
            var key = new WorkSourceKey(workspace, connection, container);
            var pageSize = limit ?? 50;
            if (!ValidPage(limit) || container.Length > 512 || afterAccount?.Length > 512)
                return Administrator(await Read(context), workspace, actor.PrincipalId) ? Results.BadRequest() : Results.NotFound();
            return await WorkspaceResourceResponse.Read(context, storage, actor.PrincipalId, requireDurable, TimeProvider.System,
                () => CurrentActor(context, scope) == actor,
                tx => Administrator(tx, workspace, actor.PrincipalId) &&
                    tx.Snapshot.WorkSources.FirstOrDefault(source => source.Registration.Key == key) is { } source
                        ? new WorkspaceResourceValue<ImmutableArray<SourceAccountMapping>>(source.Mappings
                            .Where(mapping => afterAccount is null || StringComparer.Ordinal.Compare(mapping.Account, afterAccount) > 0)
                            .OrderBy(mapping => mapping.Account, StringComparer.Ordinal).Take(pageSize).ToImmutableArray()) : null,
                (version, _) => new WorkspaceProjection.SchedulerResource.Mappings(key, afterAccount, pageSize, version),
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
            const string scope = "question:read";
            if (Actor(context, scope) is not { } actor) return Results.Unauthorized();
            var cursor = after ?? Guid.Empty;
            var pageSize = limit ?? 50;
            bool Current() => CurrentActor(context, scope) == actor;
            if (storage is IWorkspaceQuestionPageReader reader)
            {
                if (storage is not IWorkspaceResponseDelivery) return Results.StatusCode(503);
                var observed = await reader.ObserveQuestionPageAsync(workspace, actor.PrincipalId, cursor,
                    ValidPage(limit) ? pageSize : 0, context.RequestAborted);
                if (observed.Value is not { } page || !Current()) return Results.NotFound();
                if (!ValidPage(limit)) return Results.BadRequest();
                var result = await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                    new WorkspaceProjection.SchedulerResource.Questions(workspace, cursor, pageSize, observed.SchedulerVersion, page.ExpiresAt),
                    Current, page.Data.Select(Question).ToImmutableArray(), ClientApiJson.Default.ImmutableArrayClientQuestion);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                return result;
            }
            if (!ValidPage(limit))
                return (await Read(context)).IsActiveMember(workspace, actor.PrincipalId) ? Results.BadRequest() : Results.NotFound();
            return await WorkspaceResourceResponse.Read(context, storage, actor.PrincipalId, requireDurable, TimeProvider.System,
                Current, tx =>
                {
                    if (!tx.IsActiveMember(workspace, actor.PrincipalId)) return null;
                    var page = VisibleRuns(tx, workspace, actor.PrincipalId, null)
                        .Where(run => run.Id.CompareTo(cursor) > 0)
                        .Select(run => tx.ReadQuestion(run.Id, new(workspace.ToString("D"), run.Task.ToString("D"), run.Revision), actor.PrincipalId))
                        .OfType<ClarificationEvent>().OrderBy(question => question.JobId).Take(pageSize).Select(Question).ToImmutableArray();
                    return new WorkspaceResourceValue<ImmutableArray<ClientQuestion>>(page, EarliestSource(tx, workspace, page.Select(row => row.Task)));
                },
                (version, until) => new WorkspaceProjection.SchedulerResource.Questions(workspace, cursor, pageSize, version, until),
                ClientApiJson.Default.ImmutableArrayClientQuestion);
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
                    new CreditMutationResult(SchedulingStatus.NotFound), context.RequestAborted);
                await ManagementGovernanceHttp.RecordRejectedMutationAsync(context, storage, GovernanceRule.FinancialAuthority,
                    actor.PrincipalId, command.Operation, result.Status, app.Lifetime.ApplicationStopping);
                return result.Status switch
                {
                    SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied => await WorkspaceFinancialDelivery.CreditReceiptAsync(
                        context, storage, workspace, actor.PrincipalId, principal, command.Version, result,
                        () => CurrentActor(context, "workspace:admin") == actor),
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
                    ? await WorkspaceResponse.Write(context, storage, actor.PrincipalId, scope, Current,
                        row with { ImportedCandidate = ImportedCandidateBinding(observed.Status, actor.PrincipalId) },
                        ClientApiJson.Default.ClientRun)
                    : Results.NotFound();
            var events=observed.Events.Select(e=>new ClientRunEvent(e.Id,e.Version,e.Kind.ToString(),e.RecordedAt,e.Actor,e.Revision)).ToImmutableArray();
            return await WorkspaceResponse.Write(context,storage,actor.PrincipalId,scope,Current,events,ClientApiJson.Default.ImmutableArrayClientRunEvent);
        }

        async Task<IResult> Runs(HttpContext context, Guid workspace, Guid? task, Guid? after, int? limit)
        {
            const string scope = "workflow:run";
            if (Actor(context, scope) is not { } actor) return Results.Unauthorized();
            var cursor = after ?? Guid.Empty;
            var pageSize = limit ?? 50;
            bool Allowed(SchedulingTransaction tx) => tx.IsActiveMember(workspace, actor.PrincipalId) &&
                (!task.HasValue || tx.ReadBacklogItem(workspace, actor.PrincipalId, task.Value) is not null ||
                    VisibleRuns(tx, workspace, actor.PrincipalId, task).Any());
            if (!ValidPage(limit)) return Allowed(await Read(context)) ? Results.BadRequest() : Results.NotFound();
            return await WorkspaceResourceResponse.Read(context, storage, actor.PrincipalId, requireDurable, TimeProvider.System,
                () => CurrentActor(context, scope) == actor, tx =>
                {
                    if (!Allowed(tx)) return null;
                    var page = VisibleRuns(tx, workspace, actor.PrincipalId, task)
                        .Where(run => run.Id.CompareTo(cursor) > 0).OrderBy(run => run.Id).Take(pageSize).ToImmutableArray();
                    return new WorkspaceResourceValue<ImmutableArray<ClientRun>>(page, EarliestSource(tx, workspace, page.Select(row => row.Task)));
                },
                (version, until) => new WorkspaceProjection.SchedulerResource.Runs(workspace, task, cursor, pageSize, version, until),
                ClientApiJson.Default.ImmutableArrayClientRun);
        }
        async Task<IResult> Balance(HttpContext context, Guid workspace, Guid? target)
        {
            var scope = target.HasValue ? "workspace:admin" : "workspace:read";
            if (Actor(context, scope) is not { } actor) return Results.Unauthorized();
            return await WorkspaceFinancialDelivery.BalanceAsync(context, storage, workspace, actor.PrincipalId,
                target ?? actor.PrincipalId, target.HasValue, () => CurrentActor(context, scope) == actor);
        }
    }

    private static ClientQuestion Question(ClarificationEvent row) =>
        new(row.JobId, Guid.Parse(row.Inputs.Authority.Scope.Task), row.Inputs.Authority.Scope, row.Id, row.Version, row.Gaps);

    private static bool Administrator(SchedulingTransaction tx, Guid workspace, Guid actor) =>
        tx.FindMembership(workspace, actor) is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator };

    private static DateTimeOffset? EarliestSource(SchedulingTransaction tx, Guid workspace, IEnumerable<Guid> tasks) =>
        tasks.Select(task => tx.BacklogSourceFreshUntil(workspace, task)).Min();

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
                !Guid.TryParse(input.Authority.Scope.Task, out var taskId) || task.HasValue && taskId != task.Value)
                continue;
            if (job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)) continue;
            var direct = input.EngineeringIntent is { Intent.Imported: false };
            var item = direct ? null : tx.ReadBacklogItem(workspace, actor, taskId);
            if (direct ? !WorkspaceRunEvidence.MatchesDirect(workspace, taskId, actor, job, input) : item?.Issue is null)
                continue;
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
        var (job, inputs, _, invalidOutput, failedVerification) = evidence;
        var failed = invalidOutput || failedVerification;
        return new(job.Work.Id, Guid.Parse(inputs.Authority.Scope.Task), inputs.Authority.Scope.Revision, inputs.Authority.Requester,
            definition.Mode.ToString(), failed ? "Failed" : job.State.ToString(),
            invalidOutput ? "InvalidEngineeringOutput" : failedVerification ? "VerificationFailed" : job.Reason.ToString(),
            job.Version, job.EnqueuedAt, evidence.Stale)
        {
            Direct = evidence.VisibleTask is null && inputs.EngineeringIntent is { Intent: { } intent, Source: { } source }
                ? new(intent.Operation, source.Repository, source.Digest) : null
        };
    }

    internal static ClientDirectRun? ImportedCandidateBinding(WorkspaceRunEvidence evidence, Guid actor)
    {
        var (job, inputs, task, invalidOutput, failedVerification) = evidence;
        if (!evidence.ImportedCandidateAuthorized || task?.Issue is null || evidence.Stale || invalidOutput || failedVerification ||
            job is not { State: ScheduledState.Completed, Reason: SchedulingReason.None, TerminalConfirmed: true } ||
            inputs.EngineeringIntent is not { Intent: { Imported: true } intent, Source: { Valid: true } source } ||
            intent.Mode != WorkflowMode.Build || intent.Operation == Guid.Empty || intent.Principal != actor ||
            inputs.Authority.Requester != actor || inputs.MembershipRevision is not > 0 ||
            intent.Run != job.Work.Id || intent.Task != task.Id || intent.Workspace != task.Source.Workspace ||
            intent.TaskRevision != task.Revision || source.Run != intent.Run || source.Workspace != intent.Workspace ||
            source.Repository != intent.Policy.Repository || source.SourcePolicy != intent.Policy.SourcePolicy)
            return null;

        return new(intent.Operation, source.Repository, source.Digest);
    }

    private static CreditMutationResult Adjust(SchedulingTransaction tx, Guid workspace, Guid actor, Guid member,
        ClientCreditAdjustment request)
    {
        if (tx.ReadMembershipHistory(workspace, actor) is null || !tx.IsActiveMember(workspace, member))
            return new(SchedulingStatus.Denied);
        var history = tx.Snapshot.MemberCreditEvents.Where(entry => entry.Workspace == workspace && entry.Member == member).ToArray();
        var command = new MemberCreditCommand(request.Operation, request.Change, request.Usd, request.Reason);
        var before = tx.ReadMemberCredit(workspace, actor, member);
        var prior = Array.FindIndex(history, entry => entry.Command.Operation == request.Operation);
        if (prior >= 0)
        {
            if (request.Version != prior) return new(SchedulingStatus.Conflict);
            var replay = tx.ChangeMemberCredit(workspace, actor, member, command);
            return replay == SchedulingStatus.AlreadyApplied
                ? new(replay, new(history.LongLength, before, before, true), history[prior]) : new(replay);
        }

        if (request.Version != history.LongLength) return new(SchedulingStatus.Conflict);
        var status = tx.ChangeMemberCredit(workspace, actor, member, command);
        return status switch
        {
            SchedulingStatus.Applied => new(status, new(history.LongLength + 1, before,
                tx.ReadMemberCredit(workspace, actor, member), false), tx.Snapshot.MemberCreditEvents[^1]),
            SchedulingStatus.AlreadyApplied => new(status, new(history.LongLength, before, before, true)),
            _ => new(status)
        };
    }

}

public sealed record ClientBalance(long Version, MemberCreditBalance? Balance);
public sealed record ClientRun(Guid Id, Guid Task, string Revision, Guid Requester, string Mode, string State,
    string Reason, long Version, DateTimeOffset EnqueuedAt, bool Stale)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClientDirectRun? Direct { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClientDirectRun? ImportedCandidate { get; init; }
}
public sealed record ClientDirectRun(Guid Operation, Guid Repository, string Digest);
internal sealed record ClientEngineeringFeatures(bool WorkSources, bool Telemetry);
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
[JsonSerializable(typeof(ClientEngineeringFeatures))]
[JsonSerializable(typeof(ClientRun))]
[JsonSerializable(typeof(ImmutableArray<ClientRun>))]
[JsonSerializable(typeof(ImmutableArray<ClientRunEvent>))]
[JsonSerializable(typeof(ImmutableArray<ClientQuestion>))]
[JsonSerializable(typeof(ImmutableArray<ClientSource>))]
[JsonSerializable(typeof(ImmutableArray<SourceAccountMapping>))]
[JsonSerializable(typeof(ClientCreditAdjustment))]
[JsonSerializable(typeof(ClientCreditReceipt))]
internal partial class ClientApiJson : JsonSerializerContext;
