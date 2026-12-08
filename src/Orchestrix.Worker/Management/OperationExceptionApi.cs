using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static class OperationExceptionApi
{
    internal static void Map(WebApplication app, ManagementIdentity identity, PostgreSqlOrchestrationPersistence store,
        OperationExceptionRegistry registry, Func<HttpContext, CryptoEvidence> transport)
    {
        var exceptions = new OperationExceptions(registry, store, TimeProvider.System);
        app.MapPost("/api/v1/governance/operations/{rule}/exception", async (HttpContext context, string rule) =>
        {
            var token = context.RequestAborted;
            const string ownerHeader = "X-Orchestrix-Owner-Authorization";
            ApiActor? Owner() => context.Request.Headers.TryGetValue(ownerHeader, out var values) && values.Count == 1
                ? identity.ReauthenticatedOwner(values[0], transport(context)) : null;

            if (Owner() is not { } owner)
            {
                await store.RecordSystemDecisionAsync(SecurityDecision.AuthenticationDenied, token);
                return Results.Unauthorized();
            }
            if (!OperationExceptionRegistry.Identifier(rule) || !context.Request.HasJsonContentType() ||
                context.Request.ContentLength is not (> 0 and <= 8192) || context.Request.Headers.ContainsKey("Transfer-Encoding") ||
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } limit)
                return Results.BadRequest();
            limit.MaxRequestBodySize = 8192;
            ExceptionOperationRequest? request;
            try { request = await context.Request.ReadFromJsonAsync(OperationExceptionJson.Default.ExceptionOperationRequest, token); }
            catch (JsonException) { return Results.BadRequest(); }

            if (request is not null && registry.Resolve(rule, request.Operation) is { } registration)
            {
                ApiActor? Actor() => identity.Authorize(context.Request.Headers.Authorization, registration.Effect.Scope,
                    ApiIdentityKind.User, transport(context));
                if (Actor() is { } actor && actor.PrincipalId == owner.PrincipalId)
                {
                    bool Current() => Owner() == owner && Actor() == actor;
                    if (await exceptions.DecideAsync(rule, actor, Current, request, token) is { } decision && Current())
                        return decision.Allowed ? Results.Json(decision, OperationExceptionJson.Default.ExceptionOperationDecision) :
                            Results.Conflict();
                }
            }
            await GuardrailExceptionApi.RecordDenialAsync(store, owner.PrincipalId, rule, token);
            return Results.NotFound();
        });
    }
}
