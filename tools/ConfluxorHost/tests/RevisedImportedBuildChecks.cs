#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj

using System.Collections.Immutable;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Core.Observability;

var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
var workspace = Guid.NewGuid();
var actor = Guid.NewGuid();
var project = Guid.NewGuid();
var repository = Guid.NewGuid();
var run = Guid.NewGuid();
var key = new WorkSourceKey(workspace, Guid.NewGuid(), "42");
var seed = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
int passed = 0;
seed.BootstrapWorkspace(workspace, actor);
seed.ConfigureWorkSources([new(key, "fixture", TimeSpan.FromMinutes(30), [actor])]);
const string description = """{"operation":"include-lower-bound","path":"src/range.py","function":"in_range"}""";
var issue = new SourceIssue("101", "7", "https://fixture.invalid/issues/7", now, now, "rev-7",
    "Include the lower bound", description, "open", ["42"]);
Check(seed.ApplyWorkSourcePage(key, actor, 0, new([issue]), now, null) == SchedulingStatus.Applied &&
      seed.SetSourceMapping(key, actor, "42", actor, 1) == SchedulingStatus.Applied, "imported issue maps to the verified fixture owner");
var task = seed.Snapshot.WorkSources.Single().Tasks.Single().Id;
var authority = seed.ResolveBacklogAuthority(workspace, task, actor)!;
var contextPin = new string('a', 64);
var executionPin = new string('b', 64);
var source = new EngineeringSourceBaseline(workspace, run, repository, contextPin, new string('c', 64));
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), contextPin), repository, "remote-git", contextPin, executionPin, key);
var intent = new EngineeringRunIntent(workspace, actor, Guid.NewGuid(), project, Guid.NewGuid(), 1, task,
    authority.Scope.Revision, true, run, WorkflowMode.Build, policy, contextPin);
var binding = new EngineeringIntentExecution(intent, source, new("fixture", "model"), executionPin, executionPin, 0);
var graph = new EngineeringStageGraph(1, false, [.. EngineeringStageGraph.Roles(false)
    .Select(role => new EngineeringStageGrant(role, "fixture", "model", ExecutionFunding.Local, 0, 8192))]);
var definition = new StepInputDefinition(1, executionPin, "build", WorkflowMode.Build,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry],
    [new("source", "Pinned remote source", TimeSpan.FromMinutes(30),
        [new(ContextOrigin.Repository, repository.ToString("D"))], [source.Digest])]);
var inputs = new ScheduledStepInputs(definition, authority, "fixture-checkpoint",
    [new(authority.Scope, "source", source.Digest, new(ContextOrigin.Repository, repository.ToString("D"), now, source.Digest))])
{
    MembershipRevision = 1, StageGraph = graph, EngineeringIntent = binding, EngineeringPolicyDigest = executionPin,
    UsageQuote = new("fixture", now.AddMinutes(-1), now.AddMinutes(30), 0, true)
};
Check(seed.ChangeMemberCredit(workspace, actor, actor,
    new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 0, "local fixture")) == SchedulingStatus.Applied,
    "fixture verification has local zero-dollar member authority");
var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
seed.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 1));
seed.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 1));
var work = new ScheduledWork(run, "fixture", task.ToString("D"), project.ToString("D"),
    "imported-build", authority.Scope.Revision, ExecutionFunding.Local, [], now);
var parent = new ScheduledJob(work, ScheduledState.Leased, now, now, 1, 2,
    new(run, "fixture", Guid.NewGuid(), 1), now.AddMinutes(2), Governed: true);
