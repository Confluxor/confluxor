using System.Collections.Immutable;

namespace Orchestrator.Core;

/// <summary>Access required by a task or explicitly granted by its caller.</summary>
[Flags]
public enum ExecutionAccess
{
    None = 0,
    FilesystemRead = 1 << 0,
    FilesystemWrite = 1 << 1,
    Shell = 1 << 2,
    /// <summary>Task-initiated network access. Inference submission is authorised by the caller separately.</summary>
    Network = 1 << 3,
    Mcp = 1 << 4,
    WebSearch = 1 << 5,
    BrowserAutomation = 1 << 6,
    /// <summary>Onward disclosure by the task beyond the authorised inference submission.</summary>
    ExternalDataDisclosure = 1 << 7,
    ExternalSideEffects = 1 << 8
}

public sealed record McpToolIdentifier(string Server, string Tool);

/// <summary>
/// An optional workspace boundary and exact filesystem and MCP allowlists.
/// A workspace is a ceiling on exact paths. Membership alone grants no path access.
/// Path identifiers are compared lexically. Runtime containment requires preventive enforcement.
/// </summary>
public sealed record ExecutionAccessScope
{
    public ExecutionAccess Access { get; init; }
    public string? WorkspaceRoot { get; init; }
    public ImmutableArray<string> ReadPaths { get; init; } = [];
    public ImmutableArray<string> WritePaths { get; init; } = [];
    public ImmutableArray<string> McpServers { get; init; } = [];
    public ImmutableArray<McpToolIdentifier> McpTools { get; init; } = [];
}

public sealed record ProviderEnforcementRequirements
{
    public ExecutionSandbox? Sandbox { get; init; }
    public bool RequireToolActivityTelemetry { get; init; }
    public bool RequireStructuredOutput { get; init; }
    public ImmutableArray<ToolIsolationGuarantee> PreventiveIsolation { get; init; } = [];
}

/// <summary>The allowed run must be confined to the access this task requires.</summary>
public sealed record TaskExecutionRequirements(ExecutionMode Mode)
{
    public ExecutionAccessScope RequiredAccess { get; init; } = new();
    public ProviderEnforcementRequirements Enforcement { get; init; } = new();
    public bool RequiresHumanApproval { get; init; }
}

/// <summary>Supplied by the trusted caller for this evaluation.</summary>
public sealed record ExecutionAuthorisation
{
    public ImmutableArray<ExecutionMode> AllowedModes { get; init; } = [];
    public ExecutionAccessScope GrantedAccess { get; init; } = new();
    public bool RequiresHumanApproval { get; init; }
    public bool HumanApprovalGranted { get; init; }
}

public enum ExecutionPolicyOutcome
{
    Allowed = 0,
    Denied = 1,
    ApprovalRequired = 2
}

public enum ExecutionPolicyReasonCode
{
    Compatible = 0,
    ProviderNotRegistered = 1,
    ProviderDisabled = 2,
    InvalidRequirements = 3,
    InvalidAuthorisation = 4,
    ModeNotAuthorised = 5,
    AccessNotAuthorised = 6,
    PathNotAuthorised = 7,
    WorkspaceBoundaryViolation = 8,
    McpTargetNotAuthorised = 9,
    CapabilityUnknown = 10,
    CapabilityUnsupported = 11,
    CapabilityUnverified = 12,
    HumanApprovalMissing = 13
}

public enum ExecutionPolicyCapability
{
    ExecutionMode,
    Access,
    Sandbox,
    ToolActivityTelemetry,
    StructuredOutput,
    PreventiveIsolation
}

public sealed record ExecutionPolicyReason(ExecutionPolicyReasonCode Code, string Message)
{
    public ExecutionAccess Access { get; init; }
    public ExecutionPolicyCapability? Capability { get; init; }
    public ToolIsolationGuarantee? Isolation { get; init; }
}

public sealed record ExecutionPolicyResult(
    ExecutionPolicyOutcome Outcome,
    ExecutionPolicyReason Reason,
    ExecutionAccessScope? EffectiveAccess = null);
