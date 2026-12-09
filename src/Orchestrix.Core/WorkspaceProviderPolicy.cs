using System.Collections.Immutable;

namespace Orchestrix.Core.Scheduling;

/// <summary>A workspace can intersect its allowed providers with installation routing authority.</summary>
public sealed record WorkspaceProviderPolicy(Guid Workspace, long Revision, Guid Operation,
    ImmutableArray<string> AllowedProviderRefs, string InstallationRevision)
{
    public static bool ValidProvider(string? value) => value is { Length: > 0 and <= 128 } &&
        char.IsAsciiLetterOrDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '/');

    public static bool ValidProviders(ImmutableArray<string> providers) => !providers.IsDefault &&
        providers.Length <= 64 && providers.All(ValidProvider) &&
        providers.Distinct(StringComparer.Ordinal).Count() == providers.Length;

    public static bool ValidRevision(string? revision) => revision is { Length: 64 } &&
        revision.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public bool Valid => Workspace != Guid.Empty && Revision > 0 && Operation != Guid.Empty &&
        ValidProviders(AllowedProviderRefs) && ValidRevision(InstallationRevision);
}

public sealed record WorkspaceProviderChange(Guid Operation, long ExpectedRevision, string ExpectedInstallationRevision,
    ImmutableArray<string> AllowedProviderRefs);

public sealed record WorkspaceProviderPolicyResult(int Status, WorkspaceProviderPolicy? Policy = null);

public interface IWorkspaceProviderPolicies
{
    Task<WorkspaceProviderPolicyResult> ReadWorkspaceProviderPolicyAsync(Guid workspace, Guid actor, Func<bool> current,
        CancellationToken token);
    Task<WorkspaceProviderPolicyResult> SetWorkspaceProviderPolicyAsync(Guid workspace, Guid actor, Guid deployment,
        string grantRevision, string installationRevision, ImmutableArray<string> installationProviders,
        WorkspaceProviderChange change, Func<bool> current, CancellationToken token);
}

public sealed partial class SchedulingTransaction
{
    private readonly ImmutableDictionary<Guid, WorkspaceProviderPolicy> providerPolicies;

    internal bool ProviderPolicyAllows(ScheduledWork work, ScheduledStepInputs inputs) =>
        !TryWorkspace(inputs.Authority.Scope.Workspace, out var workspace) ||
        !providerPolicies.TryGetValue(workspace, out var policy) ||
        policy.AllowedProviderRefs.Contains(work.ProviderId, StringComparer.Ordinal);

    private bool ProviderPolicyAllows(ScheduledJob job) =>
        !job.Governed || clarifications.LastOrDefault(item => item.JobId == job.Work.Id) is { } checkpoint &&
        ProviderPolicyAllows(job.Work, checkpoint.Inputs);
}
