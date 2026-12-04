using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

internal static class EngineeringWorkflowApi
{
    public static void Map(WebApplication app, EngineeringWorkflowService workflows, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport)
    {
        const string route = "/api/v1/workspaces/{workspace:guid}/backlog/{task:guid}/runs/{run:guid}";
        app.MapPost(route, async (HttpContext context, Guid workspace, Guid task, Guid run, string mode) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            if (HasBody(context) || !Enum.TryParse<WorkflowMode>(mode, ignoreCase: false, out var requested) ||
                requested.ToString() != mode || !Enum.IsDefined(requested))
                return Results.BadRequest();
            var result = await workflows.SubmitAsync(workspace, task, actor.PrincipalId, run, requested,
                context.RequestAborted);
            return Reply(result);
        });
        app.MapPost(route + "/continue", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            if (HasBody(context)) return Results.BadRequest();
            var (result, output) = await workflows.ContinueAsync(workspace, task, actor.PrincipalId, run,
                context.RequestAborted);
            return Reply(result, output);
        });

        app.MapPost(route + "/cancel", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            if (HasBody(context)) return Results.BadRequest();
            return Reply(await workflows.CancelAsync(workspace, task, actor.PrincipalId, run, context.RequestAborted));
        });
        app.MapGet(route + "/candidate", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            var candidate = await workflows.ReadCandidateAsync(workspace, task, actor.PrincipalId, run,
                context.RequestAborted);
            return candidate is null ? Results.NotFound() : Results.Json(candidate);
        });

        ApiActor? Actor(HttpContext context) => identity.Authorize(context.Request.Headers.Authorization,
            "workflow:run", ApiIdentityKind.User, transport(context));
    }

    private static bool HasBody(HttpContext context) => context.Request.ContentLength is > 0 ||
        context.Request.Headers.ContainsKey("Transfer-Encoding");

    private static IResult Reply(SchedulingResult result, EngineeringModeOutput? output = null)
    {
        if (result.Status == SchedulingStatus.NotFound || result.Reason == SchedulingReason.PolicyDenied)
            return Results.NotFound();
        var code = result.Status switch
        {
            SchedulingStatus.Applied when output is not null => StatusCodes.Status200OK,
            SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied or SchedulingStatus.Deferred =>
                StatusCodes.Status202Accepted,
            SchedulingStatus.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status422UnprocessableEntity
        };
        return Results.Json(new
        {
            Status = result.Status.ToString(),
            Reason = result.Reason.ToString(),
            State = result.Job?.State.ToString(),
            Output = (object?)output
        }, statusCode: code);
    }
}
