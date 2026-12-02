using System.Collections.Immutable;
using Orchestrator.Core;
using Orchestrator.Providers.Codex;

internal static class PolicyTests
{
    private const string Workspace = "/fixture/repo";
    private const string Source = Workspace + "/source.cs";
    private const string Output = Workspace + "/output.cs";

    private static readonly ProviderCapabilities Capabilities = new(
        "fixture",
        Enum.GetValues<ExecutionMode>().ToImmutableDictionary(mode => mode, _ => CapabilitySupport.Supported),
        CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown,
        CapabilitySupport.Supported,
        Enum.GetValues<ExecutionSandbox>().ToImmutableDictionary(mode => mode, _ => CapabilitySupport.Supported),
        Enum.GetValues<ToolIsolationGuarantee>().ToImmutableDictionary(control => control, _ => CapabilitySupport.Supported))
    {
        ExecutionAccessSupport = Enum.GetValues<ExecutionAccess>().Where(access => access != ExecutionAccess.None)
            .ToImmutableDictionary(access => access, _ => CapabilitySupport.Supported),
        StructuredOutput = CapabilitySupport.Supported
    };

    internal static Task DefaultDeniesModeAndAccess()
    {
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.ModeNotAuthorised,
            ExecutionPolicy.Evaluate(new(Capabilities, true), new(ExecutionMode.AgentExecution), new()));
        var task = Agent(new() { Access = ExecutionAccess.Shell });
        var result = Evaluate(task, Grant(Agent(new())));
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.AccessNotAuthorised, result);
        Check.Equal(ExecutionAccess.Shell, result.Reason.Access);
        return Task.CompletedTask;
    }

    internal static Task AllowsOnlyExplicitlyRequiredAccess()
    {
        var task = ExecutionPolicyProfiles.WorkspaceImplementation(Workspace, [Source], [Output]);
        var grant = Grant(task) with
        {
            GrantedAccess = task.RequiredAccess with
            {
                Access = task.RequiredAccess.Access | ExecutionAccess.Shell,
                ReadPaths = [Source, Output]
            }
        };
        var result = Evaluate(task, grant);
        Expect(ExecutionPolicyOutcome.Allowed, ExecutionPolicyReasonCode.Compatible, result);
        Check.Equal(task.RequiredAccess, result.EffectiveAccess);
        return Task.CompletedTask;
    }

    internal static Task RejectsUnsupportedExecutionMode()
    {
        var result = Evaluate(ExecutionPolicyProfiles.PureInference(), capabilities: CodexProvider.Descriptor);
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnsupported, result);
        Check.Equal<ExecutionPolicyCapability?>(ExecutionPolicyCapability.ExecutionMode, result.Reason.Capability);
        return Task.CompletedTask;
    }

    internal static Task RejectsDisabledAndUnregisteredProviders()
    {
        var task = ExecutionPolicyProfiles.PureInference();
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.ProviderDisabled,
            ExecutionPolicy.Evaluate(new(Capabilities, false), task, Grant(task)));
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.ProviderNotRegistered,
            ExecutionPolicy.Evaluate(null, task, Grant(task)));
        return Task.CompletedTask;
    }

    internal static Task RejectsUnknownRequiredCapabilities()
    {
        var task = Agent(new() { Access = ExecutionAccess.Shell });
        var result = Evaluate(task, capabilities: Capabilities with { ExecutionAccessSupport = ImmutableDictionary<ExecutionAccess, CapabilitySupport>.Empty });
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnknown, result);
        Check.Equal(ExecutionAccess.Shell, result.Reason.Access);
        return Task.CompletedTask;
    }

    internal static Task RejectsUnverifiedRequiredCapabilities()
    {
        var task = Agent(new());
        var modes = Capabilities.ExecutionModes.SetItem(task.Mode, CapabilitySupport.Unverified);
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnverified,
            Evaluate(task, capabilities: Capabilities with { ExecutionModes = modes }));
        return Task.CompletedTask;
    }

    internal static Task RequiresPreventiveIsolationDespiteTelemetry()
    {
        var task = Agent(new() { Access = ExecutionAccess.Network }) with
        {
            Enforcement = new()
            {
                RequireToolActivityTelemetry = true,
                PreventiveIsolation = [ToolIsolationGuarantee.BlocksShellExecution]
            }
        };
        var isolation = Capabilities.ToolIsolation.SetItem(ToolIsolationGuarantee.BlocksShellExecution, CapabilitySupport.Unverified);
        var result = Evaluate(task, capabilities: Capabilities with { ToolIsolation = isolation });
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnverified, result);
        Check.Equal<ToolIsolationGuarantee?>(ToolIsolationGuarantee.BlocksShellExecution, result.Reason.Isolation);
        return Task.CompletedTask;
    }

    internal static Task RequiresIsolationForOmittedAccess()
    {
        var task = Agent(new() { Access = ExecutionAccess.Shell });
        var isolation = Capabilities.ToolIsolation.Remove(ToolIsolationGuarantee.BlocksNetworkAccess);
        var result = Evaluate(task, capabilities: Capabilities with { ToolIsolation = isolation });
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnknown, result);
        Check.Equal<ToolIsolationGuarantee?>(ToolIsolationGuarantee.BlocksNetworkAccess, result.Reason.Isolation);
        return Task.CompletedTask;
    }

    internal static Task DistinguishesReadAndWriteAllowlists()
    {
        var task = ExecutionPolicyProfiles.WorkspaceImplementation(Workspace, [Source], [Output]);
        var grant = Grant(task) with { GrantedAccess = task.RequiredAccess with { ReadPaths = [Output] } };
        var result = Evaluate(task, grant);
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.PathNotAuthorised, result);
        Check.Equal(ExecutionAccess.FilesystemRead, result.Reason.Access);
        grant = Grant(task) with { GrantedAccess = task.RequiredAccess with { WritePaths = [Source] } };
        result = Evaluate(task, grant);
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.PathNotAuthorised, result);
        Check.Equal(ExecutionAccess.FilesystemWrite, result.Reason.Access);
        return Task.CompletedTask;
    }

    internal static Task RequiresPathEnforcementDespiteSandboxSupport()
    {
        var task = ExecutionPolicyProfiles.WorkspaceImplementation(Workspace, [Source], [Output]);
        var isolation = Capabilities.ToolIsolation.Remove(ToolIsolationGuarantee.RestrictsFilesystemWritePaths);
        var result = Evaluate(task, capabilities: Capabilities with { ToolIsolation = isolation });
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnknown, result);
        Check.Equal<ToolIsolationGuarantee?>(ToolIsolationGuarantee.RestrictsFilesystemWritePaths, result.Reason.Isolation);
        return Task.CompletedTask;
    }

    internal static Task HonoursCallerWorkspaceBoundary()
    {
        var task = Agent(new() { Access = ExecutionAccess.FilesystemRead, ReadPaths = [Workspace + "-other/fixture"] });
        var grant = Grant(task) with { GrantedAccess = task.RequiredAccess with { WorkspaceRoot = Workspace } };
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.WorkspaceBoundaryViolation, Evaluate(task, grant));

        task = task with { RequiredAccess = task.RequiredAccess with { ReadPaths = [Source] } };
        grant = Grant(task) with { GrantedAccess = task.RequiredAccess with { WorkspaceRoot = Workspace } };
        var result = Evaluate(task, grant);
        Expect(ExecutionPolicyOutcome.Allowed, ExecutionPolicyReasonCode.Compatible, result);
        Check.Equal(Workspace, result.EffectiveAccess?.WorkspaceRoot);
        var isolation = Capabilities.ToolIsolation.Remove(ToolIsolationGuarantee.RestrictsWorkspaceBoundary);
        result = Evaluate(task, grant, Capabilities with { ToolIsolation = isolation });
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnknown, result);
        Check.Equal<ToolIsolationGuarantee?>(ToolIsolationGuarantee.RestrictsWorkspaceBoundary, result.Reason.Isolation);
        return Task.CompletedTask;
    }

    internal static Task RequiresRootForExplicitWorkspaceEnforcement()
    {
        var task = Agent(new()) with
        {
            Enforcement = new() { PreventiveIsolation = [ToolIsolationGuarantee.RestrictsWorkspaceBoundary] }
        };
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.InvalidRequirements, Evaluate(task));
        var grant = Grant(task) with { GrantedAccess = new() { WorkspaceRoot = Workspace } };
        Expect(ExecutionPolicyOutcome.Allowed, ExecutionPolicyReasonCode.Compatible, Evaluate(task, grant));
        return Task.CompletedTask;
    }

    internal static Task RejectsAmbiguousPathIdentifiers()
    {
        foreach (var path in new[] { "relative", "/fixture/../private", "/fixture//source", "/fixture/source/",
                     "/fixture/./source", "//server/share", "C:/fixture/source:stream", "/fixture/*" })
        {
            var task = Agent(new() { Access = ExecutionAccess.FilesystemRead, ReadPaths = [path] });
            var result = Evaluate(task);
            Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.InvalidRequirements, result);
            Check.Equal(false, result.Reason.Message.Contains(path, StringComparison.Ordinal));
        }

        var driveTask = Agent(new()
        {
            Access = ExecutionAccess.FilesystemRead, WorkspaceRoot = "C:/fixture", ReadPaths = ["C:/fixture/source"]
        });
        Expect(ExecutionPolicyOutcome.Allowed, ExecutionPolicyReasonCode.Compatible, Evaluate(driveTask));
        return Task.CompletedTask;
    }

    internal static Task DeniesUnauthorisedNetworkWebBrowserAndDisclosure()
    {
        foreach (var access in new[] { ExecutionAccess.Network, ExecutionAccess.WebSearch,
                     ExecutionAccess.BrowserAutomation, ExecutionAccess.ExternalDataDisclosure,
                     ExecutionAccess.ExternalSideEffects })
        {
            var result = Evaluate(Agent(new() { Access = access }), Grant(Agent(new())));
            Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.AccessNotAuthorised, result);
            Check.Equal(access, result.Reason.Access);
        }
        return Task.CompletedTask;
    }

    internal static Task EnforcesBothMcpAllowlists()
    {
        var task = Agent(new()
        {
            Access = ExecutionAccess.Mcp, McpServers = ["server"], McpTools = [new("server", "read")]
        });
        var grant = Grant(task);
        var wrongServer = grant with
        {
            GrantedAccess = grant.GrantedAccess with { McpServers = ["other"], McpTools = [new("other", "read")] }
        };
        var wrongTool = grant with { GrantedAccess = grant.GrantedAccess with { McpTools = [new("server", "write")] } };
        foreach (var restriction in new[] { wrongServer, wrongTool })
            Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.McpTargetNotAuthorised, Evaluate(task, restriction));

        Expect(ExecutionPolicyOutcome.Allowed, ExecutionPolicyReasonCode.Compatible, Evaluate(task, grant));
        var isolation = Capabilities.ToolIsolation.Remove(ToolIsolationGuarantee.RestrictsMcpAllowlist);
        var result = Evaluate(task, grant, Capabilities with { ToolIsolation = isolation });
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnknown, result);
        Check.Equal<ToolIsolationGuarantee?>(ToolIsolationGuarantee.RestrictsMcpAllowlist, result.Reason.Isolation);
        return Task.CompletedTask;
    }

    internal static Task EmptyAllowlistsGrantNoTargets()
    {
        var task = Agent(new()
        {
            Access = ExecutionAccess.FilesystemRead | ExecutionAccess.Mcp, ReadPaths = [Source],
            McpServers = ["server"], McpTools = [new("server", "read")]
        });
        var grant = Grant(task);
        var noFiles = grant with { GrantedAccess = grant.GrantedAccess with { ReadPaths = [] } };
        var noMcp = grant with { GrantedAccess = grant.GrantedAccess with { McpServers = [], McpTools = [] } };
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.PathNotAuthorised, Evaluate(task, noFiles));
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.McpTargetNotAuthorised, Evaluate(task, noMcp));
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.InvalidRequirements,
            Evaluate(task with { RequiredAccess = noMcp.GrantedAccess }));
        return Task.CompletedTask;
    }

    internal static Task RequiresExplicitHumanApprovalForExternalSideEffects()
    {
        var task = Agent(new() { Access = ExecutionAccess.ExternalSideEffects });
        Expect(ExecutionPolicyOutcome.ApprovalRequired, ExecutionPolicyReasonCode.HumanApprovalMissing, Evaluate(task));
        Expect(ExecutionPolicyOutcome.Allowed, ExecutionPolicyReasonCode.Compatible,
            Evaluate(task, Grant(task) with { HumanApprovalGranted = true }));
        return Task.CompletedTask;
    }

    internal static Task SupportsCallerAndTaskApprovalRequirements()
    {
        var task = Agent(new());
        Expect(ExecutionPolicyOutcome.ApprovalRequired, ExecutionPolicyReasonCode.HumanApprovalMissing,
            Evaluate(task with { RequiresHumanApproval = true }));
        Expect(ExecutionPolicyOutcome.ApprovalRequired, ExecutionPolicyReasonCode.HumanApprovalMissing,
            Evaluate(task, Grant(task) with { RequiresHumanApproval = true }));
        return Task.CompletedTask;
    }

    internal static Task HardDenialTakesPrecedenceAndApprovalCannotOverrideIt()
    {
        var task = ExecutionPolicyProfiles.SupervisedOperationalExecution(new() { Access = ExecutionAccess.Network });
        var access = Capabilities.ExecutionAccessSupport.SetItem(ExecutionAccess.Network, CapabilitySupport.Unsupported);
        var restricted = Capabilities with { ExecutionAccessSupport = access };
        var grant = Grant(task);
        foreach (var approved in new[] { false, true })
        {
            var result = Evaluate(task, grant with { HumanApprovalGranted = approved }, restricted);
            Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnsupported, result);
        }

        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.AccessNotAuthorised,
            Evaluate(task, Grant(Agent(new())) with { HumanApprovalGranted = true }));
        return Task.CompletedTask;
    }

    internal static Task ReusesModesAndSeparatesProfileRequirementsFromGrants()
    {
        var profiles = new[]
        {
            ExecutionPolicyProfiles.PureInference(), ExecutionPolicyProfiles.StructuredInference(),
            ExecutionPolicyProfiles.ReadOnlyRepositoryAnalysis(Workspace, [Source]),
            ExecutionPolicyProfiles.WorkspaceImplementation(Workspace, [Source], [Output]),
            ExecutionPolicyProfiles.CodeReview(Workspace, [Source]),
            ExecutionPolicyProfiles.ContextRetrieval(Workspace, [Source]),
            ExecutionPolicyProfiles.ExternalResearch(),
            ExecutionPolicyProfiles.SupervisedOperationalExecution(new())
        };
        Check.Sequence(new[] { ExecutionMode.PureInference, ExecutionMode.PureInference }
            .Concat(Enumerable.Repeat(ExecutionMode.AgentExecution, 6)), profiles.Select(task => task.Mode));
        foreach (var task in profiles)
        {
            Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.ModeNotAuthorised, Evaluate(task, new()));
            Expect(ExecutionPolicyOutcome.Allowed, ExecutionPolicyReasonCode.Compatible,
                Evaluate(task, Grant(task) with { HumanApprovalGranted = true }));
        }

        var structured = Evaluate(profiles[1], capabilities: Capabilities with { StructuredOutput = CapabilitySupport.Unknown });
        Check.Equal<ExecutionPolicyCapability?>(ExecutionPolicyCapability.StructuredOutput, structured.Reason.Capability);
        var review = Evaluate(profiles[4], capabilities: Capabilities with { ToolActivityReporting = CapabilitySupport.Unsupported });
        Check.Equal<ExecutionPolicyCapability?>(ExecutionPolicyCapability.ToolActivityTelemetry, review.Reason.Capability);
        Check.Equal(ExecutionAccess.Network | ExecutionAccess.WebSearch | ExecutionAccess.ExternalDataDisclosure,
            profiles[6].RequiredAccess.Access);
        return Task.CompletedTask;
    }

    internal static Task KeepsExternalDisclosureSeparateFromPureInference()
    {
        var task = ExecutionPolicyProfiles.PureInference(requiresExternalDataDisclosure: true);
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.AccessNotAuthorised,
            Evaluate(task, Grant(ExecutionPolicyProfiles.PureInference())));
        Expect(ExecutionPolicyOutcome.Allowed, ExecutionPolicyReasonCode.Compatible, Evaluate(task));
        var isolation = Capabilities.ToolIsolation.Remove(ToolIsolationGuarantee.BlocksExternalDataDisclosure);
        var result = Evaluate(ExecutionPolicyProfiles.PureInference(), capabilities: Capabilities with { ToolIsolation = isolation });
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnknown, result);
        Check.Equal<ToolIsolationGuarantee?>(ToolIsolationGuarantee.BlocksExternalDataDisclosure, result.Reason.Isolation);
        return Task.CompletedTask;
    }

    internal static Task KeepsCodexIsolationClaimsConservative()
    {
        var task = Agent(new()) with
        {
            Enforcement = new() { PreventiveIsolation = [ToolIsolationGuarantee.BlocksShellExecution] }
        };
        var result = Evaluate(task, capabilities: CodexProvider.Descriptor);
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.CapabilityUnsupported, result);
        Check.Equal<ToolIsolationGuarantee?>(ToolIsolationGuarantee.BlocksShellExecution, result.Reason.Isolation);
        Check.Equal(0, CodexProvider.Descriptor.ExecutionAccessSupport.Count);
        return Task.CompletedTask;
    }

    internal static Task ReturnsDeterministicSanitisedReasons()
    {
        var task = Agent(new() { Access = ExecutionAccess.FilesystemRead, ReadPaths = [Source, Output] });
        var grant = Grant(task) with { GrantedAccess = task.RequiredAccess with { ReadPaths = [] } };
        var first = Evaluate(task, grant);
        var reversed = task with { RequiredAccess = task.RequiredAccess with { ReadPaths = [Output, Source] } };
        Check.Equal(first, Evaluate(task, grant));
        Check.Equal(first, Evaluate(reversed, grant));
        Check.Equal(false, first.Reason.Message.Contains(Workspace, StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    internal static async Task EvaluatesRegistryMetadataWithoutInitialisingProviders()
    {
        await using var registry = new ProviderRegistry();
        var starts = 0;
        registry.Register(Capabilities, true, _ =>
        {
            starts++;
            return Task.FromResult<IProviderCapabilitySource>(new FakeProvider(Capabilities));
        });
        registry.Register(Capabilities with { ProviderId = "disabled" }, false,
            _ => throw new InvalidOperationException("Disabled factory was invoked."));
        var task = ExecutionPolicyProfiles.PureInference();
        var results = registry.ListRegistered()
            .Select(registration => ExecutionPolicy.Evaluate(registration, task, Grant(task))).ToArray();
        Expect(ExecutionPolicyOutcome.Denied, ExecutionPolicyReasonCode.ProviderDisabled, results[0]);
        Expect(ExecutionPolicyOutcome.Allowed, ExecutionPolicyReasonCode.Compatible, results[1]);
        Check.Equal(0, starts);
    }

    private static TaskExecutionRequirements Agent(ExecutionAccessScope scope) =>
        new(ExecutionMode.AgentExecution) { RequiredAccess = scope };

    private static ExecutionAuthorisation Grant(TaskExecutionRequirements task) =>
        new() { AllowedModes = [task.Mode], GrantedAccess = task.RequiredAccess };

    private static ExecutionPolicyResult Evaluate(TaskExecutionRequirements task,
        ExecutionAuthorisation? authorisation = null, ProviderCapabilities? capabilities = null) =>
        ExecutionPolicy.Evaluate(new(capabilities ?? Capabilities, true), task, authorisation ?? Grant(task));

    private static void Expect(ExecutionPolicyOutcome outcome, ExecutionPolicyReasonCode code, ExecutionPolicyResult result)
    {
        Check.Equal(outcome, result.Outcome);
        Check.Equal(code, result.Reason.Code);
        Check.Equal(outcome == ExecutionPolicyOutcome.Allowed, result.EffectiveAccess is not null);
    }

    private sealed record FakeProvider(ProviderCapabilities Capabilities) : IProviderCapabilitySource;
}
