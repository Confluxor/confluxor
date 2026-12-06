using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static class SourceWorkflowJourney
{
    // Uses the production services and Git reader. The transaction store and execution
    // history here are in-memory fixtures. PostgreSQL/process acceptance is separately registered.
    internal static async Task RunAsync(JsonObject original, string settingsFile, string function)
    {
        const string path = "src/ranges.py";
        var store = new FixtureStore();
        var clock = new FixtureClock(store.Now);
        var settings = (JsonObject)original.DeepClone();
        var owner = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var workspace = Guid.Parse(settings["workspace"]!.GetValue<string>());
        var source = new WorkSourceKey(workspace, Guid.Parse(settings["connection"]!.GetValue<string>()),
            settings["container"]!.GetValue<string>());
        var ticket = new JsonObject { ["operation"] = "include-lower-bound", ["path"] = path, ["function"] = function };
        var task = await store.TransactAsync(tx =>
        {
            void Applied(SchedulingStatus s) { if (s != SchedulingStatus.Applied) throw new Exception("Fixture setup " + s); }
            Applied(tx.BootstrapWorkspace(workspace, admin));
            Applied(tx.ChangeMembership(workspace, admin, owner, 0, MembershipChange.Invite));
            Applied(tx.ChangeMembership(workspace, owner, owner, 1, MembershipChange.Accept));
            Applied(tx.ChangeMemberCredit(workspace, admin, owner, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 10, "Offline")));
            foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
            foreach (var resource in new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens })
                Applied(tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Global ? null : "offline-rehearsal",
                    new(resource), resource == ResourceKind.OutputTokens ? 1000000 : 10)).Status);
            tx.ConfigureWorkSources([new(source, "synthetic", TimeSpan.FromHours(1), [owner])]);
            Applied(tx.ApplyWorkSourcePage(source, admin, 0, new([new("1", "RANGE-1", "https://fixture.invalid/1",
                store.Now, store.Now, "rev", "Include the lower bound in " + function, ticket.ToJsonString(),
                "open", ["owner"])]), store.Now, null));
            Applied(tx.SetSourceMapping(source, admin, "owner", owner, tx.ReadWorkSource(source, admin)!.Version));
            return tx.ReadBacklog(workspace, owner, Guid.Empty, 1)!.Value.Single().Id;
        });
        foreach (var k in new[] { "jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected", "draftTarget", "includePriorDraftEvidence" })
            settings.Remove(k);
        settings["version"] = 2;
        settings["context"] = new JsonObject { ["documentPaths"] = new JsonArray("docs/decision.md"),
            ["maximumInputBytes"] = 16384, ["recipients"] = new JsonArray(StockEngineeringCatalog.RehearsalProvider) };
        settings["checks"] = new JsonArray(PythonRangeBuildVerifier.CheckName);
        settings["readPaths"] = new JsonArray(path);
        settings["writablePaths"] = new JsonArray(path);
        settings["pythonRangeCheck"] = new JsonObject { ["path"] = path, ["function"] = function, ["cases"] = new JsonArray(
            Example(0, true), Example(1, true), Example(2, false)) };
        var directory = Directory.CreateDirectory(settings["outputDirectory"]!.GetValue<string>());
        if (OperatingSystem.IsWindows())
        {
            try { _ = new FileEngineeringCandidateStore(directory.FullName); }
            catch (ArgumentException) { return; } // This deployment must deny unsupported private storage.
            throw new Exception("Unverified candidate storage became eligible on Windows.");
        }
        File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var artifacts = new FileEngineeringCandidateStore(directory.FullName);
        await QualifiedCatalogJourney.RunAsync(settings, settingsFile, store, workspace, owner, task, artifacts);
        foreach (var positive in new[] { true, false })
        {
            if (!positive) settings["pythonRangeCheck"]!["cases"]![0]!["expected"] = false;
            File.WriteAllText(settingsFile, settings.ToJsonString());
            var catalog = StockEngineeringCatalog.Load(settingsFile, store, clock);
            await using var registry = new ProviderRegistry();
            catalog.Register(registry);
            if (positive)
                await BuildInterruptionChecks.RunAsync(settingsFile, store, workspace, task, owner, artifacts);
            var service = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), registry, catalog, catalog,
                clock, backend: catalog.Verifier, outputs: artifacts, generatedCandidates: artifacts);
            var run = Guid.NewGuid();
            var submission = await service.SubmitAsync(workspace, task, owner, run, WorkflowMode.Build, default);
            if (submission.Job?.State != ScheduledState.AwaitingClarification) throw new Exception("Source admission " + submission);
            var question = store.Snapshot.Clarifications.Last(e => e.JobId == run);
            if ((await store.TransactAsync(tx => tx.AnswerQuestion(run, question.Version, question.Inputs.Authority.Scope,
                owner, new Dictionary<string, string> { ["acceptance"] = "regression" }))).Status != SchedulingStatus.Applied)
                throw new Exception("Source clarification failed.");
            var (result, _) = await service.ContinueAsync(workspace, task, owner, run, default);
            var review = await service.ReadReviewAsync(workspace, task, owner, run, default);
            var stages = store.Snapshot.Jobs.Where(j => j.Work.WorkReference.StartsWith($"v02-stage:{run:N}:")).ToArray();
            if (stages.Length != 2 || stages.Any(j => !j.TerminalConfirmed || j.State != ScheduledState.Completed) ||
                stages.Select(j => j.DispatchId).Distinct().Count() != 2)
                throw new Exception($"Unexpected source stage completion {result.Status}/{result.Reason}, {stages.Length} stages.");
            foreach (var stage in stages)
            {
                var inputs = store.Snapshot.Clarifications.Last(e => e.JobId == stage.Work.Id &&
                    e.Kind == ClarificationEventKind.Dispatched).Inputs;
                if (inputs.ContextReceipt is not { } context || context.PromptSha256 != stage.Work.WorkReference.Split(':')[4] ||
                    context.RepositoryRevision != settings["baseRevision"]!.GetValue<string>() ||
                    !context.Sources.Any(s => s.SourceId == "docs/decision.md" && s.Version.Length == 40))
                    throw new Exception("Stage dispatch did not persist exact scoped input and document provenance.");
            }
            var reviewer = stages.Single(j => j.Work.WorkReference.Contains(":review:", StringComparison.Ordinal));
            var receipt = await ((IEngineeringOutputStore)artifacts).ReadAsync(reviewer.DispatchId!.Value, default);
            using var response = JsonDocument.Parse(receipt!);
            if (response.RootElement.GetProperty("disposition").GetString() != "accept")
                throw new Exception("Synthetic reviewer did not approve its independent ticket comparison.");
            if (positive)
            {
                if (review is null || review.ReadChanges().Single().After?.Content !=
                    $"def {function}(value, lower, upper):\n    return lower <= value < upper\n" ||
                    review.Candidate.ReviewDispatch != reviewer.DispatchId || review.Candidate.AuthorDispatch == reviewer.DispatchId ||
                    response.RootElement.GetProperty("report").GetString() != review.ReportDigest ||
                    !review.Candidate.RequiredChecksPassed([PythonRangeBuildVerifier.CheckName]))
                    throw new Exception("Immutable candidate did not bind source, verification and independent dispatches.");
            }
            else if (review is not null || result.Status != SchedulingStatus.Denied ||
                !store.Snapshot.Settlements.Any(s => s.Evidence.JobId == run &&
                    s.Evidence.EvidenceReference.StartsWith("v02-verification-failed:", StringComparison.Ordinal)))
                throw new Exception("Reviewer approval overrode a failed mandatory source check.");
        }
        static JsonObject Example(int value, bool expected) =>
            new() { ["value"] = value, ["lower"] = 0, ["upper"] = 2, ["expected"] = expected };
    }
}
