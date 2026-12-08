using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Workflows;

/// <summary>Operator-selected comparable work. Each registered provider is bound to one sealed local approval.</summary>
public sealed record EngineeringOutcomeFixture(Guid SourceTask, string SourceRevision, Dictionary<string, string> Approvals);

public sealed partial class StockEngineeringCatalog
{
    private static void ValidateReviewedAuthorFixtures(StockEngineeringSettings settings, EngineeringGatewayRoutes? routes)
    {
        if (settings.Gateways?.ReviewedAuthorFixtures is not { } fixtures) return;
        if (routes is null || settings.Gateways.Routing is not { } policy || settings.DraftTarget is null ||
            settings.ParallelAuthorPaths is not null || fixtures.Length < policy.MinimumReviewedFixtures ||
            fixtures.Length is < 1 or > 32 || fixtures.Any(f => f is null || f.SourceTask == Guid.Empty ||
                f.SourceRevision is not { Length: > 0 and <= 256 } || f.Approvals is not { Count: > 0 and <= 16 }) ||
            fixtures.Sum(f => f.Approvals.Count) > 32 ||
            fixtures.Select(f => f.SourceTask).Distinct().Count() != fixtures.Length)
            throw new InvalidDataException("Invalid reviewed author comparison cohort.");
        var providers = fixtures[0].Approvals.Keys.ToHashSet(StringComparer.Ordinal);
        var seals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fixture in fixtures)
        {
            if (!providers.SetEquals(fixture.Approvals.Keys) || fixture.Approvals.Any(pair =>
                routes.FindService(pair.Key)?.ReviewedRuntimeVersion is null || pair.Value is not { Length: 64 } ||
                !pair.Value.All(char.IsAsciiHexDigit) || !seals.Add(pair.Value)))
                throw new InvalidDataException("Each cohort member must have a distinct sealed approval for each pinned route.");
        }
    }

    private async Task<RouteComparison?> ReadAuthorComparisonAsync(StepInputAuthority reader,
        EngineeringOutcomeFixture[] fixtures, CancellationToken token)
    {
        if (executionHistory is null || settings.DraftTarget is not { } target || !target.Reviewers.Contains(reader.Requester))
            return null;
        var now = clock.GetUtcNow();
        bool Fresh(DateTimeOffset at) => at <= now && now - at <= TimeSpan.FromDays(30);
        var snapshot = await storage.TransactAsync(tx =>
            fixtures.All(f => tx.ResolveBacklogAuthority(settings.Workspace, f.SourceTask, reader.Requester) is { } access &&
                access.Scope.Revision == f.SourceRevision && tx.ReadBacklogItem(settings.Workspace, reader.Requester, f.SourceTask)
                    is { Availability: IssueAvailability.Visible } item &&
                item.Source == new WorkSourceKey(settings.Workspace, settings.Connection, settings.Container))
            ? tx.Snapshot : null, token);
        if (snapshot is null) return null;
        var store = new FileEngineeringCandidateStore(settings.OutputDirectory, settings.Workspace);
        var observations = ImmutableArray.CreateBuilder<ReviewedRouteObservation>();
        var fixtureIds = ImmutableArray.CreateBuilder<string>();
        var seals = new List<string> { "approved-serial-engineering-author-v1" };
        foreach (var fixture in fixtures.OrderBy(f => f.SourceTask))
        {
            string? comparable = null;
            var fixtureId = fixture.SourceTask.ToString("D");
            fixtureIds.Add(fixtureId);
            foreach (var (provider, digest) in fixture.Approvals.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var service = gateways!.FindService(provider)!;
                var intent = snapshot.DraftIntents.SingleOrDefault(i => i.Digest == digest);
                if (intent is null || !Fresh(intent.ApprovedAt)) return null;
                var m = intent.Manifest;
                if (m.Seal() != digest || m.Workspace != settings.Workspace || m.Reviewer != reader.Requester ||
                    m.Task != fixture.SourceTask || m.TaskRevision != fixture.SourceRevision ||
                    m.Git.RepositoryKey != settings.Repository || m.Git.RepositoryId != target.RepositoryId ||
                    m.Git.Repository != target.Repository || m.Git.TargetBranch != target.TargetBranch ||
                    m.Git.BaseCommit != settings.BaseRevision || !m.RequiredChecks.Order(StringComparer.Ordinal)
                        .SequenceEqual(settings.Checks.Order(StringComparer.Ordinal))) return null;
                if (!snapshot.Settlements.Any(s => s.Evidence.JobId == m.Run && s.Evidence.TerminalConfirmed &&
                    s.Evidence.EvidenceReference == m.AcceptedEvidence && s.RecordedAt <= intent.ApprovedAt &&
                    Fresh(s.RecordedAt))) return null;
                var candidate = await store.ReadAcceptedAsync(snapshot, m.Run, token);
                if (candidate is not { AuthorDispatch: { } author, ReviewDispatch: { } review, CoauthorDispatch: null } ||
                    author == review || candidate.TaskRevision != fixture.SourceRevision || candidate.DiffDigest != m.DiffDigest ||
                    new ReviewedBuild(candidate, default).ReportDigest != m.ReportDigest ||
                    !candidate.RequiredChecksPassed(m.RequiredChecks.ToImmutableHashSet(StringComparer.Ordinal))) return null;
                var job = snapshot.Jobs.SingleOrDefault(j => j.DispatchId == author);
                var reviewer = snapshot.Jobs.SingleOrDefault(j => j.DispatchId == review);
                if (!Settled(job, "author", author) || !Settled(reviewer, "review", review) || job!.Work.ProviderId != provider) return null;
                var checkpoint = snapshot.Clarifications.LastOrDefault(e => e.JobId == job.Work.Id);
                var receipt = checkpoint?.Inputs.ContextReceipt;
                if (checkpoint?.Kind != ClarificationEventKind.Dispatched || checkpoint.Inputs.Authority.Requester != reader.Requester ||
                    checkpoint.Inputs.Authority.Scope.Workspace != settings.Workspace.ToString("D") ||
                    receipt is not { Stage: "author", ComparableAuthorInputSha256.Length: 64, PromptSha256.Length: 64 } ||
                    !job.Work.WorkReference.EndsWith(":" + receipt.PromptSha256, StringComparison.Ordinal) ||
                    receipt.QualifiedRuntimeVersion != service.ReviewedRuntimeVersion || receipt.RepositoryRevision != settings.BaseRevision ||
                    receipt.Model != service.Route.Model || receipt.Recipient != service.Recipient ||
                    comparable is not null && comparable != receipt.ComparableAuthorInputSha256) return null;
                comparable = receipt.ComparableAuthorInputSha256;
                var execution = await executionHistory.GetExecutionAsync(author, token);
                if (execution is not { State: PersistedExecutionState.Completed, Attempt: not null, FinishedAt: { } finished,
                    Mode: ExecutionMode.PureInference, Completion: { Outcome: CoordinatedExecutionOutcome.Succeeded,
                        ProviderStatus: ExecutionStatus.Succeeded, CoordinationDuration: { } elapsed, Consumption.Tokens: { } usage } }
                    || execution.ExecutionId != author || execution.ProviderId != provider || execution.TaskId != fixtureId ||
                    execution.ProjectId != job.Work.ProjectId || finished > intent.ApprovedAt || !Fresh(finished) ||
                    elapsed <= TimeSpan.Zero || usage.InputTokens <= 0 || usage.OutputTokens <= 0 ||
                    usage.InputTokens > long.MaxValue - usage.OutputTokens ||
                    !snapshot.Settlements.Any(s => s.Evidence.JobId == job.Work.Id && s.Evidence.TerminalConfirmed &&
                        s.Evidence.EvidenceReference == $"execution:{author:N}" &&
                        s.Evidence.Observations.Any(o => o.Resource.Kind == ResourceKind.OutputTokens && o.Amount == usage.OutputTokens))) return null;
                observations.Add(new(service.Route, fixtureId, digest, intent.ApprovedAt, true, elapsed, usage.TotalTokens));
                seals.AddRange([fixtureId, digest, receipt.QualifiedRuntimeVersion!, comparable, author.ToString("N"),
                    elapsed.Ticks.ToString(CultureInfo.InvariantCulture), usage.TotalTokens.ToString(CultureInfo.InvariantCulture)]);

                bool Settled(ScheduledJob? stage, string role, Guid dispatch) =>
                    stage is { State: ScheduledState.Completed, TerminalConfirmed: true, Governed: true } &&
                    stage.Work.TaskId == fixtureId && stage.Work.WorkVersion == fixture.SourceRevision &&
                    stage.Work.WorkReference.Split(':') is ["v02-stage", var parent, _, var actualRole, _] &&
                    parent == m.Run.ToString("N") && actualRole == role &&
                    snapshot.Settlements.Any(s => s.Evidence.JobId == stage.Work.Id && s.Evidence.TerminalConfirmed &&
                        s.Evidence.EvidenceReference == $"execution:{dispatch:N}" && s.RecordedAt <= intent.ApprovedAt && Fresh(s.RecordedAt));
            }
        }
        return new(Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(seals))), "engineering",
            ExecutionMode.PureInference, fixtureIds.ToImmutable(), observations.ToImmutable());
    }
}
