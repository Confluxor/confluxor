using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

internal static class EngineeringOutputReadChecks
{
    public static async Task RunAsync()
    {
        var f = await Fixture.CreateAsync();
        var task = Guid.NewGuid();
        var work = await f.Enqueue(2, task: task.ToString("D"));
        var lease = (await f.Acquire(work.Id)).Job!;
        var dispatch = Guid.NewGuid();
        await f.Dispatch(lease, dispatch);
        var exact = $"execution:{dispatch:N}";
        await f.Scheduler.ReconcileAsync(f.Evidence(work.Id, 1) with { EvidenceReference = exact });
        var snapshot = await f.Store.ReadAsync();
        var facts = EngineeringRunEvidence.FromSnapshot(snapshot, work.Id);
        var inputs = facts.Current!.Inputs;
        var authority = inputs.Authority;
        var admitted = facts with { Current = facts.Current with { Inputs = inputs with
            { EngineeringPolicyDigest = new string('a', 64), Definition = inputs.Definition! with { Mode = WorkflowMode.Assist } } } };
        Check(admitted.AuthorizedOutput(authority) == (dispatch, WorkflowMode.Assist));
        Check(admitted.AuthorizedOutput(null) is null);
        Check(admitted.AuthorizedOutput(authority with { Requester = f.Other }) is null);
        Check(admitted.AuthorizedOutput(authority with { Scope = authority.Scope with { Revision = "other" } }) is null);
        Check(admitted.AuthorizedOutput(authority with { Scope = authority.Scope with { Workspace = Guid.NewGuid().ToString("D") } }) is null);
        Check((admitted with { Job = facts.Job! with { State = ScheduledState.ReconciliationRequired } }).AuthorizedOutput(authority) is null);
        Check((admitted with { Job = facts.Job! with { Work = work with { WorkReference = "v02-stage:private" } } }).AuthorizedOutput(authority) is null);

        var original = snapshot.Settlements.Single();
        var foreign = original with { Evidence = original.Evidence with { Id = Guid.NewGuid(), EvidenceReference = $"execution:{Guid.NewGuid():N}" } };
        var otherRun = foreign with { Evidence = foreign.Evidence with { JobId = Guid.NewGuid() } };
        var partial = foreign with { Evidence = foreign.Evidence with { TerminalConfirmed = false } };
        (Guid, WorkflowMode)? Read(params RecordedSettlement[] rows) =>
            (EngineeringRunEvidence.FromSnapshot(snapshot with { Settlements = [..rows] }, work.Id) with
                { Current = admitted.Current }).AuthorizedOutput(authority);
        Check(Read(original, otherRun, partial) == (dispatch, WorkflowMode.Assist));
        var legacyCase = original with { Evidence = original.Evidence with { EvidenceReference = "execution:" + dispatch.ToString("N").ToUpperInvariant() } };
        Check(Read(legacyCase) == (dispatch, WorkflowMode.Assist));
        Check(Read(foreign, original) is null);
        Check(Read(foreign) is null);
        Check(Read() is null);

        var reader = new Reader(f.Workspace, task, f.Member, work.Id, admitted, authority);
        var outputs = new Output(reader);
        var service = new EngineeringWorkflowService(reader, null!, null!, null!, null!, TimeProvider.System, outputs: outputs);
        Check(await service.ReadOutputAsync(f.Workspace, task, f.Other, work.Id, default) is null && outputs.Reads == 0);
        Check(await service.ReadOutputAsync(f.Workspace, task, f.Member, work.Id, default) is EngineeringModeOutput.Assistance);
        outputs.RevokeDuringRead = true;
        Check(await service.ReadOutputAsync(f.Workspace, task, f.Member, work.Id, default) is null && outputs.Reads == 2);
        Check(await service.ReadOutputAsync(f.Workspace, task, f.Member, work.Id, default) is null && outputs.Reads == 2);
        Console.WriteLine("PASS scoped output evidence, requester, source revision, terminal receipt ambiguity and revocation during disclosure");
    }

    private sealed class Reader(Guid workspace, Guid task, Guid requester, Guid run, EngineeringRunEvidence facts,
        StepInputAuthority authority) : IEngineeringSchedulingReads, IAtomicSchedulingStorage
    {
        public bool Revoked { get; set; }
        public Task<(Guid Dispatch, WorkflowMode Mode)?> ReadAuthorizedOutputAsync(Guid w, Guid t, Guid p, Guid r, CancellationToken ct) =>
            Task.FromResult(facts.AuthorizedOutput(!Revoked && (w, t, p, r) == (workspace, task, requester, run) ? authority : null));
        public Task<PriorEngineeringStage?> ReadPriorStageAsync(string prefix, CancellationToken ct) => throw new NotSupportedException();
        public Task<EngineeringRunEvidence> ReadEngineeringRunAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken ct) => throw new InvalidOperationException("Full transaction");
        public Task<SchedulingSnapshot> ReadAsync(CancellationToken ct) => throw new InvalidOperationException("Full snapshot");
    }

    private sealed class Output(Reader authority) : IEngineeringOutputStore
    {
        public bool RevokeDuringRead { get; set; }
        public int Reads { get; private set; }
        public Task<string?> ReadAsync(Guid dispatch, CancellationToken ct)
        {
            Reads++;
            if (RevokeDuringRead) authority.Revoked = true;
            return Task.FromResult<string?>("""{"nextAction":"review","risks":[]}""");
        }
        public Task StageAsync(Guid dispatch, string value, CancellationToken ct) => throw new NotSupportedException();
    }

    private static void Check(bool allowed)
    {
        if (!allowed) throw new InvalidOperationException("Unexpected engineering output disposition.");
    }
}
