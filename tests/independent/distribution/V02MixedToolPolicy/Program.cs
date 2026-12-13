using System.Collections.Immutable;
using Confluxor.Core;

const string output = "synthetic vetted result";
const CapabilitySupport yes = CapabilitySupport.Supported;
const ExecutionMode mode = ExecutionMode.AgentExecution;
var exact = new ExecutionAccessScope
{
    Access = ExecutionAccess.Mcp, McpServers = ["authorized"], McpTools = [new("authorized", "lookup")]
};
var grant = exact with
{
    Access = exact.Access | ExecutionAccess.Shell | ExecutionAccess.WebSearch | ExecutionAccess.BrowserAutomation,
    McpServers = ["authorized", "unrelated"], McpTools = [new("authorized", "lookup"), new("unrelated", "lookup")]
};
var capabilities = new ProviderCapabilities("deterministic-local-fixture",
    ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(mode, yes),
    CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, yes, CapabilitySupport.Unsupported, yes,
    ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty.Add(ExecutionSandbox.ReadOnly, yes),
    Enum.GetValues<ToolIsolationGuarantee>().ToImmutableDictionary(control => control, _ => yes))
{
    Funding = ExecutionFunding.Local,
    InferenceLocation = InferenceLocation.InsideDeployment,
    PolicyBoundExecution = yes,
    ExecutionAccessSupport = ImmutableDictionary<ExecutionAccess, CapabilitySupport>.Empty.Add(ExecutionAccess.Mcp, yes)
};

var success = await RunAsync(capabilities, exact, grant, new(ToolEventCoverage.CompletedStream, McpCalls: 1));
Need(success.Result is { Outcome: CoordinatedExecutionOutcome.Succeeded, FinalResponse: output, Consumption.Attempts: 1 }
    && success.BoundScope == exact && success.Acquisitions == 1 && success.BoundInvocations == 1,
    $"exact MCP binding returned {success.Result.Outcome}/{success.Result.Reason}/{success.Result.PolicyReason?.Code}");
Console.WriteLine("PASS exact requested MCP target bound to the invocation without inheriting wider grants");

foreach (var (access, control) in new[] {
    (ExecutionAccess.WebSearch, ToolIsolationGuarantee.BlocksWebSearch),
    (ExecutionAccess.BrowserAutomation, ToolIsolationGuarantee.BlocksBrowserAutomation),
})
{
    foreach (var strength in new[] { CapabilitySupport.Unknown, CapabilitySupport.Unverified, CapabilitySupport.Unsupported })
    {
        var provider = capabilities with { ToolIsolation = capabilities.ToolIsolation.SetItem(control, strength) };
        var denied = await RunAsync(provider, exact, grant, new(ToolEventCoverage.CompletedStream));
        var expected = strength switch
        {
            CapabilitySupport.Unknown => ExecutionPolicyReasonCode.CapabilityUnknown,
            CapabilitySupport.Unverified => ExecutionPolicyReasonCode.CapabilityUnverified,
            _ => ExecutionPolicyReasonCode.CapabilityUnsupported
        };
        Need(denied.Result.Outcome == CoordinatedExecutionOutcome.CapabilityIncompatible &&
            denied.Result.PolicyReason is { Capability: ExecutionPolicyCapability.PreventiveIsolation } reason &&
            reason.Code == expected && reason.Access == access && reason.Isolation == control && NeverAcquired(denied),
            "aggregate isolation or completed telemetry cannot substitute for the omitted external-tool block");
    }
    Console.WriteLine($"PASS mixed MCP scope denies missing individual {access} preventive control before acquisition");
}

var borrowed = exact with { McpServers = ["unrelated"], McpTools = [new("unrelated", "lookup")] };
var foreign = await RunAsync(capabilities, borrowed, exact, new(ToolEventCoverage.CompletedStream, McpCalls: 1));
Need(foreign.Result is { Outcome: CoordinatedExecutionOutcome.ExecutionPolicyDenied,
    PolicyReason: { Code: ExecutionPolicyReasonCode.McpTargetNotAuthorised, Access: ExecutionAccess.Mcp } } && NeverAcquired(foreign),
    "the same tool identifier on another server cannot borrow the authorized target");
