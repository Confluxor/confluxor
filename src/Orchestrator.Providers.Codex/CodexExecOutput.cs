using System.Text.Json;
using Orchestrator.Core;

namespace Orchestrator.Providers.Codex;

internal sealed class CodexExecOutput
{
    private bool completed;
    private bool failed;
    private bool fatalError;
    private bool invalidOutput;
    private string? finalResponse;

    internal string? SessionId { get; private set; }
    internal TokenUsage? Usage { get; private set; }
    internal string? FinalResponse => completed && !failed ? finalResponse : null;

    internal void Observe(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        try
        {
            using var document = JsonDocument.Parse(line);
            var value = document.RootElement;
            switch (CodexJson.RequiredString(value, "type"))
            {
                case "thread.started":
                    SessionId = CodexJson.RequiredString(value, "thread_id");
                    break;
                case "item.completed":
                    var item = CodexJson.Required(value, "item", JsonValueKind.Object);
                    if (CodexJson.RequiredString(item, "type") == "agent_message")
                        finalResponse = CodexJson.RequiredString(item, "text");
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
            }
        }
        catch (Exception error) when (error is JsonException or CodexProtocolException)
        {
            invalidOutput = true;
        }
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
