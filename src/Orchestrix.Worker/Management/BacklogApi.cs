using Orchestrix.Core.Observability;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.WorkSources;

namespace Orchestrix.Worker.Management;

public static class BacklogApi
{
    public static void Map(WebApplication app, IAtomicSchedulingStorage storage, WorkSourceBacklog backlog,
        ManagementIdentity identity, Func<HttpContext, CryptoEvidence> transport, TimeProvider clock, CancellationToken effectDrain = default)
    {
        const string root = "/api/v1/workspaces/{workspace:guid}";
        const string tasks = root + "/backlog";
        const string sources = root + "/work-sources/{connection:guid}";
        app.MapGet(tasks, (HttpContext context, Guid workspace, Guid? after, int? limit) =>
            Read(context, "workspace:read", (tx, actor) =>
                tx.ReadBacklog(workspace, actor, after ?? Guid.Empty, limit ?? 50)));
        app.MapGet(tasks + "/{task:guid}", (HttpContext context, Guid workspace, Guid task) =>
            Read(context, "workspace:read", (tx, actor) => tx.ReadBacklogItem(workspace, actor, task)));
        app.MapGet(sources, (HttpContext context, Guid workspace, Guid connection, string container) =>
            Read(context, "workspace:admin", (tx, actor) =>
                tx.ReadWorkSource(new(workspace, connection, container), actor) is { } state
                    ? new { state.Version, state.Availability, state.FreshUntil, state.RetryAt, More = state.Cursor is not null }
                    : null));
        app.MapGet(sources + "/history", (HttpContext context, Guid workspace, Guid connection, string container) =>
            Read(context, "workspace:admin", (tx, actor) => tx.ReadBacklogHistory(new(workspace, connection, container), actor)));
        app.MapPost(sources + "/sync", async (HttpContext context, Guid workspace, Guid connection, string container, bool? reconcile) =>
        {
            if (Actor(context, "workspace:admin") is not { } actor) return Results.Unauthorized();
            if (HasBody(context)) return Results.BadRequest();
            if (!backlog.HasDurableDecisions) return Results.NotFound();
            using var effect = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, effectDrain);
            WorkSourceSyncResult result;
            try
            {
                result = await backlog.SyncAsync(new(workspace, connection, container), actor.PrincipalId,
                    () => Actor(context, "workspace:admin") == actor, effect.Token, reconcile ?? false,
                    () => !app.Lifetime.ApplicationStopping.IsCancellationRequested);
            }
            catch (Orchestrix.Persistence.PostgreSql.PostgreSqlPersistenceException error) when (error.CommitMayHaveSucceeded)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
            if (Actor(context, "workspace:admin") != actor) return Results.Unauthorized();
            await RecordRejectedChangeAsync(actor.PrincipalId, result.Status);
            if (result.RetryAt is { } retry)
                context.Response.Headers["Retry-After"] = retry.ToString("R", CultureInfo.InvariantCulture);
            return result.Status switch
            {
                SchedulingStatus.Deferred => Results.StatusCode(StatusCodes.Status429TooManyRequests),
                SchedulingStatus.Applied => Results.Json(new { result.More, result.Unavailable }),
                _ => MutationResult(result.Status)
            };
        });
        app.MapPut(sources + "/mapping", (HttpContext context, Guid workspace, Guid connection, string container,
            string account, Guid? verifiedPrincipal, long version) => Mutate(context, (tx, actor) =>
            verifiedPrincipal is { } target && !identity.IsVerifiedUser(target) ? SchedulingStatus.Denied :
                tx.SetSourceMapping(new(workspace, connection, container), actor, account, verifiedPrincipal, version)));
        app.MapPut(tasks + "/{task:guid}/assignment", (HttpContext context, Guid workspace, Guid task,
            string revision, Guid? owner, Guid? delegatePrincipal) => Mutate(context, (tx, actor) =>
            (owner is { } candidate && !identity.IsVerifiedUser(candidate)) ||
            (delegatePrincipal is { } delegated && !identity.IsVerifiedUser(delegated)) ? SchedulingStatus.Denied :
                tx.SetTaskAssignment(workspace, actor, task, revision, owner, delegatePrincipal)));

        ApiActor? Actor(HttpContext context, string scope) =>
            identity.Authorize(context.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context));

        async Task<IResult> Read(HttpContext context, string scope, Func<SchedulingTransaction, Guid, object?> query)
        {
            if (Actor(context, scope) is not { } actor) return Results.Unauthorized();
            var tx = SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(context.RequestAborted), clock);
            return query(tx, actor.PrincipalId) is { } data ? Results.Json(data) : Results.NotFound();
        }

        async Task<IResult> Mutate(HttpContext context, Func<SchedulingTransaction, Guid, SchedulingStatus> change)
        {
            if (Actor(context, "workspace:admin") is not { } actor) return Results.Unauthorized();
            if (HasBody(context)) return Results.BadRequest();
            var status = await storage.TransactAsync(tx => Actor(context, "workspace:admin") == actor
                ? change(tx, actor.PrincipalId) : SchedulingStatus.Denied, context.RequestAborted);
            await RecordRejectedChangeAsync(actor.PrincipalId, status);
            return MutationResult(status);
        }

        Task RecordRejectedChangeAsync(Guid actor, SchedulingStatus status) =>
            status is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied) &&
                storage is IGovernanceDecisionJournal journal
                ? journal.RecordGovernanceDecisionAsync(new(GovernanceRule.SourceAuthority,
                    status == SchedulingStatus.Conflict ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied,
                    Guid.NewGuid(), actor, After: (int)status),
                    SecurityDecision.AuthorityDenied, app.Lifetime.ApplicationStopping)
                : Task.CompletedTask;
    }

    private static bool HasBody(HttpContext context) => context.Request.ContentLength is > 0 ||
        context.Request.Headers.ContainsKey("Transfer-Encoding");

    private static IResult MutationResult(SchedulingStatus status) => status switch
    {
        SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied => Results.NoContent(),
        SchedulingStatus.Conflict => Results.Conflict(),
        _ => Results.NotFound()
    };
}
