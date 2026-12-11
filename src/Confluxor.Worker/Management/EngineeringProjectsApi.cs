using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Confluxor.Worker.Management;

internal static partial class EngineeringProjectsApi
{
    private const int MaximumBody = 2048;
    private sealed record CreateRequest([property: JsonRequired] Guid Operation, [property: JsonRequired] string Name,
        [property: JsonRequired] string Visibility);
    private sealed record ProjectView(Guid Workspace, Guid Id, Guid Owner, string Name, string Visibility)
    {
        internal static ProjectView From(EngineeringProject value) => new(value.Workspace, value.Id, value.Owner, value.Name,
            value.Visibility == EngineeringProjectVisibility.Personal ? "personal" : "shared");
    }
    private sealed record ProjectPage(ProjectView[] Projects, Guid? After, bool PersonalCreationAllowed);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(CreateRequest))]
    [JsonSerializable(typeof(ProjectPage))]
    [JsonSerializable(typeof(ProjectView))]
    private sealed partial class EngineeringProjectsWire : JsonSerializerContext;

    internal static void Map(WebApplication app, IEngineeringProjectStore store, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, bool allowPersonalProjects)
    {
        const string route = "/api/v1/workspaces/{workspace:guid}/projects";
        app.MapGet(route, async (HttpContext context, Guid workspace, Guid? after, int? limit) =>
        {
            const string scope = "workspace:read";
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context, scope) is not { } actor) return Results.Unauthorized();
            var pageSize = limit ?? 50;
            if (workspace == Guid.Empty || after == Guid.Empty || pageSize is < 1 or > 100 ||
                context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding") ||
                context.Request.Query.Any(entry => entry.Key is not ("after" or "limit") || entry.Value.Count != 1))
                return Results.BadRequest();

            bool Current() => Actor(context, scope) == actor;
            var cursor = after ?? Guid.Empty;
            var projects = await store.ReadEngineeringProjectsAsync(workspace, actor.PrincipalId, cursor, pageSize + 1,
                Current, context.RequestAborted);
            if (!projects.HasValue || !Current()) return Results.NotFound();

            var page = projects.Value.Take(pageSize).Select(ProjectView.From).ToArray();
            return await WorkspaceResponse.Write(context, store, actor.PrincipalId,
                new WorkspaceProjection.EngineeringProjectPage(workspace, cursor, pageSize + 1, projects.Value),
                Current, new ProjectPage(page, projects.Value.Length > pageSize ? page[^1].Id : null, allowPersonalProjects),
                EngineeringProjectsWire.Default.ProjectPage);
        });

        app.MapPost(route, async (HttpContext context, Guid workspace) =>
        {
            const string memberScope = "workflow:run";
            const string adminScope = "workspace:admin";
            context.Response.Headers.CacheControl = "no-store";
            var member = Actor(context, memberScope);
            var administrator = Actor(context, adminScope);
            if (member is null && administrator is null) return Results.Unauthorized();
            var request = context.Request;
            if (workspace == Guid.Empty || request.Query.Count != 0 || !request.HasJsonContentType() ||
                request.ContentLength is not (> 0 and <= MaximumBody) || request.Headers.ContainsKey("Transfer-Encoding") ||
                request.Headers.ContainsKey("Content-Encoding") ||
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } bodyLimit)
                return Results.BadRequest();

            bodyLimit.MaxRequestBodySize = MaximumBody;
            CreateRequest? body;
            try
            {
                var bytes = new byte[(int)request.ContentLength];
                await request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
                body = JsonSerializer.Deserialize(bytes, EngineeringProjectsWire.Default.CreateRequest);
            }
            catch (Exception error) when (error is JsonException or EndOfStreamException)
            {
                return Results.BadRequest();
            }

            if (body is null || body.Operation == Guid.Empty || !EngineeringProject.ValidName(body.Name) ||
                body.Visibility is not ("personal" or "shared")) return Results.BadRequest();
            var personal = body.Visibility == "personal";
            // The native personal owner already holds workspace administration, independently of
            // engineering execution. Creating project metadata never grants permission to run.
            var scope = personal && member is not null ? memberScope : adminScope;
            var actor = personal ? member ?? administrator : administrator;
            if (actor is null || (personal && !allowPersonalProjects)) return Results.StatusCode(403);

            bool Current() => Actor(context, scope) == actor;
            var result = await store.CreateEngineeringProjectAsync(workspace, actor.PrincipalId, body.Operation, body.Name,
                personal ? EngineeringProjectVisibility.Personal : EngineeringProjectVisibility.Shared, Current, context.RequestAborted);
            if (result.Project is not { } project || !Current())
                return result.Status switch
                {
                    SchedulingStatus.Conflict => Results.Conflict(),
                    SchedulingStatus.Deferred => Results.StatusCode(503),
                    _ => Results.NotFound()
                };

            context.Response.StatusCode = result.Status == SchedulingStatus.Applied ? 201 : 200;
            return await WorkspaceResponse.Write(context, store, actor.PrincipalId,
                new WorkspaceProjection.EngineeringProjectCreated(project), Current, ProjectView.From(project), EngineeringProjectsWire.Default.ProjectView);
        });

        ApiActor? Actor(HttpContext context, string scope) => identity.Authorize(context.Request.Headers.Authorization,
            scope, ApiIdentityKind.User, transport(context));
    }
}
