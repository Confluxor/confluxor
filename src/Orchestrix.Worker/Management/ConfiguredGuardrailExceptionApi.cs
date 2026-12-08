using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

/// <summary>Mounted only by trusted composition with a separately eligible operation.</summary>
internal static class ConfiguredGuardrailExceptionApi
{
    internal static void Map(WebApplication app, ManagementIdentity identity, IOperationalSecurityStore audit,
        Func<HttpContext, CryptoEvidence> transport, GuardrailExceptionPolicy? policy = null, Func<string>? diagnostic = null)
    {
        if (policy is null)
        {
            GuardrailExceptionApi.Map(app, identity, audit, transport);
            return;
        }
        if (diagnostic is null)
            throw new InvalidOperationException("The trusted diagnostic must be configured with its exception policy.");
        app.MapPost("/api/v1/governance/guardrails/{rule}/exception", async (HttpContext context, string rule) =>
        {
            if (identity.ReauthenticatedOwner(context.Request.Headers.Authorization, transport(context)) is not { } actor)
            {
                await audit.RecordSystemDecisionAsync(SecurityDecision.AuthenticationDenied, context.RequestAborted);
                return Results.Unauthorized();
            }
            if (context.Request.HasJsonContentType() && context.Request.ContentLength is > 0 and <= 4096 &&
                !context.Request.Headers.ContainsKey("Transfer-Encoding") &&
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body)
            {
                body.MaxRequestBodySize = 4096;
                try
                {
                    var input = await context.Request.ReadFromJsonAsync(GuardrailRequestJson.Default.GuardrailExceptionInput,
                        context.RequestAborted);
                    if (identity.ReauthenticatedOwner(context.Request.Headers.Authorization, transport(context)) is not { } current
                        || current.PrincipalId != actor.PrincipalId)
                    {
                        await audit.RecordSystemDecisionAsync(SecurityDecision.AuthenticationDenied, context.RequestAborted);
                        return Results.Unauthorized();
                    }
                    if (input is not null && await policy.DecideAsync(current, rule, input, context.RequestAborted) is { } decision)
                    {
                        if (!decision.Allowed) return Results.Conflict();
                        if (input.Action == "use")
                        {
                            if (!await policy.IsUseCurrentAsync(current, input, context.RequestAborted))
                            {
                                await GuardrailExceptionApi.RecordDenialAsync(audit, current.PrincipalId, rule, context.RequestAborted);
                                return Results.Conflict();
                            }
                            // The durable decision can outlive the current identity
                            // evidence while persistence is waiting for acknowledgement.
                            if (identity.ReauthenticatedOwner(context.Request.Headers.Authorization, transport(context)) != current)
                            {
                                await audit.RecordSystemDecisionAsync(SecurityDecision.AuthenticationDenied, context.RequestAborted);
                                return Results.Unauthorized();
                            }
                            context.Response.Headers["X-Orchestrix-Diagnostic"] = diagnostic();
                        }
                        return Results.Json(decision, GuardrailRequestJson.Default.GuardrailDecision);
                    }
                }
                catch (System.Text.Json.JsonException)
                {
                    // Record a classified denial without persisting an untrusted body.
                }
            }
            await GuardrailExceptionApi.RecordDenialAsync(audit, actor.PrincipalId, rule, context.RequestAborted);
            return Results.UnprocessableEntity();
        });
    }
}

[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(GuardrailExceptionInput))]
[JsonSerializable(typeof(GuardrailDecision))]
internal partial class GuardrailRequestJson : JsonSerializerContext;
