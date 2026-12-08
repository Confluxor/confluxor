using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

if (args is ["branch"]) { await BranchContinuation.RunAsync(); return; }
if (args is ["scratch"]) { await ScratchRecovery.RunAsync(); return; }
if (args is ["docker"]) { await DockerEvidence.RunAsync(); return; }

var workspace = Guid.NewGuid();
var member = Guid.NewGuid();
var jobId = Guid.NewGuid();
var dispatch = Guid.NewGuid();
var now = new DateTimeOffset(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);
var charges = new ResourceKey(ResourceKind.MonetarySpend, "USD");
var tokens = new ResourceKey(ResourceKind.OutputTokens);
var money = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Provider, "synthetic", charges, 10);
var output = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Global, null, tokens, 100);
var lease = new LeaseIdentity(jobId, "fixture", Guid.NewGuid(), 1);
var work = new ScheduledWork(jobId, "synthetic", "task", null, "exact", "revision", ExecutionFunding.MeteredMonetary,
    [new(charges, 5), new(tokens, 10)], now, MaximumClaims: 1);
var scheduled = new ScheduledJob(work, ScheduledState.ReconciliationRequired, now.AddMinutes(-2), null,
    1, 3, lease, now.AddMinutes(-1), dispatch, Reason: SchedulingReason.UncertainDispatch, Governed: true);

var rows = new (CapacityDefinition Definition, decimal Quantity)[] { (money, 5), (output, 10) };
using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
fingerprint.AppendData("orchestrix-provider-reservations-v1\n"u8);
foreach (var (definition, quantity) in rows.OrderBy(row => row.Definition.Id))
    fingerprint.AppendData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
        $"{definition.Id:N}:{(int)definition.Resource.Kind}:{definition.Resource.Currency}:{definition.Resource.QuotaWindow}:{quantity.ToString("G29", CultureInfo.InvariantCulture)}\n")));
var bound = new ProviderDispatchBinding(workspace, member, jobId, dispatch, lease.Epoch, "synthetic", "model",
    work.Funding, "qualification-fixture", "approved-price", "revision", Convert.ToHexString(fingerprint.GetHashAndReset()));
var inputs = new ScheduledStepInputs(null, new(new(workspace.ToString("D"), "task", "revision"), member, member, []),
    "checkpoint", []);
var initial = new SchedulingSnapshot(
    rows.Select(row => new CapacityAccount(row.Definition, 0, row.Quantity)).ToImmutableArray(),
    [scheduled], rows.Select(row => new ResourceReservation(jobId, lease.Epoch, row.Definition.Id,
        row.Quantity, row.Quantity, null)).ToImmutableArray(), [])
{
    Clarifications = [new(Guid.NewGuid(), jobId, 3, ClarificationEventKind.Dispatched, now.AddMinutes(-2), null, inputs, [])
        { ProviderDispatch = bound }]
};
var store = new AtomicMemory(initial, now);
var oracle = new SyntheticAuthority(bound);
var caps = new ProviderCapabilities("synthetic", ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty,
    CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown,
    CapabilitySupport.Unknown, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
    ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty) { Funding = work.Funding };
var acquisitions = 0;
await using var registry = new ProviderRegistry();
registry.Register(caps, false, _ => throw new InvalidOperationException($"Unexpected execution acquisition {++acquisitions}."),
    monetaryEvidence: null, outcomeAuthority: oracle);
var scheduler = new DurableScheduling(store);

Check(await scheduler.ReconcileProviderOutcomeAsync(Guid.NewGuid(), jobId, dispatch, registry) == SchedulingStatus.NotFound &&
    await scheduler.ReconcileProviderOutcomeAsync(workspace, jobId, Guid.NewGuid(), registry) == SchedulingStatus.NotFound &&
    oracle.Reads == 0, "wrong workspace or dispatch");
Check(await Reconcile(scheduler) == SchedulingStatus.Deferred &&
    (await store.ReadAsync()).Reservations.Sum(r => r.Held) == 15, "missing evidence retains all holds");