var checkpoint = new ClarificationEvent(Guid.NewGuid(), run, 1, ClarificationEventKind.Registered, now, actor, inputs, []);
var author = TerminalStage("author");
var reviewer = TerminalStage("review");
var revisedAuthor = TerminalStage("author-revision");
var revisedReviewer = TerminalStage("review-revision");
var snapshot = seed.Snapshot with
{
    Accounts = [.. seed.Snapshot.Accounts.Select(account => account with
        { Reserved = account.Definition.Resource == concurrency ? 1 : 0 })],
    Reservations = [.. seed.Snapshot.Accounts.Select(account =>
        new ResourceReservation(run, 1, account.Definition.Id, account.Definition.Resource == concurrency ? 1 : 0,
            account.Definition.Resource == concurrency ? 1 : 0, null))],
    Jobs = [parent, author.Job, reviewer.Job, revisedAuthor.Job, revisedReviewer.Job],
    Clarifications = [checkpoint, author.Checkpoint, reviewer.Checkpoint, revisedAuthor.Checkpoint, revisedReviewer.Checkpoint],
    Settlements = [author.Settlement, reviewer.Settlement, revisedAuthor.Settlement, revisedReviewer.Settlement]
};
var complete = new SchedulingMutation.CompleteIntentBuild(parent, checkpoint.Id, "t04-candidate:" + contextPin,
    revisedAuthor.Job.DispatchId!.Value, revisedReviewer.Job.DispatchId!.Value, null, true, binding, () => true)
    { Revised = true };
Check((complete with { Revised = false }).Apply(new SchedulingTransaction(snapshot, now)).Status == SchedulingStatus.Denied,
    "original-round completion cannot claim the revised dispatches");
Check((complete with { Reviewer = reviewer.Job.DispatchId!.Value }).Apply(new SchedulingTransaction(snapshot, now))
      .Status == SchedulingStatus.Denied, "completion rejects a reviewer from the wrong round");
var originalReviewUnsettled = new SchedulingTransaction(snapshot with
    { Settlements = snapshot.Settlements.Remove(reviewer.Settlement) }, now);
Check(complete.Apply(originalReviewUnsettled).Status == SchedulingStatus.Denied,
    "completion requires the original review settlement after a revision");
var failed = new SchedulingTransaction(snapshot, now);
Check((complete with { Passed = false }).Apply(failed).Status == SchedulingStatus.Denied &&
    EngineeringRunEvidence.FromSnapshot(failed.Snapshot, run).AcceptedIntegratedCandidate is null,
    "an accepted revision cannot replace protected verification");
var tx = new SchedulingTransaction(snapshot, now);
Check(complete.Apply(tx).Status == SchedulingStatus.Applied,
    "an accepted revised pair can complete the imported Build");

var accepted = EngineeringRunEvidence.FromSnapshot(tx.Snapshot, run);
var candidate = EngineeringCandidate.Capture(run, authority.Scope.Revision,
    ImmutableDictionary<string, string>.Empty.Add(repository.ToString("D"), source.Digest),
    ["src/range.py"], "fixture: revised patch"u8, [new("protected", 0)], [])
    with { AuthorDispatch = complete.Author, ReviewDispatch = complete.Reviewer, Revised = true };
var previousAuthor = EngineeringRunEvidence.FromSnapshot(tx.Snapshot, author.Job.Work.Id);
var previousReviewer = EngineeringRunEvidence.FromSnapshot(tx.Snapshot, reviewer.Job.Work.Id);
var finalAuthor = EngineeringRunEvidence.FromSnapshot(tx.Snapshot, revisedAuthor.Job.Work.Id);
var finalReviewer = EngineeringRunEvidence.FromSnapshot(tx.Snapshot, revisedReviewer.Job.Work.Id);
var request = new OperationalReviewEvidence(workspace, task, run, reviewer.Job.DispatchId!.Value, contextPin, "revise", 0, 0, 1);
var decision = new OperationalReviewEvidence(workspace, task, run, complete.Reviewer, candidate.DiffDigest, "accept", 0, 0, 0);
Check(accepted.MatchesAcceptedImportedReview(binding, complete.Artifact, candidate, decision) &&
      Export(candidate, previousAuthor, previousReviewer, request),
    "export accepts the final independent review and both rounds of exact settlements");
Check(!Export(candidate, null, previousReviewer, request) &&
      !Export(candidate, previousAuthor, previousReviewer with { HasConflictingReceipt = true }, request),
    "export requires all original settlements to remain unambiguous");
