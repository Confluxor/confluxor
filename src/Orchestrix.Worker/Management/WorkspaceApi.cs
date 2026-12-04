using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

internal static class WorkspaceApi
{
    internal static void Map(WebApplication app, IAtomicSchedulingStorage storage, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport)
    {
        const string route = "/api/v1/workspaces/{workspace:guid}";

        app.MapGet(route + "/membership", async (HttpContext context, Guid workspace) =>
        {
            var actor = Actor(context, "workspace:read");
            if (actor is null) return Results.Unauthorized();
            var tx = new SchedulingTransaction(await storage.ReadAsync(context.RequestAborted), DateTimeOffset.UtcNow);
            var member = tx.FindMembership(workspace, actor.PrincipalId);
            return member is { Status: MembershipStatus.Active or MembershipStatus.Invited }
                ? Results.Json(member) : Results.NotFound();
        });

        app.MapGet(route + "/membership-history", async (HttpContext context, Guid workspace) =>
        {
            var actor = Actor(context, "workspace:admin");
            if (actor is null) return Results.Unauthorized();
            var tx = new SchedulingTransaction(await storage.ReadAsync(context.RequestAborted), DateTimeOffset.UtcNow);
            return tx.ReadMembershipHistory(workspace, actor.PrincipalId) is { } history
                ? Results.Json(history) : Results.NotFound();
        });

        app.MapPost(route + "/invitations/accept", (HttpContext context, Guid workspace, long revision) =>
            Change(context, workspace, null, revision, MembershipChange.Accept, null, "workspace:join"));

        app.MapPut(route + "/members/{principal:guid}/invitation",
            (HttpContext context, Guid workspace, Guid principal, long revision) =>
                Change(context, workspace, principal, revision, MembershipChange.Invite, null, "workspace:admin"));

        app.MapPut(route + "/members/{principal:guid}/disabled",
            (HttpContext context, Guid workspace, Guid principal, long revision) =>
                Change(context, workspace, principal, revision, MembershipChange.Disable, null, "workspace:admin"));

        app.MapPut(route + "/members/{principal:guid}/role",
            (HttpContext context, Guid workspace, Guid principal, long revision, WorkspaceRole role) =>
                Change(context, workspace, principal, revision, MembershipChange.ChangeRole, role, "workspace:admin"));

        var reports = new MemberActivityReports(storage, storage as IOrchestrationPersistence);
        app.MapPost(route + "/members/{principal:guid}/credit",
            async (HttpContext context, Guid workspace, Guid principal, MemberCreditCommand command) =>
            {
                var actor = Actor(context, "workspace:admin");
                if (actor is null) return Results.Unauthorized();
                var status = await storage.TransactAsync(tx => tx.ChangeMemberCredit(workspace,
                    actor.PrincipalId, principal, command), context.RequestAborted);
                return status switch
                {
                    SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied => Results.NoContent(),
                    SchedulingStatus.Conflict => Results.Conflict(),
                    _ => Results.NotFound()
                };
            });
        app.MapGet(route + "/activity/self", (HttpContext context, Guid workspace, DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
            Activity(context, workspace, null, fromUtc, toUtc, true));
        app.MapGet(route + "/members/{principal:guid}/activity",
            (HttpContext context, Guid workspace, Guid principal, DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
                Activity(context, workspace, principal, fromUtc, toUtc, false));
        app.MapGet(route + "/activity", (HttpContext context, Guid workspace, DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
            Activity(context, workspace, null, fromUtc, toUtc, false));

        async Task<IResult> Activity(HttpContext context, Guid workspace, Guid? target,
            DateTimeOffset fromUtc, DateTimeOffset toUtc, bool self)
        {
            var actor = Actor(context, self ? "workspace:read" : "workspace:admin");
            if (actor is null) return Results.Unauthorized();
            if (fromUtc.Offset != TimeSpan.Zero || toUtc.Offset != TimeSpan.Zero || toUtc <= fromUtc)
                return Results.BadRequest();
            var report = await reports.ReadAsync(workspace, actor.PrincipalId, self ? actor.PrincipalId : target,
                fromUtc, toUtc, context.RequestAborted);
            return report is null ? Results.NotFound() : Results.Json(report);
        }

        ApiActor? Actor(HttpContext context, string scope) =>
            identity.Authorize(context.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context));

        async Task<IResult> Change(HttpContext context, Guid workspace, Guid? principal, long revision,
            MembershipChange change, WorkspaceRole? role, string scope)
        {
            var actor = Actor(context, scope);
            if (actor is null) return Results.Unauthorized();
            if (context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
                return Results.BadRequest();
            var target = principal ?? actor.PrincipalId;
            if (change == MembershipChange.Invite && !identity.IsVerifiedUser(target)) return Results.NotFound();
            var status = await storage.TransactAsync(
                tx => tx.ChangeMembership(workspace, actor.PrincipalId, target, revision, change, role),
                context.RequestAborted);
            return status switch
            {
                SchedulingStatus.Applied => Results.NoContent(),
                SchedulingStatus.Conflict => Results.Conflict(),
                _ => Results.NotFound()
            };
        }
    }
}
