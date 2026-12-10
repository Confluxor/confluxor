using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static class RevisionInterruptionChecks
{
    internal static async Task RunAsync(string configuration, FixtureStore initial, Guid workspace, Guid task, Guid owner, string expected)
    {
        foreach (var role in new[] { "author-revision", "review-revision" })
        foreach (var boundary in Enum.GetValues<Boundary>())
            await CheckCase(role, boundary);

        Console.WriteLine("PASS 6 revision interruption cases across response persistence, terminal acknowledgement and stage identity recovery");

        async Task CheckCase(string role, Boundary boundary)
        {
            var run = Guid.NewGuid();
            var store = new FixtureStore { Now = initial.Now, Snapshot = initial.Snapshot };
            var catalog = StockEngineeringCatalog.Load(configuration, store, new FixtureClock(store.Now));
            var files = new FileEngineeringCandidateStore(catalog.OutputDirectory);
            var receipts = new FixtureExecutionPersistence();
            await using var standard = new ProviderRegistry();
            catalog.Register(standard);
            var provider = new SourceReviewChecks.ScriptedRevision(standard.GetCapabilities(catalog.ProviderId),
                (IExecutionProvider)await standard.AcquireAsync(catalog.ProviderId), expected);
            await using var registry = new ProviderRegistry();
            registry.Register(provider.Capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(provider));

            bool Selected(ScheduledJob j) => j.Work.WorkReference.Split(':') is
                ["v02-stage", var parent, _, var stageRole, _] && parent == run.ToString("N") && stageRole == role;
            var engine = Service(new InterruptedCommit(store, Selected, boundary), new InterruptedOutput(store, files, Selected, boundary));
            var admission = await engine.SubmitAsync(workspace, task, owner, run, WorkflowMode.Build, default);
            Require(admission.Job?.State == ScheduledState.AwaitingClarification, "initial clarification");
            var question = store.Snapshot.Clarifications.Last(c => c.JobId == run);
            var answer = await store.TransactAsync(tx => tx.AnswerQuestion(run, question.Version, question.Inputs.Authority.Scope, owner,
                new Dictionary<string, string> { ["acceptance"] = "regression" }));
            Require(answer.Status == SchedulingStatus.Applied, "answer");
            try
            {
                await engine.ContinueAsync(workspace, task, owner, run, default);
                throw new InvalidOperationException($"Did not reach {role}/{boundary}.");
            }
            catch (Interrupted) { }

            var prior = Stages();
            var interrupted = prior.Single(Selected);
            var dispatch = interrupted.DispatchId ?? throw new InvalidOperationException("Lost interrupted dispatch identity.");
            var actualCalls = role == "author-revision" ? 3 : 4;
            Require(prior.Length == actualCalls && provider.Calls == actualCalls, "initial effect count");
            Require((await ((IEngineeringOutputStore)files).ReadAsync(dispatch, default) is not null) ==
                (boundary != Boundary.BeforeResponse), "exact private response presence");
            Require(await engine.ReadReviewAsync(workspace, task, owner, run, default) is null, "premature accepted review");
            var unknown = boundary != Boundary.AfterSettlement;
            Require(interrupted.State == (unknown ? ScheduledState.Dispatching : ScheduledState.Completed), "interrupted state");
            if (unknown)
            {
                Require(!store.Snapshot.Settlements.Any(s => s.Evidence.JobId == interrupted.Work.Id) &&
                    store.Snapshot.Reservations.Any(r => r.JobId == interrupted.Work.Id && r.Held > 0), "uncertain exposure");
            }
            else
                Require(store.Snapshot.Settlements.Count(s => s.Evidence.JobId == interrupted.Work.Id &&
                    s.Evidence.TerminalConfirmed && s.Evidence.EvidenceReference == $"execution:{dispatch:N}") == 1, "exact terminal receipt");

            store = new FixtureStore { Snapshot = store.Snapshot, Now = unknown ? interrupted.LeaseExpiresAt!.Value.AddSeconds(1) : store.Now };
            catalog = StockEngineeringCatalog.Load(configuration, store, new FixtureClock(store.Now));
            var resumed = Service(store, new FileEngineeringCandidateStore(catalog.OutputDirectory));
            if (unknown) Require(await new DurableScheduling(store).RecoverAsync() == 1, "expired revision lease recovery");
            var stranger = Guid.NewGuid();
            var denied = await resumed.ContinueAsync(workspace, task, stranger, run, default);
            Require(denied.Status.Status != SchedulingStatus.Applied && provider.Calls == actualCalls, "foreign principal continuation");
            for (var attempt = 0; attempt < 2; attempt++)
                await resumed.ContinueAsync(workspace, task, owner, run, default);
            var final = Stages();
            foreach (var previous in prior)
            {
                var restored = final.Single(j => j.Work.Id == previous.Work.Id);
                Require(restored.Work.WorkReference == previous.Work.WorkReference && restored.DispatchId == previous.DispatchId &&
                    restored.Lease?.Epoch == previous.Lease?.Epoch && restored.Claims == 1, "exact role, job, dispatch and epoch");
            }
            Require(store.Snapshot.DraftEvents.Length == initial.Snapshot.DraftEvents.Length, "unapproved publication");
            var accepted = await resumed.ReadReviewAsync(workspace, task, owner, run, default);
            Require(await resumed.ReadReviewAsync(workspace, task, stranger, run, default) is null, "foreign principal review");
            if (unknown)
            {
                Require(accepted is null && final.Length == actualCalls && provider.Calls == actualCalls &&
                    final.Single(Selected).State == ScheduledState.ReconciliationRequired &&
                    store.Snapshot.Reservations.Any(r => r.JobId == interrupted.Work.Id && r.Held > 0),
                    "ambiguous revision must retain exposure and block subsequent effects");
            }
            else
            {
                Require(accepted is not null && final.Length == 4 && provider.Calls == 4 &&
                    final.Single(j => j.Work.WorkReference.Split(':')[3] == "author-revision").DispatchId == accepted.Candidate.AuthorDispatch &&
                    final.Single(j => j.Work.WorkReference.Split(':')[3] == "review-revision").DispatchId == accepted.Candidate.ReviewDispatch &&
                    final.All(j => j.State == ScheduledState.Completed && j.Claims == 1), "exact accepted revision identities");
            }

            EngineeringWorkflowService Service(IAtomicSchedulingStorage storage, IEngineeringOutputStore output) =>
                new(storage, receipts, registry, catalog, catalog, new FixtureClock(store.Now), backend: catalog.Verifier,
                    outputs: output, generatedCandidates: files);
            ScheduledJob[] Stages() => store.Snapshot.Jobs.Where(j => j.Work.WorkReference.StartsWith($"v02-stage:{run:N}:", StringComparison.Ordinal)).ToArray();
            void Require(bool value, string contract)
            {
                if (!value) throw new InvalidOperationException($"{role}/{boundary}: {contract}");
            }
        }
    }

    private enum Boundary { BeforeResponse, AfterResponse, AfterSettlement }
    private sealed class Interrupted : IOException;

    private sealed class InterruptedOutput(FixtureStore store, IEngineeringOutputStore inner, Func<ScheduledJob, bool> select,
        Boundary boundary) : IEngineeringOutputStore
    {
        public async Task StageAsync(Guid dispatch, string response, CancellationToken ct)
        {
            var selected = store.Snapshot.Jobs.Any(j => j.DispatchId == dispatch && select(j));
            if (selected && boundary == Boundary.BeforeResponse) throw new Interrupted();
            await inner.StageAsync(dispatch, response, ct);
            if (selected && boundary == Boundary.AfterResponse) throw new Interrupted();
        }

        public Task<string?> ReadAsync(Guid dispatch, CancellationToken ct) => inner.ReadAsync(dispatch, ct);
    }

    private sealed class InterruptedCommit(FixtureStore inner, Func<ScheduledJob, bool> select, Boundary boundary) : IAtomicSchedulingStorage, IDispatchHandoffStorage
    {
        public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken ct)
        {
            var result = await inner.TransactAsync(transition, ct);
            if (boundary == Boundary.AfterSettlement && result is SchedulingResult
                { Status: SchedulingStatus.Applied, Job: { State: ScheduledState.Completed } job } && select(job))
                throw new Interrupted();
            return result;
        }

        public Task<Task<T>?> BeginDispatchHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
            Func<CancellationToken, Task<T>> begin, CancellationToken token) =>
            inner.BeginDispatchHandoffAsync(lease, dispatch, begin, token);

        public Task<SchedulingSnapshot> ReadAsync(CancellationToken ct) => inner.ReadAsync(ct);
    }
}
