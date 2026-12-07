using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

/// <summary>Closed rule registry. Only rules explicitly designated by trusted policy can be exception eligible.</summary>
internal static class GuardrailExceptionApi
{
    internal const int PolicyVersion = 1;
    internal static string? Consequence(string rule) => rule switch
    {
        "tenant-isolation" => "Changing tenant isolation could expose another workspace's data.",
        "credential-isolation" => "Changing credential isolation could expose credentials outside their assigned purpose.",
        "financial-integrity" => "Changing financial integrity could permit an unapproved dispatch or release held exposure.",
        "containment" => "Changing containment could allow execution outside its approved boundary.",
        "test-integrity" => "Changing test integrity could allow altered evidence to satisfy verification.",
        "publication-authorization" => "Changing publication authorization could publish a candidate without exact approval.",
        "audit-integrity" => "Changing audit protection could hide a decision or its outcome.",
        "privileged-exception-integrity" => "Changing owner verification could let another principal change a guardrail.",
        _ => null
    };

    internal static void Map(WebApplication app, ManagementIdentity identity, IOperationalSecurityStore audit,
        Func<HttpContext, CryptoEvidence> transport)
    {
        const string route = "/api/v1/governance/guardrails/{rule}/exception";
        app.MapGet(route, (HttpContext context, string rule) =>
        {
            if (identity.ReauthenticatedOwner(context.Request.Headers.Authorization, transport(context)) is null)
                return Results.Unauthorized();
            var consequence = Consequence(rule);
            return consequence is null ? Results.NotFound() : Results.Json(
                new GuardrailInfo(rule, PolicyVersion, false, consequence), GuardrailJson.Default.GuardrailInfo);
        });
        app.MapPost(route, async (HttpContext context, string rule) =>
        {
            if (identity.ReauthenticatedOwner(context.Request.Headers.Authorization, transport(context)) is null)
                return Results.Unauthorized();
            // No policy version currently designates an exception-eligible guardrail.
            // Persist the denial before replying; ignore all caller-supplied claims of authority.
            await audit.RecordSystemDecisionAsync(SecurityDecision.AuthorityDenied, context.RequestAborted);
            return Consequence(rule) is null ? Results.NotFound() : Results.UnprocessableEntity();
        });
    }
}

internal sealed record GuardrailInfo(string Rule, int Version, bool ExceptionEligible, string Consequence);

[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(GuardrailInfo))]
internal partial class GuardrailJson : JsonSerializerContext;
