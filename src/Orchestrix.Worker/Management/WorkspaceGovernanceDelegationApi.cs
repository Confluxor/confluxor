using System.Collections.Immutable;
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

internal static partial class WorkspaceGovernanceDelegationApi
{
    internal const string Grant = "installation.workspace-governance.delegate";
    internal const string Scope = "platform:workspace-governance:delegate";
    private const string ReadScope = "workspace:governance:read";
    private const string Root = "/api/v1/workspaces/{workspace:guid}/governance";
    private const int MaximumBody = 2048;

    private sealed record Change([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedRevision, [property: JsonRequired] string ExpectedGrantRevision,
        [property: JsonRequired] int PolicyVersion, [property: JsonRequired] string PolicyDigest,
        [property: JsonRequired] string State, DateTimeOffset? ExpiresAtUtc);
    private sealed record Administration(Guid Workspace, Guid Principal, Guid Rule, int PolicyVersion, string PolicyDigest,
        long Revision, string GrantRevision, string State, DateTimeOffset? ExpiresAtUtc, Guid? Operation);
    private sealed record Evidence(Guid Workspace, Guid Rule, int PolicyVersion, string PolicyDigest,
        long DelegationRevision, ImmutableArray<WorkspaceGovernanceEntry> Rows);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Change))]
    [JsonSerializable(typeof(Administration))]
    [JsonSerializable(typeof(Evidence))]
    private sealed partial class WorkspaceGovernanceWire : JsonSerializerContext;

    internal static void Map(WebApplication app, object storage, ManagementIdentity identity, string? declaration,
        Guid? deployment, Func<HttpContext, CryptoEvidence> transport, Func<IDisposable>? holdEpoch = null)
    {
        if (declaration is null || deployment is not { } installed || storage is not IWorkspaceGovernanceDelegations repository ||
            storage is not IWorkspaceResponseDelivery) return;
        const string delegation = Root + "/delegations/{principal:guid}/{rule:guid}";
        app.MapGet(delegation, (Func<HttpContext, Guid, Guid, Guid, Task<IResult>>)
            ((context, workspace, principal, rule) => Admin(context, workspace, principal, rule, false)));
        app.MapPost(delegation, (Func<HttpContext, Guid, Guid, Guid, Task<IResult>>)
            ((context, workspace, principal, rule) => Admin(context, workspace, principal, rule, true)));
        app.MapGet(Root + "/evidence/{rule:guid}/{version:int}", (Func<HttpContext, Guid, Guid, int, Task<IResult>>)Read);

        ApiActor? Actor(HttpContext context, string scope) =>
            identity.Authorize(context.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context));

        InstallationManagementApi.Entry? Outer(InstallationManagementApi.Current grants, Guid workspace, Guid actor) =>
            grants.Grants.SingleOrDefault(entry => entry.Principal == actor && entry.Operation == Grant && entry.Workspace == workspace &&
                (entry.ExpiresAtUtc is null || entry.ExpiresAtUtc > DateTimeOffset.UtcNow));

        async Task<IResult> Admin(HttpContext context, Guid workspace, Guid principal, Guid rule, bool change)
        {
            var request = context.Request;
            var token = context.RequestAborted;
            context.Response.Headers.CacheControl = "no-store";
            var actor = Actor(context, Scope);
            bool SameActor() => actor is not null && Actor(context, Scope) == actor && Actor(context, "workspace:read") == actor &&
                Actor(context, "workspace:admin") == actor;
            if (actor is null || !SameActor()) return Actor(context, "workspace:read") is null ? Results.Unauthorized() : Results.NotFound();
            if (workspace == Guid.Empty || principal == Guid.Empty || principal == actor.PrincipalId || rule == Guid.Empty || request.Query.Count != 0)
                return Results.BadRequest();
            try
            {
                using var lease = InstallationGrantActivation.Hold(declaration, writer: false);
                var grants = InstallationGrantActivation.Read(declaration, installed);
                var outer = Outer(grants, workspace, actor.PrincipalId);
                if (outer is null || !identity.IsVerifiedUser(principal)) return Results.NotFound();
                var grantRevision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"installation-grant-activation-v1\n{grants.Activation:D}\n{grants.Revision}")));
                bool Current() => SameActor() && identity.IsVerifiedUser(principal) &&
                    CurrentOuter(workspace, actor.PrincipalId, grants.Activation, outer);

                if (!change)
                {
                    if (context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true) return Results.BadRequest();
                    using var epoch = holdEpoch?.Invoke();
                    var result = await repository.ReadGovernanceDelegationAsync(workspace, actor.PrincipalId, principal, rule, Current, token);
                    if (result is null) return Results.NotFound();
                    return await WriteAdmin(result.Binding, result.Grant, false);
                }

                if (!request.HasJsonContentType() || request.ContentLength is not (> 0 and <= MaximumBody) ||
                    request.Headers.ContainsKey("Transfer-Encoding") || request.Headers.ContainsKey("Content-Encoding") ||
                    context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } limit) return Results.BadRequest();
                limit.MaxRequestBodySize = MaximumBody;
                var bytes = new byte[(int)request.ContentLength];
                await request.Body.ReadExactlyAsync(bytes, token);
                if (await request.Body.ReadAsync(new byte[1], token) != 0) return Results.BadRequest();
                var input = JsonSerializer.Deserialize(bytes, WorkspaceGovernanceWire.Default.Change);
                if (input is not { Version: 1, State: "active" or "withdrawn", PolicyVersion: >= 1 and <= 1024 } ||
                    !WorkspaceNamePolicy.IsDigest(input.PolicyDigest)) return Results.BadRequest();
                var command = new WorkspaceProviderDelegationRequest(input.Operation, input.ExpectedRevision,
                    input.ExpectedGrantRevision, input.State == "active", input.ExpiresAtUtc);
                if (!command.Valid || command.Active && command.ExpiresAt is null) return Results.BadRequest();
                using var effectEpoch = holdEpoch?.Invoke();
                var changed = await repository.ChangeGovernanceDelegationAsync(installed, workspace, actor.PrincipalId, principal, rule,
                    grants.Activation, grantRevision, outer.ExpiresAtUtc, new(command, input.PolicyVersion, input.PolicyDigest), Current, token);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                if (changed.Grant is not { } committed) return Results.StatusCode(changed.Status);
                context.Response.StatusCode = changed.Status;
                return await WriteAdmin(committed.Binding, committed, true);

                Task<IResult> WriteAdmin(WorkspaceGovernanceBinding binding, WorkspaceGovernanceGrant? selected, bool receipt)
                {
                    var row = selected?.Authority;
                    return WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                        new WorkspaceProjection.GovernanceDelegation(workspace, principal, binding, selected, receipt),
                        Current, new Administration(workspace, principal, rule, binding.PolicyVersion, binding.PolicyDigest,
                            row?.Revision ?? 0, grantRevision, row is null ? "unassigned" : row.Active ? "active" : "withdrawn",
                            row?.ExpiresAt, receipt ? row?.Operation : null), WorkspaceGovernanceWire.Default.Administration);
                }
            }
            catch (Exception error) when (!context.Response.HasStarted && error is JsonException or EndOfStreamException)
            { return Results.BadRequest(); }
            catch (Exception error) when (!context.Response.HasStarted && Unavailable(error))
            { return Results.StatusCode(503); }
        }

        async Task<IResult> Read(HttpContext context, Guid workspace, Guid rule, int version)
        {
            context.Response.Headers.CacheControl = "no-store";
            var actor = Actor(context, ReadScope);
            var member = Actor(context, "workspace:read");
            if (member is null) return Results.Unauthorized();
            if (actor != member) return Results.NotFound();
            if (workspace == Guid.Empty || rule == Guid.Empty || version is < 1 or > 1024 || context.Request.Query.Count != 0 ||
                context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true) return Results.BadRequest();
            try
            {
                using var lease = InstallationGrantActivation.Hold(declaration, writer: false);
                using var epoch = holdEpoch?.Invoke();
                bool Current(WorkspaceGovernanceGrant grant)
                {
                    var authority = grant.Authority;
                    return authority.Deployment == installed && authority.Workspace == workspace && authority.Principal == actor.PrincipalId &&
                        authority.Active && authority.ExpiresAt > DateTimeOffset.UtcNow && grant.Binding.Rule == rule &&
                        grant.Binding.PolicyVersion == version && grant.Binding.Current(DateTimeOffset.UtcNow) &&
                        identity.IsVerifiedUser(authority.Actor) && CurrentOuter(workspace, authority.Actor, authority.Activation) &&
                        Actor(context, "workspace:read") == actor && Actor(context, ReadScope) == actor;
                }
                var page = await repository.ReadGovernanceEvidenceAsync(workspace, actor.PrincipalId, rule, version, Current,
                    context.RequestAborted);
                if (page is null) return Results.NotFound();
                return await WorkspaceResponse.Write(context, storage, actor.PrincipalId, new WorkspaceProjection.DelegatedGovernanceRead(page),
                    () => Current(page.Grant), new Evidence(workspace, rule, version, page.Grant.Binding.PolicyDigest,
                        page.Grant.Authority.Revision, page.Entries), WorkspaceGovernanceWire.Default.Evidence);
            }
            catch (Exception error) when (!context.Response.HasStarted && Unavailable(error))
            { return Results.StatusCode(503); }
        }

        bool CurrentOuter(Guid workspace, Guid issuer, Guid expected, InstallationManagementApi.Entry? original = null)
        {
            try
            {
                var grants = InstallationGrantActivation.Read(declaration, installed);
                return grants.Activation == expected && Outer(grants, workspace, issuer) is { } entry && (original is null || original == entry);
            }
            catch (Exception error) when (Unavailable(error)) { return false; }
        }
    }

    private static bool Unavailable(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException or PostgreSqlPersistenceException or JsonException;
}
