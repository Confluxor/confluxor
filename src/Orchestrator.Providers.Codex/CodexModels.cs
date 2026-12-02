using System.Text.Json;
using Orchestrator.Core;

namespace Orchestrator.Providers.Codex;

internal sealed class CodexModels(ICodexRpc rpc) : IModelCatalogue
{
    public async Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(
        bool includeHidden = false, CancellationToken cancellationToken = default)
    {
        var models = new List<ModelDescriptor>();
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var page = await ReadPageAsync(100, cursor, includeHidden, cancellationToken).ConfigureAwait(false);
            models.AddRange(page.Models.Where(model => includeHidden || !model.Hidden));
            cursor = page.NextCursor;
            if (cursor is not null && !cursors.Add(cursor))
                throw new CodexProtocolException(CodexProtocolError.InvalidPayload, "Codex repeated a model list cursor.");
        }
        while (cursor is not null);

        return models.AsReadOnly();
    }

    internal Task<ModelPage> ReadPageAsync(
        uint limit, string? cursor, bool includeHidden, CancellationToken cancellationToken) =>
        rpc.RequestAsync("model/list", new { limit, cursor, includeHidden, modelProvider = "openai" },
            ParsePage, cancellationToken);

    private static ModelPage ParsePage(JsonElement value) => new(
        CodexJson.ReadArray(CodexJson.Required(value, "data", JsonValueKind.Array), ParseModel),
        CodexJson.String(value, "nextCursor"));

    private static ModelDescriptor ParseModel(JsonElement value)
    {
        var efforts = CodexJson.Required(value, "supportedReasoningEfforts", JsonValueKind.Array);
        var tiers = CodexJson.Optional(value, "serviceTiers", JsonValueKind.Array);
        var modalities = CodexJson.Optional(value, "inputModalities", JsonValueKind.Array);
        return new(
            CodexJson.RequiredString(value, "id"),
            CodexJson.RequiredString(value, "model"),
            CodexJson.RequiredString(value, "displayName"),
            CodexJson.RequiredString(value, "description"),
            ParseEffort(value, "defaultReasoningEffort"),
            CodexJson.ReadArray(efforts, effort => new ReasoningEffortOption(
                ParseEffort(effort, "reasoningEffort"), CodexJson.RequiredString(effort, "description"))),
            tiers is { } serviceTiers ? CodexJson.ReadArray(serviceTiers, tier => new ServiceTier(
                CodexJson.RequiredString(tier, "id"),
                CodexJson.RequiredString(tier, "name"),
                CodexJson.RequiredString(tier, "description"))) : [],
            modalities is { } inputModalities
                ? CodexJson.ReadArray(inputModalities, modality => modality.ValueKind == JsonValueKind.String
                    ? modality.GetString()!
                    : throw CodexJson.Invalid("inputModalities"))
                : Array.AsReadOnly(new[] { "text", "image" }),
            CodexJson.Boolean(value, "hidden") ?? throw CodexJson.Invalid("hidden"));
    }

    private static ReasoningEffort ParseEffort(JsonElement value, string field)
    {
        var effort = CodexJson.RequiredString(value, field);
        return string.IsNullOrWhiteSpace(effort) ? throw CodexJson.Invalid(field) : new(effort);
    }

    internal sealed record ModelPage(IReadOnlyList<ModelDescriptor> Models, string? NextCursor);
}
