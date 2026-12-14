using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var workspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var requester = Guid.NewGuid();
var owner = Guid.NewGuid();
var replacement = Guid.NewGuid();
var delegatePrincipal = Guid.NewGuid();
var foreign = Guid.NewGuid();
const string provider = "fixture";
var slots = new ResourceKey(ResourceKind.ConcurrentExecutions);
var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
var setup = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
Require(setup.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied &&
    setup.BootstrapWorkspace(Guid.NewGuid(), foreign) == SchedulingStatus.Applied, "Bind independent workspace administrators.");
foreach (var member in new[] { requester, owner, replacement, delegatePrincipal })
    Require(setup.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
        setup.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
        "Bind a distinct active workspace member.");
Require(setup.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, slots, 2)).Status == SchedulingStatus.Applied &&
    setup.Configure(new(Guid.NewGuid(), CapacityScope.Provider, provider, slots, 2)).Status == SchedulingStatus.Applied,
    "Provision both bounded local slots through the production transition.");

var scope = new StepInputScope(workspace.ToString("D"), Guid.NewGuid().ToString("D"), "source-v2");
var run = Guid.NewGuid();
var definition = new StepInputDefinition(1, "policy-v1", "investigate", WorkflowMode.Analyze,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume, WorkflowBoundary.Dispatch],
    [new("input", "How should empty input behave?", TimeSpan.FromMinutes(10), [new(ContextOrigin.OwnerDecision, "question-answer")], ["empty"]),
     new("compatibility", "Which behavior must be preserved?", TimeSpan.FromMinutes(10), [new(ContextOrigin.OwnerDecision, "question-answer")], ["stable"])]);
var work = new ScheduledWork(run, provider, scope.Task, null, "fixture", scope.Revision,
    ExecutionFunding.Local, [new(slots, 1)], now);
var fixture = new SnapshotStorage(setup.Snapshot, now);
var result = await new DurableScheduling(fixture).EnqueueWorkspaceAsync(work,
    new(definition, new(scope, requester, owner, []), "exact-checkpoint", []) { EngineeringPolicyDigest = new string('a', 64) });
Require(result is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.AwaitingClarification },
    "Use the production scheduler to persist an unanswered question.");
var initial = await fixture.ReadAsync();
var opened = initial.Clarifications.Last();
Require(opened.Kind == ClarificationEventKind.Opened && opened.Gaps.Select(gap => gap.Key).SequenceEqual(["input", "compatibility"]),
    "The positive control must open two observed prerequisite gaps.");

var unauthorized = new SchedulingTransaction(initial, now);
foreach (var actor in new[] { requester, replacement, admin, foreign })
    Require(unauthorized.ReadQuestion(run, scope, actor) is null &&
        Answer(unauthorized, actor, opened.Version, scope, ("input", "empty"), ("compatibility", "stable")).Status == SchedulingStatus.Denied,
        "Read and answer both require exact question authority, independent of requester, membership and administrator roles.");
Require(Answer(unauthorized, owner, opened.Version, scope with { Revision = "source-v1" }, ("input", "empty")).Status == SchedulingStatus.Denied &&
    Answer(unauthorized, owner, opened.Version - 1, scope, ("input", "empty")).Status == SchedulingStatus.Conflict,
    "An otherwise valid owner cannot reuse stale source or question versions.");
Require(unauthorized.Snapshot.Clarifications.SequenceEqual(initial.Clarifications) &&
    unauthorized.Snapshot.Jobs.SequenceEqual(initial.Jobs), "No denied attempt changes the original question or job.");
NoEffect(unauthorized);
Console.WriteLine("PASS scoped asker denies other requester, member, administrator, foreign member and stale owner versions");

var assigned = new SchedulingTransaction(initial, now);
var change = new ClarificationChange.Assignment(replacement, [delegatePrincipal]);
Require(Decision(admin, opened.Version, scope, change).Apply(assigned, () => true, _ => true).Status == SchedulingStatus.Denied,
    "Workspace administration is not question reassignment authority.");
Require(Decision(owner, opened.Version, scope, change).Apply(assigned, () => true, _ => true).Status == SchedulingStatus.Applied,
    "The current owner can name one exact replacement owner and delegate.");
var current = assigned.Snapshot.Clarifications.Last();
Require(current is { Kind: ClarificationEventKind.Assigned, Actor: var assigningActor } && assigningActor == owner &&
    current.Inputs.Authority is { Owner: var newOwner, Delegates: [var delegated], Requester: var retainedRequester } &&
    newOwner == replacement && delegated == delegatePrincipal && retainedRequester == requester &&
    assigned.Snapshot.Clarifications.Take(initial.Clarifications.Length).SequenceEqual(initial.Clarifications),
    "Reassignment preserves the original requester, opening, and attributed actor in the append-only history.");
Require(assigned.ReadQuestion(run, scope, owner) is null &&
    Answer(assigned, owner, current.Version, scope, ("input", "empty")).Status == SchedulingStatus.Denied &&
    assigned.ReadQuestion(run, scope, delegatePrincipal)?.Id == current.Id,
    "The former owner loses authority and the new explicit delegate has it.");
