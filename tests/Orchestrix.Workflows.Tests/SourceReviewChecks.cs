using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static class SourceReviewChecks
{
    private const string PathName = "src/ranges.py";


    internal static async Task RevisionJourney(JsonObject original, string configPath, FixtureStore store,
        WorkSourceKey source, Guid owner, string function)
    {
        ReviewParsing();
        if (OperatingSystem.IsWindows())
        {
            var output = Directory.CreateDirectory(original["outputDirectory"]!.GetValue<string>());
            try { _ = new FileEngineeringCandidateStore(output.FullName); }
            catch (ArgumentException) { return; }
            throw new Exception("Revision storage accepted a platform with unverified directory protection.");
        }
        var expected = $"def {function}(value, lower, upper):\n    return lower <= value < upper\n";
        var config = (JsonObject)original.DeepClone();
        config["version"] = 2;
        config["readPaths"] = new JsonArray(PathName);
        config["writablePaths"] = new JsonArray(PathName);
        config["checks"] = new JsonArray("source-sha256");
        config["expectedSourceSha256"] = new JsonObject { [PathName] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expected))) };
        foreach (var key in new[] { "includePriorDraftEvidence", "draftTarget", "jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected" })
            config.Remove(key);
        File.WriteAllText(configPath, config.ToJsonString());
        var catalog = StockEngineeringCatalog.Load(configPath, store, new FixtureClock(store.Now));
        var item = await store.TransactAsync(tx =>
        {
            tx.ChangeMemberCredit(source.Workspace, owner, owner, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 1, "fixture"));
            var version = tx.ReadWorkSource(source, owner)!.Version;
            var ticket = new JsonObject { ["operation"] = "include-lower-bound", ["path"] = PathName, ["function"] = function }.ToJsonString();
            if (tx.ApplyWorkSourcePage(source, owner, version, new([new("2", "FIX-2", "https://fixture.invalid/2",
                store.Now, store.Now, "rev2", "Include lower boundary", ticket, "open", ["owner"])]), store.Now, null) != SchedulingStatus.Applied)
                throw new Exception("Failed to seed source revision task.");
            var slot = new ResourceKey(ResourceKind.ConcurrentExecutions);
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, slot, 2));
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, catalog.ProviderId, slot, 2));
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, new(ResourceKind.OutputTokens), 100000));
            return tx.ReadBacklog(source.Workspace, owner, Guid.Empty, 10)!.Value.Single(x => x.Issue?.Title == "Include lower boundary");
        });
        await using var standard = new ProviderRegistry();
        catalog.Register(standard);
        var recipient = (IExecutionProvider)await standard.AcquireAsync(catalog.ProviderId);
        var wrapper = new ScriptedRevision(standard.GetCapabilities(catalog.ProviderId), recipient, expected);
        await using var registry = new ProviderRegistry();
        registry.Register(wrapper.Capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(wrapper));
        Directory.CreateDirectory(catalog.OutputDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var files = new FileEngineeringCandidateStore(catalog.OutputDirectory);
        await RevisionInterruptionChecks.RunAsync(configPath, store, source.Workspace, item.Id, owner, expected);
        var service = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), registry, catalog, catalog,
            new FixtureClock(store.Now), backend: catalog.Verifier, outputs: files, generatedCandidates: files);
        var run = Guid.NewGuid();
        var submitted = await service.SubmitAsync(source.Workspace, item.Id, owner, run, WorkflowMode.Build, default);
        if (submitted.Job?.State != ScheduledState.AwaitingClarification) throw new Exception("Expected paused Build.");
        var question = store.Snapshot.Clarifications.Last(q => q.JobId == run);
        await store.TransactAsync(tx => tx.AnswerQuestion(run, question.Version, question.Inputs.Authority.Scope, owner,
            new Dictionary<string, string> { ["acceptance"] = "regression" }));
        var (done, _) = await service.ContinueAsync(source.Workspace, item.Id, owner, run, default);
        var build = await service.ReadCandidateAsync(source.Workspace, item.Id, owner, run, default);
        var stages = store.Snapshot.Jobs.Where(j => j.Work.WorkReference.StartsWith($"v02-stage:{run:N}:")).ToArray();
        if (done.Job?.State != ScheduledState.Completed || build?.AuthorDispatch is null || build.ReviewDispatch is null ||
            stages.Length != 4 || stages.Select(s => s.DispatchId).Distinct().Count() != 4 ||
            stages.Any(s => !s.TerminalConfirmed || s.State != ScheduledState.Completed) ||
            !stages.Any(s => s.Work.WorkReference.Contains(":author-revision:") && s.DispatchId == build.AuthorDispatch) ||
            !stages.Any(s => s.Work.WorkReference.Contains(":review-revision:") && s.DispatchId == build.ReviewDispatch) ||
            !build.RequiredChecksPassed(["source-sha256"]) || wrapper.Calls != 4)
            throw new Exception($"Expected four settled executions and the revised candidate. {done.Status}/{done.Reason}, stages={stages.Length}, calls={wrapper.Calls}.");
        await service.ContinueAsync(source.Workspace, item.Id, owner, run, default);
        if (wrapper.Calls != 4) throw new Exception("Completed revision was replayed.");

        var interrupted = Guid.NewGuid();
        wrapper.BlockNext = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await service.SubmitAsync(source.Workspace, item.Id, owner, interrupted, WorkflowMode.Build, default);
        var nextQuestion = store.Snapshot.Clarifications.Last(e => e.JobId == interrupted);
        await store.TransactAsync(tx => tx.AnswerQuestion(interrupted, nextQuestion.Version, nextQuestion.Inputs.Authority.Scope,
            owner, new Dictionary<string, string> { ["acceptance"] = "regression" }));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pending = service.ContinueAsync(source.Workspace, item.Id, owner, interrupted, limit.Token);
        await wrapper.BlockNext.Task.WaitAsync(limit.Token);
        await service.CancelAsync(source.Workspace, item.Id, owner, interrupted, default);
        await pending.WaitAsync(limit.Token);
        var unknown = store.Snapshot.Jobs.Single(j => j.Work.WorkReference.StartsWith($"v02-stage:{interrupted:N}:"));
        if (unknown.State != ScheduledState.ReconciliationRequired || unknown.DispatchId is null ||
            !store.Snapshot.Reservations.Any(r => r.JobId == unknown.Work.Id && r.Held > 0) ||
            store.Snapshot.Jobs.Single(j => j.Work.Id == interrupted).State != ScheduledState.Cancelled)
            throw new Exception("In-flight cancellation lost its outstanding exposure or parent fence.");
    }

    private static void ReviewParsing()
    {
        var diff = "fixture edit"u8.ToArray();
        var evidence = new ReviewedBuild(EngineeringCandidate.Capture(Guid.NewGuid(), "task-revision",
            ImmutableDictionary<string, string>.Empty.Add("fixture", new string('a', 40)), [PathName],
            diff, [new("source-sha256", 0)], []), diff);
        var policy = new string('B', 64);
        var finding = new JsonObject { ["severity"] = "error", ["path"] = PathName,
            ["finding"] = "Upper endpoint included", ["requestedChange"] = "Exclude the upper endpoint" };
        var accepted = new JsonObject { ["version"] = 2, ["policy"] = policy, ["diff"] = evidence.Candidate.DiffDigest,
            ["report"] = evidence.ReportDigest, ["disposition"] = "accept", ["findings"] = new JsonArray() };
        if (Parse(accepted.ToJsonString()) is not { Disposition: "accept", Findings.Count: 0 })
            throw new Exception("A valid exact review was lost.");
        foreach (var disposition in new[] { "revise", "reject" })
        {
            var reply = (JsonObject)accepted.DeepClone();
            reply["disposition"] = disposition;
            Deny(reply.ToJsonString());
            reply["findings"] = new JsonArray(finding.DeepClone());
            var decision = Parse(reply.ToJsonString());
            var expected = new SourceReviewFinding("error", PathName, "Upper endpoint included", "Exclude the upper endpoint");
            if (decision?.Disposition != disposition || !decision.Findings.SequenceEqual([expected]))
                throw new Exception("Required review finding was lost.");
        }

        foreach (var (name, value) in new[] { ("diff", new string('F', 64)), ("report", new string('F', 64)),
            ("policy", new string('F', 64)), ("disposition", "publish"), ("reviewer", "self"),
            ("verificationCommand", "unused"), ("publicationApproval", "granted") })
        {
            var invalid = (JsonObject)accepted.DeepClone();
            invalid[name] = value;
            Deny(invalid.ToJsonString());
        }

        var withFinding = (JsonObject)accepted.DeepClone();
        withFinding["findings"] = new JsonArray(finding.DeepClone());
        Deny(withFinding.ToJsonString()); // An error cannot accompany acceptance.
        withFinding["disposition"] = "revise";
        foreach (var (name, value) in new[] { ("path", "src/other.py"), ("severity", "fatal"),
            ("finding", "invalid\nmultiline"), ("requestedChange", ""), ("spendingLimit", "unlimited") })
        {
            var invalid = (JsonObject)withFinding.DeepClone();
            invalid["findings"]![0]![name] = value;
            Deny(invalid.ToJsonString());
        }
        var wire = withFinding.ToJsonString();
        Deny(wire.Replace("\"version\":2", "\"version\":2,\"version\":2", StringComparison.Ordinal));
        Deny(wire.Replace("\"severity\":\"error\"", "\"severity\":\"warning\",\"severity\":\"error\"", StringComparison.Ordinal));
        Deny(wire + " trailing");
        Deny("[]");
        SourceProposalReview? Parse(string json) => SourceProposalReview.Parse(json, policy, evidence);
        void Deny(string json)
        {
            if (Parse(json) is not null) throw new Exception("Invalid structured review accepted.");
        }
    }

    internal sealed class ScriptedRevision(ProviderCapabilities capabilities, IExecutionProvider recipient, string expected)
        : IProviderCapabilitySource, IExecutionProvider, IProviderHealthCheck
    {
        public ProviderCapabilities Capabilities => capabilities;
        public int Calls { get; private set; }
        public TaskCompletionSource? BlockNext { get; set; }
        public Task<ProviderHealth> CheckHealthAsync(CancellationToken token) => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
        public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token)
        {
            if (BlockNext is { } waiting)
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            var payload = JsonNode.Parse(request.Prompt)!.AsObject();
            var result = await recipient.ExecuteAsync(request, token);
            Calls++;
            if (Calls == 1)
            {
                var first = JsonNode.Parse(result.FinalResponse!)!;
                first["edits"]![0]!["utf8"] = expected.Replace("value < upper", "value <= upper", StringComparison.Ordinal);
                var output = first.ToJsonString();
                return result with { FinalResponse = output, Usage = result.Usage! with { OutputTokens = Encoding.UTF8.GetByteCount(output) } };
            }
            if (Calls is 2 or 4 && (payload["checks"]![0]!["outcome"]!.GetValue<string>() != (Calls == 2 ? "Failed" : "Passed") ||
                payload.ContainsKey("previousEdits") || payload["report"]!.GetValue<string>().Length != 64))
                throw new Exception("Review must receive independent evidence for the exact candidate.");
            if (Calls == 3 && payload["review"]?["disposition"]?.GetValue<string>() != "revise")
                throw new Exception("Author did not receive the prior bounded findings.");
            return result;
        }
    }
}
