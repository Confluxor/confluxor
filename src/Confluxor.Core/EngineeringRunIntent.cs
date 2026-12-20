using System.Text;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public sealed record EngineeringProfilePolicy(EngineeringProfileBinding Binding, Guid Repository, string SourceKind,
    string SourcePolicy, string ExecutionPolicy, WorkSourceKey? WorkSource,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EngineeringImportedTaskPin? ImportedTask = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BuildExecutionPolicy? BuildPolicy { get; init; }

    public bool AllowsIntent(WorkflowMode mode, Guid? task, string? revision) => ImportedTask is null ||
        mode == WorkflowMode.Build && task == ImportedTask.Task &&
        StringComparer.Ordinal.Equals(revision, ImportedTask.Revision);
}

public sealed record EngineeringImportedTaskPin([property: JsonRequired] Guid Task, [property: JsonRequired] string Revision);

public sealed record EngineeringRunIntentRequest(Guid Operation, Guid Project, Guid Profile, long ProfileRevision,
    WorkflowMode Mode, Guid? ImportedTask, string? ExpectedTaskRevision, string? Prompt)
{
    public Guid? Supersedes { get; init; }

    public bool Valid =>
        (Supersedes is null || Supersedes != Guid.Empty && ImportedTask.HasValue && Mode == WorkflowMode.Build) &&
        Operation != Guid.Empty && Project != Guid.Empty && Profile != Guid.Empty && ProfileRevision > 0 &&
        Enum.IsDefined(Mode) &&
        (ImportedTask is null
            ? ExpectedTaskRevision is null && Prompt is { Length: > 0 and <= 8192 } && !string.IsNullOrWhiteSpace(Prompt) &&
                !Prompt.Contains('\0') && Encoding.UTF8.GetByteCount(Prompt) <= 8192
            : ImportedTask != Guid.Empty && Prompt is null && ExpectedTaskRevision is { Length: > 0 and <= 256 } &&
                !ExpectedTaskRevision.Any(char.IsControl));
}

/// <summary>A server-issued intake receipt awaiting source and effect authority. It has no scheduling or spending authority.</summary>
public sealed record EngineeringRunIntent(Guid Workspace, Guid Principal, Guid Operation, Guid Project, Guid Profile,
    long ProfileRevision, Guid Task, string TaskRevision, bool Imported, Guid Run, WorkflowMode Mode, EngineeringProfilePolicy Policy,
    string RequestDigest)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AcceptedTaskProjection? AcceptedProjection { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Supersedes { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TaskContentRevision { get; init; }

    public bool MatchesProfileTask() => Policy.AllowsIntent(Mode, Imported ? Task : null, TaskRevision);

    /// <summary>Compare sealed intent identity across authenticated local projection revisions.</summary>
    public bool MatchesAcceptedSource(EngineeringRunIntent original, EngineeringSourceBaseline source) =>
        (this with { AcceptedProjection = null }) == (original with { AcceptedProjection = null }) &&
        (AcceptedProjection is null && original.AcceptedProjection is null ||
            AcceptedProjection is { Valid: true } current &&
            original.AcceptedProjection is { Valid: true } previous &&
            current.SourceDigest == source.Digest && previous.SourceDigest == source.Digest &&
            current.ProviderIssueRevision == previous.ProviderIssueRevision &&
            current.InstructionSha256 == previous.InstructionSha256);

    public StepInputAuthority DirectAuthority() =>
        new(new(Workspace.ToString("D"), Task.ToString("D"), TaskRevision), Principal, Principal, []);
}

/// <summary>Evidence for a fresh projection of the same input to a sealed personal Build.</summary>
public sealed record AcceptedTaskProjection(string CurrentTaskRevision, string ProviderIssueRevision,
    string InstructionSha256, string SourceDigest)
{
    public bool Valid => ValidRevision(CurrentTaskRevision) && ValidRevision(ProviderIssueRevision) &&
        ValidDigest(InstructionSha256) && ValidDigest(SourceDigest);

    private static bool ValidRevision(string? value) =>
        value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl);

    private static bool ValidDigest(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);

    public bool Matches(EngineeringRunIntent intent, BacklogItem item)
    {
        if (!Valid || intent is not { Imported: true, Mode: WorkflowMode.Build, Policy.SourceKind: "remote-git" } ||
            intent.Policy.ImportedTask != new EngineeringImportedTaskPin(intent.Task, intent.TaskRevision) ||
            CurrentTaskRevision == intent.TaskRevision || item.Id != intent.Task || item.Source != intent.Policy.WorkSource ||
            item.Revision != CurrentTaskRevision || item.Owner != intent.Principal || item.Delegate is not null ||
            item.Ownership != TaskOwnerState.Assigned || item.Availability != IssueAvailability.Visible ||
            item.Issue is not { Availability: IssueAvailability.Visible } issue || issue.Revision != ProviderIssueRevision)
            return false;
        var instruction = string.IsNullOrWhiteSpace(issue.Description) ? issue.Title : issue.Description;
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(instruction))) ==
            InstructionSha256;
    }
}