var receipt = Guid.NewGuid();
oracle.Observation = new(bound with { LeaseEpoch = 2 }, receipt, ProviderTerminalOutcome.Succeeded, [new(charges, 2)]);
Check(await Reconcile(scheduler) == SchedulingStatus.Conflict, "wrong lease epoch");
oracle.Observation = new(bound, receipt, ProviderTerminalOutcome.Succeeded, [new(charges, 2)]);
store.DropNextAcknowledgement = true;
try { await Reconcile(scheduler); throw new Exception("The acknowledgement fault did not fire."); }
catch (IOException) { }
scheduler = new DurableScheduling(store);
Check(await Reconcile(scheduler) == SchedulingStatus.AlreadyApplied, "restart and lost acknowledgement confirm exact duplicate");
var charged = await store.ReadAsync();
Check(charged.Reservations.Single(r => r.AccountId == money.Id) is { Actual: 2, Held: 0 } &&
    charged.Reservations.Single(r => r.AccountId == output.Id) is { Actual: null, Held: 10 }, "late attributable charge");

oracle.Observation = new(bound, receipt, ProviderTerminalOutcome.Succeeded, [new(charges, 3)]);
Check(await Reconcile(scheduler) == SchedulingStatus.Conflict, "conflicting receipt");
oracle.Observation = new(bound, Guid.NewGuid(), ProviderTerminalOutcome.Failed, []);
Check(await Reconcile(scheduler) == SchedulingStatus.Conflict, "conflicting terminal outcome");
oracle.Observation = new(bound, Guid.NewGuid(), ProviderTerminalOutcome.Succeeded, [new(tokens, 7)]);
var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Reconcile(scheduler))));
Check(results.Count(s => s == SchedulingStatus.Applied) == 1 && results.Count(s => s == SchedulingStatus.AlreadyApplied) == 7,
    "one concurrent settlement");
var settled = await store.ReadAsync();
Check(settled.Jobs.Single().State == ScheduledState.Completed && settled.Settlements.Length == 2 &&
    settled.Reservations.All(row => row.Held == 0) && acquisitions == 0, "late success after the original wait and authority ended");

var failed = new AtomicMemory(initial, now);
oracle.Observation = new(bound, Guid.NewGuid(), ProviderTerminalOutcome.Failed, [new(charges, 0), new(tokens, 0)]);
Check(await Reconcile(new DurableScheduling(failed)) == SchedulingStatus.Applied &&
    (await failed.ReadAsync()).Reservations.All(r => r.Actual == 0 && r.Held == 0), "confirmed terminal failure");
Console.WriteLine("10 passed, 0 failed, 0 skipped.");

Task<SchedulingStatus> Reconcile(DurableScheduling client) =>
    client.ReconcileProviderOutcomeAsync(workspace, jobId, dispatch, registry);

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}

sealed class SyntheticAuthority(ProviderDispatchBinding original) : IProviderOutcomeAuthority
{
    private int reads;
    internal int Reads => reads;
    internal AuthoritativeProviderOutcome? Observation { get; set; }
    public string Qualification => original.Qualification;

    public Task<AuthoritativeProviderOutcome?> LookupAsync(ProviderDispatchBinding dispatch, CancellationToken token)
    {
        if (dispatch != original) throw new InvalidOperationException("Lookup escaped the original identity.");
        Interlocked.Increment(ref reads);
        return Task.FromResult(Observation);
    }
}

sealed class AtomicMemory(SchedulingSnapshot state, DateTimeOffset now) : IAtomicSchedulingStorage
{
    private readonly object gate = new();
    internal bool DropNextAcknowledgement { get; set; }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default)
    {
        lock (gate) return Task.FromResult(state);
    }
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            var transaction = new SchedulingTransaction(state, now);
            var result = transition(transaction);
            state = transaction.Snapshot;
            if (DropNextAcknowledgement)
            {
                DropNextAcknowledgement = false;
                throw new IOException("Synthetic acknowledgement loss after commit.");
            }
            return Task.FromResult(result);
        }
    }
}
