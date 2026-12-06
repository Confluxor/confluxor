using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Orchestrix.Core.Workflows;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;

internal static class GeneratedBuildChecks
{
    internal static async Task CheckParentFenceAsync(FixtureStore source, ScheduledWork parentWork,
        EngineeringWorkflowStep template, EngineeringWorkflowAction action, IEngineeringWorkflowEstimate estimates,
        ProviderRegistry registry, Guid workspace, Guid task, Guid requester)
    {
        // Clone the admitted and answered parent so the two interleavings are independent.
        foreach (bool cancelAfterLease in new[] { false, true })
        {
            var store = new FixtureStore { Snapshot = source.Snapshot, Now = source.Now };
            var registration = new RegistrationScopeChecks(store);
            var scheduler = new DurableScheduling(registration);
            var parent = store.Snapshot.Clarifications.Last(e => e.JobId == parentWork.Id);
            var id = Guid.NewGuid();
            var work = parentWork with { Id = id, WorkReference = $"v02-stage:{parentWork.Id:N}:{parent.Id:N}:author:" + new string('A',64) };
            var repo = new StepInputSource(ContextOrigin.Repository, "repo");
            var rule = new StepInputRequirement("base", "Required source revision", TimeSpan.FromMinutes(1), [repo], ["v1"]);
            var step = template with { Inputs = template.Inputs with { Step = "author", Requirements = [rule] } };
            var fact = new StepInputEvidence(parent.Inputs.Authority.Scope, "base", "v1",
                new(ContextOrigin.Repository, "repo", store.Now, "v1"));
            var admission = new EngineeringWorkflowAdmission(scheduler, registry, estimates);
            foreach (var deniedRole in new[] { "review", "coauthor", "author-revision" })
            {
                var premature = work with { Id = Guid.NewGuid(),
                    WorkReference = work.WorkReference.Replace(":author:", ":" + deniedRole + ":", StringComparison.Ordinal) };
                var prematureStep = step with { Inputs = step.Inputs with { Step = deniedRole } };
                var deniedStage = await admission.EnqueueAsync(workspace, task, requester, premature, prematureStep, action, [fact]);
                if (deniedStage.Status != SchedulingStatus.Denied || store.Snapshot.Jobs.Any(j => j.Work.Id == premature.Id))
                    throw new Exception("Independent stage admission accepted a missing prerequisite or unconfigured coauthor.");
            }
            var result = await admission.EnqueueAsync(workspace, task, requester, work, step, action, [fact]);
            registration.Require(work.Id, workspace, task, null, true, requester);
            if (result.Status != SchedulingStatus.Applied) throw new Exception("Child admission failed.");
            var child = store.Snapshot.Clarifications.Last(e => e.JobId == id).Inputs;
            var competing = work with { Id = Guid.NewGuid() };
            var second = await new EngineeringWorkflowAdmission(scheduler, registry, estimates)
                .EnqueueAsync(workspace, task, requester, competing, step, action, [fact]);
            if (second.Status != SchedulingStatus.Conflict || store.Snapshot.Jobs.Any(j => j.Work.Id == competing.Id))
                throw new Exception("Competing worker created a second identity for the same authoring stage.");
            if ((await scheduler.EnqueueWorkspaceAsync(competing, child)).Status != SchedulingStatus.Denied)
                throw new Exception("Reserved child reference accepted outside engineering admission.");
            registration.Require(competing.Id, workspace, null, null, true);
            var plain = competing with { WorkReference = "ordinary" };
            if ((await scheduler.EnqueueAsync(plain)).Status != SchedulingStatus.Denied)
                throw new Exception("Plain enqueue accepted the existing imported task without authority.");
            registration.Require(plain.Id, null, null, null, false);
            var foreign = Guid.NewGuid();
            var foreignInputs = child with { Authority = child.Authority with
                { Scope = child.Authority.Scope with { Workspace = foreign.ToString("D") } } };
            if ((await scheduler.EnqueueGovernedAsync(parentWork, foreignInputs)).Status != SchedulingStatus.Denied)
                throw new Exception("Foreign registration replay unexpectedly disclosed or accepted the existing job.");
            registration.Require(parentWork.Id, foreign, null, null, true);
            // Simulate a crash after the actual governed dispatch fence. No provider call is
            // made in this test; external effects would be unknowable to the recovering process.
            var crash = new FixtureStore { Snapshot = store.Snapshot, Now = store.Now };
            var recovery = new DurableScheduling(crash);
            var crashed = (await recovery.AcquireAsync(id, "crashed", Guid.NewGuid(), TimeSpan.FromSeconds(2))).Job!;
            var dispatch = Guid.NewGuid();
            if ((await recovery.DispatchGovernedAsync(crashed, dispatch, child, default)).Status != SchedulingStatus.Applied)
                throw new Exception("Expected durable dispatch intent.");
            crash.Now += TimeSpan.FromMinutes(1);
            await recovery.RecoverAsync();
            var unknown = crash.Snapshot.Jobs.Single(j => j.Work.Id == id);
            if (unknown.State != ScheduledState.ReconciliationRequired || unknown.DispatchId != dispatch ||
                (await recovery.AcquireAsync(id, "restart", Guid.NewGuid(), TimeSpan.FromSeconds(5))).Status == SchedulingStatus.Applied ||
                !crash.Snapshot.Reservations.Any(r => r.JobId == id && r.Held > 0))
                throw new Exception("Unknown author outcome was retried or released.");
            ScheduledJob? leased = null;
            if (cancelAfterLease)
                leased = (await scheduler.AcquireAsync(id, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(2))).Job;
            if ((await store.TransactAsync(tx => tx.Cancel(parentWork.Id))).Status != SchedulingStatus.Applied)
                throw new Exception("Parent cancellation failed.");
            var denied = cancelAfterLease
                ? await scheduler.DispatchGovernedAsync(leased!, Guid.NewGuid(), child, default)
                : await scheduler.AcquireAsync(id, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(2));
            if (denied.Status != SchedulingStatus.Denied ||
                store.Snapshot.Jobs.Single(j=>j.Work.Id == id).DispatchId is not null ||
                store.Snapshot.Settlements.Any(s=>s.Evidence.JobId == id) ||
                store.Snapshot.Reservations.Any(r=>r.JobId == id && r.Held != 0))
                throw new Exception("Cancelled parent authorized its child or retained a pre-effect charge.");
        }
    }

