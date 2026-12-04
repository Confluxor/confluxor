using System.Collections.Immutable;

namespace Orchestrix.Core;

public enum SyntheticEngineeringTask { DocumentationEdit, DataTransformation, ArithmeticCorrection }
public enum EngineeringRole { Author, Reviewer }

/// <summary>A staged synthetic agent submission. The claim has no authority over verification or review.</summary>
public sealed record EngineeringSubmission(string Participant, EngineeringRole Role, string Artifact, bool ClaimsSuccess);

public sealed record EngineeringBudget(int MaximumSubmissions, int MaximumArtifactCharacters, TimeSpan MaximumDuration);

public sealed record EngineeringWorkflow(string FixtureId, string FixtureVersion, SyntheticEngineeringTask Task,
    EngineeringBudget Budget, ImmutableArray<EngineeringSubmission> Submissions);

/// <summary>Only the artifact and trusted fixture metadata cross the verification boundary.</summary>
public sealed record EngineeringVerificationInput(string FixtureId, string FixtureVersion, SyntheticEngineeringTask Task,
    EngineeringRole Role, string Artifact, string? ReviewedAuthorArtifact);

public enum EngineeringVerificationOutcome { Unavailable, Passed, Failed }

/// <summary>Trusted, deterministic, bounded, in-process check over synthetic data.</summary>
public interface IEngineeringArtifactVerifier
{
    string Version { get; }
    EngineeringVerificationOutcome Verify(EngineeringVerificationInput input, CancellationToken cancellationToken);
}

public sealed record EngineeringVerificationReceipt(EngineeringRole Role, EngineeringVerificationOutcome Outcome);
public enum EngineeringDisposition { AwaitingReview, Escalated, Cancelled, BudgetExceeded }
public enum EngineeringReason { IndependentChecksPassed, InvalidWorkflow, VerificationFailed, VerificationUnavailable,
    CallerCancelled, SubmissionBudgetExceeded, ArtifactBudgetExceeded, DeadlineExceeded }

public sealed record EngineeringReceipt(string FixtureId, string FixtureVersion, string VerifierVersion,
    EngineeringDisposition Disposition, EngineeringReason Reason, int ArtifactCharactersExamined,
    ImmutableArray<EngineeringVerificationReceipt> Checks);

/// <summary>Coordinates staged author and reviewer submissions for closed synthetic workflows.</summary>
public sealed class SyntheticEngineeringCoordinator(IEngineeringArtifactVerifier verifier, TimeProvider timeProvider)
{
    public EngineeringReceipt Evaluate(EngineeringWorkflow workflow, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        var started = timeProvider.GetTimestamp();
        var checks = ImmutableArray.CreateBuilder<EngineeringVerificationReceipt>();
        var characters = 0;
        var version = verifier.Version;
        EngineeringReceipt Stop(EngineeringDisposition disposition, EngineeringReason reason) =>
            new(workflow.FixtureId, workflow.FixtureVersion, version, disposition, reason, characters, checks.ToImmutable());

        if (cancellationToken.IsCancellationRequested)
            return Stop(EngineeringDisposition.Cancelled, EngineeringReason.CallerCancelled);
        if (!Enum.IsDefined(workflow.Task) || string.IsNullOrWhiteSpace(workflow.FixtureId) ||
            string.IsNullOrWhiteSpace(workflow.FixtureVersion) || string.IsNullOrWhiteSpace(version) ||
            workflow.Budget is not { MaximumSubmissions: > 0, MaximumArtifactCharacters: > 0 } budget ||
            budget.MaximumDuration <= TimeSpan.Zero || workflow.Submissions.IsDefault)
            return Stop(EngineeringDisposition.Escalated, EngineeringReason.InvalidWorkflow);

        if (workflow.Submissions.Length > budget.MaximumSubmissions)
            return Stop(EngineeringDisposition.BudgetExceeded, EngineeringReason.SubmissionBudgetExceeded);
        if (workflow.Submissions is not
            [{ Role: EngineeringRole.Author } author, { Role: EngineeringRole.Reviewer } reviewer] ||
            string.IsNullOrWhiteSpace(author.Participant) || string.IsNullOrWhiteSpace(reviewer.Participant) ||
            string.Equals(author.Participant, reviewer.Participant, StringComparison.Ordinal))
            return Stop(EngineeringDisposition.Escalated, EngineeringReason.InvalidWorkflow);

        var remaining = budget.MaximumDuration - timeProvider.GetElapsedTime(started);
        // The timer API accepts at most uint.MaxValue - 1 milliseconds.
        if (remaining <= TimeSpan.Zero)
            return Stop(EngineeringDisposition.BudgetExceeded, EngineeringReason.DeadlineExceeded);
        if (budget.MaximumDuration > TimeSpan.FromMilliseconds(uint.MaxValue - 1))
            return Stop(EngineeringDisposition.Escalated, EngineeringReason.InvalidWorkflow);

        using var deadline = new CancellationTokenSource(remaining, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        EngineeringReceipt? Interruption() => cancellationToken.IsCancellationRequested
            ? Stop(EngineeringDisposition.Cancelled, EngineeringReason.CallerCancelled)
            : deadline.IsCancellationRequested || timeProvider.GetElapsedTime(started) >= budget.MaximumDuration
                ? Stop(EngineeringDisposition.BudgetExceeded, EngineeringReason.DeadlineExceeded) : null;

        if (workflow.Submissions.Any(x => x.Artifact is null))
            return Stop(EngineeringDisposition.Escalated, EngineeringReason.InvalidWorkflow);
        if ((long)author.Artifact.Length + reviewer.Artifact.Length > budget.MaximumArtifactCharacters)
            return Stop(EngineeringDisposition.BudgetExceeded, EngineeringReason.ArtifactBudgetExceeded);

        foreach (var submission in workflow.Submissions)
        {
            if (Interruption() is { } interrupted)
                return interrupted;

            characters += submission.Artifact.Length;
            var input = new EngineeringVerificationInput(workflow.FixtureId, workflow.FixtureVersion, workflow.Task,
                submission.Role, submission.Artifact, submission.Role == EngineeringRole.Reviewer ? author.Artifact : null);
            EngineeringVerificationOutcome outcome;
            try
            {
                outcome = verifier.Verify(input, linked.Token);
            }
            catch (Exception)
            {
                outcome = EngineeringVerificationOutcome.Unavailable;
            }

            if (Interruption() is { } stopped)
                return stopped;
            if (!Enum.IsDefined(outcome))
                outcome = EngineeringVerificationOutcome.Unavailable;
            checks.Add(new(submission.Role, outcome));
            if (outcome != EngineeringVerificationOutcome.Passed)
                return Stop(EngineeringDisposition.Escalated, outcome == EngineeringVerificationOutcome.Failed
                    ? EngineeringReason.VerificationFailed : EngineeringReason.VerificationUnavailable);
        }

        return Stop(EngineeringDisposition.AwaitingReview, EngineeringReason.IndependentChecksPassed);
    }
}
