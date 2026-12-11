using System.Collections.Immutable;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public enum EngineeringProjectVisibility { Personal, Shared }

public sealed record EngineeringProject(Guid Workspace, Guid Id, Guid Owner, string Name, EngineeringProjectVisibility Visibility)
{
    public static bool ValidName(string? value) =>
        value is { Length: > 0 and <= 120 } && value == value.Trim() &&
        !value.Any(char.IsControl);
}

public sealed record EngineeringProjectCreation(SchedulingStatus Status, EngineeringProject? Project = null);

/// <summary>Project metadata crosses the existing workspace membership and scheduling boundary.
/// Repository enrollment and access require their own authority.</summary>
public interface IEngineeringProjectStore
{
    Task<bool> EngineeringProjectsAvailableAsync(CancellationToken token);

    Task<EngineeringProjectCreation> CreateEngineeringProjectAsync(Guid workspace, Guid actor, Guid operation,
        string name, EngineeringProjectVisibility visibility, Func<bool> currentAuthority, CancellationToken token);

    Task<ImmutableArray<EngineeringProject>?> ReadEngineeringProjectsAsync(Guid workspace, Guid actor,
        Guid after, int limit, Func<bool> currentAuthority, CancellationToken token);
}
