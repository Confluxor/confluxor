using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Confluxor.Worker.Management;

internal static partial class EngineeringWorkflowApi
{
    private sealed record IntentCommand([property: JsonRequired] Guid Operation, [property: JsonRequired] Guid Project,
        [property: JsonRequired] Guid Profile, [property: JsonRequired] long ProfileRevision,
        [property: JsonRequired] string Mode, Guid? ImportedTask, string? ExpectedTaskRevision, string? Prompt, Guid? Supersedes);

    private sealed record IntentResponse(Guid Project, Guid Profile, long ProfileRevision,
        Guid Task, string TaskRevision, Guid Run, string Mode, string State,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? Supersedes);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(IntentCommand))]
    [JsonSerializable(typeof(IntentResponse))]
    private sealed partial class EngineeringIntentWire : JsonSerializerContext;

    internal static void MapIntents(WebApplication app, IEngineeringRunIntentStore store, EngineeringProfilePolicies policies,
        EngineeringOperationalControls controls, ManagementIdentity identity, Func<HttpContext, CryptoEvidence> transport)
    {
        const int maximumBody = 52 * 1024;
        app.MapPost("/api/v1/workspaces/{workspace:guid}/engineering/intents", async (HttpContext context, Guid workspace) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor() is not { } actor) return Results.Unauthorized();
            if (!controls.AdmissionEnabled) return Results.StatusCode(503);
            var request = context.Request;
            if (workspace == Guid.Empty || request.Query.Count != 0 || !request.HasJsonContentType() ||
                request.ContentLength is not (> 0 and <= maximumBody) || request.Headers.ContainsKey("Transfer-Encoding") ||
                request.Headers.ContainsKey("Content-Encoding") ||
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } bodyLimit)
                return Results.BadRequest();

            bodyLimit.MaxRequestBodySize = maximumBody;
            IntentCommand? body;
            try
            {
                var bytes = new byte[(int)request.ContentLength];
                await request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
                body = JsonSerializer.Deserialize(bytes, EngineeringIntentWire.Default.IntentCommand);
            }
            catch (Exception error) when (error is JsonException or EndOfStreamException)
            {
                return Results.BadRequest();
            }

            if (body is null || !Enum.TryParse<WorkflowMode>(body.Mode, ignoreCase: false, out var mode) ||
                mode.ToString() != body.Mode || !Enum.IsDefined(mode)) return Results.BadRequest();
            var command = new EngineeringRunIntentRequest(body.Operation, body.Project, body.Profile, body.ProfileRevision,
                mode, body.ImportedTask, body.ExpectedTaskRevision, body.Prompt) { Supersedes = body.Supersedes };
            if (!command.Valid) return Results.BadRequest();

            bool Current() => controls.AdmissionEnabled && Actor() == actor;
            EngineeringProfilePolicy? Resolve(EngineeringProfileBinding binding) =>
                policies.ResolvePolicy(workspace, body.Project, actor.PrincipalId, binding.Policy) is { } policy &&
                policy.Binding == binding ? policy : null;

            var result = await store.CreateEngineeringRunIntentAsync(workspace, actor.PrincipalId, command, Resolve,
                Current, context.RequestAborted);
            if (!Current()) return Results.NotFound();
            if (result.Reason == SchedulingReason.TaskExecutionConflict)
                return Results.Conflict(new { reason = nameof(SchedulingReason.TaskExecutionConflict) });
            if (result.BuildReason == BuildReasonCode.InputLimitExceeded)
                context.Response.Headers["X-Confluxor-Engineering"] = "issue-text-too-long";
            if (result.BuildReason is { } buildReason)
                return Results.Conflict(new { reason = buildReason.ToString() });
            if (result.Intent is not { } intent)
                return result.Status == SchedulingStatus.Conflict ? Results.Conflict() : Results.NotFound();

            context.Response.StatusCode = result.Status == SchedulingStatus.Applied ? 201 : 200;
            return await WorkspaceResponse.Write(context, store, actor.PrincipalId,
                new WorkspaceProjection.EngineeringIntentCreated(intent),
                () => Current() && Resolve(intent.Policy.Binding) == intent.Policy,
                new IntentResponse(intent.Project, intent.Profile, intent.ProfileRevision, intent.Task,
                    intent.TaskRevision, intent.Run, intent.Mode.ToString(), "AwaitingSourceAndAuthority", intent.Supersedes),
                EngineeringIntentWire.Default.IntentResponse);

            ApiActor? Actor() => identity.Authorize(context.Request.Headers.Authorization, "workflow:run",
                ApiIdentityKind.User, transport(context));
        });
    }
}
