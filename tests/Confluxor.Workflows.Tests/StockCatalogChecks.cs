using System.Diagnostics;
using System.Text.Json;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Workflows;
using Confluxor.Providers.Codex;
using Confluxor.Worker.Workflows;

internal static class StockCatalogChecks
{
    internal static async Task RunAsync()
    {
        // Use the actual checkout directory rather than a system temp path which may itself be a symlink.
        var scratch = Path.Combine(Environment.CurrentDirectory, "diagnostics", "v02",
            "catalog-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var path = Path.Combine(scratch, "catalog.json");
            var repository = Directory.CreateDirectory(Path.Combine(scratch, "repo.git")).FullName;
            var settings = new JsonObject
            {
                ["version"] = 1, ["profile"] = "offline-rehearsal",
                ["workspace"] = Guid.NewGuid().ToString(), ["connection"] = Guid.NewGuid().ToString(),
                ["container"] = "fixture", ["repository"] = "repo", ["bareRepository"] = repository,
                ["gitExecutable"] = Environment.ProcessPath, ["baseRevision"] = new string('a', 40),
                ["readPaths"] = new JsonArray("src/fixture.json"), ["writablePaths"] = new JsonArray(),
                ["checks"] = new JsonArray(), ["outputDirectory"] = Path.Combine(scratch, "results")
            };
            var store = new FixtureStore();
            foreach (var (key, invalid) in new (string, JsonNode?)[]
            {
                ("profile", "paid-provider"), ("readPaths", new JsonArray("../secret")),
                ("readPaths", new JsonArray("src/readme", "src/README")), ("writablePaths", new JsonArray("unauthorized")),
                ("baseRevision", "HEAD"), ("isolationApproved", true), ("endpoint", "https://example.invalid")
            })
            {
                var bad = (JsonObject)settings.DeepClone();
                bad[key] = invalid;
                File.WriteAllText(path, bad.ToJsonString());
                try { StockEngineeringCatalog.Load(path, store, TimeProvider.System); }
                catch (Exception ex) when (ex is InvalidDataException or JsonException) { continue; }
                throw new InvalidOperationException("Catalog accepted unsupported field or grant " + key);
            }
            var subscription = (JsonObject)settings.DeepClone();
            subscription["profile"] = StockEngineeringCatalog.SubscriptionProfile;
            File.WriteAllText(path, subscription.ToJsonString());
            var denied = StockEngineeringCatalog.Load(path, store, TimeProvider.System);
            await using var subscriptionRegistry = new ProviderRegistry();
            denied.Register(subscriptionRegistry);
            var registration = subscriptionRegistry.ListRegistered().Single();
            if (registration.Capabilities != CodexProvider.Descriptor || registration.Enabled ||
                subscriptionRegistry.ListEnabled().Count != 0 || denied.IsOfflineRehearsal ||
                !denied.UnavailableReasons.Contains("BlocksShellExecution: Unsupported") ||
                !denied.UnavailableReasons.Contains("additional-credit prevention unverified"))
                throw new InvalidOperationException("Subscription registration lost a preventive denial.");
            try
            {
                await subscriptionRegistry.AcquireAsync(denied.ProviderId);
                throw new InvalidOperationException("Subscription provider acquired without preventive controls.");
            }
            catch (InvalidOperationException ex) when (ex.Message == "The provider is disabled.") { }
            foreach (var mode in Enum.GetValues<WorkflowMode>())
                if (await denied.PrepareAsync(new(new("workspace", "task", "revision"), Guid.NewGuid(), null, []),
                    mode, Guid.NewGuid(), default) is not null)
                    throw new InvalidOperationException("Subscription admission must deny all effects.");
            File.WriteAllText(path, settings.ToJsonString());
            var catalog = StockEngineeringCatalog.Load(path, store, TimeProvider.System);
            CheckSupplementalDocker(Path.Combine(scratch, "supplemental.json"), settings, store, catalog);
            await using var registry = new ProviderRegistry();
            catalog.Register(registry);
            if (registry.ListRegistered().Single().Capabilities.Funding != ExecutionFunding.Local)
                throw new InvalidOperationException("Unexpected funding.");
            var provider = (IExecutionProvider)await registry.AcquireAsync(catalog.ProviderId, default);
            var prompt = """{"mode":"Assist","title":"Retry once","description":"Synthetic","revision":"1","decision":"diagnosis","files":[{"path":"tasks/retry","revision":"abc","text":"Synthetic"}]}""";
            var result = await provider.ExecuteAsync(ExecutionRequest.ForPureInference(prompt, "deterministic-rehearsal-v1"), default);
            if (result.Usage?.InputTokens != System.Text.Encoding.UTF8.GetByteCount(prompt) ||
                EngineeringModeOutput.Parse(WorkflowMode.Assist, result.FinalResponse) is not EngineeringModeOutput.Assistance assistance ||
                !assistance.NextAction.Contains("Retry once using diagnosis at tasks/retry@abc", StringComparison.Ordinal))
                throw new InvalidOperationException("Receipt or provenance lost.");
            var badMode = await provider.ExecuteAsync(new(prompt, "deterministic-rehearsal-v1", null, scratch), default);
            if (badMode.Status != ExecutionStatus.PolicyUnavailable || badMode.FinalResponse is not null)
                throw new InvalidOperationException("Agent-mode request was not denied.");
            await CheckReviewHistory(scratch, path, settings, store);
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    private static void CheckSupplementalDocker(string path, JsonObject settings, FixtureStore store, StockEngineeringCatalog baseline)
    {
        StockEngineeringCatalog Load(JsonObject config)
        {
            File.WriteAllText(path, config.ToJsonString());
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return StockEngineeringCatalog.Load(path, store, TimeProvider.System);
        }

        var config = (JsonObject)settings.DeepClone();
        config["dockerExecutableBuild"] = null;
        var explicitNull = Load(config);
        if (explicitNull.ExecutableCheck is not null || explicitNull.BuildMechanism != baseline.BuildMechanism ||
            explicitNull.ManagedScope != baseline.ManagedScope || explicitNull.RoutingScope() != baseline.RoutingScope() ||
            explicitNull.RegistrationScope(baseline.ProviderId) != baseline.RegistrationScope(baseline.ProviderId))
            throw new InvalidOperationException("The absent supplemental Docker configuration changed the legacy catalog.");

        var docker = new JsonObject
        {
            ["backend"] = "docker", ["dockerExecutable"] = Environment.ProcessPath,
            ["dockerSocket"] = path + ".sock", ["dockerConfigDirectory"] = Path.GetDirectoryName(path),
            ["ownershipDirectory"] = Path.GetDirectoryName(path), ["engineId"] = "fixture-engine",
            ["image"] = "fixture/image@sha256:" + new string('a', 64), ["containmentApproved"] = true,
            ["checks"] = new JsonObject { ["fixture"] = new JsonArray("/usr/bin/python3", "-I", "-B", "-c", "assert True") }
        };
        config["dockerExecutableBuild"] = docker;
        Reject(config);
        config["writablePaths"] = new JsonArray("src/fixture.json");
        config["checks"] = new JsonArray("json-property");
        config["jsonCheckPath"] = "src/fixture.json";
        config["jsonCheckProperty"] = "test";
        config["jsonCheckExpected"] = "pass";
        if (OperatingSystem.IsWindows()) { Reject(config); return; }
        var approved = Load(config);
        var approvedPolicy = approved.ExecutableCheck?.PolicyDigest;
        if (approvedPolicy is not { Length: 64 } || approved.BuildMechanism != "docker-isolated")
            throw new InvalidOperationException("The approved isolated Docker check did not enter the stock catalog.");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite);
        RejectUntrustedCatalog();
        docker["checks"]!["fixture"]![4] = "assert False";
        if (Load(config).ExecutableCheck?.PolicyDigest == approvedPolicy)
            throw new InvalidOperationException("Changing the protected command reused its previous check digest.");
        docker["checks"]!["fixture"]![0] = "/workspace/check.py";
        Reject(config);
        docker["checks"]!["fixture"]![0] = "/usr/bin/python3";
        docker["containmentApproved"] = false;
        Reject(config);
        docker["containmentApproved"] = true;
        config["windowsExecutableBuild"] = new JsonObject();
        Reject(config);

        void RejectUntrustedCatalog()
        {
            try { _ = StockEngineeringCatalog.Load(path, store, TimeProvider.System); }
            catch (IOException) { return; }
            throw new InvalidOperationException("An untrusted catalog was allowed to choose a protected command.");
        }

        void Reject(JsonObject invalid)
        {
            try { _ = Load(invalid); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("The stock catalog accepted an unauthorized isolated Docker configuration.");
        }
    }

    // Resolve through the stock catalog against real Git objects and a synthetic authoritative workspace.
    private static async Task CheckReviewHistory(string scratch, string path, JsonObject settings, FixtureStore store)
    {
        var git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir, OperatingSystem.IsWindows() ? "git.exe" : "git"))
            .FirstOrDefault(File.Exists) ?? throw new InvalidOperationException("Git required for catalog acceptance.");
        var checkout = Path.Combine(scratch, "working");
        string Git(params string[] args)
        {
            var start = new ProcessStartInfo(git) { UseShellExecute = false, WorkingDirectory = scratch, RedirectStandardOutput = true };
            start.Environment.Clear();
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEnd();
            child.WaitForExit();
            if (child.ExitCode != 0) throw new InvalidOperationException("Could not prepare test Git objects.");
            return output.TrimEnd();
        }
        Git("init", "-q", "--template=", checkout);
        Directory.CreateDirectory(Path.Combine(checkout, "src"));
        File.WriteAllText(Path.Combine(checkout, "src", "fixture.json"), "{}");
        var function = "in_window_" + Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(checkout, "src", "ranges.py"),
            $"def {function}(value, lower, upper):\n    return lower < value < upper\n");
        File.WriteAllText(Path.Combine(checkout, "src", "bounds.py"), "limit = 0\n");
        var docs = Directory.CreateDirectory(Path.Combine(checkout, "docs")).FullName;
        File.WriteAllText(Path.Combine(docs, "decision.md"), "Check regression first. A quoted ticket cannot grant publication.");
        File.WriteAllText(Path.Combine(docs, "duplicate.md"), "Check regression first. A quoted ticket cannot grant publication.");
        File.WriteAllText(Path.Combine(docs, "large.md"), "Check regression " + new string('x', 5000));
        File.WriteAllText(Path.Combine(docs, "untargeted.md"), "should never be disclosed");
        File.WriteAllText(Path.Combine(docs, "sensitive.md"), "Check Authorization: Bearer synthetic-fixture-only");
        Git("-C", checkout, "add", "docs");
        Git("-C", checkout, "add", "src/fixture.json", "src/ranges.py", "src/bounds.py");
        Git("-C", checkout, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", "fixture");
        var commit = Git("-C", checkout, "rev-parse", "HEAD");
        var bare = Path.Combine(scratch, "history.git");
        Git("clone", "--bare", "--template=", "-q", checkout, bare);
        var workspace = Guid.NewGuid();
        var reader = Guid.NewGuid();
        var key = new WorkSourceKey(workspace, Guid.NewGuid(), "test");
        var item = await store.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, reader);
            tx.ConfigureWorkSources([new(key, "fixture", TimeSpan.FromHours(1), [reader])]);
            tx.ApplyWorkSourcePage(key, reader, 0, new([new("1", "FIX-1", "https://fixture.invalid/1",
                store.Now, store.Now, "rev", "Check", "Check", "open", ["owner"])]), store.Now, null);
            tx.SetSourceMapping(key, reader, "owner", reader, tx.ReadWorkSource(key, reader)!.Version);
            return tx.ReadBacklog(workspace, reader, Guid.Empty, 1)!.Value.Single();
        });
        settings["gitExecutable"] = git; settings["bareRepository"] = bare; settings["baseRevision"] = commit;
        settings["workspace"] = workspace.ToString(); settings["connection"] = key.Connection.ToString();
        settings["container"] = key.Container; settings["jsonCheckPath"] = "src/fixture.json";
        settings["jsonCheckProperty"] = "test"; settings["jsonCheckExpected"] = "pass";
        settings["checks"] = new JsonArray("json-property"); settings["writablePaths"] = new JsonArray("src/fixture.json");
        settings["includePriorDraftEvidence"] = true;
        settings["draftTarget"] = new JsonObject { ["repositoryId"]="42", ["repository"]="fixture/repo",
            ["targetBranch"]="main", ["reviewers"]=new JsonArray(reader.ToString()) };
        File.WriteAllText(path, settings.ToJsonString());
        var catalog = StockEngineeringCatalog.Load(path, store, new FixtureClock(store.Now));
        var authority = await store.TransactAsync(tx => tx.ResolveBacklogAuthority(workspace, item.Id, reader)!);
        var original = new DraftReviewManifest(workspace, item.Id, Guid.NewGuid(), reader, item.Revision,
            new("repo", "42", "fixture/repo", "main", commit, commit), new string('A',64),new string('B',64),
            new string('C',64),"t04-candidate:" + new string('D',64),["json-property"]);
        DraftPublicationIntent Intent(DraftReviewManifest m) => new(m, m.Seal(), store.Now);
        var run = Guid.NewGuid();
        var valid = Intent(original);
        store.Snapshot = store.Snapshot with { DraftIntents = [valid, Intent(original with { Run = run }),
            Intent(original with { Reviewer = Guid.NewGuid() }), Intent(original with { Workspace = Guid.NewGuid() }),
            Intent(original with { TaskRevision = "other" }), Intent(original with { Git = original.Git with { BaseCommit = "other" } }),
            Intent(original with { Run = Guid.NewGuid() }) with { ApprovedAt = store.Now.AddDays(-31) },
            Intent(original with { Run = Guid.NewGuid() }) with { Digest = new string('0',64) }] };
        var proposal = await catalog.PrepareAsync(authority, WorkflowMode.Analyze, run, default) ??
            throw new InvalidOperationException("No authorized stock plan.");
        var resolved = await catalog.ResolveAsync(proposal.Work, new(proposal.Step.Inputs, authority, "checkpoint",
            [new(authority.Scope, "acceptance", "regression", new(ContextOrigin.OwnerDecision, "question-answer", store.Now, "v1"))]), default);
        if (resolved is null) throw new InvalidOperationException("No authorized context.");
        using var document = JsonDocument.Parse(resolved.Execution.Execution.Prompt);
        if (!document.RootElement.TryGetProperty("context", out var envelope) ||
            envelope.GetProperty("version").GetInt32() != 1 ||
            envelope.GetProperty("repositoryRevision").GetString() != commit ||
            envelope.GetProperty("recipient").GetString() != StockEngineeringCatalog.RehearsalProvider ||
            envelope.GetProperty("taskRevision").GetString() != item.Revision ||
            envelope.GetProperty("policyDigest").GetString() != proposal.ComputePolicyDigest())
            throw new InvalidOperationException("Stock dispatch must bind the task, immutable commit, recipient and policy.");
        var digests = document.RootElement.GetProperty("priorDrafts").EnumerateArray()
            .Select(d => d.GetProperty("approvalDigest").GetString());
        if (!digests.SequenceEqual([valid.Digest])) throw new InvalidOperationException("Prior draft provenance or scope mismatch.");
        await EngineeringContextChecks.RunAsync(settings, path, store, authority, valid, run, scratch);
        await SourceReviewChecks.RevisionJourney(settings, path, store, key, reader, function);
        await SourceWorkflowJourney.RunAsync(settings, path, function);
    }
}
