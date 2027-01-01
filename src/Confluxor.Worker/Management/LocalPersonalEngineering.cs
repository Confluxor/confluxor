using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Management;

internal sealed record LocalPersonalEngineering(string CatalogDigest, bool AllowLocalApply, string? GatewayTrustKeyDigest, bool Managed, bool PreSubmit)
{
    internal static LocalPersonalEngineering? Read(bool native, string? diagnostics, Func<string, string?> environment,
        ManagementOperationalConfiguration controls, string? projectsMode, bool profilePolicies, string? catalog)
    {
        string? Setting(string name) => environment("CONFLUXOR_MANAGEMENT_" + name);
        var mode = Setting("LOCAL_ENGINEERING");
        var catalogDigest = Setting("LOCAL_ENGINEERING_CATALOG_SHA256");
        var localApply = Setting("LOCAL_ENGINEERING_APPLY");
        var managed = Setting("LOCAL_ENGINEERING_MANAGED");
        var preSubmit = Setting("LOCAL_ENGINEERING_PRE_SUBMIT");
        var qualification = Setting("LOCAL_QUALIFICATION_FILE");
        var qualificationPin = Setting("LOCAL_QUALIFICATION_SHA256");
        if ((qualification is null) != (qualificationPin is null) ||
            qualification is not null && (preSubmit != "enabled" || !native ||
                !Path.IsPathFullyQualified(qualification) || !EngineeringGenerationInventory.Digest(qualificationPin)))
            throw new InvalidOperationException("Personal qualification requires a closed native profile and a pinned operation.");
        var managedSettings = Setting("ENGINEERING_GENERATIONS_FILE") is not null ||
            Setting("GITHUB_PUBLICATION_FILE") is not null || Setting("REMOTE_SOURCE_POLICY_DIR") is not null ||
            Setting("WORK_SOURCES") is not null || Setting("WORK_SOURCE_CREDENTIAL_DIRECTORY") is not null;
        var gatewayKeyDigest = Setting("LOCAL_ENGINEERING_GATEWAY_KEY_SHA256");
        var gatewayKey = environment("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY");
        if (diagnostics is not null && (diagnostics != "enabled" || !native ||
            !controls.AdmissionEnabled || !controls.DispatchEnabled))
            throw new InvalidOperationException("The diagnostic queue requires explicit native personal admission and dispatch.");

        if (mode is null)
        {
            if (catalogDigest is not null || localApply is not null || gatewayKeyDigest is not null || managed is not null || preSubmit is not null ||
                native && (controls.PublicationEnabled || diagnostics is null && (controls.AdmissionEnabled || controls.DispatchEnabled) ||
                    diagnostics is not null && (catalog is not null || Setting("WORK_SOURCES") is not null)))
                throw new InvalidOperationException("Native personal setup requires explicit engineering or diagnostic configuration for effects.");
            return null;
        }

        if (mode != "enabled" || !native || diagnostics is not null || managed is not (null or "enabled") ||
            projectsMode != "personal-and-shared" || !profilePolicies || catalog is null ||
            catalogDigest is null || !EngineeringGenerationInventory.Digest(catalogDigest) ||
            localApply is not (null or "enabled") ||
            (gatewayKey is null) != (gatewayKeyDigest is null) ||
            gatewayKeyDigest is not null && !EngineeringGenerationInventory.Digest(gatewayKeyDigest) ||
            managed is null && (managedSettings || controls.PublicationEnabled) ||
            managed is not null && (Setting("INSTALLATION_GRANTS_FILE") is null ||
                controls.PublicationEnabled && Setting("GITHUB_PUBLICATION_FILE") is null) ||
            Setting("GITHUB_TRIGGER_FILE") is not null)
            throw new InvalidOperationException("Native engineering requires an explicit pinned personal catalog and local effect policy.");

        if (preSubmit is not null && (preSubmit != "enabled" || !OperatingSystem.IsMacOS() || managed != "enabled" ||
            controls.AdmissionEnabled || controls.DispatchEnabled || controls.PublicationEnabled || localApply is not null ||
            Setting("LOCAL_BUILD_FILE") is not null || Setting("LOCAL_BUILD_SHA256") is not null ||
            Setting("LOCAL_SOURCE_POLICY_DIR") is not null || Setting("LOCAL_SOURCE_ARTIFACT_DIR") is null ||
            Setting("REMOTE_SOURCE_POLICY_DIR") is null || Setting("GITHUB_PUBLICATION_FILE") is null ||
            (Setting("LOCAL_PERSONAL_CATALOGUE_DIRECTORY") is null) == (Setting("LOCAL_PERSONAL_SENDER_ROUTE_FILE") is null) ||
            qualification is not null && Setting("LOCAL_PERSONAL_SENDER_ROUTE_FILE") is not null ||
            Setting("LOCAL_PROVISIONING_FILE") is null))
            throw new InvalidOperationException("Personal pre-submit requires closed effects and pinned source, receiver, publisher and provisioning.");

        return new(catalogDigest, localApply == "enabled", gatewayKeyDigest, managed is not null, preSubmit is not null);
    }
}
