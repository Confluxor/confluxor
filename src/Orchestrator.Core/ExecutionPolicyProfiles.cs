using System.Collections.Immutable;

namespace Orchestrator.Core;

/// <summary>Reusable task requirements. The caller supplies authorisation independently.</summary>
public static class ExecutionPolicyProfiles
{
    public static TaskExecutionRequirements PureInference(bool requiresExternalDataDisclosure = false) =>
        new(ExecutionMode.PureInference)
        {
            RequiredAccess = new()
            {
                Access = requiresExternalDataDisclosure ? ExecutionAccess.ExternalDataDisclosure : ExecutionAccess.None
            }
        };

    public static TaskExecutionRequirements StructuredInference(bool requiresExternalDataDisclosure = false) =>
        PureInference(requiresExternalDataDisclosure) with { Enforcement = new() { RequireStructuredOutput = true } };

    public static TaskExecutionRequirements ReadOnlyRepositoryAnalysis(
        string workspaceRoot, ImmutableArray<string> readPaths) =>
        Repository(workspaceRoot, readPaths, [], ExecutionSandbox.ReadOnly, ExecutionAccess.FilesystemRead);

    public static TaskExecutionRequirements WorkspaceImplementation(
        string workspaceRoot, ImmutableArray<string> readPaths, ImmutableArray<string> writePaths) =>
        Repository(workspaceRoot, readPaths, writePaths, ExecutionSandbox.WorkspaceWrite,
            ExecutionAccess.FilesystemRead | ExecutionAccess.FilesystemWrite);

    public static TaskExecutionRequirements CodeReview(string workspaceRoot, ImmutableArray<string> readPaths) =>
        ReadOnlyRepositoryAnalysis(workspaceRoot, readPaths) with
        {
            Enforcement = new() { Sandbox = ExecutionSandbox.ReadOnly, RequireToolActivityTelemetry = true }
        };

    public static TaskExecutionRequirements ContextRetrieval(string workspaceRoot, ImmutableArray<string> readPaths) =>
        ReadOnlyRepositoryAnalysis(workspaceRoot, readPaths);

    public static TaskExecutionRequirements ExternalResearch() =>
        new(ExecutionMode.AgentExecution)
        {
            RequiredAccess = new()
            {
                Access = ExecutionAccess.Network | ExecutionAccess.WebSearch | ExecutionAccess.ExternalDataDisclosure
            }
        };

    public static TaskExecutionRequirements SupervisedOperationalExecution(ExecutionAccessScope requiredAccess) =>
        new(ExecutionMode.AgentExecution)
        {
            RequiredAccess = requiredAccess,
            RequiresHumanApproval = true,
            Enforcement = new() { RequireToolActivityTelemetry = true }
        };

    private static TaskExecutionRequirements Repository(string workspaceRoot, ImmutableArray<string> readPaths,
        ImmutableArray<string> writePaths, ExecutionSandbox sandbox, ExecutionAccess access)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        return new(ExecutionMode.AgentExecution)
        {
            RequiredAccess = new()
            {
                Access = access,
                WorkspaceRoot = workspaceRoot,
                ReadPaths = readPaths,
                WritePaths = writePaths
            },
            Enforcement = new() { Sandbox = sandbox }
        };
    }
}
