namespace Orchestrix.Core;

/// <summary>Evaluates static policy eligibility without acquiring a provider.</summary>
public static class ExecutionPolicy
{
    internal const ExecutionAccess ToolAccess = ExecutionAccess.FilesystemRead | ExecutionAccess.FilesystemWrite
        | ExecutionAccess.Shell | ExecutionAccess.Network | ExecutionAccess.Mcp | ExecutionAccess.WebSearch
        | ExecutionAccess.BrowserAutomation;
    private const ExecutionAccess ExternalToolAccess =
        ExecutionAccess.Mcp | ExecutionAccess.WebSearch | ExecutionAccess.BrowserAutomation;

    // Order is part of decision precedence. Each row is an independent restriction.
    private static readonly (ExecutionAccess Access, ToolIsolationGuarantee Block,
        ToolIsolationGuarantee? Scope)[] Controls =
    [
        (ExecutionAccess.FilesystemRead, ToolIsolationGuarantee.BlocksFilesystemRead,
            ToolIsolationGuarantee.RestrictsFilesystemReadPaths),
        (ExecutionAccess.FilesystemWrite, ToolIsolationGuarantee.BlocksFilesystemWrite,
            ToolIsolationGuarantee.RestrictsFilesystemWritePaths),
        (ExecutionAccess.Shell, ToolIsolationGuarantee.BlocksShellExecution, null),
        (ExecutionAccess.Network, ToolIsolationGuarantee.BlocksNetworkAccess, null),
        (ExecutionAccess.Mcp, ToolIsolationGuarantee.BlocksMcpAccess, ToolIsolationGuarantee.RestrictsMcpAllowlist),
        (ExecutionAccess.WebSearch, ToolIsolationGuarantee.BlocksWebSearch, null),
        (ExecutionAccess.BrowserAutomation, ToolIsolationGuarantee.BlocksBrowserAutomation, null),
        (ExecutionAccess.ExternalDataDisclosure, ToolIsolationGuarantee.BlocksExternalDataDisclosure, null),
        (ExecutionAccess.ExternalSideEffects, ToolIsolationGuarantee.BlocksExternalSideEffects, null)
    ];

    /// <summary>
    /// Use a registration from the provider registry snapshot, or null for an unregistered provider.
    /// Requirements and authorisation are supplied by trusted composition code.
    /// </summary>
    public static ExecutionPolicyResult Evaluate(ProviderRegistration? provider, TaskExecutionRequirements task,
        ExecutionAuthorisation authorisation)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(authorisation);

        if (provider is null)
            return Deny(ExecutionPolicyReasonCode.ProviderNotRegistered, "The provider is unregistered.");
        if (!provider.Enabled)
            return Deny(ExecutionPolicyReasonCode.ProviderDisabled, "The provider is disabled.");

        var requested = task.RequiredAccess;
        var granted = authorisation.GrantedAccess;
        var enforcement = task.Enforcement;
        if (!ValidTask(task))
            return Deny(ExecutionPolicyReasonCode.InvalidRequirements, "The task requirements are invalid.");
        if (!ValidScope(granted) || authorisation.AllowedModes.IsDefault ||
            !authorisation.AllowedModes.All(Enum.IsDefined))
            return Deny(ExecutionPolicyReasonCode.InvalidAuthorisation, "The caller authorisation is invalid.");
        var workspace = requested.WorkspaceRoot ?? granted.WorkspaceRoot;
        if (workspace is null &&
            enforcement.PreventiveIsolation.Contains(ToolIsolationGuarantee.RestrictsWorkspaceBoundary))
            return Deny(ExecutionPolicyReasonCode.InvalidRequirements, "The requested workspace boundary requires a root.");
        if (!authorisation.AllowedModes.Contains(task.Mode))
            return Deny(ExecutionPolicyReasonCode.ModeNotAuthorised, "The caller has not authorised this execution mode.");

        var scopeDenial = CheckAuthorisation(requested, granted, workspace);
        if (scopeDenial is not null)
            return new(ExecutionPolicyOutcome.Denied, scopeDenial);

        var effective = requested with { WorkspaceRoot = workspace };
        var denial = CheckCapabilities(provider.Capabilities, task.Mode, effective, enforcement);
        if (denial is not null)
            return new(ExecutionPolicyOutcome.Denied, denial);

        if ((task.RequiresHumanApproval || authorisation.RequiresHumanApproval ||
            Has(requested.Access, ExecutionAccess.ExternalSideEffects)) && !authorisation.HumanApprovalGranted)
            return new(ExecutionPolicyOutcome.ApprovalRequired,
                new(ExecutionPolicyReasonCode.HumanApprovalMissing, "This execution requires explicit human approval."));

