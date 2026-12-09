using System.Collections.Immutable;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

/// <summary>Public stop configuration only; never reads credentials or grants runtime authority.</summary>
public sealed class ManagementOperationalConfiguration
{
    public bool AdmissionEnabled { get; }
    public bool DispatchEnabled { get; }
    public bool PublicationEnabled { get; }
    public ImmutableArray<string> DisabledProviders { get; }
    internal Guid? Deployment { get; }
    internal InstallationStopPolicy Values => new(AdmissionEnabled, DispatchEnabled, PublicationEnabled, DisabledProviders.ToArray());
    internal InstallationStopPolicy? ManagedBaseline { get; private init; }
    internal long LoadedVersion { get; private init; }

    internal async Task<ManagementOperationalConfiguration> AtStartup(string? ownership,
        IInstallationStopPolicyStore? store, CancellationToken token)
    {
        if (ownership is null or "deployment") return this;
        if (ownership != "managed" || store == null || Deployment is not { } deployment)
            throw new InvalidOperationException("Managed stop configuration requires an identified deployment and durable configuration storage.");
        var selected = (await store.ReadStopPolicyAsync(deployment, token)).Selected;
        var baseline = Values;
        var overlay = selected?.Value ?? baseline;
        // External settings always impose the outer envelope, even after an operator changes that
        // envelope between selection and a later restart. Live process stops remain monotonic.
        var effective = new InstallationStopPolicy(AdmissionEnabled && overlay.AdmissionEnabled,
            DispatchEnabled && overlay.DispatchEnabled, PublicationEnabled && overlay.PublicationEnabled,
            DisabledProviders.Union(overlay.DisabledProviders, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
        if (!effective.Valid) throw new InvalidDataException("Combined deployment and managed stops exceed the supported bound.");
        return new(effective.AdmissionEnabled, effective.DispatchEnabled, effective.PublicationEnabled,
            effective.DisabledProviders.ToImmutableArray(), deployment) { ManagedBaseline = baseline, LoadedVersion = selected?.Version ?? 0 };
    }

    private ManagementOperationalConfiguration(bool admission, bool dispatch, bool publication, ImmutableArray<string> providers, Guid? deployment)
    { AdmissionEnabled = admission; DispatchEnabled = dispatch; PublicationEnabled = publication; DisabledProviders = providers; Deployment = deployment; }

    public static ManagementOperationalConfiguration Read(Func<string, string?> environment)
    {
        bool Enabled(string name) => environment("ORCHESTRIX_MANAGEMENT_" + name) switch
        {
            null or "enabled" => true,
            "disabled" => false,
            _ => throw new InvalidOperationException("Unsupported management operational control.")
        };
        var admission = Enabled("ADMISSION");
        var dispatch = Enabled("DISPATCH");
        var publication = Enabled("PUBLICATION");
        var configured = environment("ORCHESTRIX_MANAGEMENT_DISABLED_PROVIDERS");
        var providers = configured is null ? [] : configured.Split(',').Select(value => value.Trim()).ToImmutableArray();
        if (configured?.Length > 4096 || providers.Length > 128 ||
            providers.Distinct(StringComparer.Ordinal).Count() != providers.Length ||
            providers.Any(provider => provider.Length is < 1 or > 128 ||
                !provider.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
            throw new InvalidOperationException("Invalid disabled provider identifiers.");
        var deployment = environment("ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID");
        if (deployment is null) return new(admission, dispatch, publication, providers, null);
        if (!Guid.TryParseExact(deployment, "D", out var identity) || identity == Guid.Empty)
            throw new InvalidOperationException("Invalid governance deployment identity.");
        return new(admission, dispatch, publication, providers, identity);
    }

    internal string PolicyDigest() => Values.Revision;

    public void Apply(EngineeringOperationalControls controls)
    {
        if (!AdmissionEnabled) controls.StopAdmission();
        if (!DispatchEnabled) controls.StopDispatch();
        if (!PublicationEnabled) controls.StopPublication();
        foreach (var provider in DisabledProviders) controls.DisableProvider(provider);
    }
}
