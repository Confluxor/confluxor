using Orchestrix.Core.Observability;
using System.Security.Cryptography;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

public sealed partial class ClarificationApi(IAtomicSchedulingStorage storage, bool requireMembership = false,
    Func<bool>? currentEpoch = null, bool requireDurableAuthority = false)
{
    public void Map(WebApplication app, Func<HttpContext, CryptoEvidence> transport, ManagementIdentity identity)
    {
        const string route = "/api/v1/runs/{id:guid}/clarification";
        app.MapGet(route, async (HttpContext context, Guid id, string workspace, string task, string revision) =>
        {
            var actor = Actor(context, "question:read");
            if (actor is null) return Results.Unauthorized();
            var scope = new StepInputScope(workspace, task, revision);
            return await WorkspaceResourceResponse.Read(context, storage, actor.PrincipalId, requireDurableAuthority, TimeProvider.System,
                () => Actor(context, "question:read") == actor, tx =>
                {
                    if (!Member(tx, workspace, actor.PrincipalId) || tx.ReadQuestion(id, scope, actor.PrincipalId) is not { } question)
                        return null;
                    var until = Guid.TryParse(workspace, out var tenant) && Guid.TryParse(task, out var taskId)
                        ? tx.BacklogSourceFreshUntil(tenant, taskId) : null;
                    return new WorkspaceResourceValue<QuestionView>(new(question.Id, question.Version, question.Gaps), until);
                }, (version, until) => new WorkspaceProjection.SchedulerResource.Clarification(id, scope, requireMembership, version, until),
                ClarificationWire.Default.QuestionView);
        });
        app.MapPost(route + "/answer", (HttpContext context, Guid id) =>
            Mutate(context,id,"question:answer",ClarificationWire.Default.Answer,command=>new ClarificationChange.Answer(command.Values)));
        app.MapPost(route + "/assignment", (HttpContext context, Guid id) =>
            Mutate(context,id,"question:assign",ClarificationWire.Default.Assignment,command=>new ClarificationChange.Assignment(command.Owner,command.Delegates)));
        app.MapPost(route + "/supersede", (HttpContext context, Guid id) =>
            Mutate(context,id,"question:supersede",ClarificationWire.Default.Supersession,command=>new ClarificationChange.Supersession(command.ReplacementRevision)));

        bool Member(SchedulingTransaction tx, string workspace, Guid principal) =>
            !requireMembership || Guid.TryParse(workspace, out var id) && tx.IsActiveMember(id, principal);

        ApiActor? Actor(HttpContext context, string scope) =>
            currentEpoch?.Invoke() != false
                ? identity.Authorize(context.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context)) : null;

        async Task<IResult> Mutate<T>(HttpContext context, Guid id, string scope,
            JsonTypeInfo<T> wire,Func<T,ClarificationChange> change) where T : QuestionCommand
        {
            var actor = Actor(context, scope);
            if (actor is null) return Results.Unauthorized();
            const int limit = 8192;
            if (id == Guid.Empty || context.Request.ContentLength is null or <= 0 or > limit ||
                context.Request.Headers.ContainsKey("Transfer-Encoding") || !context.Request.HasJsonContentType())
                return Results.BadRequest();
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } bodyLimit)
                return Results.StatusCode(503);
            bodyLimit.MaxRequestBodySize = limit;
            var bytes=new byte[(int)context.Request.ContentLength.Value];
            T? command;
            try
            {
                await context.Request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
                using var content = new ByteArrayContent(bytes);
                content.Headers.ContentType = MediaTypeHeaderValue.Parse(context.Request.ContentType!);
                command = await content.ReadFromJsonAsync(wire, context.RequestAborted);
            }
            catch (Exception error) when (error is JsonException or EndOfStreamException or InvalidOperationException or FormatException) { return Results.BadRequest(); }
            if (command?.Scope is null || command is Answer { Values:null }) return Results.BadRequest();
            bool Current() => Actor(context,scope)==actor;
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            digest.AppendData(System.Text.Encoding.UTF8.GetBytes($"clarification/v1/{scope}/{id:D}\n"));
            digest.AppendData(bytes);
            var decision=new ClarificationDecision(Guid.NewGuid(),id,actor.PrincipalId,command.Version,command.Scope,
                Convert.ToHexStringLower(digest.GetHashAndReset()),requireMembership,change(command));
            SchedulingResult result;
            if (storage is IClarificationDecisionStore durable)
                result=await durable.DecideClarificationAsync(decision,Current,identity.IsVerifiedUser,context.RequestAborted);
            else if (requireDurableAuthority)
                return Results.StatusCode(503);
            else
            {
                try
                {
                    result=await storage.TransactAsync(tx=>
                    {
                        var evaluated=decision.Apply(tx,Current,identity.IsVerifiedUser);
                        if (evaluated.Status is not (SchedulingStatus.Denied or SchedulingStatus.NotFound) &&
                            !decision.Current(Current,identity.IsVerifiedUser)) throw new ClarificationGrantWithdrawn();
                        return evaluated;
                    },context.RequestAborted);
                }
                catch(ClarificationGrantWithdrawn) { result=new(SchedulingStatus.Denied,SchedulingReason.PolicyDenied); }
                if (result.Status is not (SchedulingStatus.Applied or SchedulingStatus.Deferred) && storage is IGovernanceDecisionJournal journal)
                    await journal.RecordGovernanceDecisionAsync(decision.Evidence(result,default).Governance!,SecurityDecision.AuthorityDenied,
                        app.Lifetime.ApplicationStopping);
            }
            return result.Status switch
            {
                SchedulingStatus.Applied => Results.NoContent(),
                SchedulingStatus.Deferred => Results.Accepted(),
                SchedulingStatus.Conflict => Results.Conflict(),
                _ => Results.NotFound()
            };
        }
    }

    private sealed class ClarificationGrantWithdrawn : Exception;

    private sealed record QuestionView(Guid Id, long Version, ImmutableArray<StepInputGap> Gaps);

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web,AllowDuplicateProperties=false)]
    [JsonSerializable(typeof(QuestionView))]
    [JsonSerializable(typeof(Answer))]
    [JsonSerializable(typeof(Assignment))]
    [JsonSerializable(typeof(Supersession))]
    private sealed partial class ClarificationWire : JsonSerializerContext;

    public abstract record QuestionCommand(long Version, StepInputScope Scope);
    public sealed record Answer(long Version, StepInputScope Scope, Dictionary<string, string> Values)
        : QuestionCommand(Version, Scope);
    public sealed record Supersession(long Version, StepInputScope Scope, string ReplacementRevision)
        : QuestionCommand(Version, Scope);
    public sealed record Assignment(long Version, StepInputScope Scope, Guid Owner, ImmutableArray<Guid> Delegates)
        : QuestionCommand(Version, Scope);
}