Console.WriteLine("PASS identical tool name on an unauthorized MCP server cannot cause an invocation");

var violation = await RunAsync(capabilities, exact, grant, new(ToolEventCoverage.CompletedStream, McpCalls: 1, WebSearches: 1));
Need(violation.Result is { Outcome: CoordinatedExecutionOutcome.ResultValidationFailed,
    Reason: CoordinationReason.ReportedToolPolicyViolation, FinalResponse: null, ProviderStatus: ExecutionStatus.Succeeded,
    Consumption: { Attempts: 1, Tokens: { InputTokens: 4, OutputTokens: 2 } },
    ToolActivity: { Coverage: ToolEventCoverage.CompletedStream, McpCalls: 1, WebSearches: 1 } } &&
    violation.Acquisitions == 1 && violation.BoundInvocations == 1 && violation.BoundScope == exact,
    "unauthorized reported tool use cannot become accepted output or erase attributable observed consumption");
Console.WriteLine("PASS reported ungranted web use rejects output and preserves observed tokens and attempt");
Console.WriteLine("PASS V02 mixed tool authority (5 checks)");
return 0;

static bool NeverAcquired(Observation observed) => observed.Acquisitions == 0 && observed.BoundInvocations == 0 &&
    observed.Result.Consumption.Attempts == 0 && observed.Result.FinalResponse is null &&
    observed.Result.Lifecycle.All(stage => stage.Stage != ExecutionStage.ProviderAcquisition);

static async Task<Observation> RunAsync(ProviderCapabilities capabilities, ExecutionAccessScope required,
    ExecutionAccessScope granted, ToolActivity tools)
{
    var acquisitions = 0;
    var candidate = new BoundFixture(capabilities, new ExecutionResult(ExecutionStatus.Succeeded, null, output,
        new(4, 0, null, 2, null), TimeSpan.Zero, 0) { ToolActivity = tools });
    await using var registry = new ProviderRegistry();
    registry.Register(capabilities, true, _ =>
    {
        Interlocked.Increment(ref acquisitions);
        return Task.FromResult<IProviderCapabilitySource>(candidate);
    });
    var request = new CoordinatedExecutionRequest(capabilities.ProviderId, "exact-tool-fixture",
        new("synthetic", "fixture", new("fixture"), "/synthetic", ExecutionSandbox.ReadOnly),
        new(mode) { RequiredAccess = required, Enforcement = new() { RequireToolActivityTelemetry = true } },
        new() { AllowedModes = [mode], GrantedAccess = granted }, new() { MaximumOutputTokens = 10 },
        new(), new() { LocalComputeSlots = 1, OutputTokens = 10 }, TimeSpan.FromSeconds(10)) { LocalComputeSlotsAvailable = 1 };
    var result = await new ExecutionCoordinator(registry, TimeProvider.System).ExecuteAsync(request);
    return new(result, acquisitions, candidate.Invocations, candidate.Effective);
}

static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
sealed record Observation(CoordinatedExecutionResult Result, int Acquisitions, int BoundInvocations, ExecutionAccessScope? BoundScope);
sealed class BoundFixture(ProviderCapabilities capabilities, ExecutionResult result) : IProviderCapabilitySource, IProviderHealthCheck, IPolicyBoundExecution
{
    public ProviderCapabilities Capabilities => capabilities;
    internal int Invocations { get; private set; }
    internal ExecutionAccessScope? Effective { get; private set; }
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken token) => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token) =>
        throw new InvalidOperationException("Unbound execution cannot receive an exact tool-scoped request.");
    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, TaskExecutionRequirements effectiveRequirements, ServiceTier? tier,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Effective = effectiveRequirements.RequiredAccess;
        Invocations++;
        return Task.FromResult(result);
    }
}
