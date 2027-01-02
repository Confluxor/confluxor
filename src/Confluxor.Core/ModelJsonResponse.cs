namespace Confluxor.Core.Workflows;

/// <summary>
/// Normalizes a model JSON response before strict parsing by unwrapping at most one clean
/// Markdown code fence (unlabeled or labeled <c>json</c>). Never repairs JSON or strips prose.
/// </summary>
public static class ModelJsonResponse
{
    public static bool TryNormalize(string? response, out string json)
    {
        json = string.Empty;
        if (string.IsNullOrWhiteSpace(response)) return false;

        var trimmed = response.AsSpan().Trim(" \t\r\n");
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            json = response;
            return true;
        }

        var firstNewline = trimmed.IndexOf('\n');
        if (firstNewline < 0) return false;

        var openLine = trimmed[..firstNewline];
        if (openLine.EndsWith('\r')) openLine = openLine[..^1];
        var info = openLine[3..].Trim(" \t");
        if (!info.IsEmpty && !info.Equals("json", StringComparison.OrdinalIgnoreCase)) return false;

        var rest = trimmed[(firstNewline + 1)..];
        var lastNewline = rest.LastIndexOf('\n');
        if (lastNewline < 0) return false;

        var closeLine = rest[(lastNewline + 1)..].Trim(" \t");
        if (!closeLine.SequenceEqual("```")) return false;

        var body = rest[..lastNewline];
        if (body.EndsWith('\r')) body = body[..^1];
        if (body.IsWhiteSpace()) return false;

        // Reject multiple or nested fences before strict JSON parsing.
        var remaining = body;
        while (true)
        {
            var nl = remaining.IndexOf('\n');
            var line = nl < 0 ? remaining : remaining[..nl];
            if (line.TrimStart(" \t").StartsWith("```", StringComparison.Ordinal)) return false;
            if (nl < 0) break;
            remaining = remaining[(nl + 1)..];
        }

        json = body.ToString();
        return true;
    }
}
