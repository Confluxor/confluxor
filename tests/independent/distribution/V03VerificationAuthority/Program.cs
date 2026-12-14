using System.Collections.Immutable;
using System.Text.Json;
using Confluxor.Core.Workflows;

const string check = "protected";
const string secondCheck = "review-policy";
const string file = "src/ranges.py";
var before = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(file, [.. "before"u8]);
var job = new EngineeringBuildJob(Guid.NewGuid(), "task-revision",
    ImmutableDictionary<string, string>.Empty.Add("fixture", new string('A', 40)),
    before, before.SetItem(file, [.. "after"u8]), ImmutableHashSet.Create(check), TimeSpan.FromSeconds(5));
var current = true;
Task<bool> Current(CancellationToken _) => Task.FromResult(current);
var independent = new Verifier([new(check, 0), new(secondCheck, 0)]);
var baseline = await EngineeringBuild.RunVerifiedReviewAsync(independent, job, Current, default)
    ?? throw new InvalidOperationException("Current verification did not produce a report.");
Need(baseline.Candidate.RequiredChecksPassed([check]), "Exact baseline must pass its declared check.");
var expandedJob = job with { Checks = job.Checks.Add(secondCheck) };
var expanded = await EngineeringBuild.RunVerifiedReviewAsync(independent, expandedJob, Current, default)
    ?? throw new InvalidOperationException("Current expanded verification did not produce a report.");
var originalPin = EngineeringBuild.InputDigest(job);
var expandedPin = EngineeringBuild.InputDigest(expandedJob);
Need(baseline.Candidate.DiffDigest == expanded.Candidate.DiffDigest && baseline.ReportDigest != expanded.ReportDigest &&
    originalPin != expandedPin && expanded.Candidate.RequiredChecksPassed([check, secondCheck]),
    "Identical bytes cannot reuse evidence under a policy that requires additional verification.");
Need(SourceProposalReview.Parse(Response(expandedPin, expanded, "accept"), expandedPin, expanded)?.Disposition == "accept" &&
    SourceProposalReview.Parse(Response(expandedPin, baseline, "accept"), expandedPin, expanded) is null,
    "Review requires its exact current report even if the old unchanged diff is given the new policy identifier.");
Console.WriteLine("PASS Policy changes require a distinct protected report for the same diff");

var conflicting = await EngineeringBuild.RunVerifiedReviewAsync(new Verifier([new(check, 0), new(check, 1)]), job, Current, default)
    ?? throw new InvalidOperationException("Conflicting check evidence should remain visible.");
Need(conflicting.Candidate.Checks.Single() is { Outcome: EngineeringCheckOutcome.Incomplete } &&
    conflicting.Candidate.OutstandingRisks.Length == 1 && !conflicting.Candidate.RequiredChecksPassed([check]),
    "Conflicting observations must not select the favorable result or authorize delivery.");
Console.WriteLine("PASS Conflicting observations cannot select a passing protected check");

var withdrawing = new Verifier([new(check, 0)], () => current = false);
Need(await EngineeringBuild.RunVerifiedReviewAsync(withdrawing, job, Current, default) is null &&
    withdrawing.Calls == 1, "Authority withdrawn during verification must withhold the result.");
Need(await EngineeringBuild.RunVerifiedReviewAsync(withdrawing, job, Current, default) is null &&
    withdrawing.Calls == 1, "Already withdrawn authority must block replay before invoking the backend.");
Console.WriteLine("PASS Effect-time authority withdrawal withholds review and prevents another check invocation");

static string Response(string policy, ReviewedBuild receipt, string disposition) =>
    JsonSerializer.Serialize(new
    {
        version = 2, policy, diff = receipt.Candidate.DiffDigest,
        report = receipt.ReportDigest, disposition, findings = Array.Empty<object>()
    });

static void Need(bool okay, string description)
{
    if (!okay) throw new InvalidOperationException(description);
}

sealed class Verifier(ImmutableArray<EngineeringCheckEvidence> evidence, Action? duringVerification = null)
    : IEngineeringBuildBackend
{
    public int Calls { get; private set; }
    public bool ContainmentApproved => true;
    public bool SupportsChecks(ImmutableHashSet<string> checks) => true;

    public Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token)
    {
        Calls++;
        duringVerification?.Invoke();
        return Task.FromResult(evidence);
    }
}
