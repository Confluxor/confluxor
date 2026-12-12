using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Confluxor.Worker.Management;

internal static partial class EngineeringCodeProfilesApi
{
    private const int MaximumBody = 2048;
    private sealed record SaveRequest(Guid? Profile, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedRevision, [property: JsonRequired] string Name,
        [property: JsonRequired] Guid Policy);
    private sealed record ProfileView(Guid Id, long Revision, string Name,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceKind = null)
    {
        internal static ProfileView From(EngineeringCodeProfile value, string? sourceKind = null) =>
            new(value.Id, value.Revision, value.Name, sourceKind);
    }
    private sealed record ProfilePage(ProfileView[] Profiles, Guid? After);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(SaveRequest))]
    [JsonSerializable(typeof(ProfilePage))]
    [JsonSerializable(typeof(ProfileView))]
    private sealed partial class EngineeringCodeProfilesWire : JsonSerializerContext;

    internal static void Map(WebApplication app, IEngineeringProjectStore store, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, EngineeringProfilePolicies policies, bool exposeRemoteSource = false)
    {
        const string route = "/api/v1/workspaces/{workspace:guid}/projects/{project:guid}/profiles";
        app.MapGet(route, async (HttpContext context, Guid workspace, Guid project, Guid? after, int? limit) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (Actor(context, "workspace:read") is not { } actor) return Results.Unauthorized();
            var pageSize = limit ?? 50;
            if (workspace == Guid.Empty || project == Guid.Empty || after == Guid.Empty || pageSize is < 1 or > 100 ||
                context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding") ||
                context.Request.Query.Any(entry => entry.Key is not ("after" or "limit") || entry.Value.Count != 1))
                return Results.BadRequest();

            bool Current() => Actor(context, "workspace:read") == actor;
            var cursor = after ?? Guid.Empty;
            var profiles = await store.ListEngineeringCodeProfilesAsync(workspace, project, actor.PrincipalId, cursor,
                pageSize + 1, Current, context.RequestAborted);
            if (!profiles.HasValue || !Current()) return Results.NotFound();

            var selected = profiles.Value.Take(pageSize).ToArray();
            var page = selected.Select(value => ProfileView.From(value, SourceKind(value))).ToArray();
            return await WorkspaceResponse.Write(context, store, actor.PrincipalId,
                new WorkspaceProjection.EngineeringCodeProfilePage(workspace, project, cursor, pageSize + 1, profiles.Value),
                () => Current() && selected.Where((value, i) => page[i].SourceKind is not null)
                    .All(value => SourceKind(value) is not null),
                new ProfilePage(page, profiles.Value.Length > pageSize ? page[^1].Id : null),
                EngineeringCodeProfilesWire.Default.ProfilePage);

            string? SourceKind(EngineeringCodeProfile value) =>
                exposeRemoteSource && policies.ResolvePolicy(workspace, project, actor.PrincipalId, value.Binding.Policy)
                    is { SourceKind: "remote-git" } policy && policy.Binding == value.Binding ? policy.SourceKind : null;
        });

        app.MapPost(route, async (HttpContext context, Guid workspace, Guid project) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var scope = Actor(context, "workspace:admin") is null ? "workflow:run" : "workspace:admin";
            if (Actor(context, scope) is not { } actor) return Results.Unauthorized();
            var request = context.Request;
            if (workspace == Guid.Empty || project == Guid.Empty || request.Query.Count != 0 || !request.HasJsonContentType() ||
                request.ContentLength is not (> 0 and <= MaximumBody) || request.Headers.ContainsKey("Transfer-Encoding") ||
                request.Headers.ContainsKey("Content-Encoding") ||
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } bodyLimit)
                return Results.BadRequest();

            bodyLimit.MaxRequestBodySize = MaximumBody;
            SaveRequest? body;
            try
            {
                var bytes = new byte[(int)request.ContentLength];
                await request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
                body = JsonSerializer.Deserialize(bytes, EngineeringCodeProfilesWire.Default.SaveRequest);
            }
            catch (Exception error) when (error is JsonException or EndOfStreamException)
            {
                return Results.BadRequest();
            }

            if (body is null || body.Policy == Guid.Empty || body.Profile == Guid.Empty ||
                !EngineeringProject.ValidName(body.Name) || (body.Profile is null) != (body.ExpectedRevision == 0) || body.Operation == Guid.Empty ||
                body.ExpectedRevision is < 0 or long.MaxValue)
                return Results.BadRequest();

            var binding = policies.Resolve(workspace, project, actor.PrincipalId, body.Policy);
            if (binding is null) return Results.NotFound();
            bool Current() => Actor(context, scope) == actor &&
                policies.Resolve(workspace, project, actor.PrincipalId, body.Policy) == binding;
            var result = await store.SaveEngineeringCodeProfileAsync(workspace, project, actor.PrincipalId, body.Profile,
                body.Operation, body.ExpectedRevision, body.Name, binding, scope == "workspace:admin", Current,
                context.RequestAborted);
            if (!Current()) return Results.NotFound();
            if (result.Status is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied) || result.Profile is not { } saved)
                return result.Status switch
                {
                    SchedulingStatus.Conflict => Results.Conflict(),
                    SchedulingStatus.Deferred => Results.StatusCode(503),
                    _ => Results.NotFound()
                };

            context.Response.StatusCode = result.Status == SchedulingStatus.Applied ? 201 : 200;
            return await WorkspaceResponse.Write(context, store, actor.PrincipalId,
                new WorkspaceProjection.EngineeringCodeProfileSaved(workspace, project, saved),
                Current, ProfileView.From(saved), EngineeringCodeProfilesWire.Default.ProfileView);
        });

        ApiActor? Actor(HttpContext context, string scope) => identity.Authorize(context.Request.Headers.Authorization, scope,
            ApiIdentityKind.User, transport(context));
    }
}