        return new(ExecutionPolicyOutcome.Allowed,
            new(ExecutionPolicyReasonCode.Compatible, "The execution meets the static policy requirements."), effective);
    }

    private static ExecutionPolicyReason? CheckAuthorisation(
        ExecutionAccessScope requested, ExecutionAccessScope granted, string? workspace)
    {
        foreach (var (access, _, _) in Controls)
        {
            if (Has(requested.Access, access) && !Has(granted.Access, access))
                return new(ExecutionPolicyReasonCode.AccessNotAuthorised, "The caller has not authorised required access.")
                    { Access = access };
        }

        if (workspace is not null &&
            ((granted.WorkspaceRoot is not null && !Within(workspace, granted.WorkspaceRoot)) ||
            !requested.ReadPaths.Concat(requested.WritePaths).All(path => Within(path, workspace))))
            return new(ExecutionPolicyReasonCode.WorkspaceBoundaryViolation,
                "The required workspace or path exceeds the authorised workspace boundary.");

        if (!requested.ReadPaths.All(path => granted.ReadPaths.Contains(path, StringComparer.Ordinal)))
            return new(ExecutionPolicyReasonCode.PathNotAuthorised, "A required read path is outside the allowlist.")
                { Access = ExecutionAccess.FilesystemRead };
        if (!requested.WritePaths.All(path => granted.WritePaths.Contains(path, StringComparer.Ordinal)))
            return new(ExecutionPolicyReasonCode.PathNotAuthorised, "A required write path is outside the allowlist.")
                { Access = ExecutionAccess.FilesystemWrite };
        if (!requested.McpServers.All(server => granted.McpServers.Contains(server, StringComparer.Ordinal)) ||
            !requested.McpTools.All(tool => granted.McpTools.Contains(tool)))
            return new(ExecutionPolicyReasonCode.McpTargetNotAuthorised, "A required MCP target is outside the allowlists.")
                { Access = ExecutionAccess.Mcp };

        return null;
    }

    private static ExecutionPolicyReason? CheckCapabilities(ProviderCapabilities capabilities, ExecutionMode mode,
        ExecutionAccessScope scope, ProviderEnforcementRequirements enforcement)
    {
        var reason = CheckMode(capabilities, mode);
        if (reason is not null)
            return reason;

        foreach (var (access, _, _) in Controls)
        {
            if (Has(scope.Access, access))
                reason = Require(capabilities.ExecutionAccessSupport.GetValueOrDefault(access),
                    ExecutionPolicyCapability.Access, access);
            if (reason is not null)
                return reason;
        }

        if (enforcement.Sandbox is { } sandbox)
            reason = Require(capabilities.Sandboxes.GetValueOrDefault(sandbox), ExecutionPolicyCapability.Sandbox);
        if (reason is not null)
            return reason;

        if (enforcement.RequireToolActivityTelemetry)
            reason = Require(capabilities.ToolActivityReporting, ExecutionPolicyCapability.ToolActivityTelemetry);
        if (reason is not null)
            return reason;

        if (enforcement.RequireStructuredOutput)
            reason = Require(capabilities.StructuredOutput, ExecutionPolicyCapability.StructuredOutput);
        if (reason is not null)
            return reason;

        foreach (var control in enforcement.PreventiveIsolation.Distinct().Order())
        {
            reason = RequireIsolation(capabilities, control);
            if (reason is not null)
                return reason;
        }

        if (scope.WorkspaceRoot is not null)
            reason = RequireIsolation(capabilities, ToolIsolationGuarantee.RestrictsWorkspaceBoundary);
        if (reason is not null)
            return reason;

        var blocksAllTools = mode == ExecutionMode.PureInference ||
            ((scope.Access & ToolAccess) == 0 &&
            capabilities.ToolIsolation.GetValueOrDefault(ToolIsolationGuarantee.BlocksAllToolExecution) ==
                CapabilitySupport.Supported);
        var blocksExternalTools = (scope.Access & ExternalToolAccess) == 0 &&
            capabilities.ToolIsolation.GetValueOrDefault(ToolIsolationGuarantee.BlocksExternalToolAccess) ==
                CapabilitySupport.Supported;

        foreach (var (access, block, limit) in Controls)
        {
            var control = Has(scope.Access, access) ? limit : block;
            if (control is null ||
                (blocksAllTools && Has(ToolAccess, access)) ||
                (blocksExternalTools && Has(ExternalToolAccess, access)))
                continue;

            reason = RequireIsolation(capabilities, control.Value, access);
            if (reason is not null)
                return reason;
        }

        return null;
    }

    private static bool ValidTask(TaskExecutionRequirements task)
    {
        var enforcement = task.Enforcement;
        var scope = task.RequiredAccess;
        if (!Enum.IsDefined(task.Mode) || !ValidScope(scope) || enforcement is null ||
            (enforcement.Sandbox is { } sandbox && !Enum.IsDefined(sandbox)) ||
            enforcement.PreventiveIsolation.IsDefault || !enforcement.PreventiveIsolation.All(Enum.IsDefined))
            return false;

        if ((task.Mode == ExecutionMode.PureInference && (scope.Access & ToolAccess) != 0) ||
            (enforcement.Sandbox == ExecutionSandbox.ReadOnly && Has(scope.Access, ExecutionAccess.FilesystemWrite)) ||
            (Has(scope.Access, ExecutionAccess.FilesystemRead) && scope.ReadPaths.IsEmpty) ||
            (Has(scope.Access, ExecutionAccess.FilesystemWrite) && scope.WritePaths.IsEmpty) ||
            (Has(scope.Access, ExecutionAccess.Mcp) && scope.McpTools.IsEmpty))
            return false;

        return enforcement.PreventiveIsolation.All(control => control switch
        {
            ToolIsolationGuarantee.BlocksAllToolExecution => (scope.Access & ToolAccess) == 0,
            ToolIsolationGuarantee.BlocksExternalToolAccess => (scope.Access & ExternalToolAccess) == 0,
            _ => !Controls.Any(row => row.Block == control && Has(scope.Access, row.Access))
        });
    }

    private static bool ValidScope(ExecutionAccessScope? scope)
    {
        if (scope is null || (scope.Access & ~(ToolAccess | ExecutionAccess.ExternalDataDisclosure |
            ExecutionAccess.ExternalSideEffects)) != 0 || scope.ReadPaths.IsDefault || scope.WritePaths.IsDefault ||
            scope.McpServers.IsDefault || scope.McpTools.IsDefault)
            return false;

        // A grant may deliberately carry an empty allowlist. It still grants no targets.
        if ((!Has(scope.Access, ExecutionAccess.FilesystemRead) && !scope.ReadPaths.IsEmpty) ||
            (!Has(scope.Access, ExecutionAccess.FilesystemWrite) && !scope.WritePaths.IsEmpty) ||
            (!Has(scope.Access, ExecutionAccess.Mcp) && (!scope.McpServers.IsEmpty || !scope.McpTools.IsEmpty)))
            return false;

        return (scope.WorkspaceRoot is null || IsAbsolutePath(scope.WorkspaceRoot)) &&
            scope.ReadPaths.Concat(scope.WritePaths).All(IsAbsolutePath) &&
            scope.McpServers.All(IsTarget) &&
            scope.McpTools.All(tool => tool is not null && IsTarget(tool.Server) && IsTarget(tool.Tool) &&
                scope.McpServers.Contains(tool.Server, StringComparer.Ordinal));
    }

    private static bool Has(ExecutionAccess set, ExecutionAccess access) => (set & access) != 0;

    internal static ExecutionPolicyReason? CheckMode(ProviderCapabilities capabilities, ExecutionMode mode) =>
        Require(capabilities.ExecutionModes.GetValueOrDefault(mode), ExecutionPolicyCapability.ExecutionMode);

    internal static bool IsWorkingDirectoryWithin(string? path, string root) =>
        path is not null && IsAbsolutePath(path) && IsAbsolutePath(root) && Within(path, root);

    private static bool Within(string path, string root) =>
        path.Equals(root, StringComparison.Ordinal) ||
        path.StartsWith(root.EndsWith('/') ? root : root + "/", StringComparison.Ordinal);

    // These are lexical policy identifiers. No filesystem or current directory is consulted.
    private static bool IsAbsolutePath(string path)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        var rootLength = path[0] == '/' ? 1 :
            path.Length >= 3 && char.IsAsciiLetterUpper(path[0]) && path[1] == ':' && path[2] == '/' ? 3 : 0;
        if (rootLength == 0)
            return false;

        return path.Length == rootLength || path[rootLength..].Split('/').All(segment =>
            segment.Length != 0 && !segment.EndsWith('.') && !segment.EndsWith(' ') &&
            segment.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) < 0 && !segment.Any(char.IsControl));
    }

    private static bool IsTarget(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.IndexOfAny(['*', '?']) < 0 && !value.Any(char.IsControl);

    private static ExecutionPolicyReason? RequireIsolation(ProviderCapabilities capabilities,
        ToolIsolationGuarantee isolation, ExecutionAccess access = ExecutionAccess.None) =>
        Require(capabilities.ToolIsolation.GetValueOrDefault(isolation),
            ExecutionPolicyCapability.PreventiveIsolation, access, isolation);

    private static ExecutionPolicyReason? Require(CapabilitySupport support, ExecutionPolicyCapability capability,
        ExecutionAccess access = ExecutionAccess.None, ToolIsolationGuarantee? isolation = null) => support switch
    {
        CapabilitySupport.Supported => null,
        CapabilitySupport.Unsupported => new(ExecutionPolicyReasonCode.CapabilityUnsupported,
            "The provider does not support a required capability.") { Capability = capability, Access = access, Isolation = isolation },
        CapabilitySupport.Unverified => new(ExecutionPolicyReasonCode.CapabilityUnverified,
            "A required provider capability is unverified.") { Capability = capability, Access = access, Isolation = isolation },
        _ => new(ExecutionPolicyReasonCode.CapabilityUnknown,
            "A required provider capability has no confirmed declaration.") { Capability = capability, Access = access, Isolation = isolation }
    };

    private static ExecutionPolicyResult Deny(ExecutionPolicyReasonCode code, string message) =>
        new(ExecutionPolicyOutcome.Denied, new(code, message));
}
