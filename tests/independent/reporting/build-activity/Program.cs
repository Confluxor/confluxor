using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

var from = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddDays(-2);
var until = from.AddDays(1);
var admission = from.AddHours(1);
var finished = until.AddHours(1);
var workspace = Guid.NewGuid();
var foreignWorkspace = Guid.NewGuid();
var requester = Guid.NewGuid();
var peer = Guid.NewGuid();
var admin = Guid.NewGuid();
var authority = new SchedulingTransaction(SchedulingSnapshot.Empty, from.AddMinutes(-1));
authority.BootstrapWorkspace(workspace, admin);
foreach (var id in new[] { requester, peer })
{
    authority.ChangeMembership(workspace, admin, id, 0, MembershipChange.Invite);
    authority.ChangeMembership(workspace, id, id, 1, MembershipChange.Accept);
}

var digest = new string('a', 64);
var snapshot = authority.Snapshot;
AddBuild("one", workspace, requester, "t04-candidate:" + digest);
AddBuild("one", workspace, requester, "t04-candidate:" + digest);
AddBuild("two", workspace, requester, "v02-verification-failed:" + digest);
AddBuild("three", workspace, requester, null);
AddBuild("other-requester", workspace, peer, "t04-candidate:" + digest);
AddBuild("other-workspace", foreignWorkspace, requester, "t04-candidate:" + digest);
AddBuild("outside-cohort", workspace, requester, "t04-candidate:" + digest, until);
AddBuild("not-terminal", workspace, requester, "t04-candidate:" + digest, confirmed: false);
AddBuild("invalid-evidence", workspace, requester, "t04-candidate:incomplete");
var report = new MemberActivityReports(new ReadStore(snapshot));

var self = await report.ReadAsync(workspace, requester, requester, from, until);
var build = self!.Modes.Single(mode => mode.Mode == WorkflowMode.Build);
Require(build is { DistinctRequested: 5, DistinctProduced: 2, DistinctCompleted: 1,
    KnownOutcomes: 3, FailedOutcomes: 1, ConfirmedAttempts: 0 },
    $"Build totals requested={build.DistinctRequested}, produced={build.DistinctProduced}, completed={build.DistinctCompleted}, known={build.KnownOutcomes}, failed={build.FailedOutcomes}");
Require(build.MeanSecondsToOutcome == (finished - admission).Ticks / (decimal)TimeSpan.TicksPerSecond, "settlement outcome time");
Require(await report.ReadAsync(workspace, peer, requester, from, until) is null, "peer authorization");
var aggregate = await report.ReadAsync(workspace, admin, null, from, until);
Require(aggregate!.Modes.Single().DistinctCompleted == 2, "workspace scope");
Require((await report.ReadAsync(workspace, requester, requester, until, until.AddDays(1)))!
    .Modes.Single().DistinctCompleted == 1, "exclusive admission cutoff");
Console.WriteLine("Member Build activity: 1 passed, 0 failed, 0 skipped.");

void AddBuild(string task, Guid scope, Guid member, string? evidence, DateTimeOffset? enqueued = null,
    bool confirmed = true)
{
    var work = new ScheduledWork(Guid.NewGuid(), "local-checks", task, "project", "governed-build", "v1",
        ExecutionFunding.Local, [], enqueued ?? admission);
    var input = new ScheduledStepInputs(
        new(1, "definition", "checks", WorkflowMode.Build, [], []),
        new(new(scope.ToString(), task, work.WorkVersion), member, member, []), "checkpoint", [])
        { EngineeringPolicyDigest = digest };
    var state = evidence is null ? ScheduledState.Queued :
        confirmed ? ScheduledState.Completed : ScheduledState.ReconciliationRequired;
    var job = new ScheduledJob(work, state, work.EligibleAt, null, 1, 1,
        Lease: evidence is null ? null : new(work.Id, "worker", Guid.NewGuid(), 1),
        LeaseExpiresAt: evidence is null ? null : work.EligibleAt.AddMinutes(10),
        DispatchId: evidence is not null ? Guid.NewGuid() : null, TerminalConfirmed: evidence is not null && confirmed,
        Reason: evidence?.StartsWith("v02-verification-failed:", StringComparison.Ordinal) == true
            ? SchedulingReason.WorkUnavailable : SchedulingReason.None, Governed: true);
    var history = new ClarificationEvent(Guid.NewGuid(), work.Id, 1, ClarificationEventKind.Registered,
        work.EligibleAt, member, input, []);
    snapshot = snapshot with { Jobs = snapshot.Jobs.Add(job), Clarifications = snapshot.Clarifications.Add(history) };
    if (evidence is not null)
        snapshot = snapshot with { Settlements = snapshot.Settlements.Add(new(
            new(Guid.NewGuid(), work.Id, confirmed, [], evidence), finished)) };
}

static void Require(bool condition, string assertion)
{
    if (!condition) throw new InvalidOperationException(assertion);
}

sealed class ReadStore(SchedulingSnapshot snapshot) : IAtomicSchedulingStorage
{
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
        throw new NotSupportedException();
}
