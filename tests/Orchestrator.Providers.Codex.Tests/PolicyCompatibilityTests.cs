using Orchestrator.Core;
using Orchestrator.Providers.Codex;
using static Orchestrator.Core.ExecutionAccess;
using static Orchestrator.Core.ExecutionPolicyReasonCode;
using static Orchestrator.Core.ToolIsolationGuarantee;

internal static class PolicyCompatibilityTests
{
    private const string Workspace = "/synthetic";
    private const string Source = Workspace + "/input.txt";

    private static readonly (ExecutionAccess Access, ToolIsolationGuarantee Control, ExecutionPolicyReasonCode Reason)[] Gaps =
    [
        (FilesystemRead, BlocksFilesystemRead, CapabilityUnknown),
        (FilesystemWrite, BlocksFilesystemWrite, CapabilityUnknown),
        (Shell, BlocksShellExecution, CapabilityUnsupported),
        (Network, BlocksNetworkAccess, CapabilityUnknown),
        (Mcp, BlocksMcpAccess, CapabilityUnknown),
        (WebSearch, BlocksWebSearch, CapabilityUnknown),
        (BrowserAutomation, BlocksBrowserAutomation, CapabilityUnknown),
        (ExternalDataDisclosure, BlocksExternalDataDisclosure, CapabilityUnknown),
        (ExternalSideEffects, BlocksExternalSideEffects, CapabilityUnknown)
    ];

    // These positive declarations exist solely to isolate a single failing control.
    private static readonly ProviderCapabilities Fixture = CodexProvider.Descriptor with
    {
        ToolIsolation = CodexProvider.Descriptor.ToolIsolation.SetItems(Gaps.Select(gap =>
            KeyValuePair.Create(gap.Control, CapabilitySupport.Supported)))
    };

    internal static readonly (string Name, Func<Task> Run)[] Cases =
    [
        .. Gaps.Select(gap => ($"CodexRequires{gap.Control}", (Func<Task>)(() =>
            IsolatesProductionGap(gap.Access, gap.Control, gap.Reason)))),
        (nameof(UnverifiedPreventionStopsBeforeAcquisition), UnverifiedPreventionStopsBeforeAcquisition),
        (nameof(ExactWorkspaceScopeRequiresBindingBeforeAcquisition), ExactWorkspaceScopeRequiresBindingBeforeAcquisition),
        (nameof(WorkspaceRootCannotReplaceExactPaths), WorkspaceRootCannotReplaceExactPaths),
        (nameof(SelectedInferenceDoesNotAuthoriseTaskEgress), SelectedInferenceDoesNotAuthoriseTaskEgress)
    ];

    private static CoordinatedExecutionRequest SmokeRequest() =>
        SmokeCli.CreateRequest("fixture-smoke", "high", Workspace);

    private static async Task IsolatesProductionGap(ExecutionAccess access, ToolIsolationGuarantee control,
        ExecutionPolicyReasonCode reason)
    {
        var production = CodexProvider.Descriptor.ToolIsolation;
        Check.Equal(reason == CapabilityUnsupported ? CapabilitySupport.Unsupported : CapabilitySupport.Unknown,
            production.GetValueOrDefault(control));
        var isolation = production.TryGetValue(control, out var declaration)
            ? Fixture.ToolIsolation.SetItem(control, declaration)
            : Fixture.ToolIsolation.Remove(control);
        await AssertPreventiveDenial(Fixture with { ToolIsolation = isolation }, access, control, reason);
    }

    private static Task UnverifiedPreventionStopsBeforeAcquisition() =>
        AssertPreventiveDenial(Fixture with
        {
            ToolIsolation = Fixture.ToolIsolation.SetItem(BlocksNetworkAccess, CapabilitySupport.Unverified)
        }, Network, BlocksNetworkAccess, CapabilityUnverified);

