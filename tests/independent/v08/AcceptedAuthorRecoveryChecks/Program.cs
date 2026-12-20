using System.Collections.Immutable;
using System.Reflection;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Context;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

var now = DateTimeOffset.UnixEpoch.AddDays(100);
var old = now.AddMinutes(-10);
var digest = new string('a', 64);
var renewedDigest = new string('b', 64);
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var task = Guid.NewGuid();
var run = Guid.NewGuid();
var project = Guid.NewGuid();
var profile = Guid.NewGuid();
var repository = Guid.NewGuid();
var job = Guid.NewGuid();
var dispatch = Guid.NewGuid();
var checkpoint = Guid.NewGuid();
var sourceKey = new WorkSourceKey(workspace, Guid.NewGuid(), "repo");
var intent = new EngineeringRunIntent(workspace, owner, Guid.NewGuid(), project, profile, 1, task, "10:0",
    true, run, WorkflowMode.Build, new(new(Guid.NewGuid(), "1"), repository, "remote-git",
        digest, digest, sourceKey, new(task, "10:0")), digest);
var binding = new EngineeringIntentExecution(intent, new(workspace, run, repository, digest, digest),
    new("fixture", "model"), digest, digest, 0);
var recovery = new AcceptedAuthorRecovery(job, dispatch, digest);
var renewed = binding with { GrantRevision = renewedDigest, AuthorRecovery = recovery };
var parent = new ScheduledWork(run, "fixture", task.ToString(), project.ToString(), "sealed-build",
    intent.TaskRevision, ExecutionFunding.Local, [new(new(ResourceKind.LocalComputeSlots), 1)], old);
var child = parent with { Id = job, Funding = ExecutionFunding.Subscription,
    Resources = [new(new(ResourceKind.OutputTokens), 1024)],
    WorkReference = $"v02-stage:{run:N}:{checkpoint:N}:author:{digest}" };
var graph = new EngineeringStageGraph(1, false, EngineeringStageGraph.Roles(false)
    .Select(role => new EngineeringStageGrant(role, "fixture", "model", ExecutionFunding.Subscription, 0, 1024)).ToImmutableArray())
{
    ProviderManagedSubscriptionCompute = true, LocalVerificationWithoutInference = true,
    QualifiedIntentGrant = digest, QualifiedGrantExpiresAt = old.AddMinutes(5)
};
var fact = new StepInputRequirement("source", "Sealed source", TimeSpan.FromDays(1),
    [new(ContextOrigin.Repository, "repository")], [digest]);
var provenance = new StepInputEvidence(intent.DirectAuthority().Scope, "source", digest,
    new(ContextOrigin.Repository, "repository", old, digest));
var inputs = new ScheduledStepInputs(new(1, digest, "qualified-author", WorkflowMode.Build,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch], [fact]), intent.DirectAuthority(), run.ToString("N"), [provenance])
{ StageGraph = graph, EngineeringIntent = binding, MembershipRevision = 1, EngineeringPolicyDigest = digest };
var replacement = inputs with
{
    EngineeringIntent = renewed, EngineeringPolicyDigest = renewedDigest,
    StageGraph = graph with { QualifiedIntentGrant = renewedDigest, QualifiedGrantExpiresAt = now.AddMinutes(5) }
};
var lease = new LeaseIdentity(job, "fixture-worker", Guid.NewGuid(), 1);
var activeJobs = ImmutableArray.Create(new ScheduledJob(parent, ScheduledState.Queued, old, old, 0, 1, Governed: true),
    new ScheduledJob(child, ScheduledState.ReconciliationRequired, old, null, 1, 2, lease, old.AddMinutes(5),
        dispatch, false, SchedulingReason.UncertainDispatch, true));
var accounts = new[] { CapacityScope.Global, CapacityScope.Provider }.SelectMany(scope =>
    new[] { ResourceKind.OutputTokens, ResourceKind.ConcurrentExecutions }.Select(kind =>
        new CapacityAccount(new(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? "fixture" : null,
            new(kind), kind == ResourceKind.OutputTokens ? 5120 : 1), 0,
            kind == ResourceKind.OutputTokens ? 1024 : 1))).ToImmutableArray();
