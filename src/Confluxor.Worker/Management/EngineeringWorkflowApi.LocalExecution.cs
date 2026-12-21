using System.Net;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Confluxor.Worker.Management;

internal static partial class EngineeringWorkflowApi
{
    internal static bool AllowsDirectLocalEngineering(HttpContext context, bool enabled) =>
        enabled && context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote) &&
        context.Connection.LocalIpAddress is { } local && IPAddress.IsLoopback(local);

    private static IResult ExplainCapacity(HttpContext context, SchedulingResult result)
    {
        if (result is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.MissingCapacity })
            context.Response.Headers["X-Confluxor-Engineering"] = "capacity-required";
        if (result.AdmissionRefusalCode is { } refusal)
            return Results.Json(new EngineeringResponse<string>(result.Status.ToString(),
                refusal, ReplyState(result), null),
                EngineeringOutputJson.Default.StatusResponse, statusCode: ReplyCode(result, hasOutput: false));
        return Reply(result);
    }

    internal static void MapLocalExecution(WebApplication app, IEngineeringRunSourceStore store,
        EngineeringProfilePolicies policies, EngineeringWorkflowService workflow, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, CancellationToken effectDrain, bool allowRemote = false,
        bool allowDirectLocal = true)
    {
        app.MapPost("/api/v1/workspaces/{workspace:guid}/engineering/intents/{operation:guid}/execute",
            async (HttpContext context, Guid workspace, Guid operation) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!allowRemote && !Loopback()) return Results.NotFound();
            if (Actor() is not { } actor) return Results.Unauthorized();
            if (workspace == Guid.Empty || operation == Guid.Empty || HasBody(context) || context.Request.Query.Count != 0)
                return Results.BadRequest();
            bool Current() => (allowRemote || Loopback()) && Actor() == actor;
            EngineeringProfilePolicy? Resolve(Guid project, EngineeringProfileBinding binding) =>
                policies.ResolvePolicy(workspace, project, actor.PrincipalId, binding.Policy) is { } policy &&
                policy.Binding == binding ? policy : null;

            using var effect = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, effectDrain);
            var acquisition = await store.ReadEngineeringSourceAcquisitionAsync(workspace, actor.PrincipalId, operation,
                Resolve, Current, effect.Token);
            if (acquisition?.Baseline is not { } source || acquisition.Intent is not { Mode: WorkflowMode.Build } intent ||
                intent.Imported && (!allowRemote || intent.Policy.SourceKind != "remote-git")) return Results.NotFound();
            bool ScopedCurrent() => Current() && (Loopback() || allowRemote && intent.Policy.SourceKind == "remote-git");
            if (!ScopedCurrent()) return Results.NotFound();
            var admission = await workflow.SubmitIntentAsync(intent, source, binding => Resolve(intent.Project, binding),
                ScopedCurrent, effect.Token);
            if (admission.Status is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied) ||
                admission.Job?.Work.Id != intent.Run) return ExplainCapacity(context, admission);
            // Remote execution is owned by the existing engineering pump
            // once the source-bound admission transaction has committed.
            if (intent.Policy.SourceKind == "remote-git" && admission.Job.State != ScheduledState.Completed)
                return ScopedCurrent() ? ExplainCapacity(context, admission) : Results.NotFound();
            var (continued, _) = await workflow.ContinueAsync(workspace, intent.Task, actor.PrincipalId, intent.Run,
                effect.Token, ScopedCurrent);
            return ScopedCurrent() ? ExplainCapacity(context, continued) : Results.NotFound();

            bool Loopback() => AllowsDirectLocalEngineering(context, allowDirectLocal);
            ApiActor? Actor() => identity.Authorize(context.Request.Headers.Authorization, "workflow:run",
                ApiIdentityKind.User, transport(context));
        });
    }
}
