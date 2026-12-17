using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Confluxor.Worker.Management;

internal static partial class EngineeringWorkflowApi
{
    internal static void MapLocalDelivery(WebApplication app, IEngineeringRunSourceStore store, EngineeringProfilePolicies policies,
        LocalEngineeringDelivery delivery, EngineeringOperationalControls controls, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, Func<EngineeringRunIntent, CancellationToken, Task<ReviewedBuild?>> readCandidate,
        CancellationToken effectDrain = default, Func<EngineeringRunIntent, bool>? currentBuildPolicy = null,
        bool allowLocalDelivery = true, bool allowRemoteReview = false, Func<bool>? localApplyEnabled = null,
        bool allowDirectLocal = true,
        Func<EngineeringSourceBaseline, CancellationToken, Task<LocalDirectorySourceCapture.Snapshot?>>? readSource = null)
    {
        const string route = "/api/v1/workspaces/{workspace:guid}/engineering/intents/{operation:guid}/candidate";
        app.MapGet(route, (HttpContext context, Guid workspace, Guid operation) => Handle(context, workspace, operation, null, false));
        app.MapGet(route + "/export", (HttpContext context, Guid workspace, Guid operation) =>
            Handle(context, workspace, operation, null, true));
        app.MapPost(route + "/{digest}/apply", (HttpContext context, Guid workspace, Guid operation, string digest) =>
            Handle(context, workspace, operation, digest, false));

        async Task<IResult> Handle(HttpContext context, Guid workspace, Guid operation, string? approval, bool export)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (export && (!Loopback() || !allowRemoteReview || readSource is null) ||
                (!Loopback() && (approval is not null || !allowRemoteReview)) ||
                approval is not null && !allowLocalDelivery) return Results.NotFound();
            if (Actor() is not { } actor) return Results.Unauthorized();
            if (approval is not null && (!LocalApplyOpen())) return Results.StatusCode(503);
            if (workspace == Guid.Empty || operation == Guid.Empty || HasBody(context) || context.Request.Query.Count != 0 ||
                approval is not null && (approval.Length != 64 || !approval.All(char.IsAsciiHexDigitUpper)))
                return Results.BadRequest();

            bool LocalApplyOpen() => (localApplyEnabled?.Invoke() ?? controls.PublicationEnabled) && !effectDrain.IsCancellationRequested;
            bool CanDisclose() => (Loopback() || !export && approval is null && allowRemoteReview) && Actor() == actor;
            bool Current() => CanDisclose() && (approval is null || LocalApplyOpen());
            EngineeringProfilePolicy? Resolve(Guid project, EngineeringProfileBinding binding) =>
                policies.ResolvePolicy(workspace, project, actor.PrincipalId, binding.Policy) is { } policy &&
                policy.Binding == binding ? policy : null;

            var ct = context.RequestAborted;
            try
            {
                var acquisition = await store.ReadEngineeringSourceAcquisitionAsync(workspace, actor.PrincipalId,
                    operation, Resolve, Current, ct);
                if (acquisition is not { Baseline: { } baseline }) return Results.NotFound();
                var intent = acquisition.Intent;
                var remoteReview = approval is null && allowRemoteReview && intent.Policy.SourceKind == "remote-git";
                if (!remoteReview && (!allowLocalDelivery || !Loopback() ||
                        !LocalDirectorySourceCapture.Supports(intent.Policy.SourceKind)) ||
                    await readCandidate(intent, ct) is not { } build || !LocalEngineeringDelivery.MatchesBuild(intent, baseline, build))
                    return Results.NotFound();
                bool DisclosureScope() => CanDisclose() && Resolve(intent.Project, intent.Policy.Binding) == intent.Policy &&
                    currentBuildPolicy?.Invoke(intent) != false;
                bool Scoped() => Current() && DisclosureScope();
                var digest = build.Candidate.DiffDigest;
                var projection = new WorkspaceProjection.EngineeringLocalReview(intent, baseline, digest)
                {
                    ImportedReview = intent.Imported && build.CandidateReference is { } reference
                        ? new(reference, build.Candidate) : null
                };
                if (export)
                {
                    if (!remoteReview || await ReadExactRemoteExportAsync(intent, baseline, build, readSource!, ct) is not { } response)
                        return Results.NotFound();
                    return await WorkspaceResponse.Write(context, store, actor.PrincipalId, projection, Scoped,
                        response, EngineeringOutputJson.Default.EngineeringExportResponse);
                }
                if (approval is null)
                {
                    var response = new EngineeringReviewResponse(build.Candidate, build.ReadDisplayChanges(), build.ReportDigest,
                        DeliveryCompleted: remoteReview ? null : delivery.ReadCompletion(baseline, build));
                    return await WorkspaceResponse.Write(context, store, actor.PrincipalId,
                        projection, Scoped,
                        response, EngineeringOutputJson.Default.EngineeringReviewResponse);
                }

                if (approval != digest) return Results.Conflict();
                using var effect = CancellationTokenSource.CreateLinkedTokenSource(ct, effectDrain);
                var result = await store.WithEngineeringLocalDeliveryAuthorityAsync(intent, baseline, Resolve, Scoped,
                    async token => new LocalApplyReceipt(await delivery.ApplyAsync(baseline, build, Scoped, token)), effect.Token);
                if (result is null || !DisclosureScope() ||
                    await store.ReadEngineeringSourceAcquisitionAsync(workspace, actor.PrincipalId, operation,
                        Resolve, DisclosureScope, ct) != acquisition || !DisclosureScope())
                    return Results.NotFound();
                if (result.Outcome == LocalDeliveryOutcome.Partial)
                    context.Response.Headers["X-Confluxor-Delivery"] = "reconciliation-required";
                return result.Outcome switch
                {
                    LocalDeliveryOutcome.Delivered => Results.NoContent(),
                    LocalDeliveryOutcome.Conflict => Results.Conflict(),
                    LocalDeliveryOutcome.Denied => Results.NotFound(),
                    LocalDeliveryOutcome.Partial => Results.Text("""{"status":"reconciliation-required"}""", "application/json", statusCode: 503),
                    _ => Results.StatusCode(503)
                };
            }
            catch (Exception error) when (error is PostgreSqlPersistenceException or IOException or InvalidDataException or OperationCanceledException)
            {
                return Results.StatusCode(503);
            }

            bool Loopback() => AllowsDirectLocalEngineering(context, allowDirectLocal);
            ApiActor? Actor() => identity.Authorize(context.Request.Headers.Authorization, "workflow:run",
                ApiIdentityKind.User, transport(context));
        }
    }

    internal static async Task<EngineeringExportResponse?> ReadExactRemoteExportAsync(EngineeringRunIntent intent,
        EngineeringSourceBaseline baseline, ReviewedBuild build,
        Func<EngineeringSourceBaseline, CancellationToken, Task<LocalDirectorySourceCapture.Snapshot?>> readSource,
        CancellationToken token)
    {
        if (intent.Policy.SourceKind != "remote-git" || !LocalEngineeringDelivery.MatchesBuild(intent, baseline, build) ||
            build.Candidate.ChangedFiles.IsDefaultOrEmpty || intent.Imported && !build.Candidate.HasSeparateReview() ||
            await readSource(baseline, token) is not { Remote: { } source })
            return null;
        return new(1, build.Candidate, build.ReportDigest, source.Commit, source.Tree, "100644", build.Diff);
    }

    private sealed record LocalApplyReceipt(LocalDeliveryOutcome Outcome);
}
