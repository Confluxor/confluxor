using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

internal static class BuildDraftLifecycleChecks
{
    private static readonly string BaseCommit = new('a', 40);
    private static readonly string AdvancedCommit = new('d', 40);

    internal static async Task RunAsync()
    {
        foreach (var driftAfterPush in new[] { false, true })
        {
            var workspace = Guid.NewGuid();
            var actor = Guid.NewGuid();
            var git = new GitReviewBinding("fixture", "42", "fixture/repository", "main", BaseCommit, new('b', 40))
                { CandidateTree = new('c', 40) };
            var manifest = new DraftReviewManifest(workspace, Guid.NewGuid(), Guid.NewGuid(), actor, "fixture-v1", git,
                new('1', 64), new('2', 64), new('3', 64), new('4', 64), ["fixture-check"]);
            var intent = new DraftPublicationIntent(manifest, manifest.Seal(), DateTimeOffset.UtcNow)
            {
                ExecutionPolicy = new(1, 300, null, 1024, 64, 128, 1024, 65536, 0, 0, 0,
                    [.. Enumerable.Repeat(new BuildStageLimits(10, 10, 20, 2, 1), Enum.GetValues<BuildStage>().Length)])
            };
            var target = new LocalGitReviewTarget(workspace, git.RepositoryKey, git.RepositoryId,
                git.Repository, git.TargetBranch, Path.GetFullPath("."), ImmutableHashSet.Create(actor));
            var endpoint = new DriftEndpoint(git, driftAfterPush);
            using var publisher = new GitHubDraftPublisher([new(target, _ => Task.FromResult<string?>("synthetic-scm"))], endpoint, endpoint);
            var claims = 0;
            var transitions = new List<DraftContinuationStage>();
            var result = await publisher.ContinueWithEffectChecksAsync(intent, false, new HashSet<DraftContinuationStage>(),
                _ => Task.FromResult(true), _ => Task.FromResult(true),
                _ => { claims++; return Task.FromResult(true); },
                (stage, _) => { transitions.Add(stage); return Task.FromResult(true); }, default);

            var expectedPushes = driftAfterPush ? 1 : 0;
            if (result is not { State: DraftPublishState.Conflict, BuildReason: BuildReasonCode.BaseAdvanced, PullRequest: null } ||
                result.ObservedBaseCommit != AdvancedCommit || endpoint.Pushes != expectedPushes || claims != expectedPushes ||
                endpoint.Posts != 0 || transitions.Contains(DraftContinuationStage.DraftIntent) ||
                driftAfterPush && !transitions.SequenceEqual([DraftContinuationStage.BranchAcknowledged]))
                throw new InvalidOperationException("Base movement did not fence the exact publishing stage.");
        }
        Console.WriteLine("PASS exact base-drift refusal before branch push and before draft creation");
        if (!OperatingSystem.IsWindows()) await CheckArtifactIntegrityAsync();
    }

    private static async Task CheckArtifactIntegrityAsync()
    {
        var directory = Directory.CreateTempSubdirectory("confluxor-draft-evidence-");
        if (OperatingSystem.IsMacOS() && directory.FullName.StartsWith("/var/", StringComparison.Ordinal))
            directory = new DirectoryInfo("/private" + directory.FullName);
        try
        {
            var store = new FileEngineeringCandidateStore(directory.FullName);
            var run = Guid.NewGuid();
            var baseline = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("README.md", [.. "before\n"u8]);
            var job = new EngineeringBuildJob(run, "fixture-v1",
                ImmutableDictionary<string, string>.Empty.Add("fixture", BaseCommit),
                baseline, baseline.SetItem("README.md", [.. "after\n"u8]), ["fixture-check"], TimeSpan.FromSeconds(10));
            var reviewed = await EngineeringBuild.RunVerifiedReviewAsync(new FixtureVerifier(), job, _ => Task.FromResult(true), default)
                ?? throw new InvalidOperationException("The synthetic verified candidate could not be created.");
            var reference = await store.StageReviewAsync(reviewed, default);
            if ((await store.ReadVerifiedReviewAsync(run, reference, default)).Candidate.DiffDigest != reviewed.Candidate.DiffDigest)
                throw new InvalidOperationException("The fixture did not read the exact verified candidate.");
            var diff = Directory.EnumerateFiles(directory.FullName, "*.diff").Single();
            var metadata = Directory.EnumerateFiles(directory.FullName, "*.json").Single();
            var originalDiff = await File.ReadAllBytesAsync(diff);
            await File.WriteAllBytesAsync(diff, new byte[originalDiff.Length]);
            await RequireFailure();
            await File.WriteAllBytesAsync(diff, originalDiff);

            var originalMetadata = await File.ReadAllTextAsync(metadata);
            var changedReport = originalMetadata.Replace("fixture-check", "other-check", StringComparison.Ordinal);
            if (changedReport == originalMetadata)
                throw new InvalidOperationException("The fixture did not alter the recorded verification check.");
            await File.WriteAllTextAsync(metadata, changedReport);
            await RequireFailure();
            await File.WriteAllTextAsync(metadata, originalMetadata);

            var displacedDiff = diff + ".original";
            File.Move(diff, displacedDiff);
            File.CreateSymbolicLink(diff, displacedDiff);
            await RequireFailure();
            File.Delete(diff);
            File.Move(displacedDiff, diff);

            File.Delete(metadata);
            await RequireFailure();
            Console.WriteLine("PASS exact commit preparation refuses a tampered diff or report, a symlinked diff, or a missing verified candidate");

            async Task RequireFailure()
            {
                try { await store.ReadVerifiedReviewAsync(run, reference, default); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("Commit preparation accepted corrupt candidate custody.");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class FixtureVerifier : IEngineeringBuildBackend
    {
        public bool ContainmentApproved => true;
        public bool SupportsChecks(ImmutableHashSet<string> checks) => checks.SetEquals(["fixture-check"]);
        public Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
            Func<CancellationToken, Task<bool>> checkpoint, CancellationToken cancellationToken) =>
            Task.FromResult<ImmutableArray<EngineeringCheckEvidence>>([new("fixture-check", 0)]);
    }

    private sealed class DriftEndpoint(GitReviewBinding git, bool driftAfterPush) : HttpMessageHandler, ICreateDraftBranch
    {
        private string? branch;
        public int Pushes { get; private set; }
        public int Posts { get; private set; }

        public Task CreateAsync(LocalGitReviewTarget target, string candidate, string name, string credential,
            CancellationToken token)
        {
            if (candidate != git.CandidateCommit) throw new InvalidOperationException("Wrong candidate commit.");
            Pushes++;
            branch = name;
            return Task.CompletedTask;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? throw new InvalidOperationException("Missing fixture path.");
            var root = "/repos/" + git.Repository;
            if (request.Method == HttpMethod.Post)
            {
                Posts++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
            }
            if (path == root) return Json(new { id = 42, full_name = git.Repository });
            if (path == root + "/pulls") return Json(Array.Empty<object>());
            var prefix = root + "/git/ref/heads/";
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidOperationException("Unknown fixture path.");
            var name = path[prefix.Length..];
            if (name == git.TargetBranch)
                return Ref(name, !driftAfterPush || Pushes > 0 ? AdvancedCommit : BaseCommit);
            return name == branch ? Ref(name, git.CandidateCommit) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static Task<HttpResponseMessage> Ref(string name, string commit) =>
            Json(new { @ref = "refs/heads/" + name, @object = new { type = "commit", sha = commit } });

        private static Task<HttpResponseMessage> Json<T>(T content) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(content) });
    }
}
