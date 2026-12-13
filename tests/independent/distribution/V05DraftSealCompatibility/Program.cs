using System.Collections.Immutable;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

// Captured from the actual compiled implementation at V05 revision
// 2d7be9f9315e912afed05e18f6cdd8ce30ef6bb1 (tree b02c3a2bbd80c5feadb086468d59bf8fad8fb6f2).
const string originalReport = "5E48CB8B1E1AE877D8EA502FE09D5BBEE6E58E765003DE40510ADA84F1011DBD";
const string originalApproval = "1D9349AF51A26FE184394705AF6CC95A0FC0DC9861693DE43AE22C52637123E7";
Guid workspace = new("11111111-1111-4111-8111-111111111111");
Guid task = new("22222222-2222-4222-8222-222222222222");
Guid run = new("33333333-3333-4333-8333-333333333333");
Guid reviewer = new("44444444-4444-4444-8444-444444444444");
var candidate = new EngineeringCandidate(run, "ticket-version-7",
    ImmutableDictionary<string, string>.Empty.Add("fixture-repository", new('a', 40)),
    ["src/a.txt", "src/b.txt"], new('d', 64), [new("unit", 0), new("integration", 0)],
    ["Review production rollout", "Keep old receipts"]);
var manifest = new DraftReviewManifest(workspace, task, run, reviewer, candidate.TaskRevision,
    new("fixture-repository", "42", "fixture/original", "main", new('a', 40), new('b', 40)),
    candidate.DiffDigest, originalReport, new('f', 64), "t04-candidate:" + new string('C', 64), ["integration", "unit"]);
Need(DraftReviewManifest.Report(candidate) == originalReport && manifest.Seal() == originalApproval,
    "Historical reviewed report or approved manifest identity changed.");
Console.WriteLine("PASS compiled historical v1 report and approval vectors remain readable");

var configuredChanges = new (string Field, DraftReviewManifest Variant)[]
{
    ("workspace", manifest with { Workspace = Guid.NewGuid() }),
    ("task", manifest with { Task = Guid.NewGuid() }),
    ("run", manifest with { Run = Guid.NewGuid() }),
    ("reviewer", manifest with { Reviewer = Guid.NewGuid() }),
    ("task revision", manifest with { TaskRevision = "ticket-version-8" }),
    ("repository key", manifest with { Git = manifest.Git with { RepositoryKey = "fixture-other" } }),
    ("repository id", manifest with { Git = manifest.Git with { RepositoryId = "44" } }),
    ("repository slug", manifest with { Git = manifest.Git with { Repository = "fixture/replacement" } }),
    ("target branch", manifest with { Git = manifest.Git with { TargetBranch = "release" } }),
    ("base commit", manifest with { Git = manifest.Git with { BaseCommit = new('e', 40) } }),
    ("candidate commit", manifest with { Git = manifest.Git with { CandidateCommit = new('f', 40) } }),
    ("diff", manifest with { DiffDigest = new('a', 64) }),
    ("report", manifest with { ReportDigest = new('b', 64) }),
    ("policy", manifest with { PolicyDigest = new('c', 64) }),
    ("accepted evidence", manifest with { AcceptedEvidence = "t04-candidate:" + new string('D', 64) }),
    ("required checks", manifest with { RequiredChecks = ["integration"] }),
};
foreach (var (field, variant) in configuredChanges)
    Need(variant.Seal() != originalApproval, "Original approval reused despite independently changed " + field);
Console.WriteLine($"PASS each of {configuredChanges.Length} independently changed approval fields requires a different seal");

Need(DraftReviewManifest.Report(candidate with { Checks = candidate.Checks.Reverse().ToImmutableArray() }) == originalReport,
    "Enumeration order changed the historical check identity.");
foreach (var unrelated in new[]
{
    candidate with { Checks = [new("unit", 1), new("integration", 0)] },
    candidate with { Checks = [new("unit", null), new("integration", 0)] },
    candidate with { Checks = [new("renamed", 0), new("integration", 0)] },
    candidate with { ChangedFiles = ["src/a.txt", "src/c.txt"] },
    candidate with { OutstandingRisks = ["Keep old receipts"] },
})
    Need(DraftReviewManifest.Report(unrelated) != originalReport, "Altered independent review reused the original report.");
Console.WriteLine("PASS normalized check order preserves report while changed check outcomes, paths and risk do not");

var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
var approval = new DraftPublicationIntent(manifest, originalApproval, now);
var receipt = new PublishedDraft(72, 9, "https://fixture.invalid/fixture/original/pull/9", "draft");
var history = new DraftSchedulingHistory([approval], [new(originalApproval, null), new(originalApproval, receipt)]);
var authority = new StepInputAuthority(new(workspace.ToString("D"), task.ToString("D"), candidate.TaskRevision),
    reviewer, reviewer, []);
var checkpoint = new ClarificationEvent(Guid.NewGuid(), run, 3, ClarificationEventKind.Dispatched, now, reviewer,
    new(null, authority, "frozen-build", []) { MembershipRevision = 4 }, []);
var member = new WorkspaceMembership(workspace, reviewer, 4, WorkspaceRole.Engineer, MembershipStatus.Active);
var expiry = now.AddMinutes(2);
WorkspaceProjection.PublishedReceipt? Resolve(DraftSchedulingHistory value, string digest) =>
    PublishedDraftReceipt.Bind(workspace, task, reviewer, run, digest, authority, expiry, checkpoint, member, value);

Need(Resolve(history, originalApproval) is { } stored && stored.Receipt == receipt && stored.Digest == originalApproval &&
    stored.Reviewer == reviewer && stored.ExpiresAt == expiry, "The stock receipt codec did not reconcile the exact historical approval.");
foreach (var (field, variant) in configuredChanges)
    Need(Resolve(history with { Intents = [approval with { Manifest = variant }] }, originalApproval) is null,
        "The durable published receipt could be read after independently changing " + field);
var replacement = manifest with { RequiredChecks = ["integration"] };
var newSeal = replacement.Seal();
Need(Resolve(history with { Intents = [new(replacement, newSeal, now)] }, newSeal) is null,
    "A new correctly sealed approval borrowed earlier claim and receipt rows.");
Console.WriteLine("PASS historical durable receipt denies substituted approvals and mismatched claim references");

Console.WriteLine("V05 draft seal compatibility: 4 passed, 0 failed, 0 skipped.");

static void Need(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