Check(!Export(candidate, previousAuthor, previousReviewer, null) &&
      !Export(candidate, previousAuthor, previousReviewer, request with { Disposition = "reject" }) &&
      !Export(candidate, previousAuthor, previousReviewer, request with { Dispatch = complete.Reviewer }),
    "export requires a durable revision request from the original reviewer");
Check(!Export(candidate, previousAuthor, previousReviewer, request with { CandidateDigest = candidate.DiffDigest }),
    "a revision must change the reviewed diff");
var checksFailed = request with { Disposition = "accept", Errors = 0, ChecksFailed = true };
Check(Export(candidate, previousAuthor, previousReviewer, checksFailed) &&
      !Export(candidate, previousAuthor, previousReviewer, checksFailed with { ChecksFailed = false }) &&
      !Export(candidate, previousAuthor, previousReviewer, checksFailed with { Disposition = "reject" }) &&
      !Export(candidate, previousAuthor, previousReviewer, checksFailed with { CandidateDigest = candidate.DiffDigest }) &&
      !JsonSerializer.SerializeToElement(checksFailed).TryGetProperty("ChecksFailed", out _),
    "export accepts a round opened by recorded failed checks and never by an acceptance alone");
Check(!Export(candidate with { Revised = false }, previousAuthor, previousReviewer, request) &&
      !accepted.MatchesAcceptedImportedReview(binding, complete.Artifact, candidate,
          decision with { Dispatch = request.Dispatch }),
    "export cannot relabel the round or reuse the first review as final acceptance");
Check(!JsonSerializer.SerializeToElement(candidate with { Revised = false }).TryGetProperty("Revised", out _) &&
      JsonSerializer.SerializeToElement(candidate).GetProperty("Revised").GetBoolean(),
    "candidate metadata preserves original serialization and records the revised round");

// A third candidate: round 1's review asked for another revision and round 2 was accepted.
var secondAuthor = TerminalStage("author-revision-2");
var secondReviewer = TerminalStage("review-revision-2");
var later = snapshot with
{
    Jobs = [.. snapshot.Jobs, secondAuthor.Job, secondReviewer.Job],
    Clarifications = [.. snapshot.Clarifications, secondAuthor.Checkpoint, secondReviewer.Checkpoint],
    Settlements = [.. snapshot.Settlements, secondAuthor.Settlement, secondReviewer.Settlement]
};
var completeLater = complete with { Author = secondAuthor.Job.DispatchId!.Value,
    Reviewer = secondReviewer.Job.DispatchId!.Value, RevisionRound = 2 };
Check(new[] { revisedAuthor, revisedReviewer }.All(stage => completeLater.Apply(new SchedulingTransaction(later with
        { Settlements = later.Settlements.Remove(stage.Settlement) }, now)).Status == SchedulingStatus.Denied) &&
    (completeLater with { RevisionRound = 0 }).Apply(new SchedulingTransaction(later, now)).Status == SchedulingStatus.Denied &&
    (completeLater with { RevisionRound = 9 }).Apply(new SchedulingTransaction(later, now)).Status == SchedulingStatus.Denied &&
    (completeLater with { Revised = false }).Apply(new SchedulingTransaction(later, now)).Status == SchedulingStatus.Denied,
    "a later round completes only as itself and with every earlier round settled");
var laterTx = new SchedulingTransaction(later, now);
Check(completeLater.Apply(laterTx).Status == SchedulingStatus.Applied, "an accepted second round can complete the imported Build");
var laterAccepted = EngineeringRunEvidence.FromSnapshot(laterTx.Snapshot, run);
var laterCandidate = candidate with { AuthorDispatch = completeLater.Author, ReviewDispatch = completeLater.Reviewer, RevisionRound = 2 };
var firstRound = new EarlierRevisionRound(EngineeringRunEvidence.FromSnapshot(laterTx.Snapshot, revisedAuthor.Job.Work.Id), null,
    EngineeringRunEvidence.FromSnapshot(laterTx.Snapshot, revisedReviewer.Job.Work.Id), null,
    request with { Dispatch = revisedReviewer.Job.DispatchId!.Value, CandidateDigest = executionPin });
