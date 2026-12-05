using System.Text;
using System.Text.RegularExpressions;

namespace Orchestrix.Core.Context;

/// <summary>Input allowance after reserving model output (including reasoning), with a separate protocol reserve.
/// The conservative input estimate charges a token per UTF-8 byte. It is not a tokenizer measurement.</summary>
public sealed record ExecutionContextBudget(int MaximumInputBytes, int InputTokens, int ReservedOutputTokens,
    int ProtocolReserveTokens)
{
    public bool Fits(string prompt) => MaximumInputBytes > 0 && InputTokens > ProtocolReserveTokens &&
        ReservedOutputTokens > 0 && ProtocolReserveTokens >= 0 && prompt.Length <= MaximumInputBytes &&
        Encoding.UTF8.GetByteCount(prompt) <= Math.Min(MaximumInputBytes, InputTokens - ProtocolReserveTokens);
}

/// <summary>Deterministic lexical scoring for both local snapshots and trusted Git object retrieval.</summary>
public static class ContextRelevance
{
    public static int Score(string text, IEnumerable<string> queryTerms) =>
        queryTerms.Count(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Supplement to path, principal and recipient grants. Operators must independently classify data.</summary>
public static partial class ContextDisclosure
{
    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY|Authorization\s*:\s*(?:Bearer|Basic)\s+|\b(?:AKIA|ASIA)[A-Z0-9]{16}\b|\b(?:ghp_|github_pat_|sk-proj-)[A-Za-z0-9_-]{12,}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex CredentialPattern();

    public static bool ContainsCredential(string? text) => text is not null && CredentialPattern().IsMatch(text);
}