public sealed record EngineeringRunIntentResult(SchedulingStatus Status, EngineeringRunIntent? Intent = null)
{
    public SchedulingReason Reason { get; init; }
    public BuildReasonCode? BuildReason { get; init; }
}

public interface IEngineeringRunIntentStore : IWorkspaceResponseDelivery
{
    Task<bool> EngineeringRunIntentsAvailableAsync(CancellationToken token);

    Task<EngineeringRunIntentResult> CreateEngineeringRunIntentAsync(Guid workspace, Guid principal,
        EngineeringRunIntentRequest request, Func<EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy,
        Func<bool> currentAuthority, CancellationToken token);
}

/// <summary>Address of a verified immutable source artifact held outside the writable execution workspace.</summary>
public sealed record EngineeringSourceBaseline(Guid Workspace, Guid Run, Guid Repository, string SourcePolicy, string Digest)
{
    public bool Valid => Workspace != Guid.Empty && Run != Guid.Empty && Repository != Guid.Empty &&
        DigestFormat(SourcePolicy) && DigestFormat(Digest);

    private static bool DigestFormat(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
}

public sealed record EngineeringSourceAcquisition(EngineeringRunIntent Intent, EngineeringSourceBaseline? Baseline)
{
    public TimeSpan? CaptureTimeRemaining { get; init; }
    public DateTimeOffset? CaptureCloseBy { get; init; }
    [JsonIgnore]
    public BuildSourceInstruction? Instruction { get; init; }
}

public sealed record BuildSourceInstruction(string ContentRevision, string Text)
{
    [JsonIgnore]
    public bool Valid => ContentRevision is { Length: 64 } && ContentRevision.All(char.IsAsciiHexDigitLower) &&
        !string.IsNullOrWhiteSpace(Text) && !Text.Contains('\0') && Encoding.UTF8.GetByteCount(Text) <= 8192;
}

public interface IEngineeringRunSourceStore : IEngineeringRunIntentStore
{
    Task<bool> EngineeringSourceBaselinesAvailableAsync(CancellationToken token);
    Task<string?> ReadEngineeringIntentPromptAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source,
        CancellationToken token);

    Task<EngineeringSourceAcquisition?> ReadEngineeringSourceAcquisitionAsync(Guid workspace, Guid principal, Guid operation,
        Func<Guid, EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy, Func<bool> currentAuthority,
        CancellationToken token);

    Task<T?> WithEngineeringLocalDeliveryAuthorityAsync<T>(EngineeringRunIntent intent, EngineeringSourceBaseline baseline,
        Func<Guid, EngineeringProfileBinding, EngineeringProfilePolicy?> resolve, Func<bool> current,
        Func<CancellationToken, Task<T>> effect, CancellationToken token) where T : class;

    Task<EngineeringSourceBaseline?> SealEngineeringSourceAsync(EngineeringRunIntent intent, EngineeringSourceBaseline captured,
        Func<Guid, EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy, Func<bool> currentAuthority,
        CancellationToken token);
}