    internal static async Task CheckPumpFairnessAsync(FixtureStore original, Guid blocked, Guid runnable,
        Guid requester, IEngineeringWorkflowEstimate estimates, IEngineeringWorkflowPlans plans)
    {
        var store = new FixtureStore { Now = original.Now, Snapshot = original.Snapshot with
            { Jobs = original.Snapshot.Jobs.Select(j => j.Work.Id == blocked
                ? j with { Work = j.Work with { Priority = 2 } } : j).ToImmutableArray() } };
        var open = store.Snapshot.Clarifications.Last(c => c.JobId == runnable);
        if ((await store.TransactAsync(tx => tx.AnswerQuestion(runnable, open.Version, open.Inputs.Authority.Scope,
            requester, new Dictionary<string,string> { ["acceptance"] = "yes" }))).Status != SchedulingStatus.Applied)
            throw new Exception("Expected runnable answered job.");
        // Neither incomplete adapter is eligible to acquire a provider. The Build head remains
        // queued while the next Analyze job records its own lease and resolution decision.
        await using var registry = new ProviderRegistry();
        var engine = new EngineeringWorkflowService(store,new FixtureExecutionPersistence(),registry,estimates,plans,new FixtureClock(store.Now));
        await engine.RunNextEngineeringAsync(default);
        if (store.Snapshot.Jobs.Single(j => j.Work.Id == runnable).Claims != 0)
            throw new Exception("Priority head did not get its first turn.");
        await engine.RunNextEngineeringAsync(default);
        if (store.Snapshot.Jobs.Single(j => j.Work.Id == runnable).Claims != 1 ||
            store.Snapshot.Jobs.Single(j => j.Work.Id == blocked).State != ScheduledState.Queued)
            throw new Exception("Unresolved parent starved another runnable job.");
    }

    public static void Run()
    {
        const string path = "src/example.json";
        var before = ImmutableArray.CreateRange("{}"u8.ToArray());
        var tree = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(path, before)
            .Add("checks/policy.json", before);
        var baseline = new EngineeringBuildJob(Guid.NewGuid(), "r1",
            ImmutableDictionary<string, string>.Empty.Add("example", new string('a', 40)), tree, tree,
            ["expected-json"], TimeSpan.FromSeconds(4));
        var policy = new GeneratedBuildPolicy(baseline, [path]) { VerificationPolicyDigest = new string('B', 64) };
        var edit = new JsonObject { ["path"] = path, ["beforeSha256"] = Convert.ToHexString(SHA256.HashData(before.AsSpan())),
            ["utf8"] = "{\"feature\":true}" };
        var payload = new JsonObject { ["policy"] = policy.Digest(), ["edits"] = new JsonArray(edit) };
        if (policy.Apply(payload.ToJsonString()) is not { } job || !job.BaseFiles[path].SequenceEqual(before) ||
            !job.CandidateFiles["checks/policy.json"].SequenceEqual(before) ||
            job.CandidateFiles[path].SequenceEqual(before)) throw new Exception("Canonical edit lost exact source binding.");
        var stale = policy with { Baseline = baseline with { TaskRevision = "r2" } };
        if (stale.Apply(payload.ToJsonString()) is not null) throw new Exception("Stale-revision edit accepted.");
        if ((policy with { VerificationPolicyDigest = new string('C', 64) }).Apply(payload.ToJsonString()) is not null)
            throw new Exception("Changed check definition accepted.");
        foreach (var invalid in new[] { "../example.json", "src/../src/example.json", "SRC/example.json",
            "/src/example.json", "checks/policy.json", "src/a", "src\\example.json" })
        {
            edit["path"] = invalid;
            if (policy.Apply(payload.ToJsonString()) is not null) throw new Exception("Out-of-scope edit accepted.");
        }
        edit["path"] = path;
        edit["beforeSha256"] = new string('0', 64);
        if (policy.Apply(payload.ToJsonString()) is not null) throw new Exception("Stale blob accepted.");
        edit["beforeSha256"] = Convert.ToHexString(SHA256.HashData(before.AsSpan()));
        payload["edits"]!.AsArray().Add(edit.DeepClone());
        if (policy.Apply(payload.ToJsonString()) is not null) throw new Exception("Duplicate edit accepted.");
        payload["edits"]!.AsArray().RemoveAt(1);
        edit["checks"] = new JsonArray();
        if (policy.Apply(payload.ToJsonString()) is not null) throw new Exception("Model check override accepted.");
    }
}
