using Orchestrix.Core.Observability;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

public sealed class ClarificationApi(IAtomicSchedulingStorage storage, bool requireMembership = false)
{
    public void Map(WebApplication app, Func<HttpContext, CryptoEvidence> transport, ManagementIdentity identity)
    {
        const string route = "/api/v1/runs/{id:guid}/clarification";
        app.MapGet(route, async (HttpContext context, Guid id, string workspace, string task, string revision) =>
        {
            var actor = Actor(context, "question:read");
            if (actor is null) return Results.Unauthorized();
            var snapshot = await storage.ReadAsync(context.RequestAborted);
            var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
            if (!Member(tx, workspace, actor.PrincipalId)) return Results.NotFound();
            var question = tx.ReadQuestion(id, new(workspace, task, revision), actor.PrincipalId);
            return question is null ? Results.NotFound() : Results.Json(new { question.Id, question.Version, question.Gaps });
        });
        app.MapPost(route + "/answer", (HttpContext context, Guid id) =>
            Mutate<Answer>(context, id, "question:answer", (tx, command, actor) =>
                tx.AnswerQuestion(id, command.Version, command.Scope, actor, command.Values)));
        app.MapPost(route + "/assignment", (HttpContext context, Guid id) =>
            Mutate<Assignment>(context, id, "question:assign", (tx, command, actor) =>
                identity.IsVerifiedUser(command.Owner) && !command.Delegates.IsDefault &&
                    Member(tx, command.Scope.Workspace, command.Owner) &&
                    command.Delegates.All(principal => identity.IsVerifiedUser(principal) && Member(tx, command.Scope.Workspace, principal))
                    ? tx.AssignQuestion(id, command.Version, command.Scope, actor, command.Owner, command.Delegates)
                    : new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied)));

        app.MapPost(route + "/supersede", (HttpContext context, Guid id) =>
            Mutate<Supersession>(context, id, "question:supersede", (tx, command, actor) =>
                tx.Supersede(id, command.Version, command.Scope, actor, command.ReplacementRevision)));

        bool Member(SchedulingTransaction tx, string workspace, Guid principal) =>
            !requireMembership || Guid.TryParse(workspace, out var id) && tx.IsActiveMember(id, principal);

        ApiActor? Actor(HttpContext context, string scope) =>
            identity.Authorize(context.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context));

        async Task<IResult> Mutate<T>(HttpContext context, Guid id, string scope,
            Func<SchedulingTransaction, T, Guid, SchedulingResult> operation) where T : QuestionCommand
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
            T? command;
            try
            {
                command = await context.Request.ReadFromJsonAsync<T>(cancellationToken: context.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }
            if (command?.Scope is null || command is Answer { Values: null })
                return Results.BadRequest();
            var result = await storage.TransactAsync(tx =>
                Actor(context, scope) == actor && Member(tx, command.Scope.Workspace, actor.PrincipalId)
                    ? operation(tx, command, actor.PrincipalId)
                    : new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied), context.RequestAborted);
            if (result.Status is not (SchedulingStatus.Applied or SchedulingStatus.Deferred) &&
                storage is IGovernanceDecisionJournal journal)
                await journal.RecordGovernanceDecisionAsync(new(GovernanceRule.ClarificationAuthority,
                    result.Status == SchedulingStatus.Conflict ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied,
                    Guid.NewGuid(), actor.PrincipalId, After: (int)result.Reason),
                    SecurityDecision.AuthorityDenied, app.Lifetime.ApplicationStopping);
            return result.Status switch
            {
                SchedulingStatus.Applied => Results.NoContent(),
                SchedulingStatus.Deferred => Results.Accepted(),
                SchedulingStatus.Conflict => Results.Conflict(),
                _ => Results.NotFound()
            };
        }
    }

    public abstract record QuestionCommand(long Version, StepInputScope Scope);
    public sealed record Answer(long Version, StepInputScope Scope, Dictionary<string, string> Values)
        : QuestionCommand(Version, Scope);
    public sealed record Supersession(long Version, StepInputScope Scope, string ReplacementRevision)
        : QuestionCommand(Version, Scope);
    public sealed record Assignment(long Version, StepInputScope Scope, Guid Owner, ImmutableArray<Guid> Delegates)
        : QuestionCommand(Version, Scope);
}
