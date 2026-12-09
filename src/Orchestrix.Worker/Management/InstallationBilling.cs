using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string ReconcileBilling = "installation.finance.reconcile";

    internal sealed record BillingRequest(
        [property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] Guid Workspace, [property: JsonRequired] Guid Job,
        [property: JsonRequired] Guid Receipt, [property: JsonRequired] long ExpectedVersion,
        [property: JsonRequired] string Reason);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
    [JsonSerializable(typeof(BillingRequest))]
    internal sealed partial class BillingWire : JsonSerializerContext;

    internal static void MapBilling(WebApplication app, ManagementIdentity identity, Func<HttpContext,CryptoEvidence> transport,
        IGovernanceDecisionJournal journal, string path, Guid deployment, WorkspaceReconciliation service,
        IWorkspaceResponseDelivery delivery)
    {
        app.MapPost("/api/v1/platform/billing/reconciliation", (Func<HttpContext,Task<IResult>>)Handle);
        async Task<IResult> Handle(HttpContext ctx)
        {
            ctx.Response.Headers.CacheControl = "no-store";
            ApiActor? Actor(string scope) => identity.Authorize(ctx.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(ctx));
            var actor = Actor(Scopes[ReconcileBilling]);
            if (actor == null) return Results.Unauthorized();
            try
            {
                Current grant;
                using (InstallationGrantActivation.Hold(path, writer:false))
                    grant = InstallationGrantActivation.Read(path, deployment);
                bool CurrentIdentity() => Actor(Scopes[ReconcileBilling]) == actor && Actor(Scopes[Finance]) == actor &&
                    Actor("workspace:admin") == actor;
                bool CurrentGrant() => grant.Grants.Contains(new(actor.PrincipalId, ReconcileBilling)) &&
                    grant.Grants.Contains(new(actor.PrincipalId, Finance)) && CurrentIdentity() &&
                    InstallationGrantActivation.Read(path, deployment).Activation == grant.Activation;
                var admission = new GovernanceAttribution(GovernanceRule.FinancialAuthority, GovernanceOutcome.Denied,
                    Guid.NewGuid(), actor.PrincipalId, PolicyDigest: grant.Revision, Deployment: deployment);
                async Task<IResult> Deny()
                {
                    await journal.RecordGovernanceDecisionAsync(admission, SecurityDecision.AuthorizationDenied, ctx.RequestAborted);
                    return Results.StatusCode(403);
                }
                if (!CurrentGrant()) return await Deny();
                var request = ctx.Request;
                if (request.Query.Count != 0 || request.ContentLength is not (> 0 and <= 1024) || !request.HasJsonContentType() ||
                    request.Headers.ContainsKey("Transfer-Encoding") || request.Headers.ContainsKey("Content-Encoding") ||
                    ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly:false } limit) return Results.BadRequest();
                limit.MaxRequestBodySize = request.ContentLength;
                BillingRequest? command;
                try { command = await JsonSerializer.DeserializeAsync(request.Body, BillingWire.Default.BillingRequest, ctx.RequestAborted); }
                catch (JsonException) { return Results.BadRequest(); }
                if (command is not { Version:1, ExpectedVersion:>0, Reason:"terminal-receipt" } || command.Workspace==Guid.Empty ||
                    command.Job==Guid.Empty || command.Receipt==Guid.Empty || command.Operation!=command.Receipt) return Results.BadRequest();

                // A single dispatch can consume its authoritative terminal receipt once. Its UUID is the operation key.
                var target = FormattableString.Invariant($"billing-terminal-receipt/v1/{command.Workspace:D}/{command.Job:D}/{command.Receipt:D}/{command.ExpectedVersion}");
                var intent = admission with { ArtifactDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(target))),
                    Outcome = GovernanceOutcome.Unconfirmed };
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                using var lease = InstallationGrantActivation.Hold(path, writer:false);
                if (!CurrentGrant()) return await Deny();
                await journal.RecordGovernanceDecisionAsync(intent, SecurityDecision.AuthorityAllowed, deadline.Token);
                // The scheduler owns final membership, receipt admission, settlement, replay and disclosure in its journal.
                var resolution = await service.ResolveBillingReceiptAsync(intent.Request, command.Workspace, actor.PrincipalId,
                    command.Job, command.Receipt, command.ExpectedVersion, CurrentGrant, deadline.Token);
                return await ReconciliationApi.Disclose(ctx, resolution, delivery, actor.PrincipalId, command.Workspace,
                    command.Job, command.Receipt, command.ExpectedVersion, intent.Request, CurrentGrant);
            }
            catch (OperationCanceledException) when (!ctx.Response.HasStarted && !ctx.RequestAborted.IsCancellationRequested)
            { return Results.StatusCode(503); }
            catch (Exception ex) when (!ctx.Response.HasStarted && ex is (IOException or InvalidDataException or
                UnauthorizedAccessException or InvalidOperationException or PostgreSqlPersistenceException))
            { return Results.StatusCode(503); }
        }
    }
}
