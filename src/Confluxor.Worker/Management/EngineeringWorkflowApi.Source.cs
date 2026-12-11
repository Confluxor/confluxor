using System.Net;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Confluxor.Worker.Management;

internal static partial class EngineeringWorkflowApi
{
    private sealed record SourceResponse(Guid Run, Guid Repository, string Digest, string State);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(SourceResponse))]
    private sealed partial class EngineeringSourceWire : JsonSerializerContext;

    internal static void MapLocalSource(WebApplication app, IEngineeringRunSourceStore store, EngineeringProfilePolicies policies,
        LocalDirectorySourceCapture capture, EngineeringOperationalControls controls, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport)
    {
        app.MapPost("/api/v1/workspaces/{workspace:guid}/engineering/intents/{operation:guid}/source",
            async (HttpContext context, Guid workspace, Guid operation) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!Loopback()) return Results.NotFound();
            if (Actor() is not { } actor) return Results.Unauthorized();
            if (!controls.AdmissionEnabled) return Results.StatusCode(503);
            if (workspace == Guid.Empty || operation == Guid.Empty || HasBody(context) || context.Request.Query.Count != 0)
                return Results.BadRequest();

            bool Current() => Loopback() && controls.AdmissionEnabled && Actor() == actor;
            EngineeringProfilePolicy? Resolve(Guid project, EngineeringProfileBinding binding) =>
                policies.ResolvePolicy(workspace, project, actor.PrincipalId, binding.Policy) is { } policy &&
                policy.Binding == binding ? policy : null;

            var ct = context.RequestAborted;
            var acquisition = await Read(ct);
            if (acquisition is null || !LocalDirectorySourceCapture.Supports(acquisition.Intent.Policy.SourceKind))
                return Results.NotFound();
            var intent = acquisition.Intent;
            var baseline = acquisition.Baseline;
            if (baseline is null)
            {
                var captured = await capture.CaptureAsync(intent, async token => (await Read(token))?.Intent == intent, ct);
                if (captured is null) return Results.Conflict();
                baseline = await store.SealEngineeringSourceAsync(intent, captured, Resolve, Current, ct);
                if (baseline is null) return Results.NotFound();
            }

            if (await capture.ReadAsync(baseline, ct) is null) return Results.StatusCode(503);
            return await WorkspaceResponse.Write(context, store, actor.PrincipalId,
                new WorkspaceProjection.EngineeringSourceSealed(intent, baseline),
                () => Current() && Resolve(intent.Project, intent.Policy.Binding) == intent.Policy,
                new SourceResponse(intent.Run, baseline.Repository, baseline.Digest, "AwaitingExecutionAuthority"),
                EngineeringSourceWire.Default.SourceResponse);

            Task<EngineeringSourceAcquisition?> Read(CancellationToken token) =>
                store.ReadEngineeringSourceAcquisitionAsync(workspace, actor.PrincipalId, operation, Resolve, Current, token);
            bool Loopback() => context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote) &&
                context.Connection.LocalIpAddress is { } local && IPAddress.IsLoopback(local);
            ApiActor? Actor() => identity.Authorize(context.Request.Headers.Authorization, "workflow:run",
                ApiIdentityKind.User, transport(context));
        });
    }
}
