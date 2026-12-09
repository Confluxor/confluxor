using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal sealed partial class SelfIdentityDisclosure(IGovernanceDecisionJournal? journal, bool journalRequired,
    Guid? deployment, Func<bool>? currentEpoch = null)
{
    internal sealed record Grant(string Route, string Scope, ApiIdentityKind Kind)
    {
        internal string PolicyDigest(int version) => Digest(Encoding.UTF8.GetBytes(
            FormattableString.Invariant($"orchestrix-self-identity-v1\n{version}\nGET\n{Route}\n{Scope}\n{Kind}")));
    }

    internal static readonly Grant User = new("/api/v1/identity", "identity:read", ApiIdentityKind.User);
    internal static readonly Grant Service = new("/api/v1/service-identity", "service:identify", ApiIdentityKind.Service);
    internal static readonly SelfIdentityDisclosure Standalone = new(null, journalRequired: false, deployment: null);

    internal async Task<IResult> WriteAsync(HttpContext context, ManagementIdentity identity, Grant grant,
        Func<HttpContext, CryptoEvidence> transport)
    {
        if (journalRequired && journal is null) return Results.StatusCode(503);

        var bearer = context.Request.Headers.Authorization.ToString();
        ApiActor? Authorize() => currentEpoch?.Invoke() != false
            ? identity.Authorize(bearer, grant.Scope, grant.Kind, transport(context)) : null;

        if (journal is not null) ManagementGovernanceHttp.AlreadyRecorded(context);
        try
        {
            var actor = Authorize();
            var decision = new GovernanceAttribution(GovernanceRule.RouteScope, GovernanceOutcome.Denied,
                Guid.NewGuid(), actor?.PrincipalId, PolicyDigest: grant.PolicyDigest(identity.PolicyVersion), Deployment: deployment);
            if (actor is null)
            {
                if (journal is not null)
                {
                    var evidence = transport(context);
                    var authenticated = currentEpoch?.Invoke() != false ? identity.AuthenticateForAudit(bearer, evidence) : null;
                    var classification = identity.DescribeCrypto(evidence).TransportKeyEstablishment is
                        CryptoPolicyStatus.Degraded or CryptoPolicyStatus.UnsupportedPolicy
                        ? SecurityDecision.CryptoPolicyIncompatible
                        : authenticated is null ? SecurityDecision.AuthenticationDenied : SecurityDecision.AuthorizationDenied;
                    await RecordAsync(decision with { Actor = authenticated?.PrincipalId, After = 401 },
                        classification, context.RequestAborted);
                }
                return Results.Unauthorized();
            }

            var bytes = JsonSerializer.SerializeToUtf8Bytes(actor, SelfIdentityWire.Default.ApiActor);
            bool CurrentRecipient() => Authorize() == actor;
            if (journal is not null)
            {
                decision = decision with { ArtifactDigest = Digest(bytes), Recipient = actor.PrincipalId };
                await RecordAsync(decision with { Outcome = GovernanceOutcome.Allowed },
                    SecurityDecision.AuthorityAllowed, context.RequestAborted);
                if (!CurrentRecipient()) return await DeniedAsync(decision);
                // Acknowledged before handing any bytes to the server. If completion is lost,
                // this record retains the possibility of disclosure under the original request.
                await RecordAsync(decision with { Outcome = GovernanceOutcome.Unconfirmed },
                    SecurityDecision.ReconciliationRequired, context.RequestAborted);
            }
            if (!CurrentRecipient()) return await DeniedAsync(decision);

            await BoundedResponseHandoff.WriteAsync(context, bytes, CurrentRecipient);
            if (journal is not null)
            {
                // Resolution means the server accepted the write, with no claim of remote consumption.
                await RecordAsync(decision with { Outcome = GovernanceOutcome.Resolved, After = 200 },
                    SecurityDecision.AuthorityAllowed, CancellationToken.None);
            }
            return Results.Empty;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidOperationException or OperationCanceledException or PostgreSqlPersistenceException)
        {
            if (!context.Response.HasStarted) return Results.StatusCode(503);
            context.Abort();
            return Results.Empty;
        }

        async Task<IResult> DeniedAsync(GovernanceAttribution decision)
        {
            if (journal is not null)
                await RecordAsync(decision with { Recipient = null, After = 401 },
                    SecurityDecision.AuthorizationDenied, context.RequestAborted);
            return Results.Unauthorized();
        }
    }

    private async Task RecordAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        await journal!.RecordGovernanceDecisionAsync(decision, classification, deadline.Token).WaitAsync(deadline.Token);
    }

    private static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(ApiActor))]
    private sealed partial class SelfIdentityWire : JsonSerializerContext;
}
