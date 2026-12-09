using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string QualityRead = "installation.telemetry.quality.read";
    internal const string DriftRead = "installation.telemetry.drift.read";
    internal const string QualityScope = "platform:telemetry:quality:read";
    internal const string DriftScope = "platform:telemetry:drift:read";
    private const string EvaluationPath = "/api/v1/platform/observability/";

    private sealed record EvaluationWirePage(int Version, string Scope, string View, DateTimeOffset AsOfUtc,
        string Coverage, InstallationEvaluationPoint[] Series);
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(EvaluationWirePage))]
    private sealed partial class EvaluationWire : JsonSerializerContext;

    private static async Task<IResult> DeliverEvaluationAsync(HttpContext context, bool drift, Guid actor,
        InstallationEvaluationEnrollment enrollment, IInstallationEvaluationReader reader, string path, Guid deployment,
        Current activation, GovernanceAttribution decision, Func<bool> authority, Func<IDisposable>? holdEpoch,
        Func<GovernanceAttribution, bool, Task> record, Func<GovernanceAttribution, Task> recordCompletedHandoff)
    {
        if (context.Request.QueryString.HasValue) return Results.BadRequest();
        var rules = enrollment.Rules(drift);
        var expected = await reader.ReadInstallationEvaluationAsync(enrollment.Workspace, actor, rules, context.RequestAborted);
        if (expected == null)
        {
            await record(decision with { Outcome = GovernanceOutcome.Denied }, false);
            ManagementGovernanceHttp.AlreadyRecorded(context);
            return Results.StatusCode(403);
        }
        var body = JsonSerializer.SerializeToUtf8Bytes(new EvaluationWirePage(1, "installation-purpose",
            drift ? "drift" : "quality", expected.AsOfUtc, expected.Series.Length == 0 ? "withheld" : "enrolled", expected.Series),
            EvaluationWire.Default.EvaluationWirePage);
        var disclosure = decision with { Recipient = actor, ArtifactDigest = Convert.ToHexStringLower(SHA256.HashData(body)) };
        await record(disclosure with { Outcome = GovernanceOutcome.Unconfirmed }, true);
        using (InstallationGrantActivation.Hold(path, writer:false))
        using (holdEpoch?.Invoke())
        {
            bool Current() => authority() && enrollment.Current() &&
                InstallationGrantActivation.Read(path, deployment).Activation == activation.Activation;
            try
            {
                if (!Current() || !await reader.DeliverInstallationEvaluationAsync(enrollment.Workspace, actor, rules, expected,
                        (source, ct) => BoundedResponseHandoff.WriteAsync(context, body, () => Current() && source(), ct,
                            reportPreStartDenial: true), context.RequestAborted))
                    return await Denied();
            }
            catch (BoundedResponseHandoff.AuthorityWithdrawnBeforeStart)
            {
                return await Denied();
            }
        }
        await recordCompletedHandoff(disclosure);
        return Results.Empty;

        async Task<IResult> Denied()
        {
            await record(disclosure with { Outcome = GovernanceOutcome.Denied }, false);
            ManagementGovernanceHttp.AlreadyRecorded(context);
            return Results.StatusCode(403);
        }
    }
}
