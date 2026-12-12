using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Confluxor.Worker.Management;

internal static partial class EngineeringProjectMembersApi
{
    private const int MaximumBody = 2048;
    private sealed record ChangeRequest([property: JsonRequired] Guid Principal, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedRevision, [property: JsonRequired] bool Active);
    private sealed record MemberPage(EngineeringProjectMember[] Members, Guid? After);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(ChangeRequest))]
    [JsonSerializable(typeof(MemberPage))]
    [JsonSerializable(typeof(EngineeringProjectMember))]
    private sealed partial class EngineeringProjectMembersWire : JsonSerializerContext;

    internal static void Map(WebApplication app, IEngineeringProjectStore store, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport)
    {
        const string route = "/api/v1/workspaces/{workspace:guid}/projects/{project:guid}/members";
        app.MapGet(route, async (HttpContext context, Guid workspace, Guid project, Guid? after, int? limit) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            var pageSize = limit ?? 50;
            if (workspace == Guid.Empty || project == Guid.Empty || after == Guid.Empty || pageSize is < 1 or > 100 ||
                context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding") ||
                context.Request.Query.Any(entry => entry.Key is not ("after" or "limit") || entry.Value.Count != 1))
                return Results.BadRequest();

            bool Current() => Actor(context) == actor;
            var cursor = after ?? Guid.Empty;
            var members = await store.ListEngineeringProjectMembersAsync(workspace, project, actor.PrincipalId, cursor,
                pageSize + 1, Current, context.RequestAborted);
            if (!members.HasValue || !Current()) return Results.NotFound();

            var page = members.Value.Take(pageSize).ToArray();
            return await WorkspaceResponse.Write(context, store, actor.PrincipalId,
                new WorkspaceProjection.EngineeringProjectMemberPage(workspace, project, cursor, pageSize + 1, members.Value),
                Current, new MemberPage(page, members.Value.Length > pageSize ? page[^1].Principal : null),
                EngineeringProjectMembersWire.Default.MemberPage);
        });

        app.MapPost(route, async (HttpContext context, Guid workspace, Guid project) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context) is not { } actor) return Results.Unauthorized();
            var request = context.Request;
            if (workspace == Guid.Empty || project == Guid.Empty || request.Query.Count != 0 || !request.HasJsonContentType() ||
                request.ContentLength is not (> 0 and <= MaximumBody) || request.Headers.ContainsKey("Transfer-Encoding") ||
                request.Headers.ContainsKey("Content-Encoding") ||
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } bodyLimit)
                return Results.BadRequest();

            bodyLimit.MaxRequestBodySize = MaximumBody;
            ChangeRequest? body;
            try
            {
                var bytes = new byte[(int)request.ContentLength];
                await request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
                body = JsonSerializer.Deserialize(bytes, EngineeringProjectMembersWire.Default.ChangeRequest);
            }
            catch (Exception error) when (error is JsonException or EndOfStreamException)
            {
                return Results.BadRequest();
            }

            if (body is null || body.Principal == Guid.Empty || body.Operation == Guid.Empty ||
                body.ExpectedRevision is < 0 or long.MaxValue)
                return Results.BadRequest();

            bool Current() => Actor(context) == actor;
            var result = await store.ChangeEngineeringProjectMemberAsync(workspace, project, actor.PrincipalId, body.Principal,
                body.Operation, body.ExpectedRevision, body.Active, Current, context.RequestAborted);
            if (!Current()) return Results.NotFound();
            if (result.Status is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied) || result.Member is not { } member)
                return result.Status switch
                {
                    SchedulingStatus.Conflict => Results.Conflict(),
                    SchedulingStatus.Deferred => Results.StatusCode(503),
                    _ => Results.NotFound()
                };

            context.Response.StatusCode = result.Status == SchedulingStatus.Applied ? 201 : 200;
            return await WorkspaceResponse.Write(context, store, actor.PrincipalId,
                new WorkspaceProjection.EngineeringProjectMemberChanged(workspace, project, body.Operation, member),
                Current, member, EngineeringProjectMembersWire.Default.EngineeringProjectMember);
        });

        ApiActor? Actor(HttpContext context) => identity.Authorize(context.Request.Headers.Authorization, "workspace:admin",
            ApiIdentityKind.User, transport(context));
    }
}
