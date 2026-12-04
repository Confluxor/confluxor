#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Orchestrix.Core/Orchestrix.Core.csproj
#:include ../../../src/Orchestrix.Worker/Workflows/FileEngineeringCandidateStore.cs

using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

var empty = ImmutableDictionary<string, ImmutableArray<byte>>.Empty;
var original = empty.Add("edit", [65]).Add("removed", []);
var proposed = empty.Add("edit", [66]).Add("added", [255]);
var (paths, bytes) = EngineeringBuild.EncodeDiff(original, proposed);
var run = Guid.NewGuid();
var evidence = EngineeringCandidate.Capture(run, "revision", ImmutableDictionary<string, string>.Empty,
    paths, bytes.Span, [new("unit", 1)], ["Unit check failed."]);
var build = new ReviewedBuild(evidence, bytes);
var changes = build.ReadChanges();
int passed = 0;
Check(changes.Select(x => x.Path).SequenceEqual(new[] { "added", "edit", "removed" }), "canonical path order");
Check(changes[0].Before is null && changes[0].After == new ReviewFileVersion("base64", "/w=="), "binary addition");
Check(changes[1].Before?.Content == "A" && changes[1].After?.Content == "B", "text edit");
Check(changes[2].Before == new ReviewFileVersion("utf-8", "") && changes[2].After is null, "empty file deletion");

if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
{
    var root = OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath();
    var dir = Path.Combine(root, "orchestrix-review-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    try
    {
        var store = new FileEngineeringCandidateStore(dir);
        Check(await store.ReadReviewAsync(evidence, default) is null, "metadata alone has no review bytes");
        var refs = await Task.WhenAll(store.StageReviewAsync(build, default), store.StageReviewAsync(build, default));
        Check(refs[0] == refs[1], "concurrent staging is idempotent");
        store = new FileEngineeringCandidateStore(dir);
        Check(await store.ReadAcceptedAsync(SchedulingSnapshot.Empty, run, default) is null, "staging alone is insufficient");
        var now = DateTimeOffset.UnixEpoch;
        var work = new ScheduledWork(run, "fixture", "task", null, "ref", "revision", ExecutionFunding.Local, [], now);
        var snapshot = SchedulingSnapshot.Empty with
        {
            Jobs = [new(work, ScheduledState.Completed, now, null, 1, 1)],
            Settlements = [new(new(Guid.NewGuid(), run, true, [], refs[0]), now)]
        };
        var accepted = await store.ReadAcceptedAsync(snapshot, run, default)
            ?? throw new Exception("Missing settled metadata.");
        var review = await store.ReadReviewAsync(accepted, default);
        Check(review is not null && review.Diff.Span.SequenceEqual(bytes.Span), "restart preserves exact bytes");
        Check(accepted.Checks.Single().Outcome == EngineeringCheckOutcome.Failed, "failed check remains visible");
        var diffPath = Directory.GetFiles(dir, "*.diff").Single();
        await File.WriteAllBytesAsync(diffPath, new byte[bytes.Length]);
        Check(await store.ReadReviewAsync(accepted, default) is null, "tampered diff refused");
    }
    finally { Directory.Delete(dir, recursive: true); }
}
Console.WriteLine($"{passed} review checks passed.");

void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    passed++;
}