Check(ExportLater(laterCandidate, firstRound) && laterCandidate.AcceptedRound == 2 && candidate.AcceptedRound == 1,
    "export accepts the second round with the exact evidence of the first");
Check(!ExportLater(laterCandidate) && !ExportLater(laterCandidate, firstRound, firstRound) &&
      !ExportLater(laterCandidate, firstRound with { Author = null }) && !ExportLater(laterCandidate, firstRound with { Reviewer = null }) &&
      !ExportLater(laterCandidate, firstRound with { Request = null }) &&
      !ExportLater(laterCandidate, firstRound with { Request = firstRound.Request! with { Disposition = "accept" } }) &&
      !ExportLater(laterCandidate, firstRound with { Request = firstRound.Request! with { Dispatch = request.Dispatch } }) &&
      !ExportLater(laterCandidate, firstRound with { Request = firstRound.Request! with { CandidateDigest = candidate.DiffDigest } }),
    "export requires the settled stages and the changed-diff revision request of every earlier round");
Check(!ExportLater(laterCandidate with { RevisionRound = 0 }, firstRound) && !ExportLater(laterCandidate with { RevisionRound = 3 }, firstRound) &&
      !ExportLater(laterCandidate with { Revised = false }, firstRound) && (candidate with { RevisionRound = 1 }).AcceptedRound is null,
    "export cannot relabel a later round");
Check(!JsonSerializer.SerializeToElement(candidate).TryGetProperty("RevisionRound", out _) &&
      !JsonSerializer.SerializeToElement(candidate).TryGetProperty("AcceptedRound", out _) &&
      JsonSerializer.Deserialize<EngineeringCandidate>(JsonSerializer.Serialize(laterCandidate))!.AcceptedRound == 2,
    "only a later round adds candidate metadata");
// A renewal of the verification carries every stage, the accepting review included, for round 0 and for later rounds.
CheckCarried(accepted, candidate, finalAuthor, finalReviewer, previousAuthor, previousReviewer, request, []);
CheckCarried(laterAccepted, laterCandidate, EngineeringRunEvidence.FromSnapshot(laterTx.Snapshot, secondAuthor.Job.Work.Id),
    EngineeringRunEvidence.FromSnapshot(laterTx.Snapshot, secondReviewer.Job.Work.Id), previousAuthor, previousReviewer, request,
    [firstRound with { AuthorCheckpoint = checkpoint, ReviewerCheckpoint = checkpoint }]);
CheckCarried(accepted, candidate with { Revised = false, AuthorDispatch = author.Job.DispatchId, ReviewDispatch = reviewer.Job.DispatchId },
    previousAuthor, previousReviewer, null, null, null, []);
Console.WriteLine($"PASS Revised imported Build ({passed} checks)");
return 0;

bool Export(EngineeringCandidate evidence, EngineeringRunEvidence? originalAuthor,
    EngineeringRunEvidence? originalReviewer, OperationalReviewEvidence? revise) =>
    accepted.MatchesAcceptedImportedSettlements(evidence, checkpoint, finalAuthor, finalReviewer, null,
        originalAuthor, originalReviewer, revise);

bool ExportLater(EngineeringCandidate evidence, params EarlierRevisionRound[] earlier) =>
    laterAccepted.MatchesAcceptedImportedSettlements(evidence, checkpoint,
        EngineeringRunEvidence.FromSnapshot(laterTx.Snapshot, secondAuthor.Job.Work.Id),
        EngineeringRunEvidence.FromSnapshot(laterTx.Snapshot, secondReviewer.Job.Work.Id), null,
        EngineeringRunEvidence.FromSnapshot(laterTx.Snapshot, author.Job.Work.Id),
        EngineeringRunEvidence.FromSnapshot(laterTx.Snapshot, reviewer.Job.Work.Id), request, earlierRounds: [.. earlier]);

