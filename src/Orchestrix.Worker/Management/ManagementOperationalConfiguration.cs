using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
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

    internal string PolicyDigest() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join('\n', "orchestrix-management-controls-v1", AdmissionEnabled.ToString(), DispatchEnabled.ToString(),
            PublicationEnabled.ToString(), string.Join(',', DisabledProviders.Order(StringComparer.Ordinal))))));

    public void Apply(EngineeringOperationalControls controls)
    {
        if (!AdmissionEnabled) controls.StopAdmission();
        if (!DispatchEnabled) controls.StopDispatch();
        if (!PublicationEnabled) controls.StopPublication();
        foreach (var provider in DisabledProviders) controls.DisableProvider(provider);
    }
}
