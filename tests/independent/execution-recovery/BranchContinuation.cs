using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static class BranchContinuation
{
    private static readonly string Basis = new('b', 40);
    private static readonly string Head = new('c', 40);

    internal static async Task RunAsync()
    {
        var workspace = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var target = new LocalGitReviewTarget(workspace, "source", "42", "example/project", "main", "/unused", [reviewer]);
        var manifest = new DraftReviewManifest(workspace, Guid.NewGuid(), Guid.NewGuid(), reviewer, "v1",
            new("source", "42", "example/project", "main", Basis, Head),
            new('d', 64), new('e', 64), new('f', 64), "candidate", ["regression"]);
        var intent = new DraftPublicationIntent(manifest, manifest.Seal(), DateTimeOffset.UtcNow);
        var branch = "orchestrix/draft/" + intent.Digest.ToLowerInvariant();

        using (var remote = new Remote(intent, branch) { LoseBranchResponse = true })
        using (var publisher = Create(remote))
        {
            var ledger = new Ledger();
            Check((await Publish(publisher, ledger)).State == DraftPublishState.Retry && remote.Branches == 1 &&
                remote.Drafts == 0, "branch acknowledgement lost");
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Publish(publisher, ledger))));
            Check(results.Any(result => result.State == DraftPublishState.Published) && remote.Branches == 1 &&
                remote.Drafts == 1 && ledger.Stages.ContainsKey(DraftContinuationStage.DraftIntent), "one concurrent continuation");
        }

        using (var remote = new Remote(intent, branch) { Branch = Head, LoseDraftResponse = true, HideDraft = true })
        using (var publisher = Create(remote))
        {
            var ledger = new Ledger(DraftContinuationStage.BranchIntent, DraftContinuationStage.BranchAcknowledged);
            Check((await Publish(publisher, ledger)).State == DraftPublishState.Retry &&
                (await Publish(publisher, ledger)).State == DraftPublishState.Retry &&
                remote.Branches == 0 && remote.Drafts == 1, "uncertain draft and negative lookup forbid another post");
            remote.HideDraft = false;
            Check((await Publish(publisher, ledger)).State == DraftPublishState.Published && remote.Drafts == 1,
                "exact draft reconciles after restart");
        }

        using (var remote = new Remote(intent, branch) { Branch = new('a', 40) })
        using (var publisher = Create(remote))
        {
            var ledger = new Ledger(DraftContinuationStage.BranchIntent);
            Check((await Publish(publisher, ledger)).State == DraftPublishState.Conflict && remote.Drafts == 0,
                "wrong branch commit");
        }

        using (var remote = new Remote(intent, branch) { Branch = Head })
        using (var publisher = Create(remote))
        {
            var ledger = new Ledger(DraftContinuationStage.BranchIntent) { WithdrawAtDraft = true };
            Check((await Publish(publisher, ledger)).State == DraftPublishState.Retry && remote.Drafts == 0,
                "late withdrawal");
            ledger = new Ledger(DraftContinuationStage.BranchIntent) { LoseDraftIntentAck = true };
            Check((await Publish(publisher, ledger)).State == DraftPublishState.Retry &&
                (await Publish(publisher, ledger)).State == DraftPublishState.Retry && remote.Drafts == 0,
                "lost durable draft-intent acknowledgement fences continuation");
        }

        using (var remote = new Remote(intent, branch) { Branch = Head })
        using (var publisher = Create(remote))
        {
            var legacy = new Ledger { LegacyClaim = true };
            Check((await Publish(publisher, legacy)).State == DraftPublishState.Retry && remote.Drafts == 0,
                "legacy claim and matching branch retain uncertainty");
        }
        Console.WriteLine("8 passed, 0 failed, 0 skipped.");

        GitHubDraftPublisher Create(Remote remote) => new([new(target, _ => Task.FromResult<string?>("synthetic")) { BranchContinuationApproved = true }], remote, remote);

        Task<DraftPublishResult> Publish(GitHubDraftPublisher publisher, Ledger ledger) =>
            publisher.ContinueAsync(intent, ledger.LegacyClaim || ledger.Stages.ContainsKey(DraftContinuationStage.BranchIntent),
                ledger.Stages.Keys.ToHashSet(), _ => Task.FromResult(ledger.Authorized),
                _ => Task.FromResult(ledger.Stages.TryAdd(DraftContinuationStage.BranchIntent, 0)), ledger.Advance, default);
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
    }

    private sealed class Ledger(params DraftContinuationStage[] stages)
    {
        internal bool Authorized { get; private set; } = true;
        internal bool LegacyClaim { get; init; }
        internal bool WithdrawAtDraft { get; init; }
        internal bool LoseDraftIntentAck { get; init; }
        internal readonly ConcurrentDictionary<DraftContinuationStage, byte> Stages = new(
            stages.Select(stage => KeyValuePair.Create(stage, (byte)0)));

        internal Task<bool> Advance(DraftContinuationStage stage, CancellationToken token)
        {
            if (stage != DraftContinuationStage.DraftIntent)
            {
                Stages.TryAdd(stage, 0);
                return Task.FromResult(true);
            }
            if (WithdrawAtDraft) Authorized = false;
            return Task.FromResult(Authorized && Stages.TryAdd(stage, 0) && !LoseDraftIntentAck);
        }
    }

    private sealed class Remote(DraftPublicationIntent intent, string branch) : HttpMessageHandler, ICreateDraftBranch
    {
        internal string? Branch { get; set; }
        internal int Branches;
        internal int Drafts;
        internal bool LoseBranchResponse { get; init; }
        internal bool LoseDraftResponse { get; init; }
        internal bool HideDraft { get; set; }

        public Task CreateAsync(LocalGitReviewTarget target, string commit, string name, string credential, CancellationToken token)
        {
            if (Interlocked.Increment(ref Branches) != 1 || name != branch || commit != Head)
                throw new InvalidOperationException("Unexpected branch mutation.");
            Branch = commit;
            return LoseBranchResponse ? Task.FromException(new IOException("Synthetic branch response loss.")) : Task.CompletedTask;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            const string root = "/repos/example/project";
            if (path == root) return Json(new { id = 42, full_name = "example/project" });
            if (path == root + "/git/ref/heads/main") return Ref("main", Basis);
            if (Uri.UnescapeDataString(path) == root + "/git/ref/heads/" + branch)
                return Branch is { } commit ? Ref(branch, commit) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (path != root + "/pulls") throw new InvalidOperationException("Unexpected fixture route.");
            var pull = new
            {
                id = 123, number = 2, state = "open", draft = true,
                body = "<!-- orchestrix-draft:" + intent.Digest + " -->",
                head = new { repo = new { id = 42 }, @ref = branch, sha = Head },
                @base = new { repo = new { id = 42 }, @ref = "main", sha = Basis }
            };
            if (request.Method == HttpMethod.Get) return Json(Drafts > 0 && !HideDraft ? new[] { pull } : []);
            if (request.Method != HttpMethod.Post || Interlocked.Increment(ref Drafts) != 1)
                throw new InvalidOperationException("Unexpected draft mutation.");
            return LoseDraftResponse ? Task.FromException<HttpResponseMessage>(new IOException("Synthetic lost draft acknowledgement.")) :
                Json(pull, HttpStatusCode.Created);
        }

        private static Task<HttpResponseMessage> Ref(string name, string commit) =>
            Json(new { @ref = "refs/heads/" + name, @object = new { type = "commit", sha = commit } });

        private static Task<HttpResponseMessage> Json<T>(T value, HttpStatusCode state = HttpStatusCode.OK) =>
            Task.FromResult(new HttpResponseMessage(state) { Content = new StringContent(JsonSerializer.Serialize(value)) });
    }
}
