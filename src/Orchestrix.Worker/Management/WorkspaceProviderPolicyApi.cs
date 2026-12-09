using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static partial class WorkspaceProviderPolicyApi
{
    internal const string Grant = "installation.workspace-providers.manage";
    internal const string Scope = "platform:workspace-providers:manage";
    internal const string Route = "/api/v1/configuration/workspaces/{workspace:guid}/providers/eligibility";
    private const int MaximumBody = 12 * 1024;

    internal sealed record Baseline(string Revision, ImmutableArray<string> Eligible);
    private sealed record PolicyView(int Version, Guid Workspace, long Revision, string InstallationRevision,
        Guid? Operation, ImmutableArray<string>? AllowedProviderRefs, ImmutableArray<string> EligibleProviderRefs,
        ImmutableArray<string> EffectiveProviderRefs);
    private sealed record PolicyReceipt(int Version, Guid Workspace, long Revision, string InstallationRevision,
        Guid Operation, ImmutableArray<string> AllowedProviderRefs);
    private sealed record Request([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedRevision, [property: JsonRequired] string ExpectedInstallationRevision,
        [property: JsonRequired] ImmutableArray<string> AllowedProviderRefs);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Request))]
    [JsonSerializable(typeof(PolicyView))]
    [JsonSerializable(typeof(PolicyReceipt))]
    private sealed partial class WorkspaceProviderPolicyWire : JsonSerializerContext;

    internal static Baseline FromInstallation(ProviderRegistry registry, string catalogRevision,
        ManagementOperationalConfiguration configuration, EngineeringOperationalControls? controls)
    {
        var eligible = registry.ListEnabled().Select(registration => registration.Capabilities.ProviderId)
            .Where(provider => !configuration.DisabledProviders.Contains(provider))
            .Where(provider => controls?.MayDispatch(provider) ?? configuration.DispatchEnabled)
            .Order(StringComparer.Ordinal).ToImmutableArray();
        if (eligible.Any(provider => !WorkspaceProviderPolicy.ValidProvider(provider)))
            throw new InvalidOperationException("Invalid installed provider eligibility.");
        var revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"workspace-provider-baseline-v1\n{catalogRevision}\n{configuration.PolicyDigest()}\n{string.Join('\n', eligible)}")));
        return new(revision, eligible);
    }

    internal static void Map(WebApplication app, ManagementIdentity identity, object storage,
        string? grants, Guid? deployment, Func<Baseline?> installation, Func<HttpContext, CryptoEvidence> transport)
    {
        app.MapGet(Route, (Func<HttpContext, Guid, Task<IResult>>)((context, workspace) => Handle(context, workspace, change: false)));
        app.MapPost(Route, (Func<HttpContext, Guid, Task<IResult>>)((context, workspace) => Handle(context, workspace, change: true)));

        async Task<IResult> Handle(HttpContext context, Guid workspace, bool change)
        {
            context.Response.Headers.CacheControl = "no-store";
            var request = context.Request;
            if (workspace == Guid.Empty || request.Query.Count != 0) return Results.BadRequest();
            if (change && request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode >= 400 &&
                        context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize == 0)
                        context.Response.Headers.Connection = "close";
                    return Task.CompletedTask;
                });
            ApiActor? Actor(string permission) => identity.Authorize(request.Headers.Authorization,
                permission, ApiIdentityKind.User, transport(context));
            var actor = Actor(Scope);
            if (actor is null || Actor("workspace:admin") != actor || Actor("workspace:read") != actor)
                return Results.Unauthorized();
            if (grants == null || deployment is not { } installationId) return Results.NotFound();
            if (storage is not IWorkspaceProviderPolicies policies || storage is not IWorkspaceResponseDelivery)
                return Results.StatusCode(503);
            try
            {
                InstallationManagementApi.Current active;
                using (InstallationGrantActivation.Hold(grants, writer: false))
                    active = InstallationGrantActivation.Read(grants, installationId);
                bool Permitted(InstallationManagementApi.Current grant) => grant.Grants.Any(entry =>
                    entry.Principal == actor.PrincipalId && entry.Operation == Grant && entry.Workspace == workspace &&
                    (entry.ExpiresAtUtc is null || entry.ExpiresAtUtc > DateTimeOffset.UtcNow));
                if (!Permitted(active)) return Results.NotFound();
                var baseline = installation();
                if (baseline is null) return Results.StatusCode(503);
                var grantRevision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"installation-grant-activation-v1\n{active.Activation:D}\n{active.Revision}")));
                bool Current()
                {
                    if (Actor(Scope) != actor || Actor("workspace:admin") != actor || Actor("workspace:read") != actor ||
                        installation()?.Revision != baseline.Revision) return false;
                    var received = InstallationGrantActivation.Read(grants, installationId);
                    return received.Activation == active.Activation && received.Revision == active.Revision && Permitted(received);
                }

                if (!change)
                {
                    if (context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                        return Results.BadRequest();
                    using var readGrant = InstallationGrantActivation.Hold(grants, writer: false);
                    var read = await policies.ReadWorkspaceProviderPolicyAsync(workspace, actor.PrincipalId, Current,
                        context.RequestAborted);
                    if (read.Status != 200) return Results.StatusCode(read.Status);
                    var selection = read.Policy;
                    var effective = selection is null ? baseline.Eligible :
                        baseline.Eligible.Intersect(selection.AllowedProviderRefs, StringComparer.Ordinal).ToImmutableArray();
                    var payload = new PolicyView(1, workspace, selection?.Revision ?? 0, baseline.Revision,
                        selection?.Operation, selection?.AllowedProviderRefs, baseline.Eligible, effective);
                    return await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                        new WorkspaceProjection.ProviderPolicy(workspace, payload.Revision, null), Current, payload, WorkspaceProviderPolicyWire.Default.PolicyView);
                }

                // Reject cross-workspace actors before consuming a mutation body.
                if ((await policies.ReadWorkspaceProviderPolicyAsync(workspace, actor.PrincipalId, Current,
                    context.RequestAborted)).Status != 200) return Results.NotFound();
                if (!request.HasJsonContentType() || request.ContentLength is not (> 0 and <= MaximumBody) ||
                    request.Headers.ContainsKey("Transfer-Encoding") || request.Headers.ContainsKey("Content-Encoding") ||
                    context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } limit)
                    return Results.BadRequest();
                limit.MaxRequestBodySize = MaximumBody;
                var bytes = new byte[(int)request.ContentLength];
                await request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
                if (await request.Body.ReadAsync(new byte[1], context.RequestAborted) != 0) return Results.BadRequest();
                var body = JsonSerializer.Deserialize(bytes, WorkspaceProviderPolicyWire.Default.Request);
                if (body is not { Version: 1 } || body.Operation == Guid.Empty || body.ExpectedRevision is < 0 or long.MaxValue ||
                    !WorkspaceProviderPolicy.ValidRevision(body.ExpectedInstallationRevision) ||
                    !WorkspaceProviderPolicy.ValidProviders(body.AllowedProviderRefs))
                    return Results.BadRequest();
                using var writeGrant = InstallationGrantActivation.Hold(grants, writer: false);
                var result = await policies.SetWorkspaceProviderPolicyAsync(workspace, actor.PrincipalId, installationId,
                    grantRevision, baseline.Revision, baseline.Eligible,
                    new(body.Operation, body.ExpectedRevision, body.ExpectedInstallationRevision, body.AllowedProviderRefs),
                    Current, context.RequestAborted);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                if (result.Policy is not { } receipt) return Results.StatusCode(result.Status);
                var response = new PolicyReceipt(1, workspace, receipt.Revision, receipt.InstallationRevision,
                    receipt.Operation, receipt.AllowedProviderRefs);
                return await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                    new WorkspaceProjection.ProviderPolicy(workspace, receipt.Revision, receipt.Operation),
                    Current, response, WorkspaceProviderPolicyWire.Default.PolicyReceipt);
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (EndOfStreamException or JsonException))
            {
                return Results.BadRequest();
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (IOException or InvalidDataException or
                UnauthorizedAccessException or InvalidOperationException or PostgreSqlPersistenceException))
            {
                return Results.StatusCode(503);
            }
        }
    }
}
