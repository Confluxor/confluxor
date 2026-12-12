using System.Collections.Immutable;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Persistence;
using Confluxor.Core.Observability;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Management;

internal static partial class WorkspaceApi
{
    internal static void Map(WebApplication app, IAtomicSchedulingStorage storage, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport) => MapCore(app, storage, identity, transport, requireDurableMembership: false);

    internal static void MapHosted(WebApplication app, IAtomicSchedulingStorage storage, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport,
        Func<EngineeringIntentExecution, Guid, CancellationToken, Task<EngineeringCandidate?>>? protectedReview = null) =>
        MapCore(app, storage, identity, transport, requireDurableMembership: true, protectedReview);

    internal static bool SupportsHostedMembership(IAtomicSchedulingStorage? storage) =>
        storage is IWorkspaceMembershipReader and IWorkspaceMembersPageReader and IWorkspaceResponseDelivery;

    private static void MapCore(WebApplication app, IAtomicSchedulingStorage storage, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, bool requireDurableMembership,
        Func<EngineeringIntentExecution, Guid, CancellationToken, Task<EngineeringCandidate?>>? protectedReview = null)
    {
        var memberships = new WorkspaceMembershipReads(storage);
        var scheduling = new DurableScheduling(storage);
        const string route = "/api/v1/workspaces/{workspace:guid}";

        MapWorkspaceNames(app,storage,identity,transport);
        bool NamePolicyCurrent() => storage is not IWorkspaceNameAdministration names || names.CurrentNameAuthority();
        app.MapGet("/api/v1/session/workspaces", async (HttpContext context, Guid? after, int? limit) =>
        {
            var actor = Actor(context, "workspace:read");
            if (actor is null) return Results.Unauthorized();
            var pageSize = limit ?? 50;
            if (pageSize is < 1 or > 100 || context.Request.Query.Any(parameter =>
                    parameter.Key is not ("limit" or "after") || parameter.Value.Count != 1))
                return Results.BadRequest();
            context.Response.Headers.CacheControl = "no-store";
            if (storage is not IWorkspaceDirectoryDisclosure disclosure) return Results.StatusCode(503);
            var page = await disclosure.DiscloseDirectoryAsync(actor.PrincipalId, after ?? Guid.Empty, pageSize + 1,
                () => Actor(context, "workspace:read") == actor, context.RequestAborted);
            ManagementGovernanceHttp.AlreadyRecorded(context);
            if (page.Status == SchedulingStatus.Conflict) return Results.Conflict();
            if (page.Status != SchedulingStatus.Applied) return Results.Unauthorized();
            var rows = page.Entries;
            if (Actor(context, "workspace:read") != actor) return Results.Unauthorized();
            var entries = rows.Take(pageSize).Select(row => new DirectoryWorkspace(row.Membership.Workspace,
                row.Membership.Status == MembershipStatus.Active ? "active" : "invited", row.Membership.Revision, row.DisplayName)).ToArray();
            return await WorkspaceResponse.Write(context, storage, actor.PrincipalId, new WorkspaceProjection.Directory(after ?? Guid.Empty, pageSize + 1, page),
                () => Actor(context, "workspace:read") == actor && NamePolicyCurrent(), new WorkspaceDirectoryPage(entries,
                rows.Length > pageSize ? entries[^1].Id : null, page.AsOfUtc, page.PersonalDefault), LegacyCreditJson.Default.WorkspaceDirectoryPage);
        });

        app.MapGet(route + "/settings", async (HttpContext context, Guid workspace) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var actor = Actor(context, "workspace:read");
            if (actor == null) return Results.Unauthorized();
            if (workspace == Guid.Empty || context.Request.Query.Count != 0 || context.Request.ContentLength > 0 ||
                context.Request.Headers.ContainsKey("Transfer-Encoding")) return Results.BadRequest();
            if (storage is not IWorkspaceDirectoryDisclosure disclosure) return Results.StatusCode(503);
            var view = await disclosure.DiscloseSettingsAsync(actor.PrincipalId, workspace,
                () => Actor(context, "workspace:read") == actor, context.RequestAborted);
            ManagementGovernanceHttp.AlreadyRecorded(context);
            if (view == null || Actor(context, "workspace:read") != actor) return Results.NotFound();
            return await WorkspaceResponse.Write(context, storage, actor.PrincipalId, new WorkspaceProjection.Settings(view),
                () => Actor(context, "workspace:read") == actor && NamePolicyCurrent(), new WorkspaceSettings(view.Workspace, view.Revision, view.Ownership, view.DisplayName) {PolicyRevision=view.PolicyRevision}, LegacyCreditJson.Default.WorkspaceSettings);
        });

