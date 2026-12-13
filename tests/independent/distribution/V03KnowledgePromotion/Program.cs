using Confluxor.Context.LocalFiles;
using Confluxor.Core.Context;

var scope = new ContextScope("project", "repository", "pinned-revision", "task");
var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
var clock = new FixedClock(now);
var first = new KnowledgeCandidate(scope, Guid.NewGuid(), now.AddMinutes(-3), "approved knowledge A");
var second = first with { Summary = "approved knowledge B" };
var receipt = new KnowledgeReview("verified-receipt", "reviewed-receipt", now.AddMinutes(-2), now.AddMinutes(-1));
var query = new ContextQuery("knowledge", [], TimeSpan.FromHours(1), 5, 256, 256);
var authority = new ReviewGate(2, receipt);
var context = MakeContext(authority);

var candidates = new[] { first, second };
var pending = candidates.Select(candidate => context.PromoteAsync(candidate).AsTask()).ToArray();
await authority.Arrived.WaitAsync(TimeSpan.FromSeconds(5));
authority.Release();
var outcomes = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5));
Require(outcomes.Count(result => result == KnowledgePromotion.Applied) == 1 &&
    outcomes.Count(result => result == KnowledgePromotion.Conflict) == 1,
    "Simultaneous conflicting reviews must not replace the winning execution record.");
var winner = candidates[Array.IndexOf(outcomes, KnowledgePromotion.Applied)];
var result = await context.RetrieveAsync(query);
Require(result.Excerpts is [{ } entry] && entry.ReferenceText == winner.Summary &&
    entry.Provenance.SourceId == winner.ExecutionId.ToString("N") && entry.Provenance.Review == receipt,
    "Only the winning immutable bytes and their exact receipt may be returned.");
Console.WriteLine("PASS simultaneous competing promotions commit exactly one immutable result");

var replayAuthority = new ReviewGate(2, receipt);
var replayContext = MakeContext(replayAuthority);
var replay = Enumerable.Range(0, 2).Select(_ => replayContext.PromoteAsync(first).AsTask()).ToArray();
await replayAuthority.Arrived.WaitAsync(TimeSpan.FromSeconds(5));
replayAuthority.Release();
var replayOutcomes = await Task.WhenAll(replay).WaitAsync(TimeSpan.FromSeconds(5));
Require(replayOutcomes.Count(result => result == KnowledgePromotion.Applied) == 1 &&
    replayOutcomes.Count(result => result == KnowledgePromotion.AlreadyApplied) == 1 &&
    (await replayContext.RetrieveAsync(query)).Excerpts.Length == 1,
    "Simultaneous exact replay must keep one durable logical result.");
Console.WriteLine("PASS simultaneous exact promotion replay is idempotent");

var cancelAuthority = new ReviewGate(1, receipt);
var cancelContext = MakeContext(cancelAuthority);
using var cancellation = new CancellationTokenSource();
var cancelled = cancelContext.PromoteAsync(first, cancellation.Token).AsTask();
await cancelAuthority.Arrived.WaitAsync(TimeSpan.FromSeconds(5));
cancellation.Cancel();
cancelAuthority.Release();
var interrupted = false;
try { await cancelled.WaitAsync(TimeSpan.FromSeconds(5)); }
catch (OperationCanceledException) { interrupted = true; }
Require(interrupted && (await cancelContext.RetrieveAsync(query)).Excerpts.IsEmpty,
    "Cancellation before authority returns must leave no readable promoted text.");
Console.WriteLine("PASS cancellation before review handoff leaves no promoted context");
Console.WriteLine("V03 knowledge promotion: 3 passed, 0 failed, 0 skipped.");

LocalContext MakeContext(IKnowledgeReviewAuthority approval) =>
    new(scope, (_, _) => throw new InvalidOperationException("Reviewed history must not touch the repository."), approval, clock);

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class ReviewGate(int expected, KnowledgeReview receipt) : IKnowledgeReviewAuthority
{
    private readonly TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int readers;

    internal Task Arrived => arrived.Task;
    internal void Release() => release.SetResult();

    public async ValueTask<KnowledgeReview?> FindApprovalAsync(KnowledgeCandidate candidate, CancellationToken cancellationToken)
    {
        // Model an approval source that returns a result after the caller's cancellation.
        if (Interlocked.Increment(ref readers) == expected) arrived.SetResult();
        await release.Task;
        return receipt;
    }
}

sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
