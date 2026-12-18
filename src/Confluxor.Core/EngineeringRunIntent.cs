using System.Text;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public sealed record EngineeringProfilePolicy(EngineeringProfileBinding Binding, Guid Repository, string SourceKind,
    string SourcePolicy, string ExecutionPolicy, WorkSourceKey? WorkSource,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EngineeringImportedTaskPin? ImportedTask = null)
{
    public bool AllowsIntent(WorkflowMode mode, Guid? task, string? revision) => ImportedTask is null ||
        mode == WorkflowMode.Build && task == ImportedTask.Task &&
        StringComparer.Ordinal.Equals(revision, ImportedTask.Revision);
}

public sealed record EngineeringImportedTaskPin([property: JsonRequired] Guid Task, [property: JsonRequired] string Revision);

public sealed record EngineeringRunIntentRequest(Guid Operation, Guid Project, Guid Profile, long ProfileRevision,
    WorkflowMode Mode, Guid? ImportedTask, string? ExpectedTaskRevision, string? Prompt)
{
    public bool Valid =>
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
    public bool MatchesProfileTask() => Policy.AllowsIntent(Mode, Imported ? Task : null, TaskRevision);

    public StepInputAuthority DirectAuthority() =>
        new(new(Workspace.ToString("D"), Task.ToString("D"), TaskRevision), Principal, Principal, []);
}

public sealed record EngineeringRunIntentResult(SchedulingStatus Status, EngineeringRunIntent? Intent = null);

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

public sealed record EngineeringSourceAcquisition(EngineeringRunIntent Intent, EngineeringSourceBaseline? Baseline);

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