        app.MapGet(route + "/membership", async (HttpContext context, Guid workspace) =>
        {
            var actor = Actor(context, "workspace:read");
            if (actor is null) return Results.Unauthorized();
            if (requireDurableMembership && !SupportsHostedMembership(storage)) return Results.StatusCode(503);
            var member = await memberships.ReadMembershipAsync(workspace, actor.PrincipalId, context.RequestAborted);
            if (member is not { Status: MembershipStatus.Active or MembershipStatus.Invited }) return await HiddenDenial(context, actor.PrincipalId);
            context.Response.Headers.CacheControl = "no-store";
            if (storage is IWorkspaceResponseDelivery)
                return await WorkspaceResponse.Write(context, storage, actor.PrincipalId, new WorkspaceProjection.Membership(member),
                    () => Actor(context, "workspace:read") == actor, member, LegacyCreditJson.Default.WorkspaceMembership);
            return Results.Json(member, LegacyCreditJson.Default.WorkspaceMembership);
        });

        app.MapGet(route + "/membership-history", async (HttpContext context, Guid workspace) =>
        {
            var actor = Actor(context, "workspace:admin");
            if (actor is null) return Results.Unauthorized();
            if (requireDurableMembership && !SupportsHostedMembership(storage)) return Results.StatusCode(503);
            var history = await memberships.ReadMembershipHistoryAsync(workspace, actor.PrincipalId, context.RequestAborted);
            if (!history.HasValue) return await HiddenDenial(context, actor.PrincipalId);
            context.Response.Headers.CacheControl = "no-store";
            if (storage is IWorkspaceResponseDelivery)
                return await WorkspaceResponse.Write(context, storage, actor.PrincipalId,
                    new WorkspaceProjection.History(workspace, history.Value.Length), () => Actor(context, "workspace:admin") == actor,
                    history.Value, LegacyCreditJson.Default.ImmutableArrayMembershipEvent);
            return Results.Json(history.Value, LegacyCreditJson.Default.ImmutableArrayMembershipEvent);
        });

        app.MapPost(route + "/invitations/accept", (HttpContext context, Guid workspace, long revision) =>
            Change(context, workspace, null, revision, MembershipChange.Accept, null, "workspace:join"));

        app.MapPut(route + "/members/{principal:guid}/invitation",
            (HttpContext context, Guid workspace, Guid principal, long revision) =>
                Change(context, workspace, principal, revision, MembershipChange.Invite, null, "workspace:admin"));

        app.MapPut(route + "/members/{principal:guid}/disabled",
            (HttpContext context, Guid workspace, Guid principal, long revision) =>
                Change(context, workspace, principal, revision, MembershipChange.Disable, null, "workspace:admin"));

        app.MapPut(route + "/members/{principal:guid}/role",
            (HttpContext context, Guid workspace, Guid principal, long revision, WorkspaceRole role) =>
                Change(context, workspace, principal, revision, MembershipChange.ChangeRole, role, "workspace:admin"));

