using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Workflows;

/// <summary>Explicit offline rehearsal recipient. No client, file, process or external runtime access.</summary>
internal sealed class OfflineEngineeringProvider : IProviderCapabilitySource, IExecutionProvider, IProviderHealthCheck, IModelCatalogue
{
    internal const string Model = "deterministic-rehearsal-v1";
    private const CapabilitySupport Yes = CapabilitySupport.Supported;
    private const CapabilitySupport No = CapabilitySupport.Unsupported;
    public ProviderCapabilities Capabilities { get; } = new(StockEngineeringCatalog.RehearsalProvider,
        ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, Yes)
            .Add(ExecutionMode.AgentExecution, No), Yes, No, Yes, No, No,
        ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty.Add(ToolIsolationGuarantee.BlocksAllToolExecution, Yes)
            .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, Yes).Add(ToolIsolationGuarantee.BlocksExternalSideEffects, Yes))
        { Funding = ExecutionFunding.Local, InferenceLocation = InferenceLocation.InsideDeployment, PreventsAdditionalUsageCredits = Yes, PolicyBoundExecution = No };

    internal static void Register(ProviderRegistry registry)
    {
        var provider = new OfflineEngineeringProvider();
        registry.Register(provider.Capabilities, true, token =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<IProviderCapabilitySource>(provider);
        });
        registry.RegisterModelDiscovery(provider.Capabilities.ProviderId, (_, current, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (!current()) throw new UnauthorizedAccessException("Catalogue authority changed.");
            return Task.FromResult(new PublicModelPage([new(Model, Model)], false));
        });
    }

    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(bool includeHidden = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<ModelDescriptor>>([new(Model, Model, "Deterministic rehearsal",
            "Local synthetic verification", new ReasoningEffort("none"), [], [], ["text"], false)]);
    }

    public Task<ProviderHealth> CheckHealthAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
    }

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.Model != Model || request.Mode != ExecutionMode.PureInference || request.WorkingDirectory is not null ||
            request.Sandbox is not null || request.ReasoningEffort is not null || request.Prompt.Length > 98304)
            return new ExecutionResult(ExecutionStatus.PolicyUnavailable, null, null, null, TimeSpan.Zero, null);
        var start = Stopwatch.GetTimestamp();
        var partitionedAuthor = false;
        try
        {
            string? output;
            if (GeneratedRehearsalResponses.TryRespond(request.Prompt, out var generated, out partitionedAuthor))
            {
                // Rehearse an in-flight author window without involving a live recipient.
                if (partitionedAuthor) await Task.Delay(TimeSpan.FromMilliseconds(750), token);
                output = generated;
            }
            else
            {
                var input = JsonSerializer.Deserialize(request.Prompt, StockEngineeringJson.Default.EngineeringPrompt);
                output = input is null ? null : Answer(input);
            }
            if (output is null || Encoding.UTF8.GetByteCount(output) > 8192)
                return new ExecutionResult(ExecutionStatus.InvalidOutput, null, null, null, Stopwatch.GetElapsedTime(start), null);
            token.ThrowIfCancellationRequested();
            return Completed(output);
        }
        catch (JsonException) when (partitionedAuthor)
        {
            token.ThrowIfCancellationRequested();
            // This exact local transport finished. Its refusal cannot satisfy the
            // engineering proposal schema, but can settle the known zero-cost invocation.
            return Completed("""{"refusal":"unsupported-edit-directive"}""");
        }
        catch (JsonException)
        {
            return new ExecutionResult(ExecutionStatus.InvalidOutput, null, null, null, Stopwatch.GetElapsedTime(start), null);
        }

        // The rehearsal tokenizer uses one unit per UTF-8 byte.
        ExecutionResult Completed(string output) => new(ExecutionStatus.Succeeded, null, output,
            new(Encoding.UTF8.GetByteCount(request.Prompt), 0, null, Encoding.UTF8.GetByteCount(output), null),
            Stopwatch.GetElapsedTime(start), 0) { LocalComputeSlotsUsed = 1 };
    }

    private static string? Answer(EngineeringPrompt input)
    {
        if (input.Files.IsDefaultOrEmpty || input.Title is null || input.Decision is null) return null;
        var citation = input.Files[0].Path + "@" + input.Files[0].Revision;
        var title = input.Title[..Math.Min(input.Title.Length, 256)];
        var prior = input.PriorDrafts?.FirstOrDefault();
        var history = prior is null ? "" : $" Prior draft approval {prior.ApprovalDigest}, report {prior.ReportDigest}.";

        return input.Mode switch
        {
            "Analyze" => new JsonObject
            {
                ["findings"] = new JsonArray("Offline rehearsal of " + title + history),
                ["breakdown"] = new JsonArray("Inspect " + citation),
                ["reproduction"] = new JsonArray("Reproduce against the pinned blob " + citation),
                ["acceptance"] = new JsonArray("Use the owner's selected evidence: " + input.Decision),
                ["risks"] = new JsonArray("Deterministic rehearsal supplies no model diagnosis."),
                ["automationVersusAssistance"] = "Engineer must review the proposed evidence."
            }.ToJsonString(),
            "Assist" => new JsonObject
            {
                ["nextAction"] = $"Investigate {title} using {input.Decision} at {citation}{history}",
                ["risks"] = new JsonArray("Engineering judgement is still required.")
            }.ToJsonString(),
            _ => null
        };
    }

    internal static RouteComparison ObserveComparison(RouteIdentity route, DateTimeOffset now)
    {
        // Measure the installed deterministic route on two known inputs; these observations only compare the rehearsal route.
        var observations = ImmutableArray.CreateBuilder<ReviewedRouteObservation>();
        foreach (var mode in new[] { WorkflowMode.Analyze, WorkflowMode.Assist })
        {
            var id = mode.ToString();
            var start = Stopwatch.GetTimestamp();
            var text = Answer(new(id, "known rehearsal", "", "revision", "diagnosis", [new("file", "abc", "source")]));
            var parsed = EngineeringModeOutput.Parse(mode, text);
            var valid = parsed switch
            {
                EngineeringModeOutput.Analysis analysis => analysis.Breakdown.SequenceEqual(["Inspect file@abc"]),
                EngineeringModeOutput.Assistance assistance => assistance.NextAction.Contains("diagnosis at file@abc", StringComparison.Ordinal),
                _ => false
            };
            if (!valid) throw new InvalidOperationException("Installed rehearsal route failed its reference case.");
            observations.Add(new(route, id, "offline-reference-v1", now, valid, Stopwatch.GetElapsedTime(start),
                Encoding.UTF8.GetByteCount(text!)));
        }
        return new("offline-fixtures-v1", "engineering-rehearsal", ExecutionMode.PureInference,
            ["Analyze", "Assist"], observations.ToImmutable());
    }
}
