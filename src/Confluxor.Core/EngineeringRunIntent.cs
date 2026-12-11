using System.Text;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public sealed record EngineeringProfilePolicy(EngineeringProfileBinding Binding, Guid Repository, string SourceKind,
    string SourcePolicy, string ExecutionPolicy, WorkSourceKey? WorkSource);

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
    string RequestDigest);

public sealed record EngineeringRunIntentResult(SchedulingStatus Status, EngineeringRunIntent? Intent = null);

public interface IEngineeringRunIntentStore : IWorkspaceResponseDelivery
{
    Task<bool> EngineeringRunIntentsAvailableAsync(CancellationToken token);

    Task<EngineeringRunIntentResult> CreateEngineeringRunIntentAsync(Guid workspace, Guid principal,
        EngineeringRunIntentRequest request, Func<EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy,
        Func<bool> currentAuthority, CancellationToken token);
}