        app.MapPut(route + "/funding-allowances/{operation:guid}", async (HttpContext context, Guid workspace,
            Guid operation, string funding, decimal limitUsd, decimal openingConsumedUsd) =>
        {
            var actor = Actor(context, "workspace:admin");
            if (actor is null) return Results.Unauthorized();
            var kind = funding switch
            {
                nameof(ExecutionFunding.MeteredMonetary) => ResourceKind.MonetarySpend,
                nameof(ExecutionFunding.PrepaidMonetaryCredit) => ResourceKind.PrepaidDebit,
                _ => (ResourceKind?)null
            };
            if (!kind.HasValue || operation == Guid.Empty || limitUsd is < 0 or > 1_000_000_000_000m ||
                decimal.Round(limitUsd, 6) != limitUsd || openingConsumedUsd < 0 || openingConsumedUsd > limitUsd ||
                decimal.Round(openingConsumedUsd, 6) != openingConsumedUsd || context.Request.ContentLength is > 0 ||
                context.Request.Headers.ContainsKey("Transfer-Encoding") ||
                context.Request.Query.Any(p => p.Value.Count != 1))
                return Results.BadRequest();
            var definition = CapacityDefinition.WorkspaceFunding(operation, workspace, new(kind.Value, "USD"), limitUsd, openingConsumedUsd);
            var result = await scheduling.ConfigureWorkspaceFundingAsync(workspace, actor.PrincipalId, definition,
                () => Actor(context, "workspace:admin") == actor, context.RequestAborted);
            return result.Status switch
            {
                SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied => Results.NoContent(),
                SchedulingStatus.NotFound => await HiddenDenial(context, actor.PrincipalId),
                _ => Results.Conflict()
            };
        });

