using System.Text.Json;
using Orchestrator.Core;

namespace Orchestrator.Providers.Codex;

internal sealed class CodexExecOutput
{
    private enum ToolKind { Shell, Mcp, FileChange, WebSearch, Other }

    private readonly Lock gate = new();
    private readonly Dictionary<(ToolKind Kind, string Id), bool> toolItems = new();
    private readonly HashSet<ToolKind> toolsWithoutId = new();
    private bool turnStarted;
    private bool itemObserved;
    private bool incompleteToolEvents;
    private bool completed;
    private bool failed;
    private bool fatalError;
    private bool invalidOutput;
    private string? finalResponse;

    internal string? SessionId { get; private set; }
    internal TokenUsage? Usage { get; private set; }
    internal string? FinalResponse => completed && !failed ? finalResponse : null;

    internal ToolActivity GetToolActivity(ExecutionStatus status)
    {
        lock (gate)
        {
            if (SessionId is null && !turnStarted && !completed && !failed && !itemObserved && !fatalError)
                return new(ToolEventCoverage.Unavailable);

            var coverage = status == ExecutionStatus.Succeeded && SessionId is not null && turnStarted
                && !fatalError && !incompleteToolEvents && toolItems.Values.All(terminal => terminal)
                ? ToolEventCoverage.CompletedStream
                : ToolEventCoverage.Incomplete;

            // Unkeyed events establish activity but may duplicate a keyed item in the same category.
            int Count(ToolKind kind) => Math.Max(toolItems.Keys.Count(item => item.Kind == kind),
                toolsWithoutId.Contains(kind) ? 1 : 0);
            return new(coverage, Count(ToolKind.Shell), Count(ToolKind.Mcp), Count(ToolKind.FileChange),
                Count(ToolKind.WebSearch), Count(ToolKind.Other));
        }
    }

    internal void Observe(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        lock (gate)
            ObserveEvent(line);
    }

    private void ObserveEvent(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var value = document.RootElement;
            var type = CodexJson.RequiredString(value, "type");
            switch (type)
            {
                case "thread.started":
                    SessionId = CodexJson.RequiredString(value, "thread_id");
                    break;
                case "turn.started":
                    turnStarted = true;
                    break;
                case "item.started" or "item.updated" or "item.completed":
                    ObserveItem(value, type == "item.completed");
                    break;
                case "turn.completed":
                    Usage = ParseUsage(CodexJson.Required(value, "usage", JsonValueKind.Object));
                    completed = true;
                    break;
                case "turn.failed":
                    failed = true;
                    break;
                case "error":
                    fatalError = true;
                    break;
                default:
                    incompleteToolEvents = true;
                    break;
            }
        }
        catch (Exception error) when (error is JsonException or CodexProtocolException)
        {
            invalidOutput = true;
        }
    }

    private void ObserveItem(JsonElement value, bool terminal)
    {
        try
        {
            var item = CodexJson.Required(value, "item", JsonValueKind.Object);
            var type = CodexJson.RequiredString(item, "type");
            itemObserved = true;
            switch (type)
            {
                case "agent_message":
                    if (terminal)
                        finalResponse = CodexJson.RequiredString(item, "text");
                    break;
                case "reasoning" or "error":
                    break;
                case "command_execution":
                    CountTool(item, ToolKind.Shell, terminal);
                    break;
                case "mcp_tool_call":
                    CountTool(item, ToolKind.Mcp, terminal);
                    break;
                case "file_change":
                    CountTool(item, ToolKind.FileChange, terminal);
                    break;
                case "web_search":
                    CountTool(item, ToolKind.WebSearch, terminal);
                    break;
                // A to-do list represents plan activity, potentially aggregated across several updates.
                case "collab_tool_call" or "todo_list":
                    CountTool(item, ToolKind.Other, terminal);
                    break;
                default:
                    incompleteToolEvents = true;
                    break;
            }
        }
        catch (CodexProtocolException) when (!terminal)
        {
            // Preserve execution parsing for streams with unrecognised progress events.
            incompleteToolEvents = true;
        }
    }

    private void CountTool(JsonElement item, ToolKind kind, bool terminal)
    {
        if (!item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(id.GetString()))
        {
            incompleteToolEvents = true;
            toolsWithoutId.Add(kind);
            return;
        }

        var key = (kind, id.GetString()!);
        toolItems[key] = terminal || toolItems.GetValueOrDefault(key);
    }

    internal ExecutionStatus Classify(int exitCode)
    {
        if (failed || (fatalError && (!completed || exitCode != 0)))
            return ExecutionStatus.AgentFailed;
        if (exitCode != 0)
            return ExecutionStatus.ProcessFailed;
        return completed && !invalidOutput ? ExecutionStatus.Succeeded : ExecutionStatus.InvalidOutput;
    }

    private static TokenUsage ParseUsage(JsonElement value)
    {
        var input = CodexJson.Integer(value, "input_tokens") ?? throw CodexJson.Invalid("input_tokens");
        var cached = CodexJson.Integer(value, "cached_input_tokens") ?? throw CodexJson.Invalid("cached_input_tokens");
        var cacheWrite = CodexJson.Integer(value, "cache_write_input_tokens");
        var output = CodexJson.Integer(value, "output_tokens") ?? throw CodexJson.Invalid("output_tokens");
        var reasoning = CodexJson.Integer(value, "reasoning_output_tokens");
        if (input < 0 || cached < 0 || cached > input || cacheWrite < 0
            || output < 0 || reasoning < 0 || reasoning > output || input > long.MaxValue - output)
            throw CodexJson.Invalid("usage");

        return new(input, cached, cacheWrite, output, reasoning);
    }
}
