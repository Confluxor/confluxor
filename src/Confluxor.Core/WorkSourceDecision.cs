using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Observability;

namespace Confluxor.Core.Scheduling;

public sealed record WorkSourceDecision(WorkSourceKey Key, Guid Actor, long Version, Guid Request, string Binding,
    bool Reconcile, DateTimeOffset RequestedAt, DateTimeOffset? Since)
{
    /// <summary>Limits the decision to one issue behind the actor's own task. It never authorizes an import.</summary>
    public IssueRead? Issue { get; init; }

    public static TimeSpan InvocationWindow { get; } = TimeSpan.FromSeconds(2);

    public SchedulingStatus Admit(SchedulingTransaction tx, bool authorized)
    {
        if (!authorized || Issue is not null || tx.ReadWorkSource(Key, Actor) is not { } current) return SchedulingStatus.Denied;
        return current.Version == Version ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }

    public SchedulingStatus Import(SchedulingTransaction tx, bool authorized, WorkSourcePage page)
    {
        var admission = Admit(tx, authorized);
        if (admission != SchedulingStatus.Applied) return admission;
        var status = tx.ApplyWorkSourcePage(Key, Actor, Version, page, RequestedAt, Since);
        // An invalid observation must invalidate the apparently actionable local projection.
        return status == SchedulingStatus.Denied
            ? tx.ApplyWorkSourcePage(Key, Actor, Version, new([], Availability: IssueAvailability.Inaccessible), RequestedAt, Since)
            : status;
    }

    public OperationalEvent Evidence(GovernanceOutcome outcome, SchedulingStatus? status, DateTimeOffset now)
    {
        var target = FormattableString.Invariant($"source-read/v1/{Key.Workspace:N}/{Key.Connection:N}/{Version}/{Reconcile}/{Since?.UtcTicks}/{Key.Container}");
        if (Issue is not null)
            target = FormattableString.Invariant($"source-issue-read/v1/{Key.Workspace:N}/{Key.Connection:N}/{Version}/{Issue.Task:N}/{Issue.Id}/{Key.Container}");
        return new OperationalEvent(0, 1, "source-authority", Key.Workspace, null, null, null, null, null,
            Key.Connection, Version, null, (int?)status, now, default, null, null)
        {
            Governance = new(GovernanceRule.SourceAuthority, outcome, Request, Actor, Seal(target), Seal(Binding))
            { Workspace = Key.Workspace }
        };
    }

    private static string Seal(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

public interface IWorkSourceDecisionStore : IScopedGovernanceJournal
{
    Task<WorkSourceCheckpoint?> ReadWorkSourceCheckpointAsync(WorkSourceKey key, Guid actor, string binding, CancellationToken token);
    Task<SchedulingStatus> DecideWorkSourceAsync(WorkSourceDecision decision, WorkSourcePage? page,
        Func<bool> authorized, CancellationToken token);
}

public sealed record IssueRead(Guid Task, string Id, Workflows.EngineeringRunIntent? Intent);

/// <summary>The synced copy of an imported task. The issue is null when the requester may not act on it now.</summary>
public sealed record ImportedIssue(WorkSourceKey Source, WorkSourceCheckpoint Checkpoint, SourceIssue? Issue);

public interface IImportedIssueReader
{
    /// <summary>Returns null for a task that no work source imported.</summary>
    Task<ImportedIssue?> ReadImportedIssueAsync(Guid workspace, Guid task, Guid requester,
        Workflows.EngineeringRunIntent? intent, CancellationToken token);
}

/// <summary>Launches one source transport request against current source and administrator authority.
/// The callback returns the in-flight operation. The storage fence does not wait for remote I/O.</summary>
public interface IWorkSourceInvocationStorage
{
    Task<Task<T>?> BeginWorkSourceInvocationAsync<T>(WorkSourceDecision decision, WorkSourceCheckpoint expected,
        Func<bool> current, Func<CancellationToken, Task<T>> launch, CancellationToken token);

    /// <summary>Runs one synchronous, nonblocking physical write while the scheduler fence is held.</summary>
    Task<bool> WriteWorkSourceInvocationAsync(WorkSourceDecision decision, WorkSourceCheckpoint expected,
        Func<bool> current, Action<CancellationToken> write, CancellationToken token);
}
