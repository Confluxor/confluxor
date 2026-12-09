using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string AllocationRead = "installation.finance.allocations.read";
    internal const string AllocationManage = "installation.finance.allocations.manage";
    internal const string AllocationReadScope = "platform:finance:allocations:read";
    internal const string AllocationManageScope = "platform:finance:allocations:manage";
    private const string AllocationPath = "/api/v1/configuration/installation/funding/{resource}";

    private sealed record AllocationInput([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedVersion, [property: JsonRequired] string Action, Guid? From = null,
        Guid? To = null, string? Amount = null, long? SourceVersion = null);
    private sealed record AllocationBalance(Guid Workspace, string Ceiling, string Consumed, string Held);
    private sealed record AllocationEffect(Guid Workspace, string Before, string After);
    private sealed record AllocationReceipt(Guid Operation, Guid Actor, string Action, long Version, long? SourceVersion,
        AllocationEffect[] Effects);
    private sealed record AllocationPage(int SchemaVersion, string Resource, string Currency, string Ceiling, long Version, DateTimeOffset AsOfUtc,
        Guid[] EligibleWorkspaces, AllocationBalance[] Allocations, AllocationReceipt? Latest);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(AllocationInput))]
    [JsonSerializable(typeof(AllocationPage))]
    [JsonSerializable(typeof(AllocationReceipt))]
    private sealed partial class AllocationWire : JsonSerializerContext;

    private static AllocationReceipt PublicAllocation(FundingAllocationReceipt receipt) =>
        new(receipt.Command.Operation, receipt.Actor, receipt.Command.Action.ToString().ToLowerInvariant(), receipt.Version,
            receipt.Command.SourceVersion, receipt.Effects.Select(effect => new AllocationEffect(
                effect.Workspace, Exact(effect.Before), Exact(effect.After))).ToArray());

    private static void MapFundingAllocations(WebApplication app, ManagementIdentity identity, Func<HttpContext, CryptoEvidence> transport,
        Guid deployment, string path, FundingAllocationEnrollment enrollment, IFundingAllocations store,
        IWorkspaceResponseDelivery delivery, IGovernanceDecisionJournal journal, Func<IDisposable>? holdEpoch)
    {
        app.MapGet(AllocationPath, (HttpContext context, string resource) => Handle(context, resource, false));
        app.MapPost(AllocationPath, (HttpContext context, string resource) => Handle(context, resource, true));

        async Task<IResult> Handle(HttpContext context, string resource, bool write)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (write && context.Request.ContentLength is > 0 && context.Request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode >= 400 &&
                        context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize == 0)
                        context.Response.Headers.Connection = "close";
                    return Task.CompletedTask;
                });
            ApiActor? Authorize(string scope) => identity.Authorize(context.Request.Headers.Authorization,
                scope, ApiIdentityKind.User, transport(context));
            var actor = Authorize(AllocationReadScope);
            if (actor is null || Authorize("workspace:admin") != actor || write && Authorize(AllocationManageScope) != actor)
                return Results.Unauthorized();
            if (context.Request.Query.Count != 0 || !write &&
                context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                return Results.BadRequest();
            var kind = resource switch { "metered" => ResourceKind.MonetarySpend, "prepaid" => ResourceKind.PrepaidDebit, _ => (ResourceKind?)null };
            try
            {
                Current grant;
                using (InstallationGrantActivation.Hold(path, writer: false))
                    grant = InstallationGrantActivation.Read(path, deployment);
                bool CurrentAuthority() => grant.Grants.Contains(new(actor.PrincipalId, AllocationRead)) &&
                    (!write || grant.Grants.Contains(new(actor.PrincipalId, AllocationManage))) &&
                    Authorize(AllocationReadScope) == actor && Authorize("workspace:admin") == actor &&
                    (!write || Authorize(AllocationManageScope) == actor) &&
                    enrollment.Current() && InstallationGrantActivation.Read(path, deployment).Activation == grant.Activation;
                async Task<IResult> Deny()
                {
                    await journal.RecordGovernanceDecisionAsync(new(GovernanceRule.FundingAllocationAuthority, GovernanceOutcome.Denied,
                        Guid.NewGuid(), actor.PrincipalId, PolicyDigest: grant.Revision, Deployment: deployment),
                        SecurityDecision.AuthorizationDenied, context.RequestAborted);
                    ManagementGovernanceHttp.AlreadyRecorded(context);
                    return Results.NotFound();
                }
                if (!CurrentAuthority() || kind is null || enrollment.Find(kind.Value) is not { } pool) return await Deny();
                var input = write ? await ReadProviderChange(context, AllocationWire.Default.AllocationInput) : null;
                var command = Parse(input);
                if (write && command is not { Valid: true }) return Results.BadRequest();

                using var grantLease = InstallationGrantActivation.Hold(path, writer: false);
                using var epochLease = holdEpoch?.Invoke();
                if (!CurrentAuthority()) return await Deny();

                if (!write)
                {
                    var state = await store.ReadFundingAllocationsAsync(deployment, actor.PrincipalId, pool, CurrentAuthority, context.RequestAborted);
                    if (state is null) return await Deny();
                    var page = new AllocationPage(1, resource, "USD", Exact(state.Ceiling), state.Version, state.AsOfUtc, state.EligibleWorkspaces,
                        state.Allocations.Select(row => new AllocationBalance(row.Workspace, Exact(row.Limit), Exact(row.Consumed),
                            Exact(row.Held))).ToArray(), state.Latest == null ? null : PublicAllocation(state.Latest));
                    ManagementGovernanceHttp.AlreadyRecorded(context);
                    return await WorkspaceResponse.Write(context, delivery, actor.PrincipalId,
                        new WorkspaceProjection.FundingAllocation(deployment, pool.Account, state.EligibleWorkspaces, state.Version, null),
                        CurrentAuthority, page, AllocationWire.Default.AllocationPage);
                }

                var grantDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"funding-allocation-grant-v1\n{grant.Activation:D}\n{grant.Revision}")));
                var result = await store.ChangeFundingAllocationsAsync(deployment, actor.PrincipalId,
                    grantDigest, pool, command!, CurrentAuthority, context.RequestAborted);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                if (result.Receipt is not { } saved) return Results.StatusCode(result.Status);
                if (saved.Command != command || saved.Actor != actor.PrincipalId || saved.Pool != pool.Account ||
                    saved.Deployment != deployment) return Results.StatusCode(503);
                context.Response.StatusCode = result.Status;
                return await WorkspaceResponse.Write(context, delivery, actor.PrincipalId,
                    new WorkspaceProjection.FundingAllocation(deployment, pool.Account,
                        [.. saved.Effects.Select(effect => effect.Workspace)], saved.Version, command!.Operation),
                    CurrentAuthority, PublicAllocation(saved), AllocationWire.Default.AllocationReceipt);
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (IOException or InvalidOperationException or
                UnauthorizedAccessException or OperationCanceledException or PostgreSqlPersistenceException))
            { return Results.StatusCode(503); }
        }
    }

    private static FundingAllocationCommand? Parse(AllocationInput? input)
    {
        if (input is not { Version: 1 }) return null;
        var action = input.Action switch
        {
            "create" => FundingAllocationAction.Create,
            "transfer" => FundingAllocationAction.Transfer,
            "reverse" => FundingAllocationAction.Reverse,
            _ => (FundingAllocationAction?)null
        };
        if (action == null) return null;
        decimal amount = 0;
        if (action == FundingAllocationAction.Reverse ? input.Amount != null : !TryCeiling(input.Amount, out amount))
            return null;
        return new(input.Operation, input.ExpectedVersion, action.Value, input.From, input.To, amount, input.SourceVersion);
    }
}
