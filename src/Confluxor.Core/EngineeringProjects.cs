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

public sealed record EngineeringProjectMember(Guid Principal, long Revision, bool Active);
public sealed record EngineeringProjectMemberChange(SchedulingStatus Status, EngineeringProjectMember? Member = null);

public sealed record EngineeringProfileBinding(Guid Policy, string Revision)
{
    public bool Valid => Policy != Guid.Empty && Revision is { Length: 64 } &&
        Revision.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

public sealed record EngineeringCodeProfile(Guid Id, long Revision, string Name, EngineeringProfileBinding Binding);
public sealed record EngineeringCodeProfileChange(SchedulingStatus Status, EngineeringCodeProfile? Profile = null);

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

    Task<ImmutableArray<EngineeringProjectMember>?> ListEngineeringProjectMembersAsync(Guid workspace, Guid project,
        Guid actor, Guid after, int limit, Func<bool> currentAuthority, CancellationToken token);

    Task<EngineeringProjectMemberChange> ChangeEngineeringProjectMemberAsync(Guid workspace, Guid project, Guid actor,
        Guid member, Guid operation, long expectedRevision, bool active, Func<bool> currentAuthority, CancellationToken token);

    Task<ImmutableArray<EngineeringCodeProfile>?> ListEngineeringCodeProfilesAsync(Guid workspace, Guid project,
        Guid actor, Guid after, int limit, Func<bool> currentAuthority, CancellationToken token);

    Task<EngineeringCodeProfileChange> SaveEngineeringCodeProfileAsync(Guid workspace, Guid project, Guid actor,
        Guid? profile, Guid operation, long expectedRevision, string name, EngineeringProfileBinding binding,
        bool canAdministerShared, Func<bool> currentAuthority, CancellationToken token);
}
