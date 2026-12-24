namespace Confluxor.Core.Workflows;

/// <summary>
/// The durable names of inference stages. Round 1 of a revision keeps the original role names; round N, from 2 to
/// <see cref="MaximumRevisionRounds"/>, appends "-N". The sender's database function derives the same stage and ordinal.
/// </summary>
public static class BuildStageRole
{
    /// <summary>The largest configurable number of revision rounds. Role names and migration 1059 share this bound.</summary>
    public const int MaximumRevisionRounds = 8;

    private const string AuthorRevisionName = "author-revision", ReviewRevisionName = "review-revision";

    public static string AuthorRevision(int round) => Revision(AuthorRevisionName, round);
    public static string ReviewRevision(int round) => Revision(ReviewRevisionName, round);

    /// <summary>The role of a persisted inference stage, or null when the position is not an inference stage.</summary>
    public static string? For(BuildStage stage, int ordinal) => (stage, ordinal) switch
    {
        (BuildStage.Author, 0) => "author",
        (BuildStage.Review, 0) => "review",
        (BuildStage.AuthorRevision, >= 1 and <= MaximumRevisionRounds) => AuthorRevision(ordinal),
        (BuildStage.ReviewRevision, >= 1 and <= MaximumRevisionRounds) => ReviewRevision(ordinal),
        _ => null
    };

    /// <summary>Parses a sequential role. The parallel "coauthor" has no lifecycle stage and is not one.</summary>
    public static bool TryParse(string? role, out BuildStage stage, out int ordinal)
    {
        (stage, ordinal) = role switch
        {
            "author" => (BuildStage.Author, 0),
            "review" => (BuildStage.Review, 0),
            _ => (default, 0)
        };
        if (stage != default) return true;
        foreach (var (name, kind) in new[] { (AuthorRevisionName, BuildStage.AuthorRevision), (ReviewRevisionName, BuildStage.ReviewRevision) })
        {
            if (role is null || !role.StartsWith(name, StringComparison.Ordinal)) continue;
            if (role.Length == name.Length) ordinal = 1;
            else if (role.Length == name.Length + 2 && role[^2] == '-' && role[^1] is >= '2' and <= (char)('0' + MaximumRevisionRounds))
                ordinal = role[^1] - '0';
            else return false;
            stage = kind;
            return true;
        }
        return false;
    }

    public static bool IsAuthor(string? role) => TryParse(role, out var stage, out _) && stage is BuildStage.Author or BuildStage.AuthorRevision;
    public static bool IsReview(string? role) => TryParse(role, out var stage, out _) && stage is BuildStage.Review or BuildStage.ReviewRevision;
    public static bool IsAuthorRevision(string? role) => TryParse(role, out var stage, out _) && stage == BuildStage.AuthorRevision;

    public static bool IsRevision(string? role) => TryParse(role, out _, out var ordinal) && ordinal > 0;

    /// <summary>The sealed grant a role runs under. Every revision round uses the round-1 revision grants.</summary>
    public static string Grant(string role) => !TryParse(role, out var stage, out _) ? role :
        stage switch { BuildStage.AuthorRevision => AuthorRevisionName, BuildStage.ReviewRevision => ReviewRevisionName, _ => role };

    private static string Revision(string name, int round) => round switch
    {
        1 => name,
        > 1 and <= MaximumRevisionRounds => FormattableString.Invariant($"{name}-{round}"),
        _ => throw new ArgumentOutOfRangeException(nameof(round))
    };
}
