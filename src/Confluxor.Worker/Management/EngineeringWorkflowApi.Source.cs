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
        Func<HttpContext, CryptoEvidence> transport, bool allowLocal = true, bool allowRemote = false,
        bool allowLoopbackFixture = false, bool allowDirectLocal = true)
    {
        app.MapPost("/api/v1/workspaces/{workspace:guid}/engineering/intents/{operation:guid}/source",
            async (HttpContext context, Guid workspace, Guid operation) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!allowRemote && !Loopback()) return Results.NotFound();
            if (Actor() is not { } actor) return Results.Unauthorized();
            if (!controls.AdmissionEnabled) return Results.StatusCode(503);
            if (workspace == Guid.Empty || operation == Guid.Empty || HasBody(context) || context.Request.Query.Count != 0)
                return Results.BadRequest();

            bool Current() => (allowRemote || Loopback()) && controls.AdmissionEnabled && Actor() == actor;
            EngineeringProfilePolicy? Resolve(Guid project, EngineeringProfileBinding binding) =>
                policies.ResolvePolicy(workspace, project, actor.PrincipalId, binding.Policy) is { } policy &&
                policy.Binding == binding ? policy : null;

            var acquisition = await Read(context.RequestAborted);
            if (acquisition is null) return Results.NotFound();
            var intent = acquisition.Intent;
            var remote = intent.Policy.SourceKind == "remote-git" && allowRemote && !OperatingSystem.IsWindows();
            if (!remote && (!allowLocal || !Loopback() || !LocalDirectorySourceCapture.Supports(intent.Policy.SourceKind)))
                return Results.NotFound();
            bool ScopedCurrent() => Current() && (remote || Loopback());
            var captureBudget = acquisition.CaptureTimeRemaining;
            if (acquisition.Baseline is null && captureBudget is { Ticks: <= 0 }) return Results.Conflict();
            // The authorized remote capture belongs to the server. A lost client
            // connection cannot stop sealing, while shutdown and expiry still can.
            using var captureLifetime = remote
                ? CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping)
                : captureBudget.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted) : null;
            captureLifetime?.CancelAfter(captureBudget ?? TimeSpan.FromMinutes(2));
            var ct = captureLifetime?.Token ?? context.RequestAborted;
            var baseline = acquisition.Baseline;
            if (baseline is null)
            {
                async Task<bool> Authorized(CancellationToken token) => ScopedCurrent() && (await Read(token))?.Intent == intent;
                try
                {
                    var captured = remote && !OperatingSystem.IsWindows()
                        ? await capture.CaptureRemoteAsync(intent, allowLoopbackFixture, Authorized, ct, acquisition.Instruction)
                        : await capture.CaptureAsync(intent, Authorized, ct);
                    if (captured is null) return Results.Conflict();
                    baseline = await store.SealEngineeringSourceAsync(intent, captured, Resolve, ScopedCurrent, ct);
                }
                catch (OperationCanceledException) when (captureBudget.HasValue && ct.IsCancellationRequested &&
                    !context.RequestAborted.IsCancellationRequested && !app.Lifetime.ApplicationStopping.IsCancellationRequested)
                {
                    return Results.Conflict();
                }
                if (baseline is null) return Results.NotFound();
            }

            if (await capture.ReadAsync(baseline, ct) is not { } snapshot) return Results.StatusCode(503);
            if (remote && (OperatingSystem.IsWindows() ||
                !await capture.RemoteSourceCurrentAsync(intent, snapshot, allowLoopbackFixture, ct))) return Results.NotFound();
            return await WorkspaceResponse.Write(context, store, actor.PrincipalId,
                new WorkspaceProjection.EngineeringSourceSealed(intent, baseline),
                () => ScopedCurrent() && Resolve(intent.Project, intent.Policy.Binding) == intent.Policy,
                new SourceResponse(intent.Run, baseline.Repository, baseline.Digest, "AwaitingExecutionAuthority"),
                EngineeringSourceWire.Default.SourceResponse);

            Task<EngineeringSourceAcquisition?> Read(CancellationToken token) =>
                store.ReadEngineeringSourceAcquisitionAsync(workspace, actor.PrincipalId, operation, Resolve, Current, token);
            bool Loopback() => AllowsDirectLocalEngineering(context, allowDirectLocal);
            ApiActor? Actor() => identity.Authorize(context.Request.Headers.Authorization, "workflow:run",
                ApiIdentityKind.User, transport(context));
        });
    }
}
