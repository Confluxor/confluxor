using System.Collections.Immutable;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Observability;

public enum ReportingEntryKind { Signal, Release, Redaction, AccessAudit }
public enum ReportingMutationKind { Confirmation = 1, Annotation, Redaction }
public enum ReportingWriteStatus { Applied, AlreadyApplied, Conflict, Denied }
/// <summary>Versioned metadata journal. Payloads are validated by the reporting service, never provider payloads.</summary>
public sealed record ReportingEntry(Guid Workspace, Guid EventId, ReportingEntryKind Kind, Guid LogicalId,
    long Revision, DateTimeOffset RecordedAt, string PayloadJson);
public interface IReportingEvidenceStore
{
    Task<ImmutableArray<ReportingEntry>> ReadReportingAsync(Guid workspace, CancellationToken token);
    /// <summary>Authorization is evaluated against a current scheduling snapshot under the scheduling write lock.
    /// The callback must be pure. Replay still requires current authority.</summary>
    Task<ReportingWriteStatus> AppendReportingAsync(ReportingEntry entry, long expectedRevision,
        Func<SchedulingTransaction, bool> authorize, CancellationToken token);
    /// <summary>Deletes only optional reporting metadata, never source execution or accounting history.</summary>
    Task<int> PruneReportingAsync(Guid workspace, DateTimeOffset beforeUtc, CancellationToken token);
}

/// <summary>Publish one immutable aggregate only while its observed source and retention window still hold.</summary>
public interface IReportingReleaseStorage
{
    Task<ReportingWriteStatus> AppendSelectedReleaseAsync(ReportingEntry entry, long expectedRevision,
        WorkspaceProjection.OutcomeReport selected, Func<SchedulingTransaction, bool> authorize, CancellationToken token);
}