        var reports = new MemberActivityReports(storage, storage as IOrchestrationPersistence, protectedReview);
        app.MapPost(route + "/members/{principal:guid}/credit",
            async (HttpContext context, Guid workspace, Guid principal) =>
            {
                var actor = Actor(context, "workspace:admin");
                if (actor is null) return Results.Unauthorized();
                const int maximumBody = 4096;
                if (context.Request.ContentLength is null or <= 0 or > maximumBody ||
                    context.Request.Headers.ContainsKey("Transfer-Encoding") || !context.Request.HasJsonContentType())
                {
                    if (context.Request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
                        context.Response.Headers.Connection = "close";
                    return Results.BadRequest();
                }
                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } bodyLimit)
                    return Results.StatusCode(503);
                bodyLimit.MaxRequestBodySize = maximumBody;
                MemberCreditCommand? command;
                try
                {
                    command = await context.Request.ReadFromJsonAsync(LegacyCreditJson.Default.MemberCreditCommand,
                        context.RequestAborted);
                }
                catch (JsonException) { return Results.BadRequest(); }
                if (command is null) return Results.BadRequest();
                var status = await CommitMutationAsync(storage,
                    tx => tx.ChangeMemberCredit(workspace, actor.PrincipalId, principal, command),
                    () => Actor(context, "workspace:admin") == actor, SchedulingStatus.NotFound, context.RequestAborted);
                await ManagementGovernanceHttp.RecordRejectedMutationAsync(context, storage, GovernanceRule.FinancialAuthority,
                    actor.PrincipalId, command.Operation, status, app.Lifetime.ApplicationStopping);
                return status switch
                {
                    SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied => Results.NoContent(),
                    SchedulingStatus.Conflict => Results.Conflict(),
                    _ => Results.NotFound()
                };
            });
        app.MapGet(route + "/activity/self", (HttpContext context, Guid workspace, DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
            Activity(context, workspace, null, fromUtc, toUtc, true));
        app.MapGet(route + "/members/{principal:guid}/activity",
            (HttpContext context, Guid workspace, Guid principal, DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
                Activity(context, workspace, principal, fromUtc, toUtc, false));
        app.MapGet(route + "/activity", (HttpContext context, Guid workspace, DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
            Activity(context, workspace, null, fromUtc, toUtc, false));

        async Task<IResult> Activity(HttpContext context, Guid workspace, Guid? target,
            DateTimeOffset fromUtc, DateTimeOffset toUtc, bool self)
        {
            var scope = self ? "workspace:read" : "workspace:admin";
            var actor = Actor(context, scope);
            if (actor is null) return Results.Unauthorized();
            if (fromUtc.Offset != TimeSpan.Zero || toUtc.Offset != TimeSpan.Zero || toUtc <= fromUtc)
                return Results.BadRequest();
            return await WorkspaceFinancialDelivery.ActivityAsync(context, storage, reports, workspace, actor.PrincipalId,
                self ? actor.PrincipalId : target, !self, fromUtc, toUtc, () => Actor(context, scope) == actor);
        }

        async Task<IResult> HiddenDenial(HttpContext context, Guid actor)
        {
            // Keep authenticated actor attribution without trusting a requested tenant.
            if (storage is IGovernanceDecisionJournal journal)
                await journal.RecordGovernanceDecisionAsync(new(GovernanceRule.WorkspaceAuthorization,
                    GovernanceOutcome.Denied, Guid.NewGuid(), actor), SecurityDecision.AuthorizationDenied,
                    app.Lifetime.ApplicationStopping);
            else if (storage is IOperationalSecurityStore audit)
                await audit.RecordSystemDecisionAsync(SecurityDecision.AuthorizationDenied, app.Lifetime.ApplicationStopping);
            ManagementGovernanceHttp.AlreadyRecorded(context);
            return Results.NotFound();
        }

        ApiActor? Actor(HttpContext context, string scope) =>
            identity.Authorize(context.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context));

        async Task<IResult> Change(HttpContext context, Guid workspace, Guid? principal, long revision,
            MembershipChange change, WorkspaceRole? role, string scope)
        {
            var actor = Actor(context, scope);
            if (actor is null) return Results.Unauthorized();
            if (context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
                return Results.BadRequest();
            var target = principal ?? actor.PrincipalId;
            if (change == MembershipChange.Invite && !identity.IsVerifiedUser(target)) return await HiddenDenial(context, actor.PrincipalId);
            var status = await CommitMutationAsync(storage,
                tx => tx.ChangeMembership(workspace, actor.PrincipalId, target, revision, change, role),
                () => Actor(context, scope) == actor && (change != MembershipChange.Invite || identity.IsVerifiedUser(target)),
                SchedulingStatus.NotFound, context.RequestAborted);
            if (status == SchedulingStatus.Conflict && storage is IGovernanceDecisionJournal journal)
                await journal.RecordGovernanceDecisionAsync(new(GovernanceRule.MembershipAuthority,
                    GovernanceOutcome.Conflict, Guid.NewGuid(), actor.PrincipalId, After: (int)status),
                    SecurityDecision.AuthorizationDenied, app.Lifetime.ApplicationStopping);
            return status switch
            {
                SchedulingStatus.Applied => Results.NoContent(),
                SchedulingStatus.Conflict => Results.Conflict(),
                _ => await HiddenDenial(context, actor.PrincipalId)
            };
        }
    }

    internal static Task<T> CommitMutationAsync<T>(IAtomicSchedulingStorage storage, Func<SchedulingTransaction, T> transition,
        Func<bool> hasCurrentRequestAuthority, T denied, CancellationToken token)
    {
        if (storage is IWorkspaceMutationCommit durable)
            return durable.TransactWorkspaceMutationAsync(transition, hasCurrentRequestAuthority, denied, token);
        // The managed host requires both capabilities. An incomplete managed store must never bypass the commit fence.
        if (storage is IWorkspaceResponseDelivery and IWorkspaceMembersPageReader)
            return Task.FromResult(denied);
        return storage.TransactAsync(tx => hasCurrentRequestAuthority() ? transition(tx) : denied, token);
    }
}

internal sealed record DirectoryWorkspace(Guid Id, string Relation, long MembershipRevision,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DisplayName = null);
internal sealed record WorkspaceDirectoryPage(DirectoryWorkspace[] Entries, Guid? NextAfter, DateTimeOffset AsOfUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DefaultPersonalWorkspace = null);
internal sealed record WorkspaceSettings(Guid Workspace, long Revision, string Ownership,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DisplayName)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PolicyRevision {get;init;}
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WorkspaceDirectoryPage))]
[JsonSerializable(typeof(WorkspaceSettings))]
[JsonSerializable(typeof(MemberCreditCommand))]
[JsonSerializable(typeof(MemberActivityReport))]
[JsonSerializable(typeof(WorkspaceMembership))]
[JsonSerializable(typeof(ImmutableArray<MembershipEvent>))]
internal partial class LegacyCreditJson : JsonSerializerContext;
