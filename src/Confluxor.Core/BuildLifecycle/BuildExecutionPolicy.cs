using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Confluxor.Core.Workflows;

public enum BuildStage : short
{
    SourceCapture = 1, Author, Review, AuthorRevision, ReviewRevision,
    Verify, CreateCommit, PushBranch, CreateDraft
}

public sealed record BuildStageLimits(
    int ScheduleToStartSeconds, int StartToCloseSeconds, int ScheduleToCloseSeconds,
    int HeartbeatSeconds, int MaximumAttempts);

public sealed record BuildExecutionPolicy(
    int Version, int RunSeconds, int? ApprovalSeconds, int MaximumInputBytes,
    int MaximumOutputTokensPerAttempt, int MaximumOutputTokensPerRun,
    int MaximumFinalOutputBytes, int MaximumStreamBytes, decimal MaximumRunUsd,
    decimal MaximumDailyUsd, int MaximumRevisionRounds, ImmutableArray<BuildStageLimits> Stages)
{
    public const int CurrentVersion = 1;

    /// <summary>
    /// Every revision round states the response limit and may answer with replacements. Replacements that do not apply are
    /// left out and reported instead of ending the run. A policy sealed without it keeps its serialized form and digest.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CompactRevisions { get; init; }

    /// <summary>
    /// The author starts from the last reviewed candidate and open review of the rejected run that this one supersedes, and
    /// answers like a compact revision. Its answer is reviewed independently like any other. A policy sealed without it keeps
    /// its serialized form and digest.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ContinuePredecessor { get; init; }

    /// <summary>
    /// Every reviser and reviewer also receives the bounded findings of the earlier reviews, including those of a continued
    /// run. A policy sealed without it keeps its serialized form and digest.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReviewHistory { get; init; }

    /// <summary>
    /// The required checks run on every candidate before its review. The reviewer and the next author receive the bounded
    /// result, and a candidate with a failed check is never approved. The checks after an approval still run. A policy
    /// sealed without it keeps its serialized form and digest.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CandidateChecks { get; init; }

    /// <summary>
    /// Authors and reviewers also receive the original text around every writable excerpt, which stays read-only. A policy
    /// sealed without it keeps its serialized form and digest.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExcerptContext { get; init; }

    /// <summary>
    /// Only errors, failed checks and incomplete revisions send a candidate back. A review that asks for changes without an
    /// error accepts it, and its findings become outstanding risks of the candidate that the person approves. A policy
    /// sealed without it keeps its serialized form and digest.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WarningsDoNotBlock { get; init; }

    /// <summary>
    /// From this round on, 0 being the first candidate, a reviewed candidate whose checks passed is accepted even when its
    /// review still asks for corrections. Its open errors become outstanding risks that the person approves. Null, which is
    /// omitted, never accepts an open error.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? OpenErrorsFromRound { get; init; }

    public bool AcceptsOpenErrors(int? round) => WarningsDoNotBlock && OpenErrorsFromRound is { } first && round >= first;

    public BuildStageLimits Stage(BuildStage stage) => Stages[(int)stage - 1];

    public int MaximumProviderExecutionSeconds()
    {
        var initial = Math.Max(Stage(BuildStage.Author).StartToCloseSeconds, Stage(BuildStage.Review).StartToCloseSeconds);
        return MaximumRevisionRounds == 0 ? initial : Math.Max(initial,
            Math.Max(Stage(BuildStage.AuthorRevision).StartToCloseSeconds, Stage(BuildStage.ReviewRevision).StartToCloseSeconds));
    }

    /// <summary>Each round's candidate can reach the required checks once, with the sealed attempts per verification.</summary>
    public int MaximumVerificationClaims() => (int)Math.Min(BuildExecutionPolicyCeilings.MaximumAttemptsPerStage,
        (long)Stage(BuildStage.Verify).MaximumAttempts * (1 + MaximumRevisionRounds));

    public DateTimeOffset SourceCaptureCloseBy(DateTimeOffset admittedAt) =>
        admittedAt.AddSeconds(Math.Min(RunSeconds, Stage(BuildStage.SourceCapture).ScheduleToCloseSeconds));

    public TimeSpan SourceCaptureBudget(DateTimeOffset admittedAt, DateTimeOffset databaseNow) =>
        BuildAttemptDeadlines.Create(Stage(BuildStage.SourceCapture), admittedAt, databaseNow, admittedAt.AddSeconds(RunSeconds))
            is { } deadlines ? deadlines.FinishBy - databaseNow : TimeSpan.Zero;

    // A policy read back from a durable checkpoint has a different immutable array instance.
    public bool Equals(BuildExecutionPolicy? other) => ReferenceEquals(this, other) || other is not null &&
        Version == other.Version && RunSeconds == other.RunSeconds && ApprovalSeconds == other.ApprovalSeconds &&
        MaximumInputBytes == other.MaximumInputBytes && MaximumOutputTokensPerAttempt == other.MaximumOutputTokensPerAttempt &&
        MaximumOutputTokensPerRun == other.MaximumOutputTokensPerRun && MaximumFinalOutputBytes == other.MaximumFinalOutputBytes &&
        MaximumStreamBytes == other.MaximumStreamBytes && MaximumRunUsd == other.MaximumRunUsd &&
        MaximumDailyUsd == other.MaximumDailyUsd && MaximumRevisionRounds == other.MaximumRevisionRounds && CompactRevisions == other.CompactRevisions &&
        ContinuePredecessor == other.ContinuePredecessor && ReviewHistory == other.ReviewHistory &&
        CandidateChecks == other.CandidateChecks && ExcerptContext == other.ExcerptContext &&
        WarningsDoNotBlock == other.WarningsDoNotBlock && OpenErrorsFromRound == other.OpenErrorsFromRound &&
        Stages.IsDefault == other.Stages.IsDefault && (Stages.IsDefault || Stages.SequenceEqual(other.Stages));

    public override int GetHashCode() => HashCode.Combine(Version, RunSeconds, ApprovalSeconds,
        MaximumInputBytes, MaximumOutputTokensPerRun, MaximumRunUsd, MaximumDailyUsd, MaximumRevisionRounds);

    public ImmutableArray<string> Validate()
    {
        var violations = ImmutableArray.CreateBuilder<string>();
        Require(Version == CurrentVersion, nameof(Version));
        Require(RunSeconds > 0, nameof(RunSeconds));
        Require(ApprovalSeconds is null or > 0, nameof(ApprovalSeconds));
        Require(MaximumInputBytes is > 0 and <= PersonalBuildTechnicalBounds.RequestBytes, nameof(MaximumInputBytes));
        Require(MaximumOutputTokensPerAttempt is > 0 and <= PersonalBuildTechnicalBounds.OutputTokens, nameof(MaximumOutputTokensPerAttempt));
        Require(MaximumOutputTokensPerRun > 0 && MaximumOutputTokensPerRun >= MaximumOutputTokensPerAttempt, nameof(MaximumOutputTokensPerRun));
        Require(MaximumFinalOutputBytes is > 0 and <= PersonalBuildTechnicalBounds.ArtifactBytes, nameof(MaximumFinalOutputBytes));
        Require(MaximumFinalOutputBytes is > 0 and <= PersonalBuildTechnicalBounds.ArtifactBytes &&
            MaximumStreamBytes >= PersonalBuildTechnicalBounds.ReceiptBytes(MaximumFinalOutputBytes) &&
            MaximumStreamBytes <= PersonalBuildTechnicalBounds.ParserBufferBytes, nameof(MaximumStreamBytes));
        Require(MaximumRunUsd >= 0 && MaximumDailyUsd >= MaximumRunUsd, nameof(MaximumRunUsd) + "/" + nameof(MaximumDailyUsd));
        Require(MaximumRevisionRounds is >= 0 and <= BuildStageRole.MaximumRevisionRounds, nameof(MaximumRevisionRounds));
        Require(!CompactRevisions || MaximumRevisionRounds > 0, nameof(CompactRevisions));
        Require(!ContinuePredecessor || CompactRevisions, nameof(ContinuePredecessor));
        Require(!ReviewHistory || CompactRevisions, nameof(ReviewHistory));
        Require(!CandidateChecks || CompactRevisions, nameof(CandidateChecks));
        Require(!ExcerptContext || CompactRevisions, nameof(ExcerptContext));
        Require(!WarningsDoNotBlock || CandidateChecks, nameof(WarningsDoNotBlock));
        Require(OpenErrorsFromRound is null || WarningsDoNotBlock && OpenErrorsFromRound >= 0 &&
            OpenErrorsFromRound <= MaximumRevisionRounds, nameof(OpenErrorsFromRound));
        var stages = Enum.GetValues<BuildStage>();
        Require(!Stages.IsDefault && Stages.Length == stages.Length, nameof(Stages));
        if (Stages.IsDefault || Stages.Length != stages.Length) return violations.ToImmutable();

        foreach (var stage in stages)
        {
            var limits = Stage(stage);
            if (limits is null)
            {
                violations.Add($"Stages.{stage}");
                continue;
            }

            var maximum = stage switch
            {
                BuildStage.Author or BuildStage.Review or BuildStage.AuthorRevision or BuildStage.ReviewRevision =>
                    PersonalBuildTechnicalBounds.TransportSeconds,
                BuildStage.Verify => BuildExecutionPolicyCeilings.VerificationSeconds,
                _ => PersonalBuildTechnicalBounds.MaximumLeaseSeconds - PersonalBuildTechnicalBounds.SettlementMarginSeconds
            };
            var minimum = stage == BuildStage.Verify ? BuildExecutionPolicyCeilings.MinimumVerificationSeconds : 1;
            Require(limits.ScheduleToStartSeconds > 0, $"Stages.{stage}.ScheduleToStartSeconds");
            Require(limits.StartToCloseSeconds >= minimum && limits.StartToCloseSeconds <= maximum, $"Stages.{stage}.StartToCloseSeconds");
            Require(limits.ScheduleToCloseSeconds <= RunSeconds &&
                limits.ScheduleToCloseSeconds >= (long)limits.ScheduleToStartSeconds + limits.StartToCloseSeconds,
                $"Stages.{stage}.ScheduleToCloseSeconds");
            Require(limits.HeartbeatSeconds > 0 && limits.HeartbeatSeconds <= limits.StartToCloseSeconds,
                $"Stages.{stage}.HeartbeatSeconds");
            Require(limits.MaximumAttempts is > 0 and <= BuildExecutionPolicyCeilings.MaximumAttemptsPerStage,
                $"Stages.{stage}.MaximumAttempts");
        }

        return violations.ToImmutable();

        void Require(bool valid, string property)
        {
            if (!valid) violations.Add(property);
        }
    }

    public string Digest()
        => Convert.ToHexStringLower(SHA256.HashData(CanonicalBytes()));

    public byte[] CanonicalBytes()
    {
        if (!Validate().IsEmpty) throw new InvalidOperationException("Invalid Build execution policy.");
        return JsonSerializer.SerializeToUtf8Bytes(this, BuildExecutionPolicyJson.Default.BuildExecutionPolicy);
    }
}

