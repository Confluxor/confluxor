using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string PlanConfiguration = "installation.configuration.plan";
    internal sealed record ProposedStopPolicy(
        [property: JsonRequired] bool AdmissionEnabled, [property: JsonRequired] bool DispatchEnabled,
        [property: JsonRequired] bool PublicationEnabled, [property: JsonRequired] string[] DisabledProviders);
    internal sealed record PlanRequest([property: JsonRequired] int Version, [property: JsonRequired] string ExpectedRevision,
        [property: JsonRequired] ProposedStopPolicy Proposed);
    internal sealed record PlanResponse(int Version, string Owner, StopPolicy Current, StopPolicy Proposed,
        IReadOnlyList<string> ChangedFields, bool RequiresRestart);

    private static StopPolicy Snapshot(ManagementOperationalConfiguration config) =>
        new("deployment", config.PolicyDigest(), config.AdmissionEnabled, config.DispatchEnabled, config.PublicationEnabled,
            config.DisabledProviders.Order(StringComparer.Ordinal).ToArray(), true);

    private static async Task<(int Status, PlanResponse? Plan)> ReadPlan(HttpRequest request, ManagementOperationalConfiguration current,
        CancellationToken token)
    {
        if (!request.HasJsonContentType() || request.ContentLength is not (> 0 and <= 16384) ||
            request.Headers.ContainsKey("Content-Encoding") || request.Headers.ContainsKey("Transfer-Encoding"))
            return (400, null);
        if (request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is {} size)
        {
            if (size.IsReadOnly) return (400, null);
            size.MaxRequestBodySize = request.ContentLength.Value;
        }
        var bytes = new byte[(int)request.ContentLength];
        try
        {
            await request.Body.ReadExactlyAsync(bytes, token);
            if (await request.Body.ReadAsync(new byte[1], token) != 0) return (400, null);
            return Compare(current, JsonSerializer.Deserialize(bytes, Wire.Default.PlanRequest));
        }
        catch (Exception e) when (e is JsonException or EndOfStreamException) { return (400, null); }
    }

    internal static (int Status, PlanResponse? Plan) Compare(ManagementOperationalConfiguration current, PlanRequest? request)
    {
        if (request is not { Version: 1, ExpectedRevision.Length: 64, Proposed.DisabledProviders.Length: <= 128 } ||
            request.ExpectedRevision.Any(c => !(c is >= 'a' and <= 'f' or >= '0' and <= '9')) ||
            request.Proposed.DisabledProviders.Any(id => string.IsNullOrEmpty(id) || id.Contains(',') || id.Trim() != id))
            return (400, null);
        var wanted = request.Proposed;
        // Delegate the vocabulary, identifier/size checks and version digest to the same configuration
        // reader used at startup. A delimiter in a submitted identifier must never become two IDs.
        ManagementOperationalConfiguration next;
        try
        {
            next = ManagementOperationalConfiguration.Read(key => key switch
            {
                "ORCHESTRIX_MANAGEMENT_ADMISSION" => wanted.AdmissionEnabled ? "enabled" : "disabled",
                "ORCHESTRIX_MANAGEMENT_DISPATCH" => wanted.DispatchEnabled ? "enabled" : "disabled",
                "ORCHESTRIX_MANAGEMENT_PUBLICATION" => wanted.PublicationEnabled ? "enabled" : "disabled",
                "ORCHESTRIX_MANAGEMENT_DISABLED_PROVIDERS" => wanted.DisabledProviders.Length == 0 ? null : string.Join(',', wanted.DisabledProviders),
                _ => null
            });
        }
        catch (InvalidOperationException) { return (400, null); }

        var before = Snapshot(current);
        if (before.Revision != request.ExpectedRevision) return (409, null);
        var after = Snapshot(next);
        var changes = new List<string>();
        if (before.AdmissionEnabled != after.AdmissionEnabled) changes.Add("admissionEnabled");
        if (before.DispatchEnabled != after.DispatchEnabled) changes.Add("dispatchEnabled");
        if (before.PublicationEnabled != after.PublicationEnabled) changes.Add("publicationEnabled");
        if (!before.DisabledProviders.SequenceEqual(after.DisabledProviders)) changes.Add("disabledProviders");
        return (200, new(1, "deployment", before, after, changes, changes.Count > 0));
    }
}
