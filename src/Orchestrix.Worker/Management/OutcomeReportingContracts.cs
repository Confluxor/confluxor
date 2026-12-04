using System.Collections.Immutable;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

public sealed record ReportingOutcomeRequest(Guid Operation, long ExpectedRevision, Guid Run,
    string? CandidateDigest, string? ReportDigest, OutcomeDisposition Disposition, Guid? Supersedes = null, bool MaterialRework = false);
public sealed record ReportingSignalRequest(Guid Operation, long ExpectedRevision, Guid Run,
    OutcomeSignalKind Kind, Guid? Supersedes = null, OutcomeIntake? Intake = null,
    OutcomeClarification? Clarification = null, OutcomeFollowUp? FollowUp = null);
public sealed record ReportingEvidence(OutcomeSignal Signal, Guid Run, string TaskRevision,
    string? CandidateDigest, string? ReportDigest);
public sealed record ReportingRelease(int PolicyVersion, string Fingerprint,
    ImmutableDictionary<Guid,string> People, OutcomeReport Report, bool Suppressed = false);
public sealed record ReportingResponse(string State, string Scope, Guid? Subject, Guid? ReleaseId,
    OutcomeReport? Report, string Notice, string Audience, int RetentionDays);
public sealed record ReportingRun(Guid Run, string TaskRevision, string Mode, string? CandidateDigest, string? ReportDigest);
public sealed record ReportingOutcome(Guid Operation, Guid Run, string TaskRevision, string? CandidateDigest,
    string? ReportDigest, string Disposition, Guid? Supersedes, int Submission, bool MaterialRework);
public sealed record ReportingTaskResponse(long Revision, ImmutableArray<ReportingOutcome> Outcomes, ImmutableArray<ReportingRun> Runs);
public sealed record ReportingWriteResponse(string Status, long Revision);
