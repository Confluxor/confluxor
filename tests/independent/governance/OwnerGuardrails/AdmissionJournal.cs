using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

internal sealed class AdmissionJournal : IAtomicSchedulingStorage, IOperationalSecurityStore, IEngineeringWorkflowEstimate
{
    private SecurityDecision? decision;
    private bool unavailable;

    internal static async Task VerifyAsync()
    {
        var journal = new AdmissionJournal();
        await using var registry = new ProviderRegistry();
        var admission = new EngineeringWorkflowAdmission(new(journal), registry, journal);
        var step = new EngineeringWorkflowStep(new(1, "v1", "analyze", WorkflowMode.Analyze, [], []),
            [], [], [], [], 16, 0, []);
        var action = new EngineeringWorkflowAction(WorkflowMode.Analyze, "missing", ExecutionMode.PureInference,
            [], [], [], 16, false, false);
        var work = new ScheduledWork(Guid.NewGuid(), "missing", "task", null, "test", "v1",
            ExecutionFunding.Local, [], DateTimeOffset.UnixEpoch);
        async Task<SchedulingResult> Attempt() => await admission.EnqueueAsync(Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), work, step, action, []);
        if ((await Attempt()).Status != SchedulingStatus.Denied || journal.decision != SecurityDecision.AuthorityDenied)
            throw new InvalidOperationException("Unregistered provider denial was not journaled.");
        journal.unavailable = true;
        try { await Attempt(); throw new InvalidOperationException("Journal failure was swallowed."); }
        catch (IOException) { }
        Console.WriteLine("PASS engineering denial precedes scheduling and propagates mandatory audit failure");
    }

    public Task RecordSystemDecisionAsync(SecurityDecision value, CancellationToken token)
    {
        if (unavailable) throw new IOException("Synthetic audit outage.");
        decision = value;
        return Task.CompletedTask;
    }

    public MemberUsageQuote? Find(ScheduledWork work) => throw new InvalidOperationException("Unexpected quote lookup.");
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
        throw new InvalidOperationException("Unexpected scheduling mutation.");
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) =>
        throw new InvalidOperationException("Unexpected scheduling read.");
}
