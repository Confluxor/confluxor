using System.Text;
using System.Text.Json;
using Orchestrix.Core;

namespace Orchestrix.Worker.Management;

internal static class ModelDiscoveryEnrollment
{
    internal sealed record Observation(InstallationManagementApi.DiscoveredModels Page, string Source, DateTimeOffset ObservedAtUtc,
        DateTimeOffset? ExpiresAtUtc, Guid? SourceRevision, Func<bool> Current)
    {
        internal InstallationManagementApi.VersionedDiscovery Receipt(Guid deployment)
        {
            var projection = JsonSerializer.SerializeToUtf8Bytes(Page, InstallationManagementApi.Wire.Default.DiscoveredModels);
            var pageDigest = PinnedProviderEvidence.Digest(projection);
            var receipt = PinnedProviderEvidence.Digest(Encoding.UTF8.GetBytes(FormattableString.Invariant(
                $"model-discovery-v1\n{deployment:D}\n{Source}\n{SourceRevision:D}\n{ObservedAtUtc:O}\n{ExpiresAtUtc:O}\n{pageDigest}")));
            return new(1, Page.Provider, Page.Models, Page.HasMore, Source, ObservedAtUtc, ExpiresAtUtc, SourceRevision, pageDigest, receipt);
        }
    }

    internal static bool ProviderId(string? id) => id is { Length: >= 1 and <= 80 } &&
        char.IsAsciiLetterOrDigit(id[0]) && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    internal static HashSet<string> Read(string? configured)
    {
        if (configured is null) return new(StringComparer.Ordinal);
        if (configured.Length > 2048) throw new InvalidDataException("Invalid model discovery enrollment.");
        var ids = configured.Split(',');
        if (ids.Length > 32 || ids.Any(id => !ProviderId(id)) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            throw new InvalidDataException("Invalid model discovery enrollment.");
        return ids.ToHashSet(StringComparer.Ordinal);
    }

    internal static InstallationManagementApi.DiscoveredModels PublicPage(string provider, PublicModelPage page)
    {
        static bool Valid(string? value) => value is { Length: >= 1 and <= 128 } && char.IsAsciiLetterOrDigit(value[0]) &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '/' or '.' or '-' or '_');
        if (page?.Models is not { Count: <= 64 } models)
            throw new InvalidDataException("Invalid model discovery page.");
        var visible = models.ToArray();
        if (visible.Length > 64 || visible.Any(m => m is null || !Valid(m.Id) || !Valid(m.Model)) ||
            visible.DistinctBy(m => m.Id, StringComparer.Ordinal).Count() != visible.Length)
            throw new InvalidDataException("Invalid public model identifiers.");
        return new(provider, visible, page.HasMore);
    }
}
