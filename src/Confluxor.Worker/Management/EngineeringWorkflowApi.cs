using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;

namespace Confluxor.Worker.Management;

internal static partial class EngineeringWorkflowApi
{
    public static void Map(WebApplication app, EngineeringWorkflowService workflows, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, CancellationToken effectDrain = default) =>
        Register(app, workflows, identity, transport, effectDrain, hosted: false);

    internal static void MapHosted(WebApplication app, EngineeringWorkflowService workflows, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, CancellationToken effectDrain) =>
        Register(app, workflows, identity, transport, effectDrain, hosted: true);

    private static void Register(WebApplication app, EngineeringWorkflowService workflows, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, CancellationToken effectDrain, bool hosted)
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
            // A continuation may commit a provider dispatch that runs for minutes. A client
            // deadline or disconnect must not cancel that effect and leave it uncertain; only
            // host drain stops it, exactly as for the background engineering pump.
            var (result, output) = await workflows.ContinueAsync(workspace, task, actor.PrincipalId, run, effectDrain,
                () => Actor(context) == actor);
            if (Actor(context) != actor) return Results.Unauthorized();
            if (output == null) return Reply(result);
            if (result.Status == SchedulingStatus.NotFound || result.Reason == SchedulingReason.PolicyDenied || result.Job?.DispatchId is not { } dispatch)
                return Results.NotFound();
            return await SendOutput(context,workspace,task,run,actor,dispatch,output,result);
        });

        // Explicit, effect-free legacy adoption. Continuation is a separate operation.
        app.MapPost(route + "/adopt-legacy-author", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            bool Current() => Actor(context) == actor && identity.Authorize(context.Request.Headers.Authorization,
                "workspace:admin", ApiIdentityKind.User, transport(context)) == actor;
            if (!Current()) return Results.Unauthorized();
            if (HasBody(context) || context.Request.Query.Count != 0) return Results.BadRequest();
            using var effect = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, effectDrain);
            var adopted = await workflows.AdoptLegacyBuildAuthorAsync(workspace, task, actor.PrincipalId, run,
                Current, effect.Token);
            return !Current() ? Results.Unauthorized() : adopted ? Results.Ok(new { state = "ReviewReady" }) : Results.Conflict();
        });

        app.MapPost(route + "/renew-admitted-review", async (HttpContext context, Guid workspace, Guid task,
            Guid run, Guid operation) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            bool Current() => Actor(context) == actor && identity.Authorize(context.Request.Headers.Authorization,
                "workspace:admin", ApiIdentityKind.User, transport(context)) == actor;
            if (!Current()) return Results.Unauthorized();
            if (context.Request.Query.Count != 1 || operation == Guid.Empty)
                return Results.BadRequest();
            // An optional text/plain UTF-8 body is bounded evidence for the reviewers of a carried author.
            string? reviewEvidence = null;
            if (HasBody(context))
            {
                if (context.Request.ContentLength is not (> 0 and <= BuildAuthorCarryover.MaximumReviewEvidenceBytes) ||
                    context.Request.Headers.ContainsKey("Transfer-Encoding") ||
                    !System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var media) ||
                    media.MediaType != "text/plain" || media.CharSet is not null &&
                        !string.Equals(media.CharSet, "utf-8", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest();
                if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is not
                    { IsReadOnly: false } bodyLimit) return Results.StatusCode(503);
                bodyLimit.MaxRequestBodySize = BuildAuthorCarryover.MaximumReviewEvidenceBytes;
                var bytes = new byte[(int)context.Request.ContentLength.Value];
                try
                {
                    await context.Request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
                    reviewEvidence = new System.Text.UTF8Encoding(false, true).GetString(bytes);
                }
                catch (Exception error) when (error is EndOfStreamException or System.Text.DecoderFallbackException)
                {
                    return Results.BadRequest();
                }
                if (!BuildAuthorCarryover.AcceptsReviewEvidence(reviewEvidence)) return Results.BadRequest();
            }
            using var effect = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, effectDrain);
            var refused = await workflows.RenewAdmittedReviewWithReasonAsync(workspace, task, actor.PrincipalId, run,
                operation, Current, effect.Token, reviewEvidence);
            if (refused is not null)
                Console.Error.WriteLine(FormattableString.Invariant($"Admitted review renewal refused: run={run} reason={refused}"));
            return !Current() ? Results.Unauthorized() : refused is null ? Results.Ok(new { state = "ReviewReady" }) : Results.Conflict();
        });

        // Prepares the explicit retry of a sent stage attempt whose outcome is unresolved. The operator names that
        // attempt's dispatch; nothing is dispatched, settled or released here. Without a dispatch, renews a run whose
        // authority lapsed before its current stage was registered, or whose current stage was never sent.
        app.MapPost(route + "/renew-admitted-stage", async (HttpContext context, Guid workspace, Guid task,
            Guid run, Guid operation, Guid? dispatch) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            bool Current() => Actor(context) == actor && identity.Authorize(context.Request.Headers.Authorization,
                "workspace:admin", ApiIdentityKind.User, transport(context)) == actor;
            if (!Current()) return Results.Unauthorized();
            if (HasBody(context) || context.Request.Query.Count != (dispatch is null ? 1 : 2) || context.Request.Query.Any(field => field.Value.Count != 1) ||
                operation == Guid.Empty || dispatch == Guid.Empty)
                return Results.BadRequest();
            using var effect = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, effectDrain);
            var refused = await workflows.RenewAdmittedStageWithReasonAsync(workspace, task, actor.PrincipalId, run,
                operation, dispatch, Current, effect.Token);
            if (refused is not null)
                Console.Error.WriteLine(FormattableString.Invariant($"Admitted stage renewal refused: run={run} reason={refused}"));
            return !Current() ? Results.Unauthorized() : refused is null ? Results.Ok(new { state = "StageReady" }) : Results.Conflict();
        });

        app.MapPost(route + "/continue/recovery", async (HttpContext context, Guid workspace, Guid task, Guid run,
            Guid approval, Guid predecessor, Guid dispatch, long version, Guid successor, int attempt, DateTimeOffset expiresAt) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            bool Current() => Actor(context) == actor && identity.Authorize(context.Request.Headers.Authorization,
                "workspace:admin", ApiIdentityKind.User, transport(context)) == actor;
            if (!Current()) return Results.Unauthorized();
            // uncertain=true is the explicit authorization to retry a predecessor that was sent and is unresolved.
            var uncertain = context.Request.Query.TryGetValue("uncertain", out var flag);
            if (HasBody(context) || context.Request.Query.Count != (uncertain ? 8 : 7) ||
                context.Request.Query.Any(field => field.Value.Count != 1) || uncertain && flag.ToString() != "true" ||
                approval == Guid.Empty || predecessor == Guid.Empty || dispatch == Guid.Empty || successor == Guid.Empty ||
                predecessor == successor || version < 1 || attempt < 2 || expiresAt.Offset != TimeSpan.Zero)
                return Results.BadRequest();
            // As for /continue, a committed recovery dispatch is stopped only by host drain.
            var recovery = new BuildStageRecovery(approval, actor.PrincipalId, predecessor, dispatch, version, successor, attempt, expiresAt)
                { UncertainPredecessor = uncertain };
            var (result, _) = await workflows.ContinueAsync(workspace, task, actor.PrincipalId, run, effectDrain, Current, recovery);
            if (result.Status is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied))
                Console.Error.WriteLine(FormattableString.Invariant(
                    $"Build stage recovery refused: run={run} status={result.Status} reason={result.Reason} build={result.BuildReason?.ToString() ?? "none"}"));
            return Current() ? Reply(result) : Results.Unauthorized();
        });

        app.MapGet(route + "/graph", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            var graph = await workflows.ReadGraphPresentationAsync(workspace,task,actor.PrincipalId,run,context.RequestAborted);
            return graph == null ? Results.NotFound() : await SendPresentation(context,graph.Binding,() => Actor(context)==actor,
                graph.Value,EngineeringOutputJson.Default.EngineeringRunGraph);
        });

        app.MapGet(route + "/output", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            var output = await workflows.ReadOutputDisclosureAsync(workspace, task, actor.PrincipalId, run, context.RequestAborted);
            return output == null ? Results.NotFound() :
                await SendOutput(context,workspace,task,run,actor,output.Dispatch,output.Output,null);
        });
        app.MapPost(route + "/cancel", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            if (HasBody(context)) return Results.BadRequest();
            var result = await workflows.CancelAsync(workspace, task, actor.PrincipalId, run,
                () => Actor(context) == actor, context.RequestAborted);
            return Actor(context) == actor ? Reply(result) : Results.Unauthorized();
        });
        app.MapPost(route + "/revoke", async (HttpContext context, Guid workspace, Guid task, Guid run, Guid operation) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            bool Current() => Actor(context) == actor && identity.Authorize(context.Request.Headers.Authorization,
                "workspace:admin", ApiIdentityKind.User, transport(context)) == actor;
            if (!Current()) return Results.Unauthorized();
            if (HasBody(context) || operation == Guid.Empty || context.Request.Query.Count != 1 ||
                context.Request.Query["operation"].Count != 1) return Results.BadRequest();
            var result = await workflows.RevokeBuildRunAsync(workspace, task, run, actor.PrincipalId,
                operation, Current, context.RequestAborted);
            return Current() ? Reply(result) : Results.Unauthorized();
        });
        app.MapGet(route + "/candidate", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            var candidate = await workflows.ReadCandidatePresentationAsync(workspace,task,actor.PrincipalId,run,context.RequestAborted);
            return candidate == null ? Results.NotFound() : await SendPresentation(context,candidate.Binding,() => Actor(context)==actor,
                candidate.Value,EngineeringOutputJson.Default.EngineeringCandidate, candidate.Value);
        });

        app.MapGet(route + "/candidate/review", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (identity.Authorize(context.Request.Headers.Authorization, "workflow:review",
                    ApiIdentityKind.User, transport(context)) is not { } reviewer) return Results.Unauthorized();
            bool Current() => identity.Authorize(context.Request.Headers.Authorization,"workflow:review",ApiIdentityKind.User,transport(context))==reviewer;
            var review = await workflows.ReadReviewPresentationAsync(workspace,task,reviewer.PrincipalId,run,context.RequestAborted);
            if (!Current()) return Results.Unauthorized();
            return review == null ? Results.NotFound() : await SendPresentation(context,review.Binding,Current,
                new EngineeringReviewResponse(review.Value.Candidate,review.Value.ReadDisplayChanges(),review.Value.ReportDigest, review.RemoteSource),EngineeringOutputJson.Default.EngineeringReviewResponse);
        });

        app.MapGet(route + "/candidate/publication", async (HttpContext context, Guid workspace, Guid task, Guid run) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (PublicationActor(context) is not { } reviewer) return Results.Unauthorized();
            bool Current() => PublicationActor(context)==reviewer;
            var manifest=await workflows.ReadManifestPresentationAsync(workspace,task,reviewer.PrincipalId,run,Current,context.RequestAborted);
            if (!Current()) return Results.Unauthorized();
            return manifest==null ? Results.NotFound() : await SendPresentation(context,manifest.Binding,Current,
                new EngineeringManifestResponse(manifest.Value,manifest.Value.Seal()),EngineeringOutputJson.Default.EngineeringManifestResponse);
        });
        app.MapPost(route + "/candidate/publication/{digest}/approve", async (HttpContext context, Guid workspace,
            Guid task, Guid run, string digest) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (PublicationActor(context) is not { } reviewer) return Results.Unauthorized();
            if (HasBody(context) || digest.Length != 64 || !digest.All(char.IsAsciiHexDigit)) return Results.BadRequest();
            var approval = await workflows.ApproveDraftAsync(workspace, task, reviewer.PrincipalId, run, digest,
                () => PublicationActor(context) == reviewer, context.RequestAborted);
            if (PublicationActor(context) == reviewer) DescribeTaskSource(context, approval.TaskSource);
            return Reply(approval);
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
            var delivery = workflows.ResponseDelivery;
            var reader = delivery as IPublishedDraftReceiptReader;
            if (hosted && reader == null) return Results.StatusCode(503);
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
            var response = new EngineeringPublicationResponse(result.State.ToString(), result.PullRequest)
            {
                ReasonCode = result.BuildReason?.ToString(), ObservedBaseCommit = result.ObservedBaseCommit
            };
            if (result.BuildReason == BuildReasonCode.BaseAdvanced && CurrentIdentity())
            {
                context.Response.Headers["X-Confluxor-Engineering"] = "base-advanced";
                if (result.ObservedBaseCommit is { } observed)
                    context.Response.Headers["X-Confluxor-Observed-Base"] = observed;
            }
            DescribeTaskSource(context, result.TaskSource);
            if (result.State == DraftPublishState.Published && reader is not null)
                return await WritePublishedReceiptAsync(context, delivery!, reader, workspace, task, reviewer.PrincipalId,
                    run, digest, response, CurrentIdentity);
            return Results.Json(response, EngineeringOutputJson.Default.EngineeringPublicationResponse, statusCode: status);
        }

        Task<IResult> SendPresentation<T>(HttpContext context, EngineeringPresentationBinding binding, Func<bool> current, T payload,
            System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> wire, EngineeringCandidate? candidate = null)
        {
            context.Response.Headers.CacheControl="no-store";
            return workflows.ResponseDelivery is { } storage
                ? WorkspaceResponse.Write(context,storage,binding.Actor,
                    new WorkspaceProjection.EngineeringRead(binding) { Candidate = candidate },current,payload,wire)
                : Task.FromResult(Results.StatusCode(503));
        }

        async Task<IResult> SendOutput(HttpContext context, Guid workspace, Guid task, Guid run, ApiActor actor,
            Guid dispatch, EngineeringModeOutput output, SchedulingResult? result)
        {
            if (workflows.ResponseDelivery is not { } storage) return Results.StatusCode(503);
            var scope = new WorkspaceProjection.EngineeringOutput(workspace,task,run,dispatch,
                output is EngineeringModeOutput.Analysis ? WorkflowMode.Analyze : WorkflowMode.Assist,result != null);
            bool Current() => Actor(context) == actor;
            context.Response.Headers.CacheControl = "no-store";
            if (result != null) context.Response.StatusCode = ReplyCode(result, hasOutput:true);
            return (output,result) switch
            {
                (EngineeringModeOutput.Analysis a,null) =>
                    await WorkspaceResponse.Write(context,storage,actor.PrincipalId,scope,Current,a,EngineeringOutputJson.Default.Analysis),
                (EngineeringModeOutput.Assistance a,null) =>
                    await WorkspaceResponse.Write(context,storage,actor.PrincipalId,scope,Current,a,EngineeringOutputJson.Default.Assistance),
                (EngineeringModeOutput.Analysis a,{} r) =>
                    await WorkspaceResponse.Write(context,storage,actor.PrincipalId,scope,Current,
                        new EngineeringResponse<EngineeringModeOutput.Analysis>(r.Status.ToString(),r.Reason.ToString(),ReplyState(r),a),
                        EngineeringOutputJson.Default.AnalysisResponse),
                (EngineeringModeOutput.Assistance a,{} r) =>
                    await WorkspaceResponse.Write(context,storage,actor.PrincipalId,scope,Current,
                        new EngineeringResponse<EngineeringModeOutput.Assistance>(r.Status.ToString(),r.Reason.ToString(),ReplyState(r),a),
                        EngineeringOutputJson.Default.AssistanceResponse),
                _ => Results.NotFound()
            };
        }

        ApiActor? PublicationActor(HttpContext context) => identity.Authorize(context.Request.Headers.Authorization,
            "workflow:approve-publication", ApiIdentityKind.User, transport(context));

        ApiActor? Actor(HttpContext context) => identity.Authorize(context.Request.Headers.Authorization,
            "workflow:run", ApiIdentityKind.User, transport(context));
    }

    internal static async Task<IResult> WritePublishedReceiptAsync(HttpContext context, IWorkspaceResponseDelivery delivery,
        IPublishedDraftReceiptReader reader, Guid workspace, Guid task, Guid reviewer, Guid run, string digest,
        EngineeringPublicationResponse response, Func<bool> currentIdentity)
    {
        if (!currentIdentity()) return Results.Unauthorized();
        WorkspaceProjection.PublishedReceipt? receipt;
        try
        {
            receipt = await reader.ReadPublishedReceiptAsync(workspace, task, reviewer, run, digest, context.RequestAborted);
        }
        catch (PostgreSqlPersistenceException)
        {
            return Results.StatusCode(503);
        }
        if (receipt == null || receipt.Workspace != workspace || receipt.Task != task || receipt.Run != run ||
            receipt.Reviewer != reviewer || receipt.Digest != digest || receipt.Receipt != response.PullRequest)
            return Results.NotFound();
        return await WorkspaceResponse.Write(context, delivery, reviewer, receipt, currentIdentity,
            response, EngineeringOutputJson.Default.EngineeringPublicationResponse);
    }

    private static bool HasBody(HttpContext context) => context.Request.ContentLength is > 0 ||
        context.Request.Headers.ContainsKey("Transfer-Encoding");

    // The author of a Build without stages settles before the checks. Its job alone would call an unfinished Build completed.
    internal static string? ReplyState(SchedulingResult result) => result switch
    {
        { Job.State: ScheduledState.Completed, Status: SchedulingStatus.Denied } => "Failed",
        { Job.State: ScheduledState.Completed, Reason: SchedulingReason.Cancelled } => nameof(ScheduledState.Cancelled),
        { Job.State: ScheduledState.Completed, Status: SchedulingStatus.Deferred, Reason: SchedulingReason.CapacityExhausted } =>
            nameof(ScheduledState.Queued),
        { Job.State: ScheduledState.Completed, Status: SchedulingStatus.Deferred } => nameof(BuildRunState.Verifying),
        _ => result.Job?.State.ToString()
    };

    private static int ReplyCode(SchedulingResult result, bool hasOutput) => result.Status switch
    {
        SchedulingStatus.Applied when hasOutput => StatusCodes.Status200OK,
        SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied or SchedulingStatus.Deferred => StatusCodes.Status202Accepted,
        SchedulingStatus.Conflict => StatusCodes.Status409Conflict,
        _ when result.TaskSource == TaskSourceState.Unavailable => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status422UnprocessableEntity
    };

    private static void DescribeTaskSource(HttpContext context, TaskSourceState? source)
    {
        if (source is TaskSourceState.Changed or TaskSourceState.Unavailable)
            context.Response.Headers["X-Confluxor-Engineering"] =
                source == TaskSourceState.Changed ? "issue-changed" : "issue-unavailable";
    }

    private static IResult Reply(SchedulingResult result)
    {
        if (result.Status == SchedulingStatus.NotFound || result.Reason == SchedulingReason.PolicyDenied)
            return Results.NotFound();
        return Results.Json(new EngineeringResponse<string>(result.Status.ToString(),(result.BuildReason?.ToString() ?? result.Reason.ToString()),ReplyState(result),null),
            EngineeringOutputJson.Default.StatusResponse,statusCode:ReplyCode(result, hasOutput:false));
    }
}


