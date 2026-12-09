using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Observability;

public sealed record PersonalRunCase(Guid Job, Guid Dispatch, long Version, SchedulingReason Reason, DateTimeOffset OpenedAtUtc);
public sealed record PersonalRunCases(OperationalRunTarget Target, IReadOnlyList<PersonalRunCase> Rows, DateTimeOffset Watermark);
public interface IPersonalRunCaseReader : IPersonalGovernanceReader
{
    Task<PersonalRunCases?> ReadPersonalRunCasesAsync(Guid workspace, Guid actor, Guid task, Guid run, CancellationToken token);
}
