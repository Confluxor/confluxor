using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var task = Guid.NewGuid();
var run = Guid.NewGuid();
var project = Guid.NewGuid();
var profile = Guid.NewGuid();
var account = Guid.NewGuid();
var digest = new string('a', 64);
var expiry = now.AddMinutes(10);
tx.BootstrapWorkspace(workspace, owner);
Require(tx.ChangeMemberCredit(workspace, owner, owner,
    new(account, MemberCreditChange.EnrolPilot, 5m, "fixture credit")) == SchedulingStatus.Applied,
    "open the fixture allowance");

var source = new EngineeringSourceBaseline(workspace, run, Guid.NewGuid(), digest, digest);
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), digest), source.Repository, "remote-git", digest, digest, null);
var intent = new EngineeringRunIntent(workspace, owner, Guid.NewGuid(), project, profile, 1,
    task, "source-v1", true, run, WorkflowMode.Build, policy, digest);
var parentWork = new ScheduledWork(run, "fixture", task.ToString("D"), null, "fixture", "source-v1",
    ExecutionFunding.Local, [], now);
var graph = new EngineeringStageGraph(1, false, EngineeringStageGraph.Roles(false)
    .Select(role => new EngineeringStageGrant(role, "fixture", "fixture-model", ExecutionFunding.MeteredMonetary, .5m, 64))
    .ToImmutableArray())
    { QualifiedIntentGrant = digest, QualifiedGrantExpiresAt = expiry };
var admission = new ScheduledStepInputs(null, intent.DirectAuthority(), run.ToString("N"), [])
{
    EngineeringIntent = new(intent, source, new("fixture", "fixture-model"), "fixture-v1", digest, 2m),
    StageGraph = graph
};
var parentCheckpoint = Guid.NewGuid();
var snapshot = tx.Snapshot with
{
    Jobs = [new(parentWork, ScheduledState.Queued, now, now, 0, 1, Governed: true)],
    Clarifications = [new(parentCheckpoint, run, 1, ClarificationEventKind.Registered, now, owner, admission, [])]
};

tx = new SchedulingTransaction(snapshot, now);
Require(tx.ReadMemberCredit(workspace, owner, owner) is { AvailableUsd: 3m, ReservedUsd: 2m },
    "durable parent admission reserves two dollars before any child lease");
Require(tx.ChangeMemberCredit(workspace, owner, owner,
    new(Guid.NewGuid(), MemberCreditChange.Revoke, 4m, "fixture revocation")) == SchedulingStatus.Denied,
    "credit revocation cannot consume an active parent commitment");
Require(tx.ChangeMemberCredit(workspace, owner, owner,
    new(Guid.NewGuid(), MemberCreditChange.Revoke, 3m, "fixture revocation")) == SchedulingStatus.Applied,
    "credit revocation can consume the uncommitted remainder");
Require(new SchedulingTransaction(tx.Snapshot, now.AddMinutes(1)).ReadMemberCredit(workspace, owner, owner) is
    { AvailableUsd: 0m, ReservedUsd: 2m }, "restart preserves the commitment and revocation");
Require(new SchedulingTransaction(tx.Snapshot, expiry).ReadMemberCredit(workspace, owner, owner) is
    { AvailableUsd: 2m, ReservedUsd: 0m }, "expired unconverted commitment returns to availability");
var childId = Guid.NewGuid();
var child = parentWork with
{
    Id = childId, WorkReference = $"v02-stage:{run:N}:{parentCheckpoint:N}:author:{digest}",
    Funding = ExecutionFunding.MeteredMonetary, Resources = [new(new(ResourceKind.MonetarySpend, "USD"), .5m)]
};
var lease = new LeaseIdentity(childId, "fixture-worker", Guid.NewGuid(), 1);
var leased = new ScheduledJob(child, ScheduledState.Leased, now, now, 1, 1, lease, now.AddMinutes(1), Governed: true);
var childAdmission = new ScheduledStepInputs(null, intent.DirectAuthority(), childId.ToString("N"), [])
    { UsageQuote = new("fixture-v1", now, expiry, .5m, true) };
var converted = snapshot with
{
    Accounts = snapshot.Accounts.Select(item => item with { Reserved = .5m }).ToImmutableArray(),
    Jobs = snapshot.Jobs.Add(leased),
    Clarifications = snapshot.Clarifications.Add(
        new(Guid.NewGuid(), childId, 1, ClarificationEventKind.Registered, now, owner, childAdmission, [])),
    Reservations = [new(childId, 1, account, .5m, .5m, null)]
};
Require(new SchedulingTransaction(converted, now).ReadMemberCredit(workspace, owner, owner) is
    { AvailableUsd: 3m, ReservedUsd: 2m }, "a child hold replaces part of the parent commitment");
var settled = converted with
{
    Accounts = snapshot.Accounts.Select(item => item with { Consumed = .25m }).ToImmutableArray(),
    Jobs = snapshot.Jobs.Add(leased with
        { State = ScheduledState.Completed, DispatchId = Guid.NewGuid(), TerminalConfirmed = true }),
    Reservations = [new(childId, 1, account, .5m, 0m, .25m)]
};
Require(new SchedulingTransaction(settled, now).ReadMemberCredit(workspace, owner, owner) is
    { AvailableUsd: 3m, ReservedUsd: 1.75m, SettledUsd: .25m },
    "an actual debit replaces part of the commitment without double counting");
Console.WriteLine("8 imported member commitment checks passed.");

static void Require(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
}
