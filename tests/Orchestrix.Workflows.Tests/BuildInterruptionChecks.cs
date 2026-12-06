using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static class BuildInterruptionChecks
{
    internal static async Task RunAsync(string configuration, FixtureStore initial, Guid workspace, Guid task,
        Guid owner, FileEngineeringCandidateStore files)
    {
        foreach (var boundary in Enum.GetValues<Boundary>())
        {
            var store = new FixtureStore { Now = initial.Now, Snapshot = initial.Snapshot };
            var clock = new FixtureClock(store.Now);
            var catalog = StockEngineeringCatalog.Load(configuration, store, clock);
            var execution = new FixtureExecutionPersistence();
            var backend = (IPureSourceBuildVerifier)catalog.Verifier!;
            await using var providers = new ProviderRegistry();
            catalog.Register(providers);
            var fault = new Fault(boundary);
            var run = Guid.NewGuid();
            var engine = Service(new InterruptedVerifier(backend, fault), new InterruptedStore(files, fault, async () =>
            {
                var parentJob = store.Snapshot.Jobs.Single(j => j.Work.Id == run);
                var newLimit = boundary == Boundary.MissingPeriod
                    ? DayLimit(-1) : new CapacityDefinition(Guid.NewGuid(), CapacityScope.Task, parentJob.Work.TaskId,
                    new(ResourceKind.ConcurrentExecutions), 1, TaskProjectId: parentJob.Work.ProjectId);
                if ((await new DurableScheduling(store).ConfigureAsync(newLimit)).Status != SchedulingStatus.Applied)
                    throw new Exception("Could not install the new scoped Build policy.");
            }));
            if ((await engine.SubmitAsync(workspace, task, owner, run, WorkflowMode.Build, default)).Job?.State
                != ScheduledState.AwaitingClarification) throw new Exception("Build interruption admission failed.");
            var question = store.Snapshot.Clarifications.Last(c => c.JobId == run);
            await store.TransactAsync(tx => tx.AnswerQuestion(run, question.Version, question.Inputs.Authority.Scope,
                owner, new Dictionary<string, string> { ["acceptance"] = "regression" }));
            try
            {
                var (status, _) = await engine.ContinueAsync(workspace, task, owner, run, default);
                if (boundary is not (Boundary.NewPolicy or Boundary.MissingPeriod) || status.Status != SchedulingStatus.Deferred ||
                    status.Job is not { Reason: SchedulingReason.MissingCapacity, DispatchId: null })
                    throw new Exception($"Build did not stop at {boundary}.");
            }
            catch (Interrupted) { }

            var parent = store.Snapshot.Jobs.Single(j => j.Work.Id == run);
            var prior = Stages();
            var expected = boundary is Boundary.BeforePreview or Boundary.AfterPreview ? 1 : 2;
            if (prior.Length != expected || prior.Any(j => !j.TerminalConfirmed || j.DispatchId is null) ||
                parent.TerminalConfirmed || await files.ReadAcceptedAsync(store.Snapshot, run, default) is not null)
                throw new Exception($"Unexpected visible state at {boundary}.");
            if (parent.LeaseExpiresAt is { } expires)
            {
                store.Now = expires.AddSeconds(1);
                if (await new DurableScheduling(store).RecoverAsync() != 1)
                    throw new Exception($"Parent lease recovery failed at {boundary}.");
            }
            var restarted = Service(backend, files);
            if (boundary == Boundary.MissingPeriod)
            {
                var (held, _) = await restarted.ContinueAsync(workspace, task, owner, run, default);
                if (held.Status != SchedulingStatus.Deferred || store.Snapshot.Jobs.Single(j => j.Work.Id == run) != parent ||
                    !Stages().Select(j => j.DispatchId).SequenceEqual(prior.Select(j => j.DispatchId)))
                    throw new Exception("An absent replacement period changed the held Build or repeated a stage.");
                if ((await new DurableScheduling(store).ConfigureAsync(DayLimit(0))).Status != SchedulingStatus.Applied)
                    throw new Exception("Could not install a valid replacement period.");
            }
            await restarted.ContinueAsync(workspace, task, owner, run, default);
            var review = await restarted.ReadReviewAsync(workspace, task, owner, run, default);
            var final = Stages();
            if (review is null || final.Length != 2 || final.Any(j => j.Claims != 1 || !j.TerminalConfirmed) ||
                prior.Any(j => final.Single(s => s.Work.Id == j.Work.Id).DispatchId != j.DispatchId) ||
                !final.Any(j => j.DispatchId == review.Candidate.AuthorDispatch) ||
                !final.Any(j => j.DispatchId == review.Candidate.ReviewDispatch) ||
                review.Candidate.AuthorDispatch == review.Candidate.ReviewDispatch ||
                store.Snapshot.DraftEvents.Length != initial.Snapshot.DraftEvents.Length)
                throw new Exception($"Restart failed to retain exact stage identities at {boundary}.");
            CapacityDefinition DayLimit(int offset)
            {
                var day = new DateTimeOffset(store.Now.UtcDateTime.Date, TimeSpan.Zero).AddDays(offset);
                return new(Guid.NewGuid(), CapacityScope.Daily, null, new(ResourceKind.ConcurrentExecutions), 1,
                    StartsAt: day, EndsAt: day.AddDays(1));
            }
            EngineeringWorkflowService Service(IEngineeringBuildBackend verifier, IEngineeringReviewStore artifacts) =>
                new(store, execution, providers, catalog, catalog, clock, backend: verifier, outputs: files,
                    generatedCandidates: artifacts);
            ScheduledJob[] Stages() => store.Snapshot.Jobs.Where(j =>
                j.Work.WorkReference.StartsWith($"v02-stage:{run:N}:", StringComparison.Ordinal)).ToArray();
        }
        Console.WriteLine("Six Build interruption boundaries and two financial policy restart cases passed.");
    }

    private enum Boundary { BeforePreview, AfterPreview, BeforeFinalCheck, AfterFinalCheck, BeforeStage, AfterStage, NewPolicy, MissingPeriod }
    private sealed class Interrupted : Exception { }
    private sealed class Fault(Boundary at)
    {
        public bool ChangesPolicy => at is Boundary.NewPolicy or Boundary.MissingPeriod;
        public void Check(Boundary current) { if (current == at) throw new Interrupted(); }
    }

    private sealed class InterruptedVerifier(IPureSourceBuildVerifier inner, Fault fault) : IPureSourceBuildVerifier
    {
        private int calls;
        public bool ContainmentApproved => inner.ContainmentApproved;
        public string PolicyDigest => inner.PolicyDigest;
        public JsonObject DescribeChecks() => inner.DescribeChecks();
        public bool SupportsChecks(ImmutableHashSet<string> checks) => inner.SupportsChecks(checks);
        public async Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
            Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token)
        {
            var preview = ++calls == 1;
            fault.Check(preview ? Boundary.BeforePreview : Boundary.BeforeFinalCheck);
            var result = await inner.ExecuteAsync(job, checkpoint, token);
            fault.Check(preview ? Boundary.AfterPreview : Boundary.AfterFinalCheck);
            return result;
        }
    }

    private sealed class InterruptedStore(IEngineeringReviewStore inner, Fault fault, Func<Task> changePolicy) : IEngineeringReviewStore
    {
        public async Task<string> StageReviewAsync(ReviewedBuild build, CancellationToken token)
        {
            fault.Check(Boundary.BeforeStage);
            var reference = await inner.StageReviewAsync(build, token);
            if (fault.ChangesPolicy) await changePolicy();
            fault.Check(Boundary.AfterStage);
            return reference;
        }
        public Task<string> StageAsync(EngineeringCandidate candidate, CancellationToken token) => inner.StageAsync(candidate, token);
        public Task<EngineeringCandidate?> ReadAcceptedAsync(SchedulingSnapshot snapshot, Guid run, CancellationToken token) =>
            inner.ReadAcceptedAsync(snapshot, run, token);
        public Task<ReviewedBuild?> ReadReviewAsync(EngineeringCandidate candidate, CancellationToken token) =>
            inner.ReadReviewAsync(candidate, token);
    }
}
