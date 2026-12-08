using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static class EngineeringWorkflowApi
{
    public static void Map(WebApplication app, EngineeringWorkflowService workflows, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, CancellationToken effectDrain = default)
    {
        const string route = "/api/v1/workspaces/{workspace:guid}/backlog/{task:guid}/runs/{run:guid}";
        app.MapPost(route, async (HttpContext context, Guid workspace, Guid task, Guid run, string mode) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            if (HasBody(context) || !Enum.TryParse<WorkflowMode>(mode, ignoreCase: false, out var requested) ||
                requested.ToString() != mode || !Enum.IsDefined(requested))
                return Results.BadRequest();
            var result = await workflows.SubmitAsync(workspace, task, actor.PrincipalId, run, requested,
                () => Actor(context) == actor, context.RequestAborted);
            return Reply(result);
        });
        app.MapPost(route + "/continue", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            if (HasBody(context)) return Results.BadRequest();
            using var effect = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, effectDrain);
            var (result, output) = await workflows.ContinueAsync(workspace, task, actor.PrincipalId, run, effect.Token,
                () => Actor(context) == actor);
            return Actor(context) == actor ? Reply(result, output) : Results.Unauthorized();
        });

        app.MapGet(route + "/graph", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            var graph = await workflows.ReadGraphAsync(workspace, task, actor.PrincipalId, run, context.RequestAborted);
            return graph is null ? Results.NotFound() : Results.Json(graph, EngineeringOutputJson.Default.EngineeringRunGraph);
        });

        app.MapGet(route + "/output", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            var output = await workflows.ReadOutputAsync(workspace, task, actor.PrincipalId, run, context.RequestAborted);
            return output switch
            {
                EngineeringModeOutput.Analysis analysis => Results.Json(analysis, EngineeringOutputJson.Default.Analysis),
                EngineeringModeOutput.Assistance assistance => Results.Json(assistance, EngineeringOutputJson.Default.Assistance),
                _ => (IResult)Results.NotFound()
            };
        });
        app.MapPost(route + "/cancel", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            if (HasBody(context)) return Results.BadRequest();
            var result = await workflows.CancelAsync(workspace, task, actor.PrincipalId, run,
                () => Actor(context) == actor, context.RequestAborted);
            return Actor(context) == actor ? Reply(result) : Results.Unauthorized();
        });
        app.MapGet(route + "/candidate", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            var candidate = await workflows.ReadCandidateAsync(workspace, task, actor.PrincipalId, run,
                context.RequestAborted);
            return candidate is null ? Results.NotFound() : Results.Json(candidate);
        });

        app.MapGet(route + "/candidate/review", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (identity.Authorize(context.Request.Headers.Authorization, "workflow:review",
                    ApiIdentityKind.User, transport(context)) is not { } reviewer) return Results.Unauthorized();
            var review = await workflows.ReadReviewAsync(workspace, task, reviewer.PrincipalId, run,
                context.RequestAborted);
            if (identity.Authorize(context.Request.Headers.Authorization, "workflow:review",
                    ApiIdentityKind.User, transport(context)) != reviewer) return Results.Unauthorized();
            if (review is null) return Results.NotFound();
            return Results.Json(new { Evidence = review.Candidate, Changes = review.ReadChanges(), review.ReportDigest });
        });

        app.MapGet(route + "/candidate/publication", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (PublicationActor(context) is not { } reviewer) return Results.Unauthorized();
            var manifest = await workflows.PresentDraftReviewAsync(workspace, task, reviewer.PrincipalId, run,
                () => PublicationActor(context) == reviewer, context.RequestAborted);
            if (PublicationActor(context) != reviewer) return Results.Unauthorized();
            return manifest is null ? Results.NotFound() : Results.Json(new { Manifest = manifest, Digest = manifest.Seal() });
        });
        app.MapPost(route + "/candidate/publication/{digest}/approve", async (HttpContext context, Guid workspace,
            Guid task, Guid run, string digest) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (PublicationActor(context) is not { } reviewer) return Results.Unauthorized();
            if (HasBody(context) || digest.Length != 64 || !digest.All(char.IsAsciiHexDigit)) return Results.BadRequest();
            return Reply(await workflows.ApproveDraftAsync(workspace, task, reviewer.PrincipalId, run, digest,
                () => PublicationActor(context) == reviewer, context.RequestAborted));
        });

        app.MapPost(route + "/candidate/publication/{digest}/publish", (HttpContext context, Guid workspace,
            Guid task, Guid run, string digest) => PublicationResult(context, workspace, task, run, digest, false));
        app.MapPost(route + "/candidate/publication/{digest}/reconcile", (HttpContext context, Guid workspace,
            Guid task, Guid run, string digest) => PublicationResult(context, workspace, task, run, digest, true));

        async Task<IResult> PublicationResult(HttpContext context, Guid workspace, Guid task, Guid run,
            string digest, bool lookupOnly)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (PublicationActor(context) is not { } reviewer) return Results.Unauthorized();
            if (HasBody(context) || digest.Length != 64 || !digest.All(char.IsAsciiHexDigit)) return Results.BadRequest();
            bool CurrentIdentity() => PublicationActor(context) == reviewer;
            using var effect = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, effectDrain);
            DraftPublishResult result;
            try
            {
                result = lookupOnly
                    ? await workflows.ReconcilePublicationAsync(workspace, task, reviewer.PrincipalId, run, digest, CurrentIdentity, effect.Token)
                    : await workflows.PublishApprovedAsync(workspace, task, reviewer.PrincipalId, run, digest, CurrentIdentity, effect.Token);
            }
            catch (PostgreSqlPersistenceException error) when (error.CommitMayHaveSucceeded)
            {
                // Never repeat the operation to resolve an uncertain commit. The same
                // publication identity can be inspected through the reconciliation route.
                result = new(DraftPublishState.Retry);
            }
            if (!CurrentIdentity()) return Results.Unauthorized();
            var status = result.State switch
            {
                DraftPublishState.Published => StatusCodes.Status200OK,
                DraftPublishState.Conflict => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status503ServiceUnavailable
            };
            return Results.Json(new { State = result.State.ToString(), result.PullRequest }, statusCode: status);
        }

        ApiActor? PublicationActor(HttpContext context) => identity.Authorize(context.Request.Headers.Authorization,
            "workflow:approve-publication", ApiIdentityKind.User, transport(context));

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
            State = result.Job is { State: ScheduledState.Completed } && result.Status == SchedulingStatus.Denied
                ? "Failed" : result.Job?.State.ToString(),
            Output = (object?)output
        }, statusCode: code);
    }
}


[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringRunGraph))]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringModeOutput.Analysis))]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringModeOutput.Assistance))]
[System.Text.Json.Serialization.JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
internal partial class EngineeringOutputJson : System.Text.Json.Serialization.JsonSerializerContext;