var held = accounts.Select(a => new ResourceReservation(job, 1, a.Definition.Id, a.Reserved, a.Reserved, null)).ToImmutableArray();
var reservationDigest = SchedulingTransaction.ComputeReservationDigest(accounts.Select(a =>
    (a.Definition.Id, a.Definition.Resource, a.Reserved)));
var authorInputs = inputs with { EngineeringIntent = null, StageGraph = null, Checkpoint = job.ToString("N"),
    Definition = inputs.Definition! with { Step = "author", Mode = WorkflowMode.Analyze } };
var entries = ImmutableArray.Create(new ClarificationEvent(checkpoint, run, 1, ClarificationEventKind.Registered, old,
    owner, inputs, []), new ClarificationEvent(Guid.NewGuid(), job, 1, ClarificationEventKind.Registered, old, owner, authorInputs, []),
    new ClarificationEvent(Guid.NewGuid(), job, 2, ClarificationEventKind.Dispatched, old, null, authorInputs, [])
    {
        ProviderDispatch = new(workspace, owner, job, dispatch, 1, "fixture", "model", ExecutionFunding.Subscription,
            digest, null, intent.TaskRevision, reservationDigest) { PersonalProviderManagedSubscription = true }
    });
var fixture = new SchedulingTransaction(new([], [], [], []), old);
Require(fixture.BootstrapWorkspace(workspace, owner) == SchedulingStatus.Applied, "fixture owner established");
var original = new SchedulingSnapshot(accounts, activeJobs, held, [])
{ Clarifications = entries, MembershipEvents = fixture.Snapshot.MembershipEvents };

