using Confluxor.Core.Scheduling;

var now = DateTimeOffset.UtcNow;
var workspace = Guid.NewGuid();
var administrator = Guid.NewGuid();
var foreign = Guid.NewGuid();
var key = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
var registration = new WorkSourceRegistration(key, "pinned-fixture-binding", TimeSpan.FromHours(1), [administrator]);

SchedulingTransaction Open(SchedulingSnapshot snapshot) => new(snapshot, now);
var original = Open(SchedulingSnapshot.Empty);
Check(original.BootstrapWorkspace(workspace, administrator) == SchedulingStatus.Applied, "Fixture workspace bootstrap");
original.ConfigureWorkSources([registration]);
var initialVersion = Get(original).Checkpoint.Version;
Check(original.SetSourceMapping(key, administrator, "42", administrator, initialVersion) == SchedulingStatus.Applied,
    "Fixture source mapping");
var saved = original.Snapshot;
var originalState = Get(original);

var kept = Open(saved);
kept.ConfigureWorkSources([registration]);
Check(Get(kept) == originalState && kept.ReadWorkSource(key, administrator) == originalState.Checkpoint,
    "Restart with the same source registration preserves every checkpoint and mapping field");
Pass("Configured startup preserves restored unsynchronized source");

var absent = Open(saved);
absent.ConfigureWorkSources([]);
var paused = Get(absent);
var resumed = Open(absent.Snapshot);
resumed.ConfigureWorkSources([registration]);
var advanced = Get(resumed);
Check(!paused.Enabled && absent.ReadWorkSource(key, administrator) is null &&
    paused.Checkpoint.Version == originalState.Checkpoint.Version + 1 &&
    advanced.Enabled && advanced.Checkpoint.Version == paused.Checkpoint.Version + 1 &&
    advanced.Checkpoint.Cycle == originalState.Checkpoint.Cycle &&
    advanced.Checkpoint.FreshUntil is null && advanced.Checkpoint.Cursor is null &&
    advanced.Checkpoint.Watermark is null && advanced.Tasks.IsEmpty &&
    advanced.MappingVersion == originalState.MappingVersion &&
    advanced.Mappings.SequenceEqual(originalState.Mappings) &&
    advanced.History.SequenceEqual(originalState.History),
    "Disable then re-enable advances only the checkpoint revision with no source ingest");
Pass("Advanced checkpoint alone provides no evidence of synchronization");

var changed = registration with { Binding = "other-repository" };
var rejected = false;
try { resumed.ConfigureWorkSources([changed]); }
catch (InvalidOperationException) { rejected = true; }
Check(rejected && Get(resumed) == advanced && resumed.ReadWorkSource(key, foreign) is null,
    "Existing source cannot be rebound and foreign readers get no checkpoint");
Pass("Changed binding and foreign reader denied");

var issue = new SourceIssue("exact-1", "fixture#1", "https://127.0.0.1/example", now, now, "revision-1",
    "Deterministic issue", null, "open", ["42"]);
Check(resumed.ApplyWorkSourcePage(key, administrator, originalState.Checkpoint.Version, new([issue]), now, null)
    == SchedulingStatus.Conflict && Get(resumed) == advanced, "Stale source caller made no change");
Check(resumed.ApplyWorkSourcePage(key, administrator, advanced.Checkpoint.Version, new([issue]), now, null)
    == SchedulingStatus.Applied, "Current exact source page accepted");
var imported = Get(resumed);
var restored = Open(resumed.Snapshot);
restored.ConfigureWorkSources([registration]);
Check(Get(restored) == imported && imported.Tasks is [{ Issue.Id: "exact-1" }] &&
    imported.Checkpoint.Version == advanced.Checkpoint.Version + 1 &&
    imported.Checkpoint.Cycle == advanced.Checkpoint.Cycle + 1 &&
    imported.Checkpoint.FreshUntil == now + registration.Freshness &&
    imported.Checkpoint.Watermark == now && imported.Mappings.SequenceEqual(advanced.Mappings),
    "Exact completed import is distinguishable from an invalidated checkpoint after restart");
Pass("Stale compare-and-swap denied and completed import resumable");

var partial = Open(saved);
Check(partial.ApplyWorkSourcePage(key, administrator, originalState.Checkpoint.Version,
    new([issue], Next: "continuation"), now, null) == SchedulingStatus.Applied, "Fixture first page applied");
var continuation = Open(partial.Snapshot);
continuation.ConfigureWorkSources([registration]);
var inProgress = Get(continuation);
Check(inProgress.Checkpoint.Cursor == "continuation" && inProgress.Checkpoint.FreshUntil is null &&
    inProgress.Checkpoint.Watermark is null && inProgress.Tasks.Length == 1 &&
    inProgress.Checkpoint.Cycle == originalState.Checkpoint.Cycle + 1,
    "Persisted partial import must not be mistaken for a completed source checkpoint");
Check(continuation.ApplyWorkSourcePage(key, administrator, inProgress.Checkpoint.Version,
    new([]), now, null) == SchedulingStatus.Applied &&
    Get(continuation) is { Tasks.Length: 1, Checkpoint.Cursor: null } completed &&
    completed.Checkpoint.Cycle == inProgress.Checkpoint.Cycle &&
    completed.Checkpoint.FreshUntil == now + registration.Freshness,
    "Completing the durable partial page keeps the same cycle and the exact issue");
Pass("Interrupted pagination persists and resumes in the same cycle");

var candidate = Open(saved);
Check(candidate.SetSourceMapping(key, administrator, "42", administrator, originalState.Checkpoint.Version) ==
    SchedulingStatus.AlreadyApplied && Get(candidate) == originalState,
    "Exact mapping replay does not advance either revision");
Pass("Exact mapping replay does not create another durable effect");
Console.WriteLine("Managed source checkpoint: 6 passed, 0 failed, 0 skipped.");

WorkSourceState Get(SchedulingTransaction tx) => tx.Snapshot.WorkSources.Single();
static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
static void Pass(string message) => Console.WriteLine($"PASS {message}");