var authorizedDelegate = new SchedulingTransaction(assigned.Snapshot, now);
Require(Answer(authorizedDelegate, delegatePrincipal, current.Version, scope, ("input", "empty"), ("compatibility", "stable")) is
    { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Queued } &&
    authorizedDelegate.Snapshot.Clarifications.Last().Actor == delegatePrincipal,
    "An active exact delegate can complete the question under its own recorded identity.");
Require(assigned.ChangeMembership(workspace, admin, delegatePrincipal, 2, MembershipChange.Disable) == SchedulingStatus.Applied &&
    assigned.ReadQuestion(run, scope, delegatePrincipal) is null &&
    Answer(assigned, delegatePrincipal, current.Version, scope, ("input", "empty"), ("compatibility", "stable")).Status == SchedulingStatus.Denied &&
    assigned.ReadQuestion(run, scope, replacement)?.Id == current.Id &&
    assigned.Snapshot.Clarifications.Last().Id == current.Id,
    "Revocation denies both read and answer even with a still-linked identity and does not change replacement-owner authority.");
NoEffect(assigned);
NoEffect(authorizedDelegate);
Console.WriteLine("PASS owner-only reassignment preserves history and revocation immediately removes an exact delegate");

var firstAnswer = new SchedulingTransaction(initial, now);
Require(Answer(firstAnswer, owner, opened.Version, scope, ("input", "empty")) is
    { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.AwaitingClarification },
    "A valid partial answer is persisted but cannot resume the work.");
var followUp = firstAnswer.ReadQuestion(run, scope, owner)!;
Require(followUp is { Kind: ClarificationEventKind.FollowUp, Actor: var answeringActor,
        Gaps: [{ Key: "compatibility", Question: "Which behavior must be preserved?", Issue: StepInputIssue.Missing }] } &&
    answeringActor == owner && followUp.Version == opened.Version + 1 &&
    followUp.Inputs.Evidence is [{ Key: "input", Value: "empty", Provenance.Origin: ContextOrigin.OwnerDecision,
        Provenance.ContentVersion: var originalQuestion }] && originalQuestion == opened.Id.ToString("N"),
    "The follow-up keeps only the missing question and binds the accepted answer to its exact original question.");
NoEffect(firstAnswer);

var rehydrated = new SchedulingTransaction(firstAnswer.Snapshot, now.AddSeconds(1));
Require(Answer(rehydrated, owner, opened.Version, scope, ("compatibility", "stable")).Status == SchedulingStatus.Conflict &&
    Answer(rehydrated, owner, followUp.Version, scope, ("compatibility", "stable")) is
        { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Queued } &&
    Answer(rehydrated, owner, followUp.Version, scope, ("compatibility", "stable")).Status == SchedulingStatus.Denied,
    "Only the current focused version can queue work, once.");
var final = rehydrated.Snapshot.Clarifications.Last();
Require(final.Kind == ClarificationEventKind.Answered && final.Actor == owner &&
    final.Inputs.Evidence.Select(answer => (answer.Key, answer.Provenance.ContentVersion)).SequenceEqual(
        [("input", opened.Id.ToString("N")), ("compatibility", followUp.Id.ToString("N"))]),
    "The continued run keeps separately attributed exact evidence from both clarification steps.");
NoEffect(rehydrated);
Console.WriteLine("PASS partial answer leaves one focused follow-up and exact replay cannot reopen resumed work");
Console.WriteLine("PASS V02 clarification authority and follow-up (3 checks)");

ClarificationDecision Decision(Guid actor, long version, StepInputScope answerScope, ClarificationChange change) =>
    new(Guid.NewGuid(), run, actor, version, answerScope, new string('b', 64), true, change);

SchedulingResult Answer(SchedulingTransaction tx, Guid actor, long version, StepInputScope answerScope,
    params (string Key, string Value)[] values) => Decision(actor, version, answerScope,
        new ClarificationChange.Answer(values.ToDictionary(item => item.Key, item => item.Value)))
        .Apply(tx, () => true, _ => true);

static void NoEffect(SchedulingTransaction tx)
{
    var snapshot = tx.Snapshot;
    Require(snapshot.Reservations.IsEmpty && snapshot.Settlements.IsEmpty && snapshot.DraftIntents.IsEmpty &&
        snapshot.Jobs.All(job => job is { Claims: 0, Lease: null, DispatchId: null }) &&
        snapshot.Accounts.All(account => account is { Reserved: 0, Consumed: 0 }),
        "Clarification and ownership changes must not reserve, dispatch, settle or publish.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class SnapshotStorage(SchedulingSnapshot current, DateTimeOffset now) : IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot = current;

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
    {
        var transaction = new SchedulingTransaction(snapshot, now);
        var result = transition(transaction);
        snapshot = transaction.Snapshot;
        return Task.FromResult(result);
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
}