    private static async Task AssertPreventiveDenial(ProviderCapabilities capabilities, ExecutionAccess access,
        ToolIsolationGuarantee control, ExecutionPolicyReasonCode reason)
    {
        var result = await RejectBeforeAcquisition(capabilities, SmokeRequest());
        Check.Equal(CoordinatedExecutionOutcome.CapabilityIncompatible, result.Outcome);
        Check.Equal(CoordinationReason.ExecutionPolicy, result.Reason);
        Check.Equal(reason, result.PolicyReason?.Code);
        Check.Equal(ExecutionPolicyCapability.PreventiveIsolation, result.PolicyReason?.Capability);
        Check.Equal(access, result.PolicyReason?.Access);
        Check.Equal(control, result.PolicyReason?.Isolation);
    }

    private static async Task ExactWorkspaceScopeRequiresBindingBeforeAcquisition()
    {
        var scope = new ExecutionAccessScope { WorkspaceRoot = Workspace, Access = FilesystemRead, ReadPaths = [Source] };
        var request = SmokeRequest();
        var result = await RejectBeforeAcquisition(CodexProvider.Descriptor, request with
        {
            Requirements = request.Requirements with { RequiredAccess = scope },
            ExecutionAuthorisation = request.ExecutionAuthorisation with { GrantedAccess = scope }
        });
        Check.Equal(CoordinatedExecutionOutcome.CapabilityIncompatible, result.Outcome);
        Check.Equal(CoordinationReason.PolicyBindingUnsupported, result.Reason);
    }

    private static async Task WorkspaceRootCannotReplaceExactPaths()
    {
        foreach (var (access, sandbox) in new[]
        {
            (FilesystemRead, ExecutionSandbox.ReadOnly),
            (FilesystemWrite, ExecutionSandbox.WorkspaceWrite)
        })
        {
            var scope = new ExecutionAccessScope { WorkspaceRoot = Workspace, Access = access };
            var request = SmokeRequest();
            var result = await RejectBeforeAcquisition(Fixture with { PolicyBoundExecution = CapabilitySupport.Supported },
                request with
                {
                    Execution = request.Execution with { Sandbox = sandbox },
                    Requirements = request.Requirements with
                    {
                        RequiredAccess = scope,
                        Enforcement = request.Requirements.Enforcement with { Sandbox = sandbox }
                    },
                    ExecutionAuthorisation = request.ExecutionAuthorisation with { GrantedAccess = scope }
                });
            Check.Equal(CoordinatedExecutionOutcome.InvalidRequest, result.Outcome);
            Check.Equal(InvalidRequirements, result.PolicyReason?.Code);
        }
    }

    private static async Task SelectedInferenceDoesNotAuthoriseTaskEgress()
    {
        // The smoke caller selects the recipient, supplies the prompt and grants subscription inference.
        // Its execute-mode grant remains insufficient for each independently requested task action.
        var request = SmokeRequest();
        foreach (var access in new[] { Network, ExternalDataDisclosure, ExternalSideEffects })
        {
            var result = await RejectBeforeAcquisition(Fixture with
            {
                ExecutionAccessSupport = Fixture.ExecutionAccessSupport.SetItem(access, CapabilitySupport.Supported)
            }, request with { Requirements = request.Requirements with { RequiredAccess = new() { Access = access } } });
            Check.Equal(CoordinatedExecutionOutcome.ExecutionPolicyDenied, result.Outcome);
            Check.Equal(AccessNotAuthorised, result.PolicyReason?.Code);
            Check.Equal(access, result.PolicyReason?.Access);
        }
    }

    private static async Task<CoordinatedExecutionResult> RejectBeforeAcquisition(ProviderCapabilities capabilities,
        CoordinatedExecutionRequest request)
    {
        var acquisitions = 0;
        await using var registry = new ProviderRegistry();
        registry.Register(capabilities, true, _ =>
        {
            Interlocked.Increment(ref acquisitions);
            throw new InvalidOperationException("Denied requests must never acquire a provider.");
        });
        var result = await new ExecutionCoordinator(registry, TimeProvider.System).ExecuteAsync(request);
        Check.Equal(0, acquisitions);
        Check.Equal(0, result.Consumption.Attempts);
        Check.Equal(false, result.Lifecycle.Any(stage => stage.Stage == ExecutionStage.ProviderAcquisition));
        return result;
    }
}
