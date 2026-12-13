using Confluxor.Core;
using Confluxor.Core.Scheduling;

var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
const string provider = "synthetic";
var tokens = new ResourceKey(ResourceKind.TotalTokens);
var slots = new ResourceKey(ResourceKind.ConcurrentExecutions);
foreach (var (scope, key) in new[] { (CapacityScope.Global, (string?)null), (CapacityScope.Provider, provider) })
{
    Require(tx.Configure(new(Guid.NewGuid(), scope, key, tokens, 100)).Status == SchedulingStatus.Applied, "Token capacity setup");
    Require(tx.Configure(new(Guid.NewGuid(), scope, key, slots, 1)).Status == SchedulingStatus.Applied, "Concurrency setup");
}
var work = new ScheduledWork(Guid.NewGuid(), provider, "exact-task", null, "fixture", "exact-revision",
    ExecutionFunding.Local, [new(tokens, 10)], now);
Require(tx.Enqueue(work).Status == SchedulingStatus.Applied, "Synthetic admission");
var lease = tx.Acquire(work.Id, "exact-worker", Guid.NewGuid(), TimeSpan.FromSeconds(2)).Job?.Lease
    ?? throw new InvalidOperationException("Reservation did not produce a lease.");
Require(tx.Dispatch(lease, Guid.NewGuid()).Status == SchedulingStatus.Applied, "Synthetic dispatch");
var receipt = new SettlementEvidence(Guid.NewGuid(), work.Id, true, [new(tokens, 6)], "confirmed-local-use");
Require(tx.Settle(lease, receipt).Status == SchedulingStatus.Applied, "Exact settlement");
var snapshot = tx.Snapshot;
var restart = new SchedulingTransaction(snapshot, now.AddMinutes(1));

CheckRefusal(lease with { WorkerId = "foreign-worker" }, "a different worker with the correct token and epoch");
CheckRefusal(lease with { Token = Guid.NewGuid() }, "a different token with the correct worker and epoch");
CheckRefusal(lease with { Epoch = lease.Epoch + 1 }, "a different epoch with the correct worker and token");
var replay = restart.Settle(lease, receipt);
Require(replay.Status == SchedulingStatus.AlreadyApplied && replay.Job?.Work.Id == work.Id,
    "The exact expired fence must recover the committed acknowledgement after restart.");
AssertSingleSettlement();
Console.WriteLine("PASS matching expired fence acknowledges the original receipt");
Console.WriteLine("V05 settlement fence: 4 passed, 0 failed, 0 skipped.");

void CheckRefusal(LeaseIdentity other, string description)
{
    var result = restart.Settle(other, receipt);
    Require(result.Status == SchedulingStatus.Conflict && result.Job is null, "Acknowledgement disclosed to " + description);
    AssertSingleSettlement();
    Console.WriteLine("PASS refuses " + description);
}

void AssertSingleSettlement()
{
    var state = restart.Snapshot;
    Require(state.Settlements is [{ } eventRow] && eventRow.Evidence == receipt &&
        state.Accounts.Where(account => account.Definition.Resource == tokens)
            .All(account => account.Consumed == 6 && account.Reserved == 0) &&
        state.Accounts.SequenceEqual(snapshot.Accounts) && state.Jobs.SequenceEqual(snapshot.Jobs),
        "Receipt replay must never repeat settlement, advance the scheduler, or change consumption.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
