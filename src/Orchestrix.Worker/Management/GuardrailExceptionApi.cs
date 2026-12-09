using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

/// <summary>Closed rule registry. Only rules explicitly designated by trusted policy can be exception eligible.</summary>
internal static class GuardrailExceptionApi
{
    internal const int PolicyVersion = 1;
    private static readonly FrozenDictionary<string, string> Foundational =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tenant-isolation"] = "Changing tenant isolation could expose another workspace's data.",
            ["credential-isolation"] = "Changing credential isolation could expose credentials outside their assigned purpose.",
            ["financial-integrity"] = "Changing financial integrity could permit an unapproved dispatch or release held exposure.",
            ["containment"] = "Changing containment could allow execution outside its approved boundary.",
            ["test-integrity"] = "Changing test integrity could allow altered evidence to satisfy verification.",
            ["publication-authorization"] = "Changing publication authorization could publish a candidate without exact approval.",
            ["audit-integrity"] = "Changing audit protection could hide a decision or its outcome.",
            ["privileged-exception-integrity"] = "Changing owner verification could let another principal change a guardrail.",
        }.ToFrozenDictionary(StringComparer.Ordinal);

    internal static string? Consequence(string rule) => rule is null ? null : Foundational.GetValueOrDefault(rule);

    internal static GuardrailInfo[] FoundationalRules() => Foundational.OrderBy(rule => rule.Key, StringComparer.Ordinal)
        .Select(rule => new GuardrailInfo(rule.Key, PolicyVersion, false, rule.Value)).ToArray();

    internal static void Map(WebApplication app, ManagementIdentity identity, IOperationalSecurityStore audit,
        Func<HttpContext, CryptoEvidence> transport)
    {
        const string route = "/api/v1/governance/guardrails/{rule}/exception";
        app.MapGet(route, async (HttpContext context, string rule) =>
        {
            if (identity.ReauthenticatedOwner(context.Request.Headers.Authorization, transport(context)) is not { } actor)
                return Results.Unauthorized();
            var consequence = Consequence(rule);
            if (audit is IGovernanceDecisionJournal)
                await RecordDenialAsync(audit, actor.PrincipalId, rule, context.RequestAborted);
            return consequence is null ? Results.NotFound() : Results.Json(
                new GuardrailInfo(rule, PolicyVersion, false, consequence), GuardrailJson.Default.GuardrailInfo);
        });
        app.MapPost(route, async (HttpContext context, string rule) =>
        {
            if (identity.ReauthenticatedOwner(context.Request.Headers.Authorization, transport(context)) is not { } actor)
                return Results.Unauthorized();
            // No policy version currently designates an exception-eligible guardrail.
            // Persist the denial before replying; ignore all caller-supplied claims of authority.
            await RecordDenialAsync(audit, actor.PrincipalId, rule, context.RequestAborted);
            return Consequence(rule) is null ? Results.NotFound() : Results.UnprocessableEntity();
        });
    }

    internal static Task RecordDenialAsync(IOperationalSecurityStore audit, Guid actor, string rule, CancellationToken token)
    {
        if (audit is not IGovernanceDecisionJournal journal)
            return audit.RecordSystemDecisionAsync(SecurityDecision.AuthorityDenied, token);
        var warning = Consequence(rule);
        var policy = warning is null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            FormattableString.Invariant($"orchestrix-guardrail-policy-v{PolicyVersion}\n{rule}\n{warning}"))));
        return journal.RecordGovernanceDecisionAsync(new(GovernanceRule.GuardrailEligibility, GovernanceOutcome.Denied,
            Guid.NewGuid(), actor, PolicyDigest: policy, WarningVersion: warning is null ? null : PolicyVersion,
            Acknowledged: warning is null ? null : false), SecurityDecision.AuthorityDenied, token);
    }
}

internal sealed record GuardrailInfo(string Rule, int Version, bool ExceptionEligible, string Consequence);

[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(GuardrailInfo))]
internal partial class GuardrailJson : JsonSerializerContext;
