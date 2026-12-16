using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) ||
    RuntimeInformation.ProcessArchitecture is not (Architecture.Arm64 or Architecture.X64))
{
    Console.Error.WriteLine("The exact review custody fixture requires macOS or Linux on ARM64 or x64.");
    return 2;
}
await Cases.RunAsync();
return 0;

[UnsupportedOSPlatform("windows")]
static class Cases
{
    private const string PathReviewed = "src/example.txt";
    private const string Before = "candidate preimage";
    private const string After = "reviewed replacement";
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private static readonly DateTimeOffset At = new(2026, 12, 13, 14, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken Token = CancellationToken.None;

    internal static async Task RunAsync()
    {
        var cases = new (string Description, Func<Fixture, Task> Check)[]
        {
            ("private stage requires the exact successful terminal settlement before accepted review", TerminalCustodyAsync),
            ("identical diff bytes in distinct runs do not transfer accepted review authority", RunBindingAsync),
            ("tampered candidate metadata does not return accepted evidence or allow overwrite", CandidateTamperAsync),
            ("tampered diff is never returned even with exact authorized candidate metadata", DiffTamperAsync),
            ("concurrent exact stage retries retain a single immutable evidence address", ConcurrentStageAsync),
        };
        foreach (var (description, check) in cases)
        {
            using var fixture = new Fixture();
            await check(fixture);
            Console.WriteLine("PASS " + description);
        }
        ReviewPresentation();
        Console.WriteLine($"V02 accepted review custody: {cases.Length + 1} passed, 0 failed, 0 skipped.");
    }

    private static async Task TerminalCustodyAsync(Fixture f)
    {
        var build = Build(Guid.NewGuid());
        var run = build.Candidate.Run;
        var reference = await f.Open().StageReviewAsync(build, Token);
        var fresh = f.Open();
        Need(await fresh.ReadAcceptedAsync(SchedulingSnapshot.Empty, run, Token) is null,
            "Private artifact staging alone exposed accepted review.");
        foreach (var state in new[] { ScheduledState.Dispatching, ScheduledState.ReconciliationRequired, ScheduledState.Cancelled })
            Need(await fresh.ReadAcceptedAsync(Reported(run, reference, state), run, Token) is null,
                "Wrong lifecycle admitted accepted review.");
        Need(await fresh.ReadAcceptedAsync(Reported(run, reference, terminal: false), run, Token) is null &&
            await fresh.ReadAcceptedAsync(Reported(run, "v02-verification-failed:" + reference.Split(':')[1]), run, Token) is null,
            "Nonterminal or failed verification admitted accepted review.");

        var accepted = await fresh.ReadAcceptedAsync(Reported(run, reference), run, Token);
        Need(accepted is not null && accepted.RequiredChecksPassed(["independent-check"]) &&
            accepted.AuthorDispatch == build.Candidate.AuthorDispatch && accepted.ReviewDispatch == build.Candidate.ReviewDispatch &&
            accepted.AuthorDispatch != accepted.ReviewDispatch && accepted.TaskRevision == build.Candidate.TaskRevision,
            "Exact terminal evidence failed to preserve independent review identities.");
        var review = await fresh.ReadReviewAsync(accepted!, Token);
        Need(review is not null && review.ReadChanges() is
            [{ Path: PathReviewed, Before.Content: Before, After.Content: After }] && review.ReportDigest == build.ReportDigest,
            "The verified candidate did not expose the exact bound change and report.");
    }

    private static async Task RunBindingAsync(Fixture f)
    {
        var first = Build(Guid.NewGuid());
        var second = Build(Guid.NewGuid());
        Need(first.Candidate.DiffDigest == second.Candidate.DiffDigest, "Fixture did not stage identical change bytes.");
        var store = f.Open();
        var firstReference = await store.StageReviewAsync(first, Token);
        var secondReference = await store.StageReviewAsync(second, Token);
        Need(firstReference != secondReference, "Candidate evidence identity did not include distinct run lineage.");
        var firstRun = first.Candidate.Run;
        var secondRun = second.Candidate.Run;
        Need(await store.ReadAcceptedAsync(Reported(secondRun, firstReference), secondRun, Token) is null &&
            await store.ReadAcceptedAsync(Reported(firstRun, secondReference), firstRun, Token) is null,
            "An independently accepted candidate reference transferred across runs.");
        Need((await store.ReadAcceptedAsync(Reported(firstRun, firstReference), firstRun, Token))?.Run == firstRun &&
            (await store.ReadAcceptedAsync(Reported(secondRun, secondReference), secondRun, Token))?.Run == secondRun,
            "Cross-run refusals disrupted either exact accepted review.");
    }

    private static async Task CandidateTamperAsync(Fixture f)
    {
        var build = Build(Guid.NewGuid());
        var run = build.Candidate.Run;
        var store = f.Open();
        var reference = await store.StageReviewAsync(build, Token);
        var path = f.Metadata(reference);
        var original = File.ReadAllText(path);
        var substituted = original.Replace("exact-task-revision", "fake-task-revision!", StringComparison.Ordinal);
        Need(substituted != original && substituted.Length == original.Length, "Expected valid same-length metadata substitution.");
        File.WriteAllText(path, substituted);
        Need(await f.Open().ReadAcceptedAsync(Reported(run, reference), run, Token) is null,
            "Changed metadata was returned under the previous candidate digest.");
        await RejectImmutableRewriteAsync(f.Open(), build);
        Need(File.ReadAllText(path) == substituted, "A staging retry rewrote a conflicting immutable metadata artifact.");
    }

    private static async Task DiffTamperAsync(Fixture f)
    {
        var build = Build(Guid.NewGuid());
        var run = build.Candidate.Run;
        var store = f.Open();
        var reference = await store.StageReviewAsync(build, Token);
        var diff = f.Diff(build.Candidate);
        var changed = File.ReadAllBytes(diff);
        changed[^1] ^= 1;
        File.WriteAllBytes(diff, changed);
        var authorizedMetadata = await f.Open().ReadAcceptedAsync(Reported(run, reference), run, Token);
        Need(authorizedMetadata is not null && authorizedMetadata.Run == run &&
            await f.Open().ReadReviewAsync(authorizedMetadata, Token) is null,
            "A different diff was returned under the exact accepted metadata.");
        await RejectImmutableRewriteAsync(f.Open(), build);
        Need(File.ReadAllBytes(diff).SequenceEqual(changed), "A staging retry rewrote a conflicting immutable diff.");
    }

    private static async Task ConcurrentStageAsync(Fixture f)
    {
        var build = Build(Guid.NewGuid());
        var one = f.Open();
        var two = f.Open();
        var references = await Task.WhenAll(one.StageReviewAsync(build, Token), two.StageReviewAsync(build, Token));
        Need(references.Distinct(StringComparer.Ordinal).Count() == 1, "Exact simultaneous staging used multiple review addresses.");
        var installed = await f.Open().ReadAcceptedAsync(Reported(build.Candidate.Run, references[0]), build.Candidate.Run, Token);
        Need(installed is not null && f.Search("*.json").Length == 1 && f.Search("*.diff").Length == 1 &&
            f.StagingClean() && (await f.Open().ReadReviewAsync(installed, Token))?.ReportDigest == build.ReportDigest,
            "Concurrent stage left a duplicate, orphaned custody entry or changed report.");
    }

    private static async Task RejectImmutableRewriteAsync(FileEngineeringCandidateStore store, ReviewedBuild build)
    {
        try { await store.StageReviewAsync(build, Token); }
        catch (InvalidDataException error) when (error.Message == "Conflicting immutable candidate artifact.") { return; }
        throw new InvalidOperationException("Conflicting candidate evidence did not fail closed.");
    }

    private static void ReviewPresentation()
    {
        const string ordinary = "ordinary UTF-8: café";
        const string directional = "before\u202Eafter\u2069";
        var safe = Build(Guid.NewGuid(), ordinary);
        var unsafeText = Build(Guid.NewGuid(), directional + @"\u202E");
        Need(safe.ReadDisplayChanges() is [{ After: { Encoding: "utf-8", Content: ordinary } }],
            "Ordinary international text should remain readable.");
        Need(unsafeText.ReadDisplayChanges() is [{ After: { Encoding: "utf-8-escaped", Content: var encoded } }] &&
            encoded == @"before\u202Eafter\u2069\\u202E" &&
            unsafeText.ReadChanges() is [{ After: { Encoding: "utf-8", Content: var raw } }] &&
            raw == directional + @"\u202E" && unsafeText.HasBoundDiff(), "Directional review text must be presented losslessly without rendering the control characters.");
        Console.WriteLine("PASS exact review content encodes unsafe directional text without changing the candidate digest");
    }

    private static ReviewedBuild Build(Guid run, string after = After)
    {
        var baseline = ImmutableDictionary<string, ImmutableArray<byte>>.Empty
            .Add(PathReviewed, [.. Encoding.UTF8.GetBytes(Before)]);
        var (paths, diff) = EngineeringBuild.EncodeDiff(baseline, baseline.SetItem(PathReviewed, [.. Encoding.UTF8.GetBytes(after)]));
        var candidate = EngineeringCandidate.Capture(run, "exact-task-revision",
            ImmutableDictionary<string, string>.Empty.Add("fixture-repository", "source-baseline"), paths,
            diff.Span, [new("independent-check", 0)], []) with { AuthorDispatch = Guid.NewGuid(), ReviewDispatch = Guid.NewGuid() };
        return new(candidate, diff);
    }

    private static SchedulingSnapshot Reported(Guid run, string reference, ScheduledState state = ScheduledState.Completed,
        bool terminal = true) => SchedulingSnapshot.Empty with
    {
        Jobs = [new(new(run, "fixture", "task", null, "review", "exact-task-revision", ExecutionFunding.Local, [], At),
            state, At, null, 1, 1, TerminalConfirmed: terminal)],
        Settlements = [new(new(Guid.NewGuid(), run, terminal, [], reference), At)]
    };

    private static void Need(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class Fixture : IDisposable
    {
        private string Directory { get; } = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp",
            $"confluxor-v02-review-custody-{Guid.NewGuid():N}");

        internal Fixture() => System.IO.Directory.CreateDirectory(Directory, PrivateDirectory);
        internal FileEngineeringCandidateStore Open() => new(Directory);
        internal string Metadata(string reference) => Path.Combine(Directory, reference.Split(':')[1] + ".json");
        internal string Diff(EngineeringCandidate candidate) =>
            Path.Combine(Directory, $"{candidate.Run:N}-{candidate.DiffDigest}.diff");
        internal string[] Search(string pattern) => System.IO.Directory.GetFileSystemEntries(Directory, pattern);
        internal bool StagingClean() => System.IO.Directory
            .GetFileSystemEntries(Path.Combine(Directory, "git-scratch-v1"))
            .Select(Path.GetFileName).SequenceEqual([".lock"]);
        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
