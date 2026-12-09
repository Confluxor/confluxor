using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static partial class TeamWorkspaceApi
{
    internal const string Grant = "installation.workspaces.create";
    internal const string Scope = "platform:workspaces:create";
    internal const string Route = "/api/v1/platform/workspaces/changes";
    private const int MaximumBody = 2048;

    private sealed record Request([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] string Action, [property: JsonRequired] long ExpectedRevision,
        [property: JsonRequired] string ExpectedGrantRevision, [property: JsonRequired] string DisplayName);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Request))]
    [JsonSerializable(typeof(TeamWorkspaceReceipt))]
    private sealed partial class TeamWorkspaceWire : JsonSerializerContext;

    internal static string GrantRevision(InstallationManagementApi.Current approved) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"team-workspace-grant-v1\n{approved.Activation:D}\n{approved.Revision}")));

    internal static void Map(WebApplication app, ITeamWorkspaceCreation store, ManagementIdentity identity,
        string grants, Guid deployment, Func<HttpContext, CryptoEvidence> transport)
    {
        if (store is not IWorkspaceResponseDelivery) return;

        app.MapPost(Route, (Func<HttpContext, Task<IResult>>)Create);

        async Task<IResult> Create(HttpContext context)
        {
            var request = context.Request;
            var token = context.RequestAborted;
            context.Response.Headers.CacheControl = "no-store";
            if (request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode >= 400 && context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize == 0)
                        context.Response.Headers.Connection = "close";
                    return Task.CompletedTask;
                });
            ApiActor? Actor() => identity.Authorize(request.Headers.Authorization, Scope, ApiIdentityKind.User, transport(context));
            var actor = Actor();
            if (actor is null) return Results.Unauthorized();

            try
            {
                var grant = new InstallationManagementApi.Entry(actor.PrincipalId, Grant);
                using (InstallationGrantActivation.Hold(grants, writer: false))
                    if (!InstallationGrantActivation.Read(grants, deployment).Grants.Contains(grant)) return Results.StatusCode(403);
                if (request.Query.Count != 0 || !request.HasJsonContentType() || request.ContentLength is not (> 0 and <= MaximumBody) ||
                    request.Headers.ContainsKey("Transfer-Encoding") || request.Headers.ContainsKey("Content-Encoding") ||
                    context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } limit)
                    return Results.BadRequest();

                limit.MaxRequestBodySize = MaximumBody;
                Request? body;
                try
                {
                    var bytes = new byte[(int)request.ContentLength];
                    await request.Body.ReadExactlyAsync(bytes, token);
                    if (await request.Body.ReadAsync(new byte[1], token) != 0) return Results.BadRequest();
                    body = JsonSerializer.Deserialize(bytes, TeamWorkspaceWire.Default.Request);
                }
                catch (Exception error) when (error is JsonException or EndOfStreamException)
                { return Results.BadRequest(); }
                if (body is not { Version: 1, Action: "create" }) return Results.BadRequest();
                var command = new TeamWorkspaceCommand(body.Operation, body.ExpectedRevision, body.ExpectedGrantRevision, body.DisplayName);
                if (!command.Valid) return Results.BadRequest();

                using var lease = InstallationGrantActivation.Hold(grants, writer: false);
                var active = InstallationGrantActivation.Read(grants, deployment);
                bool Current()
                {
                    try
                    {
                        var now = InstallationGrantActivation.Read(grants, deployment);
                        return now.Activation == active.Activation && now.Grants.Contains(grant) && Actor() == actor;
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or JsonException)
                    {
                        return false;
                    }
                }

                var result = await store.CreateTeamWorkspaceAsync(deployment, actor.PrincipalId, GrantRevision(active), command, Current, token);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                if (result.Receipt is null) return Results.StatusCode(result.Status);
                context.Response.StatusCode = result.Status;
                return await WorkspaceResponse.Write(context, store, actor.PrincipalId, new WorkspaceProjection.TeamCreation(deployment, result.Receipt),
                    Current, result.Receipt, TeamWorkspaceWire.Default.TeamWorkspaceReceipt);
            }
            catch (Exception error) when (!context.Response.HasStarted && error is IOException or InvalidDataException or JsonException
                or InvalidOperationException or UnauthorizedAccessException or PostgreSqlPersistenceException)
            { return Results.StatusCode(503); }
        }
    }
}
