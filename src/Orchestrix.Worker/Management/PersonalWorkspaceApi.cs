using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Observability;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static class PersonalWorkspaceApi
{
    internal static void Map(WebApplication app, IPersonalWorkspaceStore store, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport)
    {
        var routes = app.MapGroup("/api/v1/bootstrap").AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (Exception e) when (e is PostgreSqlPersistenceException or OperationCanceledException or IOException or UnauthorizedAccessException or InvalidDataException) { return Results.StatusCode(503); }
        });
        routes.MapGet("/status", async (HttpContext context) =>
        {
            if (Owner(context) is not { } actor) return await Refuse(context, null);
            if (context.Request.Query.Count != 0 || context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding")) return Results.BadRequest();
            using var authority = OwnerRevocationActivation.HoldCurrent(identity);
            var result = await store.ReadPersonalWorkspaceAsync(actor.PrincipalId, authority.Receipt.Id, () => Owner(context, authority.Allows) == actor && authority.Current(), context.RequestAborted);
            return result != null && Owner(context, authority.Allows) == actor ? await WorkspaceResponse.Write(context, store, actor.PrincipalId, new WorkspaceProjection.BootstrapStatus(result, authority.Receipt.Id),
                () => Owner(context, authority.Allows) == actor && authority.Current(), new BootstrapStatus(result.State, result.Revision, actor.PrincipalId,
                result.PersonalWorkspace, result.ReadinessReceipt), BootstrapJson.Default.BootstrapStatus) : Results.NotFound();
        });
        routes.MapPost("/personal-workspace", async (HttpContext context) =>
        {
            if (Owner(context) is not { } actor) return await Refuse(context, null);
            if (context.Request.Query.Count != 0 || !context.Request.HasJsonContentType() ||
                context.Request.ContentLength is null or <= 0 or > 4096 || context.Request.Headers.ContainsKey("Transfer-Encoding")) return Results.BadRequest();
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = 4096;
            BootstrapInput? input;
            try { input = await JsonSerializer.DeserializeAsync(context.Request.Body, BootstrapJson.Default.BootstrapInput, context.RequestAborted); }
            catch (JsonException) { return Results.BadRequest(); }
            if (input is null) return Results.BadRequest();
            if (input.ExpectedOwner is { } expected && expected != actor.PrincipalId) return await Refuse(context, actor);
            var command = new PersonalWorkspaceCommand(input.Operation, input.ExpectedRevision, input.DisplayName);
            if (!command.Valid) return Results.BadRequest();
            using var authority = OwnerRevocationActivation.HoldCurrent(identity);
            var decision = await store.ClaimPersonalWorkspaceAsync(actor.PrincipalId, authority.Receipt.Id, command, () => Owner(context, authority.Allows) == actor && authority.Current(), context.RequestAborted);
            if (Owner(context, authority.Allows) != actor) return Results.NotFound();
            if (decision.Status == SchedulingStatus.Conflict) return Results.Conflict();
            return decision.Claim is { } claim && decision.Status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied
                ? await WorkspaceResponse.Write(context, store, actor.PrincipalId, new WorkspaceProjection.BootstrapClaim(claim, authority.Receipt.Id),
                    () => Owner(context, authority.Allows) == actor && authority.Current(), new BootstrapReply("claimed", claim.Workspace, claim.Owner, 1, claim.Receipt), BootstrapJson.Default.BootstrapReply) : Results.NotFound();
        });
        async Task<IResult> Refuse(HttpContext context, ApiActor? owner)
        {
            if (store is not IGovernanceDecisionJournal journal) return Results.StatusCode(503);
            var actor = owner ?? identity.AuthenticateForAudit(context.Request.Headers.Authorization, transport(context));
            await journal.RecordGovernanceDecisionAsync(new(GovernanceRule.WorkspaceAuthorization, GovernanceOutcome.Denied,
                Guid.NewGuid(), actor?.PrincipalId), actor == null ? SecurityDecision.AuthenticationDenied : SecurityDecision.AuthorizationDenied,
                app.Lifetime.ApplicationStopping);
            ManagementGovernanceHttp.AlreadyRecorded(context);
            return Results.NotFound();
        }

        ApiActor? Owner(HttpContext context, Func<VerifiedApiToken, Guid, bool>? activatedTrust = null) =>
            identity.ReauthenticatedOwner(context.Request.Headers.Authorization, transport(context), "installation:bootstrap", activatedTrust);
    }
}
internal sealed record BootstrapInput([property: JsonRequired] Guid Operation, [property: JsonRequired] long ExpectedRevision,
    [property: JsonRequired] string DisplayName, Guid? ExpectedOwner = null);
internal sealed record BootstrapStatus(string State, int Revision, Guid Owner, Guid? PersonalWorkspace, Guid? ReadinessReceipt);
internal sealed record BootstrapReply(string State, Guid Workspace, Guid Owner, int Revision, Guid Receipt);
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BootstrapInput))]
[JsonSerializable(typeof(BootstrapStatus))]
[JsonSerializable(typeof(BootstrapReply))]
internal sealed partial class BootstrapJson : JsonSerializerContext;