internal sealed record EngineeringReviewResponse(EngineeringCandidate Evidence, IReadOnlyList<ReviewFileChange> Changes, string ReportDigest,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    RemoteDraftSource? RemoteSource = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? DeliveryCompleted = null);
internal sealed record EngineeringPublicationResponse(string State, PublishedDraft? PullRequest)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasonCode { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ObservedBaseCommit { get; init; }
}
internal sealed record EngineeringExportResponse(int Version, EngineeringCandidate Evidence, string ReportDigest,
    string BaseCommit, string BaseTree, string FileMode, ReadOnlyMemory<byte> Diff);
internal sealed record EngineeringManifestResponse(DraftReviewManifest Manifest, string Digest);
internal sealed record EngineeringResponse<T>(string Status, string Reason, string? State, T? Output) where T : class;

[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringResponse<EngineeringModeOutput.Analysis>), TypeInfoPropertyName="AnalysisResponse")]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringResponse<EngineeringModeOutput.Assistance>), TypeInfoPropertyName="AssistanceResponse")]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringResponse<string>), TypeInfoPropertyName="StatusResponse")]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringCandidate))]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringReviewResponse))]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringExportResponse))]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringManifestResponse))]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringPublicationResponse))]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringRunGraph))]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringModeOutput.Analysis))]
[System.Text.Json.Serialization.JsonSerializable(typeof(EngineeringModeOutput.Assistance))]
[System.Text.Json.Serialization.JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
internal partial class EngineeringOutputJson : System.Text.Json.Serialization.JsonSerializerContext;
