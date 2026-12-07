using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

internal static class ManagementGovernanceHttp
{
    internal static void AlreadyRecorded(HttpContext context) => context.Items[typeof(ManagementGovernanceHttp)] = true;

    internal static Task RecordRefusalAsync(HttpContext context, IOperationalSecurityStore audit,
        ManagementIdentity? identity, CryptoEvidence transport, CancellationToken token)
    {
        var status = context.Response.StatusCode;
        var route = context.GetEndpoint() as RouteEndpoint;
        var template = route?.RoutePattern.RawText;
        if (context.Items.ContainsKey(typeof(ManagementGovernanceHttp)) ||
            status is not (401 or 403) && !(status is 400 or 404 && IsProtected(template)))
            return Task.CompletedTask;

        var actor = identity?.AuthenticateForAudit(context.Request.Headers.Authorization, transport);
        if (status is 400 or 404 && actor is null) return Task.CompletedTask;
        var classification = actor is null && status == 401
            ? SecurityDecision.AuthenticationDenied : SecurityDecision.AuthorizationDenied;
        if (identity?.DescribeCrypto(transport).TransportKeyEstablishment is
            CryptoPolicyStatus.Degraded or CryptoPolicyStatus.UnsupportedPolicy)
            classification = SecurityDecision.CryptoPolicyIncompatible;

        if (audit is not IGovernanceDecisionJournal journal)
            return audit.RecordSystemDecisionAsync(classification, token);
        // Only a registered route template is sealed. Identifiers and query parameters supplied by clients stay out.
        var methods = route?.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
        var method = methods is null ? null : string.Join(',', methods.Order(StringComparer.Ordinal));
        var policyDigest = template is null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            FormattableString.Invariant($"orchestrix-route-scope-v{identity?.PolicyVersion ?? 1}\n{method}\n{template}"))));
        return journal.RecordGovernanceDecisionAsync(new(GovernanceRule.RouteScope, GovernanceOutcome.Denied,
            Guid.NewGuid(), actor?.PrincipalId, PolicyDigest: policyDigest, After: status), classification, token);
    }

    internal static async Task RecordRejectedMutationAsync(HttpContext context, object storage, GovernanceRule rule,
        Guid actor, Guid operation, SchedulingStatus status, CancellationToken token)
    {
        if (storage is not IGovernanceDecisionJournal journal ||
            status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied)
            return;
        var outcome = status == SchedulingStatus.Conflict
            ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied;
        await journal.RecordGovernanceDecisionAsync(new(rule, outcome, operation == Guid.Empty ? Guid.NewGuid() : operation, actor, After: (int)status),
            SecurityDecision.AuthorityDenied, token);
        AlreadyRecorded(context);
    }

    private static bool IsProtected(string? template) =>
        template?.StartsWith("/api/v1/workspaces/", StringComparison.Ordinal) == true ||
        template?.StartsWith("/api/v1/runs/", StringComparison.Ordinal) == true;
}