public static class BuildExecutionPolicyCeilings
{
    // The durable scheduler stores a maximum-claims value in the range 1 through 100.
    public const int MaximumAttemptsPerStage = 100;

    // Supported range of the contained verification job. A finite ceiling also
    // bounds how long a detached verifier can live after its caller disappears.
    public const int MinimumVerificationSeconds = 2;
    public const int VerificationSeconds = 600;
}

public readonly record struct BuildAttemptDeadlines(DateTimeOffset StartBy, DateTimeOffset FinishBy,
    DateTimeOffset CloseBy, DateTimeOffset GrantExpiresAt)
{
    public static BuildAttemptDeadlines? Create(BuildStageLimits limits, DateTimeOffset queuedAt,
        DateTimeOffset startedAt, DateTimeOffset runDeadline)
    {
        var close = queuedAt.AddSeconds(limits.ScheduleToCloseSeconds);
        if (runDeadline < close) close = runDeadline;
        var startBy = queuedAt.AddSeconds(limits.ScheduleToStartSeconds);
        var finish = startedAt.AddSeconds(limits.StartToCloseSeconds);
        if (startedAt < queuedAt || startedAt >= startBy || finish > close) return null;
        return new(startBy, finish, close, finish.AddSeconds(PersonalBuildTechnicalBounds.SettlementMarginSeconds));
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(BuildExecutionPolicy))]
internal sealed partial class BuildExecutionPolicyJson : JsonSerializerContext;