void CheckCarried(EngineeringRunEvidence completed, EngineeringCandidate evidence, EngineeringRunEvidence last,
    EngineeringRunEvidence reviewed, EngineeringRunEvidence? firstAuthor, EngineeringRunEvidence? firstReviewer,
    OperationalReviewEvidence? revise, ImmutableArray<EarlierRevisionRound> earlier)
{
    var round = evidence.AcceptedRound!.Value;
    BuildStageCarryover Carry(string role, EngineeringRunEvidence stage) =>
        new(1, role, checkpoint.Id, stage.Job!.Work.Id, stage.Job.DispatchId!.Value, contextPin);
    var reviewRole = round == 0 ? "review" : BuildStageRole.ReviewRevision(round);
    var first = firstAuthor ?? last;
    var carriedInputs = inputs with
    {
        CarriedBuildAuthor = new BuildAuthorCarryover(1, checkpoint.Id, first.Job!.Work.Id, first.Job.DispatchId!.Value, contextPin, source.Digest),
        CarriedBuildReview = Carry("review", firstReviewer ?? reviewed),
        CarriedBuildRevision = round == 0 ? null : Carry("author-revision", round == 1 ? last : earlier[0].Author!),
        CarriedBuildRounds = round == 0 ? null : round == 1 ? [Carry(reviewRole, reviewed)] :
            [Carry("review-revision", earlier[0].Reviewer!), Carry("author-revision-2", last), Carry(reviewRole, reviewed)]
    };
    bool Exports(ScheduledStepInputs renewed, EngineeringRunEvidence? reviewer = null, bool original = true) =>
        (completed with { Current = completed.Current! with { Version = 9, Inputs = renewed } }).MatchesAcceptedImportedSettlements(
            evidence, new(Guid.NewGuid(), run, 8, ClarificationEventKind.AuthorityRenewed, now, actor, renewed, []), last,
            reviewer ?? reviewed, null, firstAuthor, firstReviewer, revise, carriedAuthorCheckpoint: renewed.CarriedBuildAuthor is null ? null : checkpoint,
            carriedReviewCheckpoint: round == 0 || renewed.CarriedBuildReview is null ? null : checkpoint,
            carriedRevisionCheckpoint: round == 0 ? null : checkpoint, earlierRounds: earlier,
            acceptingReviewCheckpoint: original ? checkpoint : null);
    Check(Exports(carriedInputs), $"export accepts a renewed verification of round {round}");
    Check(!Exports(carriedInputs, original: false) && !Exports(carriedInputs, last) &&
          !Exports(carriedInputs, reviewed with { HasConflictingReceipt = true }) &&
          !Exports(carriedInputs with { CarriedBuildAuthor = null }) &&
          (round == 0 || !Exports(carriedInputs with { CarriedBuildReview = null })) &&
          !Exports(carriedInputs with { CarriedBuildRounds = [.. carriedInputs.CarriedBuildRounds ?? [],
              Carry(BuildStageRole.AuthorRevision(round + 2), last)] }) &&
          (round > 0 || !Exports(carriedInputs with { CarriedBuildRevision = Carry("author-revision", last) })),
        $"export of a renewed round {round} requires its exact review, every earlier stage and no later one");
}

(ScheduledJob Job, ClarificationEvent Checkpoint, RecordedSettlement Settlement) TerminalStage(string role)
{
    var id = Guid.NewGuid();
    var dispatch = Guid.NewGuid();
    var stageWork = work with { Id = id, WorkReference = $"v02-stage:{run:N}:{checkpoint.Id:N}:{role}:{executionPin}" };
    var stageJob = new ScheduledJob(stageWork, ScheduledState.Completed, now, null, 1, 3,
        new(id, "fixture", Guid.NewGuid(), 1), now.AddMinutes(1), dispatch, true, Governed: true);
    return (stageJob, new(Guid.NewGuid(), id, 3, ClarificationEventKind.Dispatched, now, actor,
        inputs with { EngineeringIntent = null, StageGraph = null, Definition = definition with { Mode = WorkflowMode.Analyze, Step = role } }, []),
        new(new(Guid.NewGuid(), id, true, [], $"execution:{dispatch:N}"), now));
}

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    passed++;
}