var transition = typeof(SchedulingTransaction).GetMethod("RecoverAcceptedAuthor",
    BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Missing scheduler transition.");
SchedulingResult Apply(SchedulingTransaction tx, ScheduledStepInputs proposed, EngineeringIntentExecution proposal) =>
    (SchedulingResult)transition.Invoke(tx, [parent, proposed, proposal])!;
var working = new SchedulingTransaction(original, now);
Require(Apply(working, replacement, renewed).Status == SchedulingStatus.Applied, "one recovery checkpoint authorized on the original run");
var stored = working.Snapshot;
Require(stored.Jobs.Length == 2 && stored.Jobs.Contains(activeJobs[1]) && stored.Reservations.SequenceEqual(original.Reservations.OrderBy(r => r.AccountId)),
    "original child and full reservations remain intact");
var restarted = new SchedulingTransaction(stored, now);
Require(Apply(restarted, replacement, renewed).Status == SchedulingStatus.AlreadyApplied &&
    restarted.Snapshot.Clarifications.Length == stored.Clarifications.Length, "restart preserves idempotent admission");
var another = renewed with { GrantRevision = new string('c', 64) };
Require(Apply(restarted, replacement with { EngineeringIntent = another }, another).Status == SchedulingStatus.Denied,
    "a second recovery grant cannot supersede the durable authorization");
var wrong = renewed with { AuthorRecovery = recovery with { Dispatch = Guid.NewGuid() } };
Require(Apply(new SchedulingTransaction(original, now), replacement with { EngineeringIntent = wrong }, wrong).Status == SchedulingStatus.Denied,
    "another dispatch cannot be substituted");
var differentSource = renewed with { Source = renewed.Source with { Digest = renewedDigest } };
Require(Apply(new SchedulingTransaction(original, now), replacement with { EngineeringIntent = differentSource }, differentSource).Status == SchedulingStatus.Denied,
    "a changed source seal is refused");
var tight = original with { Accounts = accounts.Select(a => a.Definition.Resource.Kind == ResourceKind.OutputTokens
    ? a with { Definition = a.Definition with { Limit = 4096 } } : a).ToImmutableArray() };
Require(Apply(new SchedulingTransaction(tight, now), replacement, renewed).Reason == SchedulingReason.CapacityExhausted,
    "original holds count against the whole new Build commitment");

var active = stored.Clarifications.Single(entry => entry.Kind == ClarificationEventKind.Superseded);
var nextId = Guid.NewGuid();
var nextAuthor = child with { Id = nextId, WorkReference = $"v02-stage:{run:N}:{active.Id:N}:author:{digest}" };
var nextInputs = authorInputs with
{
    Checkpoint = nextId.ToString("N"),
    Definition = authorInputs.Definition! with
    { DefinitionRevision = EngineeringStageGraph.QualifiedStageRevision(renewedDigest, nextId, "author") },
    UsageQuote = new("fixture", now, now.AddMinutes(5), 0, true)
};
var admit = typeof(SchedulingTransaction).GetMethod("CheckGeneratedStageAdmission",
    BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Missing author admission gate.");
SchedulingResult? CheckStage(SchedulingTransaction tx, ScheduledWork work, ScheduledStepInputs proposed) =>
    (SchedulingResult?)admit.Invoke(tx, [work, proposed]);

Require(CheckStage(restarted, nextAuthor, nextInputs) is null, "fresh child with exact author prompt may enter ordinary admission");
var changedPrompt = nextAuthor with { WorkReference = $"v02-stage:{run:N}:{active.Id:N}:author:{renewedDigest}" };
Require(CheckStage(restarted, changedPrompt, nextInputs)?.Status == SchedulingStatus.Conflict,
    "same sealed source cannot authorize changed author input");
var competing = nextAuthor with { Id = Guid.NewGuid() };
var competingInputs = nextInputs with
{
    Definition = nextInputs.Definition! with
    { DefinitionRevision = EngineeringStageGraph.QualifiedStageRevision(renewedDigest, competing.Id, "author") }
};
var withChild = stored with
{
    Jobs = stored.Jobs.Add(new(nextAuthor, ScheduledState.Queued, now, now, 0, 1, Governed: true)),
    Clarifications = stored.Clarifications.Add(new(Guid.NewGuid(), nextId, 1, ClarificationEventKind.Registered, now,
        owner, nextInputs, []))
};
Require(CheckStage(new SchedulingTransaction(withChild, now), competing, competingInputs)?.Status == SchedulingStatus.Conflict,
    "second child is refused after the first becomes durable");
var oldSettled = original with
{
    Settlements = [new(new(Guid.NewGuid(), job, false, [new(new(ResourceKind.OutputTokens), 12)], "fixture-evidence"), now)]
};
Require(Apply(new SchedulingTransaction(oldSettled, now), replacement, renewed).Status == SchedulingStatus.Denied,
    "observed original output blocks recovery");

// A completed author and an uncertain review can coexist in a pinned mixed
// quarantine. The review hold remains in the ledger while a distinct claimant
// isolates only its expired local occupancy.
var reviewId = Guid.NewGuid();
var reviewDispatch = Guid.NewGuid();
var reviewLease = new LeaseIdentity(reviewId, "fixture-worker", Guid.NewGuid(), 1);
var reviewWork = child with { Id = reviewId, WorkReference = $"v02-stage:{run:N}:{checkpoint:N}:review:{digest}" };
var reviewJob = new ScheduledJob(reviewWork, ScheduledState.ReconciliationRequired, old, null, 1, 2,
    reviewLease, old.AddMinutes(5), reviewDispatch, false, SchedulingReason.UncertainDispatch, true);
var completedAuthor = activeJobs[1] with
    { State = ScheduledState.Completed, TerminalConfirmed = true, Reason = SchedulingReason.None };
var reviewHeld = accounts.Select(a => new ResourceReservation(reviewId, 1, a.Definition.Id,
    a.Reserved, a.Reserved, null)).ToImmutableArray();
var reviewInputs = authorInputs with { Definition = authorInputs.Definition! with { Step = "review" } };
var reviewEntries = entries.Add(new ClarificationEvent(Guid.NewGuid(), reviewId, 2,
    ClarificationEventKind.Dispatched, old, null, reviewInputs, [])
{
    ProviderDispatch = new(workspace, owner, reviewId, reviewDispatch, 1, "fixture", "model",
        ExecutionFunding.Subscription, digest, null, intent.TaskRevision, reservationDigest)
        { PersonalProviderManagedSubscription = true }
});
var reviewSnapshot = original with
{
    Jobs = [activeJobs[0], completedAuthor, reviewJob], Reservations = reviewHeld,
    Settlements = [new(new(Guid.NewGuid(), job, true, [], "terminal-author"), old)],
    Clarifications = reviewEntries
};
var plan = new PersonalQualificationQuarantine(1, owner, workspace, "fixture", reviewId,
    reviewDispatch, digest, digest);
var outputAccounts = accounts.Where(a => a.Definition.Resource.Kind == ResourceKind.OutputTokens).ToArray();
var reviewPolicy = new PersonalOutputAdmission(2, owner, workspace, "fixture",
    outputAccounts.Single(a => a.Definition.Scope == CapacityScope.Global).Definition.Id,
    outputAccounts.Single(a => a.Definition.Scope == CapacityScope.Provider).Definition.Id,
    5120, 10240) { Quarantines = [plan] };
var quarantineMethod = typeof(SchedulingTransaction).GetMethod("QuarantinedLeases",
    BindingFlags.Instance | BindingFlags.NonPublic)!;
int QuarantinedCount(SchedulingSnapshot state) =>
    ((IReadOnlyList<LeaseIdentity>)quarantineMethod.Invoke(new SchedulingTransaction(state, now)
    { QualificationQuarantine = plan, QualificationQuarantineCurrent = () => true,
        PersonalOutputPolicy = reviewPolicy }, ["fixture", workspace, owner])!).Count;
Require(reviewPolicy.Valid && QuarantinedCount(reviewSnapshot) == 1,
    "settled author permits pinned uncertain-review occupancy isolation");
Require(QuarantinedCount(reviewSnapshot with { Settlements = [] }) == 0,
    "unsettled author cannot authorize uncertain-review isolation");
var missingHold = reviewHeld[0];
Require(QuarantinedCount(reviewSnapshot with
{
    Reservations = reviewHeld.RemoveAt(0),
    Accounts = accounts.Select(a => a.Definition.Id == missingHold.AccountId
        ? a with { Reserved = 0 } : a).ToImmutableArray()
}) == 0,
    "missing review hold cannot be isolated");

if (OperatingSystem.IsMacOS())
{
    var scratch = Path.Combine(Path.GetFullPath(args.Single()), "permit-identity-fixture");
    const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    Directory.CreateDirectory(scratch, privateDirectory);
    using var ledger = PosixPrivateStorage.OpenDirectory(scratch);
    var claim = Path.Combine(scratch, $"{job:N}.inference-permit");
    Directory.CreateDirectory(claim, privateDirectory);
    var request = System.Security.Cryptography.SHA256.HashData("controlled synthetic request"u8);
    using (var file = new FileStream(Path.Combine(claim, "request.sha256"), new FileStreamOptions
    {
        Mode = FileMode.CreateNew, Access = FileAccess.Write,
        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
    }))
        file.Write(request);
    var route = new NativeInferenceRoute("fixture", NativeInferenceRoute.ChatGpt, "model",
        "registered-oauth", 32768, 1024, 30) { SubscriptionInputLimits = new(2000, 32768) };
    var sender = new DedicatedProviderSender.Configuration(1, PosixPrivateStorage.User, PosixPrivateStorage.User,
        route, digest, 4096, null, "fixture", null, null,
        PermitLedgerDirectory: scratch, PermitLedgerIdentity: PosixPrivateStorage.Identity(ledger), RequireCommittedHandoff: true)
        { PersonalInstallation = new(Guid.NewGuid(), "fixture") };
    var verified = recovery with { PermitSha256 = DedicatedProviderSender.Digest(request).ToLowerInvariant() };
    Require(ExclusiveProviderDispatch.ConfirmsConsumedWorkPermit(sender, verified), "native read verifies the exact consumed work permit");
    Require(!ExclusiveProviderDispatch.ConfirmsConsumedWorkPermit(sender, verified with { Job = Guid.NewGuid() }),
        "a permit under another work identity cannot authorize recovery");
    Require(!ExclusiveProviderDispatch.ConfirmsConsumedWorkPermit(sender with { PermitLedgerIdentity = "different" }, verified),
        "replacement permit ledger cannot authorize recovery");
    Require(!ExclusiveProviderDispatch.ConfirmsConsumedWorkPermit(sender with { PersonalInstallation = null }, verified),
        "managed sender cannot use personal author recovery");
}

static void Require(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    Console.WriteLine($"PASS {description}");
}
