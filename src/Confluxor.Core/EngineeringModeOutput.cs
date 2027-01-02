using System.Collections.Immutable;
using System.Text.Json;

namespace Confluxor.Core.Workflows;

public abstract record EngineeringModeOutput
{
    public sealed record Analysis(ImmutableArray<string> Findings, ImmutableArray<string> Breakdown,
        ImmutableArray<string> Reproduction, ImmutableArray<string> Acceptance, ImmutableArray<string> Risks,
        string AutomationVersusAssistance) : EngineeringModeOutput;

    public sealed record Assistance(string NextAction, ImmutableArray<string> Risks) : EngineeringModeOutput;

    /// <summary>Only application data crosses this boundary. Model output confers no action authority.</summary>
    public static EngineeringModeOutput? Parse(WorkflowMode mode, string? response)
    {
        if (response is null || response.Length is 0 or > 32768 || mode == WorkflowMode.Build ||
            !ModelJsonResponse.TryNormalize(response, out var normalized)) return null;
        try
        {
            using var document = JsonDocument.Parse(normalized, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            return mode switch
            {
                WorkflowMode.Analyze when ExactKeys("findings", "breakdown", "reproduction", "acceptance", "risks",
                    "automationVersusAssistance") => new Analysis(ReadList("findings"), ReadList("breakdown"),
                        ReadList("reproduction"), ReadList("acceptance"), ReadList("risks"),
                        ReadText(root.GetProperty("automationVersusAssistance"))),
                WorkflowMode.Assist when ExactKeys("nextAction", "risks") =>
                    new Assistance(ReadText(root.GetProperty("nextAction")), ReadList("risks")),
                _ => null
            };

            bool ExactKeys(params string[] keys)
            {
                var properties = root.EnumerateObject().Select(item => item.Name).ToArray();
                return properties.Length == keys.Length && keys.All(key => properties.Contains(key, StringComparer.Ordinal));
            }

            ImmutableArray<string> ReadList(string name)
            {
                var list = root.GetProperty(name);
                if (list.GetArrayLength() > 32 || (name != "risks" && list.GetArrayLength() == 0))
                    throw new JsonException();
                return list.EnumerateArray().Select(ReadText).ToImmutableArray();
            }

            static string ReadText(JsonElement text) =>
                text.GetString() is { Length: > 0 and <= 2048 } value && !string.IsNullOrWhiteSpace(value)
                    ? value : throw new JsonException();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
