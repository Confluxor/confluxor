#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj

using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var workspace = Guid.NewGuid();
var principal = Guid.NewGuid();
var repository = Guid.NewGuid();
var run = Guid.NewGuid();
var task = Guid.NewGuid();
var project = Guid.NewGuid();
var author = Guid.NewGuid();
var reviewer = Guid.NewGuid();
var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
const string revision = "imported-revision";
var digest = new string('a', 64);
var policyPin = new string('b', 64);
var artifact = "t04-candidate:" + new string('c', 64);
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), policyPin), repository, "remote-git",
    policyPin, policyPin, new(workspace, Guid.NewGuid(), "fixture"));
var intent = new EngineeringRunIntent(workspace, principal, Guid.NewGuid(), project, Guid.NewGuid(), 1,
    task, revision, true, run, WorkflowMode.Build, policy, digest);
var source = new EngineeringSourceBaseline(workspace, run, repository, policyPin, digest);
var binding = new EngineeringIntentExecution(intent, source, new("fixture", "model"), policyPin, policyPin, 0);
var work = new ScheduledWork(run, "fixture", task.ToString("D"), project.ToString("D"),
    "remote-reviewed-build", revision, ExecutionFunding.Local, [], now);
var parent = new ScheduledJob(work, ScheduledState.Completed, now, null, 1, 3,
    DispatchId: Guid.NewGuid(), TerminalConfirmed: true, Governed: true);
var graph = new EngineeringStageGraph(1, false, [.. EngineeringStageGraph.Roles(false)
    .Select(role => new EngineeringStageGrant(role, "fixture", "model", ExecutionFunding.Local, 0, 1024))]);
var checkpoint = new ClarificationEvent(Guid.NewGuid(), run, 3, ClarificationEventKind.Dispatched, now, principal,
    new ScheduledStepInputs(null, intent.DirectAuthority(), "fixture", [])
    {
        StageGraph = graph, EngineeringIntent = binding
    }, []);
var sealedRun = new EngineeringRunEvidence(parent, checkpoint, false, false, artifact);
var candidate = EngineeringCandidate.Capture(run, revision,
    ImmutableDictionary<string, string>.Empty.Add(repository.ToString("D"), source.Digest),
    ["tools/ConfluxorCli/Program.cs"], "synthetic exact candidate diff"u8, [new("protected", 0)], []) with
    { AuthorDispatch = author, ReviewDispatch = reviewer };
var accepted = new OperationalReviewEvidence(workspace, task, run, reviewer, candidate.DiffDigest, "accept", 0, 0, 0);

int passed = 0;
Check(sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate, accepted),
    "the verified parent and exact accepted reviewer observation authorize the same artifact");
Check(!sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate, null), "missing reviewer observation fails closed");
Check(!sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate, accepted with { Disposition = "reject" }),
    "terminal reviewer refusal cannot authorize export");
Check(!sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate, accepted with { Errors = 1 }),
    "an internally invalid accept observation fails closed");
Check(!sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate, accepted with { Dispatch = author }),
    "the author cannot stand in for the reviewer");
Check(!sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate, accepted with { CandidateDigest = digest }),
    "review acceptance for another diff cannot authorize this candidate");
Check(!sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate, accepted with { Task = Guid.NewGuid() }) &&
      !sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate, accepted with { Workspace = Guid.NewGuid() }) &&
      !sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate, accepted with { Run = Guid.NewGuid() }),
    "the reviewer observation is scoped to the exact workspace, task and run");
Check(!sealedRun.MatchesAcceptedImportedReview(binding, "t04-candidate:" + digest, candidate, accepted) &&
      !sealedRun.MatchesAcceptedImportedReview(binding with { GrantRevision = digest }, artifact, candidate, accepted),
    "artifact and intent grant must match the parent's durable acceptance");
Check(!sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate with { TaskRevision = "new-revision" }, accepted) &&
      !sealedRun.MatchesAcceptedImportedReview(binding, artifact,
          candidate with { BaseRevisions = candidate.BaseRevisions.SetItem(repository.ToString("D"), policyPin) }, accepted),
    "the candidate retains the exact task and source revisions");
Check(!(sealedRun with { HasConflictingReceipt = true }).MatchesAcceptedImportedReview(binding, artifact, candidate, accepted) &&
      !(sealedRun with { Job = parent with { Reason = SchedulingReason.WorkUnavailable } })
          .MatchesAcceptedImportedReview(binding, artifact, candidate, accepted),
    "conflicting settlement and failed protected verification both deny review readback");
Check(!(candidate with { ReviewDispatch = null }).HasSeparateReview() &&
      !(candidate with { ReviewDispatch = author }).HasSeparateReview() &&
      !(candidate with { CoauthorDispatch = reviewer }).HasSeparateReview(),
    "only distinct nonempty author and reviewer dispatch identities attest separate review");
Check(!sealedRun.MatchesAcceptedImportedReview(binding, artifact, candidate with { CoauthorDispatch = Guid.NewGuid() }, accepted),
    "a serial graph does not accept an unrelated second author receipt");
var parallel = sealedRun with { Current = checkpoint with { Inputs = checkpoint.Inputs with
{
    StageGraph = new(1, true, [.. EngineeringStageGraph.Roles(true)
        .Select(role => new EngineeringStageGrant(role, "fixture", "model", ExecutionFunding.Local, 0, 1024))])
} } };
Check(parallel.MatchesAcceptedImportedReview(binding, artifact, candidate with { CoauthorDispatch = Guid.NewGuid() }, accepted) &&
      !parallel.MatchesAcceptedImportedReview(binding, artifact, candidate, accepted),
    "a parallel graph retains its requirement for a distinct second author");

Console.WriteLine($"PASS Imported review evidence ({passed} checks)");
return 0;

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    passed++;
}
