using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Management;

internal sealed record LocalPersonalEngineering(string CatalogDigest, bool AllowLocalApply, string? GatewayTrustKeyDigest)
{
    internal static LocalPersonalEngineering? Read(bool native, string? diagnostics, Func<string, string?> environment,
        ManagementOperationalConfiguration controls, string? projectsMode, bool profilePolicies, string? catalog)
    {
        string? Setting(string name) => environment("CONFLUXOR_MANAGEMENT_" + name);
        var mode = Setting("LOCAL_ENGINEERING");
        var catalogDigest = Setting("LOCAL_ENGINEERING_CATALOG_SHA256");
        var localApply = Setting("LOCAL_ENGINEERING_APPLY");
        var gatewayKeyDigest = Setting("LOCAL_ENGINEERING_GATEWAY_KEY_SHA256");
        var gatewayKey = environment("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY");
        if (diagnostics is not null && (diagnostics != "enabled" || !native ||
            !controls.AdmissionEnabled || !controls.DispatchEnabled))
            throw new InvalidOperationException("The diagnostic queue requires explicit native personal admission and dispatch.");

        if (mode is null)
        {
            if (catalogDigest is not null || localApply is not null || gatewayKeyDigest is not null ||
                native && (controls.PublicationEnabled || diagnostics is null && (controls.AdmissionEnabled || controls.DispatchEnabled) ||
                    diagnostics is not null && (catalog is not null || Setting("WORK_SOURCES") is not null)))
                throw new InvalidOperationException("Native personal setup requires explicit engineering or diagnostic configuration for effects.");
            return null;
        }

        if (mode != "enabled" || !native || diagnostics is not null || controls.PublicationEnabled ||
            projectsMode != "personal-and-shared" || !profilePolicies || catalog is null ||
            catalogDigest is null || !EngineeringGenerationInventory.Digest(catalogDigest) ||
            localApply is not (null or "enabled") ||
            (gatewayKey is null) != (gatewayKeyDigest is null) ||
            gatewayKeyDigest is not null && !EngineeringGenerationInventory.Digest(gatewayKeyDigest) ||
            Setting("ENGINEERING_GENERATIONS_FILE") is not null || Setting("GITHUB_PUBLICATION_FILE") is not null ||
            Setting("GITHUB_TRIGGER_FILE") is not null || Setting("REMOTE_SOURCE_POLICY_DIR") is not null ||
            Setting("WORK_SOURCES") is not null)
            throw new InvalidOperationException("Native engineering requires an explicit pinned personal catalog and local effect policy.");

        return new(catalogDigest, localApply == "enabled", gatewayKeyDigest);
    }
}
