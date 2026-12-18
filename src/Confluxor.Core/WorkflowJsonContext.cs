using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Confluxor.Core.Workflows;

// Declaration order is part of the existing v1 digest representation.
internal sealed record DraftManifestV1(int Version, string Action, Guid Workspace, Guid Task, Guid Run,
    Guid Reviewer, string TaskRevision, string RepositoryKey, string RepositoryId, string Repository,
    string TargetBranch, string BaseCommit, string CandidateCommit, string DiffDigest, string ReportDigest,
    string PolicyDigest, string AcceptedEvidence, ImmutableArray<string> RequiredChecks)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CandidateTree { get; init; }
}
internal sealed record DraftReportV1(ImmutableArray<string> ChangedFiles,
    ImmutableArray<EngineeringCheckEvidence> Checks, ImmutableArray<string> OutstandingRisks);
internal sealed record WorkflowActionV1(WorkflowMode Mode, string Provider, ExecutionMode ExecutionMode,
    int OutputTokens, bool Edits, bool Publishes, string? BuildInputDigest, IEnumerable<string> Repositories,
    IEnumerable<ManagedToolGrant> Tools, IEnumerable<string> Checks, IEnumerable<string> Egress);
internal sealed record WorkflowPolicyV1(int Version, int FormatVersion, string DefinitionRevision, string Step,
    WorkflowMode Mode, IEnumerable<string> Repositories, IEnumerable<ManagedToolGrant> Tools,
    IEnumerable<string> InferenceRecipients, IEnumerable<ToolIsolationGuarantee> Isolation, IEnumerable<string> Egress,
    int MaximumOutputTokens, decimal MaximumAllowanceUsd, IEnumerable<string> Checks, WorkflowActionV1 Action);

[JsonSerializable(typeof(DraftManifestV1))]
[JsonSerializable(typeof(DraftReportV1))]
[JsonSerializable(typeof(WorkflowPolicyV1))]
internal partial class WorkflowJsonContext : JsonSerializerContext;
