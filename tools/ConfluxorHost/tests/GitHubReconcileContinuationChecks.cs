#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Worker/Confluxor.Worker.csproj

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.WorkSources;

var clock = new FixtureClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
var workspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var key = new WorkSourceKey(workspace, Guid.NewGuid(), "42");
var storage = new FixtureStorage(clock);
await storage.TransactAsync(tx => { tx.BootstrapWorkspace(workspace, admin); return true; }, default);
using var handler = new GitHubFixture(clock.GetUtcNow());
using var client = new HttpClient(handler);
var source = new GitHubIssueSource(client, new AuthenticationHeaderValue("Bearer", "synthetic"),
    clock, "fixture", "private-repo", key.Container);
var backlog = new WorkSourceBacklog(storage, [new(new(key, "fixture", TimeSpan.FromMinutes(30), [admin]), source)], clock);
await backlog.InitializeAsync(default);

int passed = 0;
var initial = await backlog.SyncAsync(key, admin, default, reconcile: true);
var original = await Checkpoint();
var firstTasks = (await storage.ReadAsync(default)).WorkSources.Single().Tasks;
var missing = firstTasks.Single(task => task.Issue.Key == "2");
Check(initial is { Status: SchedulingStatus.Applied, More: false, Unavailable: false } &&
    original.FreshUntil.HasValue && firstTasks.Length == 2, "full GitHub intake records the current issue inventory");

clock.Advance(TimeSpan.FromMinutes(3));
handler.IncrementalHasTwoPages = true;
var updated = await backlog.SyncAsync(key, admin, default);
var progress = await Checkpoint();
Check(updated is { Status: SchedulingStatus.Applied, More: true } &&
    progress is { Cursor: "2", ScanSince: not null }, "incremental intake retains its page and watermark");
Check((await backlog.SyncAsync(key, Guid.NewGuid(), default, reconcile: true)).Status == SchedulingStatus.Denied &&
    handler.Pages.Count == 2, "reconciliation refuses a caller outside the registered workspace");

handler.RateLimitNext = true;
var limited = await backlog.SyncAsync(key, admin, default, reconcile: true);
Check(limited is { Status: SchedulingStatus.Deferred, RetryAt: not null } &&
    (await Checkpoint()).Cursor == "2", "rate-limited reconciliation retains the interrupted incremental page");
clock.Advance(TimeSpan.FromMinutes(2));

var finishedIncremental = await backlog.SyncAsync(key, admin, default, reconcile: true);
var afterIncremental = await Checkpoint();
var afterTasks = (await storage.ReadAsync(default)).WorkSources.Single().Tasks;
Check(finishedIncremental is { Status: SchedulingStatus.Applied, More: true, Unavailable: false },
    "explicit reconciliation reports more work after completing an incremental scan");
Check(afterIncremental.Cursor is null && afterIncremental.FreshUntil == original.FreshUntil &&
    afterTasks.Single(task => task.Id == missing.Id).Issue.Availability == IssueAvailability.Visible,
    "an incremental tail cannot infer issue absence or renew full-scan freshness");
var resumed = await backlog.SyncAsync(key, admin, default, reconcile: true);
var final = await Checkpoint();
var finalTasks = (await storage.ReadAsync(default)).WorkSources.Single().Tasks;
Check(resumed is { Status: SchedulingStatus.Applied, More: false, Unavailable: false } &&
    final.FreshUntil > original.FreshUntil && finalTasks.Single(task => task.Id == missing.Id)
        .Issue.Availability == IssueAvailability.Inaccessible,
    "the next reconcile runs a full inventory before marking an absent issue inaccessible");
Check(handler.Pages.SequenceEqual([(1, false), (1, true), (2, true), (2, true), (1, false)]),
    "source requests resume the same page after rate limiting and then restart at page one without since");

handler.IncrementalHasTwoPages = false;
var ordinary = await backlog.SyncAsync(key, admin, default);
Check(ordinary is { Status: SchedulingStatus.Applied, More: false } && handler.Pages[^1] == (1, true),
    "ordinary sync still completes an incremental scan in one page when possible");
Console.WriteLine($"PASS GitHub reconcile continuation ({passed} checks)");
return 0;

async Task<WorkSourceCheckpoint> Checkpoint() =>
    (await storage.ReadAsync(default)).WorkSources.Single().Checkpoint;

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    passed++;
    Console.WriteLine("PASS " + label);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan amount) => now += amount;
}

sealed class FixtureStorage(TimeProvider clock) : IAtomicSchedulingStorage
{
    private SchedulingSnapshot state = SchedulingSnapshot.Empty;

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token) => Task.FromResult(state);

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> operation, CancellationToken token)
    {
        var tx = new SchedulingTransaction(state, clock.GetUtcNow());
        var result = operation(tx);
        state = tx.Snapshot;
        return Task.FromResult(result);
    }
}

sealed class GitHubFixture(DateTimeOffset created) : HttpMessageHandler
{
    private const string Repository = "https://api.github.com/repos/fixture/private-repo";
    public bool IncrementalHasTwoPages { get; set; }
    public bool RateLimitNext { get; set; }
    public List<(int Page, bool Incremental)> Pages { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri?.AbsoluteUri == Repository)
            return Task.FromResult(Json(new { id = 42 }));
        if (request.RequestUri?.GetLeftPart(UriPartial.Path) != Repository + "/issues")
            throw new InvalidOperationException("Unexpected fixture issue URL.");
        var query = request.RequestUri.Query;
        var incremental = query.Contains("&since=", StringComparison.Ordinal);
        var page = query.EndsWith("&page=2", StringComparison.Ordinal) ? 2 : 1;
        var firstRead = Pages.Count == 0;
        Pages.Add((page, incremental));
        if (RateLimitNext)
        {
            RateLimitNext = false;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1)) }
            });
        }
        var response = Json(firstRead ? new[] { Issue(1), Issue(2) } : new[] { Issue(1) });
        if (incremental && IncrementalHasTwoPages && page == 1)
            response.Headers.Add("Link", "<" + Repository + "/issues?page=2>; rel=\"next\"");
        return Task.FromResult(response);
    }

    private object Issue(int number) => new { id = 100 + number, number, repository_url = Repository,
        created_at = created, updated_at = created, title = $"Synthetic issue {number}", body = "Fixture instruction",
        state = "open", assignees = Array.Empty<object>() };

    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json")
    };
}
