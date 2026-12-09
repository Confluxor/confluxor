using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string RecoveryRead = "installation.recovery.read";
    internal const string RecoveryScope = "platform:recovery:read";
    private const string RecoveryPath = "/api/v1/platform/recovery/receipts";

    private sealed record RecoveryPage(int Version, Guid Workspace, Guid Job, Guid Receipt, long ExpectedVersion,
        string State, DateTimeOffset RecordedAtUtc);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(RecoveryPage))]
    private sealed partial class RecoveryWire : JsonSerializerContext;

    private static void MapRecoveryReceipts(WebApplication app, ManagementIdentity identity,
        Func<HttpContext, CryptoEvidence> transport, IGovernanceDecisionJournal journal,
        IRecoveryReceiptReader source, string path, Guid deployment, Func<IDisposable>? holdEpoch)
    {
        app.MapGet(RecoveryPath, (Func<HttpContext, Task<IResult>>)Handle);

        async Task<IResult> Handle(HttpContext context)
        {
            context.Response.Headers.CacheControl = "no-store";
            ApiActor? Actor(string scope) => identity.Authorize(context.Request.Headers.Authorization,
                scope, ApiIdentityKind.User, transport(context));
            var actor = Actor(RecoveryScope);
            if (actor == null || Actor("workspace:admin") != actor) return Results.Unauthorized();

            var query = context.Request.Query;
            if (query.Count != 4 || query.Any(value => value.Value.Count != 1) ||
                !Guid.TryParseExact(query["workspace"], "D", out var workspace) ||
                !Guid.TryParseExact(query["job"], "D", out var job) ||
                !Guid.TryParseExact(query["receipt"], "D", out var receipt) ||
                !long.TryParse(query["version"], NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
                context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                return Results.BadRequest();
            var key = new RecoveryReceiptKey(workspace, job, receipt, version);
            if (!key.Valid) return Results.BadRequest();

            try
            {
                Current grant;
                using (InstallationGrantActivation.Hold(path, writer: false))
                    grant = InstallationGrantActivation.Read(path, deployment);
                bool CurrentRecipient() => grant.Grants.Contains(new(actor.PrincipalId, RecoveryRead)) &&
                    Actor(RecoveryScope) == actor && Actor("workspace:admin") == actor &&
                    InstallationGrantActivation.Read(path, deployment).Activation == grant.Activation;

                async Task<IResult> Deny()
                {
                    await journal.RecordGovernanceDecisionAsync(new(GovernanceRule.FinancialAuthority, GovernanceOutcome.Denied,
                        Guid.NewGuid(), actor.PrincipalId, PolicyDigest: grant.Revision, Deployment: deployment),
                        SecurityDecision.AuthorizationDenied, context.RequestAborted);
                    ManagementGovernanceHttp.AlreadyRecorded(context);
                    return Results.NotFound();
                }

                var observed = CurrentRecipient() ? await source.ReadRecoveryReceiptAsync(actor.PrincipalId, key, context.RequestAborted) : null;
                if (observed == null || observed.Key != key) return await Deny();
                using var grantLease = InstallationGrantActivation.Hold(path, writer: false);
                using var epochLease = holdEpoch?.Invoke();
                if (!CurrentRecipient()) return await Deny();
                var projection = new WorkspaceProjection.TerminalRecovery(observed, deployment, grant.Activation.ToString("N"));
                ManagementGovernanceHttp.AlreadyRecorded(context);
                return await WorkspaceResponse.Write(context, source, actor.PrincipalId, projection, CurrentRecipient,
                    new RecoveryPage(1, workspace, job, receipt, version, observed.State.ToString(), observed.RecordedAtUtc),
                    RecoveryWire.Default.RecoveryPage);
            }
            catch (Exception error) when (!context.Response.HasStarted && error is (IOException or InvalidOperationException or
                UnauthorizedAccessException or OperationCanceledException or PostgreSqlPersistenceException))
            {
                return Results.StatusCode(503);
            }
        }
    }
}
