using Orchestrix.Core.Observability;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.WorkSources;

namespace Orchestrix.Worker.Management;

public static partial class BacklogApi
{
    public static void Map(WebApplication app, IAtomicSchedulingStorage storage, WorkSourceBacklog backlog,
        ManagementIdentity identity, Func<HttpContext, CryptoEvidence> transport, TimeProvider clock, CancellationToken effectDrain = default,
        Func<bool>? currentEpoch = null, bool requireDurableAuthority = false)
    {
        const string root = "/api/v1/workspaces/{workspace:guid}";
        const string tasks = root + "/backlog";
        const string sources = root + "/work-sources/{connection:guid}";
        app.MapGet(tasks, (HttpContext context, Guid workspace, Guid? after, int? limit) =>
        {
            var cursor = after ?? Guid.Empty;
            var count = Math.Clamp(limit ?? 50, 1, 100);
            return Read(context, "workspace:read", (tx, actor) =>
            {
                if (tx.ReadBacklog(workspace, actor, cursor, count) is not { } page) return null;
                var until = page.Where(item => item.Issue != null).Select(item => tx.BacklogSourceFreshUntil(workspace, item.Id)).Min();
                return new WorkspaceResourceValue<ImmutableArray<BacklogItem>>(page, until);
            }, (version, until) => new WorkspaceProjection.SchedulerResource.BacklogPage(workspace, cursor, count, version, until),
                BacklogWire.Default.ImmutableArrayBacklogItem);
        });
        app.MapGet(tasks + "/{task:guid}", (HttpContext context, Guid workspace, Guid task) =>
            Read(context, "workspace:read", (tx, actor) =>
                tx.ReadBacklogItem(workspace, actor, task) is { } item
                    ? new WorkspaceResourceValue<BacklogItem>(item, item.Issue == null ? null : tx.BacklogSourceFreshUntil(workspace, task))
                    : null,
                (version, until) => new WorkspaceProjection.SchedulerResource.BacklogTask(workspace, task, version, until),
                BacklogWire.Default.BacklogItem));
        app.MapGet(sources, (HttpContext context, Guid workspace, Guid connection, string container) =>
        {
            var key = new WorkSourceKey(workspace, connection, container);
            return Read(context, "workspace:admin", (tx, actor) => tx.ReadWorkSource(key, actor) is { } state
                ? new WorkspaceResourceValue<SourceView>(new(state.Version, state.Availability, state.FreshUntil, state.RetryAt, state.Cursor is not null)) : null,
                (version, _) => new WorkspaceProjection.SchedulerResource.Source(key, WorkspaceProjection.SchedulerResource.SourceKind.Checkpoint, version), BacklogWire.Default.SourceView);
        });
        app.MapGet(sources + "/history", (HttpContext context, Guid workspace, Guid connection, string container) =>
        {
            var key = new WorkSourceKey(workspace, connection, container);
            return Read(context, "workspace:admin", (tx, actor) => tx.ReadBacklogHistory(key, actor) is { } history
                ? new WorkspaceResourceValue<ImmutableArray<BacklogChange>>(history) : null,
                (version, _) => new WorkspaceProjection.SchedulerResource.Source(key, WorkspaceProjection.SchedulerResource.SourceKind.History, version), BacklogWire.Default.ImmutableArrayBacklogChange);
        });
        app.MapPost(sources + "/sync", async (HttpContext context, Guid workspace, Guid connection, string container, bool? reconcile) =>
        {
            if (Actor(context, "workspace:admin") is not { } actor) return Results.Unauthorized();
            if (HasBody(context)) return Results.BadRequest();
            if (!backlog.HasDurableDecisions) return Results.NotFound();
            if (requireDurableAuthority && (storage is not IWorkspaceResourceObservations || storage is not IWorkspaceResponseDelivery))
                return Results.StatusCode(503);
            var key = new WorkSourceKey(workspace, connection, container);
            using var effect = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, effectDrain);
            WorkSourceSyncResult result;
            try
            {
                result = await backlog.SyncAsync(key, actor.PrincipalId,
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
                SchedulingStatus.Applied => await WorkspaceResourceResponse.Read(context, storage, actor.PrincipalId, requireDurableAuthority,
                    clock, () => Actor(context, "workspace:admin") == actor,
                    tx => tx.ReadWorkSource(key, actor.PrincipalId) is null ? null : new WorkspaceResourceValue<SyncView>(new(result.More, result.Unavailable)),
                    (version, _) => new WorkspaceProjection.SchedulerResource.Source(key, WorkspaceProjection.SchedulerResource.SourceKind.SyncReceipt, version),
                    BacklogWire.Default.SyncView),
                _ => MutationResult(result.Status)
            };
        });
        app.MapPut(sources + "/mapping", (HttpContext context, Guid workspace, Guid connection, string container,
            string account, Guid? verifiedPrincipal, long version) => Mutate(context,
            () => verifiedPrincipal is not { } target || identity.IsVerifiedUser(target),
            (tx, actor) => tx.SetSourceMapping(new(workspace, connection, container), actor, account, verifiedPrincipal, version)));
        app.MapPut(tasks + "/{task:guid}/assignment", (HttpContext context, Guid workspace, Guid task,
            string revision, Guid? owner, Guid? delegatePrincipal) => Mutate(context,
            () => (owner is not { } candidate || identity.IsVerifiedUser(candidate)) &&
                (delegatePrincipal is not { } delegated || identity.IsVerifiedUser(delegated)),
            (tx, actor) => tx.SetTaskAssignment(workspace, actor, task, revision, owner, delegatePrincipal)));

        ApiActor? Actor(HttpContext context, string scope) =>
            currentEpoch?.Invoke() != false && backlog.CredentialEpoch?.Invoke() != false
                ? identity.Authorize(context.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context)) : null;

