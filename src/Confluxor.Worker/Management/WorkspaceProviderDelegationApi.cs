using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;

namespace Confluxor.Worker.Management;

internal static partial class WorkspaceProviderDelegationApi
{
    internal const string Operation = "workspace.providers.read";
    private const string ManageScope = "workspace:delegations:manage";
    private const string RecipientScope = "workspace:providers:read";
    private const string Root = "/api/v1/workspaces/{workspace:guid}/delegations";
    private const int MaximumBody = 2048;

    private sealed record Request([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] Guid Principal, [property: JsonRequired] Guid Resource,
        [property: JsonRequired] string[] Operations, [property: JsonRequired] long ExpectedRevision,
        [property: JsonRequired] string ExpectedGrantRevision, [property: JsonRequired] string State,
        DateTimeOffset? ExpiresAtUtc);
    private sealed record View(Guid Workspace, Guid Principal, long Revision, string State, string GrantRevision, DateTimeOffset? ExpiresAtUtc);
    private sealed record Receipt(Guid Workspace, Guid Principal, Guid Operation, long Revision);
    private sealed record ProviderEligibility(Guid Workspace, long PolicyRevision, string[] EffectiveProviderRefs);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Request))]
    [JsonSerializable(typeof(View))]
    [JsonSerializable(typeof(Receipt))]
    [JsonSerializable(typeof(ProviderEligibility))]
    private sealed partial class ProviderDelegationWire : JsonSerializerContext;

    internal static void Map(WebApplication app, object storage, ManagementIdentity identity, string? declarations, Guid? deployment,
        Func<WorkspaceProviderPolicyApi.Baseline?> installation, Func<HttpContext, CryptoEvidence> transport)
    {
        if (storage is not IWorkspaceProviderDelegations store || storage is not IWorkspaceResponseDelivery ||
            declarations is null || deployment is not { } installed) return;
        app.MapGet(Root + "/{principal:guid}", (Func<HttpContext, Guid, Guid, Task<IResult>>)
            ((context, workspace, principal) => HandleAdmin(context, workspace, principal)));
        app.MapPost(Root + "/changes", (Func<HttpContext, Guid, Task<IResult>>)
            ((context, workspace) => HandleAdmin(context, workspace, null)));
        app.MapGet(Root + "/provider-eligibility", (Func<HttpContext, Guid, Task<IResult>>)HandleRecipient);

        ApiActor? Authorize(HttpContext context, string scope) =>
            identity.Authorize(context.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context));

        InstallationManagementApi.Entry? FindOuter(InstallationManagementApi.Current grants, Guid workspace, Guid principal) =>
            grants.Grants.SingleOrDefault(entry => entry.Principal == principal && entry.Operation == WorkspaceProviderPolicyApi.Grant &&
                entry.Workspace == workspace && (entry.ExpiresAtUtc is null || entry.ExpiresAtUtc > DateTimeOffset.UtcNow));

        async Task<IResult> HandleAdmin(HttpContext context, Guid workspace, Guid? selectedPrincipal)
        {
            var request = context.Request;
            var token = context.RequestAborted;
            context.Response.Headers.CacheControl = "no-store";
            if (workspace == Guid.Empty || request.Query.Count != 0) return Results.BadRequest();
            if (selectedPrincipal is null && request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode >= 400 && context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize == 0)
                        context.Response.Headers.Connection = "close";
                    return Task.CompletedTask;
                });
            var actor = Authorize(context, ManageScope);
            bool Authorized() => actor is not null && Authorize(context, WorkspaceProviderPolicyApi.Scope) == actor &&
                Authorize(context, "workspace:read") == actor && Authorize(context, "workspace:admin") == actor &&
                Authorize(context, ManageScope) == actor;
            if (actor is null || !Authorized()) return Results.Unauthorized();

            try
            {
                var principal = selectedPrincipal.GetValueOrDefault();
                WorkspaceProviderDelegationRequest? command = null;
                if (selectedPrincipal is null)
                {
                    using (InstallationGrantActivation.Hold(declarations, writer: false))
                        if (FindOuter(InstallationGrantActivation.Read(declarations, installed), workspace, actor.PrincipalId) is null)
                            return Results.NotFound();
                    if (!request.HasJsonContentType() || request.ContentLength is not (> 0 and <= MaximumBody) ||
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
                        body = JsonSerializer.Deserialize(bytes, ProviderDelegationWire.Default.Request);
                    }
                    catch (Exception error) when (error is JsonException or EndOfStreamException)
                    { return Results.BadRequest(); }
                    if (body is not { Version: 1, Operations: [Operation], State: "active" or "withdrawn" } || body.Resource != workspace)
                        return Results.BadRequest();
                    principal = body.Principal;
                    command = new(body.Operation, body.ExpectedRevision, body.ExpectedGrantRevision, body.State == "active", body.ExpiresAtUtc);
                    if (!command.Valid) return Results.BadRequest();
                }
                else if (context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                    return Results.BadRequest();

                if (principal == Guid.Empty || principal == actor.PrincipalId) return Results.BadRequest();
                using var lease = InstallationGrantActivation.Hold(declarations, writer: false);
                var enrolled = InstallationGrantActivation.Read(declarations, installed);
                var outer = FindOuter(enrolled, workspace, actor.PrincipalId);
                if (outer is null || !identity.IsVerifiedUser(principal)) return Results.NotFound();
                var revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"installation-grant-activation-v1\n{enrolled.Activation:D}\n{enrolled.Revision}")));

                bool Current()
                {
                    try
                    {
                        var current = InstallationGrantActivation.Read(declarations, installed);
                        return current.Activation == enrolled.Activation &&
                            FindOuter(current, workspace, actor.PrincipalId) == outer &&
                            identity.IsVerifiedUser(principal) && installation() is not null && Authorized();
                    }
                    catch (Exception error) when (Unavailable(error)) { return false; }
                }
                if (command is null)
                {
                    var result = await store.ReadProviderDelegationAsync(workspace, actor.PrincipalId, principal, Current, token);
                    if (result.Status != 200) return Results.StatusCode(result.Status);
                    var row = result.Grant;
                    var view = new View(workspace, principal, row?.Revision ?? 0,
                        row is null ? "unassigned" : row.Active ? "active" : "withdrawn", revision, row?.ExpiresAt);
                    return await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                        new WorkspaceProjection.ProviderDelegationAdmin(workspace, principal, row, false),
                        Current, view, ProviderDelegationWire.Default.View);
                }

                var mutation = await store.ChangeProviderDelegationAsync(installed, workspace, actor.PrincipalId, principal,
                    enrolled.Activation, revision, outer.ExpiresAtUtc, command, Current, token);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                if (mutation.Grant is not { } granted) return Results.StatusCode(mutation.Status);
                context.Response.StatusCode = mutation.Status;
                return await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                    new WorkspaceProjection.ProviderDelegationAdmin(workspace, principal, granted, true),
                    Current, new Receipt(workspace, principal, granted.Operation, granted.Revision), ProviderDelegationWire.Default.Receipt);
            }
            catch (Exception error) when (!context.Response.HasStarted && Unavailable(error))
            { return Results.StatusCode(503); }
        }

        async Task<IResult> HandleRecipient(HttpContext context, Guid workspace)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (workspace == Guid.Empty || context.Request.Query.Count != 0 ||
                context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true) return Results.BadRequest();
            var actor = Authorize(context, RecipientScope);
            if (actor is null || Authorize(context, "workspace:read") != actor) return Results.Unauthorized();
            try
            {
                using var lease = InstallationGrantActivation.Hold(declarations, writer: false);
                bool Current(WorkspaceProviderDelegation delegated)
                {
                    try
                    {
                        var current = InstallationGrantActivation.Read(declarations, installed);
                        return delegated.Deployment == installed && delegated.Workspace == workspace &&
                            delegated.Principal == actor.PrincipalId && current.Activation == delegated.Activation &&
                            (delegated.ExpiresAt is null || delegated.ExpiresAt > DateTimeOffset.UtcNow) &&
                            FindOuter(current, workspace, delegated.Actor) is not null && identity.IsVerifiedUser(delegated.Actor) &&
                            Authorize(context, "workspace:read") == actor && Authorize(context, RecipientScope) == actor;
                    }
                    catch (Exception error) when (Unavailable(error)) { return false; }
                }

                var read = await store.ReadDelegatedProviderPolicyAsync(workspace, actor.PrincipalId, Current, context.RequestAborted);
                if (read is null) return Results.NotFound();
                var baseline = installation();
                if (baseline is null) return Results.StatusCode(503);
                var effective = read.Policy is { InheritsProviderEligibility: false } policy
                    ? baseline.Eligible.Intersect(policy.AllowedProviderRefs, StringComparer.Ordinal) : baseline.Eligible;
                var projection = new ProviderEligibility(workspace, read.Policy?.Revision ?? 0, effective.ToArray());
                return await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                    new WorkspaceProjection.DelegatedProviderRead(read.Grant, projection.PolicyRevision),
                    () => Current(read.Grant) && installation()?.Revision == baseline.Revision, projection, ProviderDelegationWire.Default.ProviderEligibility);
            }
            catch (Exception error) when (!context.Response.HasStarted && Unavailable(error))
            { return Results.StatusCode(503); }
        }
    }

    private static bool Unavailable(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or JsonException or InvalidOperationException or PostgreSqlPersistenceException;
}