        async Task<IResult> Read<T>(HttpContext context, string scope, Func<SchedulingTransaction, Guid, WorkspaceResourceValue<T>?> query,
            Func<long, DateTimeOffset?, WorkspaceProjection.SchedulerResource> projection, JsonTypeInfo<T> wire)
        {
            if (Actor(context, scope) is not { } actor) return Results.Unauthorized();
            return await WorkspaceResourceResponse.Read(context, storage, actor.PrincipalId, requireDurableAuthority, clock,
                () => Actor(context, scope) == actor, tx => query(tx, actor.PrincipalId), projection, wire);
        }

        async Task<IResult> Mutate(HttpContext context, Func<bool> verifiedTarget, Func<SchedulingTransaction, Guid, SchedulingStatus> change)
        {
            if (Actor(context, "workspace:admin") is not { } actor) return Results.Unauthorized();
            if (HasBody(context)) return Results.BadRequest();
            bool Current() => Actor(context, "workspace:admin") == actor && verifiedTarget();
            SchedulingStatus status;
            if (storage is IWorkspaceBacklogChanges durable)
                status = await durable.ApplyBacklogChangeAsync(tx => change(tx, actor.PrincipalId), Current, context.RequestAborted);
            else if (requireDurableAuthority)
                return Results.StatusCode(503);
            else
            {
                try
                {
                    status = await storage.TransactAsync(tx =>
                    {
                        if (!Current()) return SchedulingStatus.Denied;
                        var result = change(tx, actor.PrincipalId);
                        if (result == SchedulingStatus.Applied && !Current()) throw new SourceAuthorityWithdrawn();
                        return result;
                    }, context.RequestAborted);
                }
                catch (SourceAuthorityWithdrawn) { status = SchedulingStatus.Denied; }
            }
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

    private sealed class SourceAuthorityWithdrawn : Exception;
    private sealed record SourceView(long Version, IssueAvailability Availability, DateTimeOffset? FreshUntil, DateTimeOffset? RetryAt, bool More);
    private sealed record SyncView(bool More, bool Unavailable);

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(SourceView))]
    [JsonSerializable(typeof(SyncView))]
    [JsonSerializable(typeof(BacklogItem))]
    [JsonSerializable(typeof(ImmutableArray<BacklogItem>))]
    [JsonSerializable(typeof(ImmutableArray<BacklogChange>))]
    private sealed partial class BacklogWire : JsonSerializerContext;

    private static bool HasBody(HttpContext context) => context.Request.ContentLength is > 0 ||
        context.Request.Headers.ContainsKey("Transfer-Encoding");

    private static IResult MutationResult(SchedulingStatus status) => status switch
    {
        SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied => Results.NoContent(),
        SchedulingStatus.Conflict => Results.Conflict(),
        _ => Results.NotFound()
    };
}
