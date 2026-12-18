using System.Text.Json;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

var workspace = Guid.NewGuid();
var principal = Guid.NewGuid();
var operation = Guid.NewGuid();
var run = Guid.NewGuid();
var project = Guid.NewGuid();
var profile = Guid.NewGuid();
var task = Guid.NewGuid();
var repository = Guid.NewGuid();
var executionPolicy = new string('a', 64);
var sourcePolicy = new string('b', 64);
var sourceDigest = new string('c', 64);
var requestDigest = new string('d', 64);
var qualification = new string('e', 64);
const string revision = "10:0";
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), "1"), repository, "remote-git", sourcePolicy,
    executionPolicy, null, new(task, revision));
var intent = new EngineeringRunIntent(workspace, principal, operation, project, profile, 2, task, revision,
    true, run, WorkflowMode.Build, policy, requestDigest);
var source = new EngineeringSourceBaseline(workspace, run, repository, sourcePolicy, sourceDigest);
var starts = DateTimeOffset.UnixEpoch.AddDays(1);
var renewal = new AcceptedIntentExecutionRenewal(workspace, principal, operation, run, project, profile, 2, task,
    revision, requestDigest, executionPolicy, sourceDigest, qualification, starts, starts.AddMinutes(12));

Require(renewal.Valid && renewal.Replaces(starts) && renewal.Matches(intent, source), "Exact sealed intent");
Require(!renewal.Replaces(starts.AddTicks(1)), "Original window is still active");
Require(!renewal.Current(starts.AddTicks(-1), renewal.ExpiresAt), "Future window");
Require(renewal.Current(starts, renewal.ExpiresAt), "Renewed window");
Require(!renewal.Current(renewal.ExpiresAt, renewal.ExpiresAt), "Expired window");
Require(!renewal.Current(starts, renewal.ExpiresAt.AddTicks(-1)), "Short provider authority");
Require(!(renewal with { ExpiresAt = renewal.ExpiresAt.AddTicks(1) }).Valid, "Unbounded window");
Require(!(renewal with { StartsAt = starts.ToOffset(TimeSpan.FromHours(1)) }).Valid, "UTC required");

foreach (var drift in new[] {
    intent with { Workspace = Guid.NewGuid() }, intent with { Principal = Guid.NewGuid() },
    intent with { Operation = Guid.NewGuid() }, intent with { Run = Guid.NewGuid() },
    intent with { Project = Guid.NewGuid() }, intent with { Profile = Guid.NewGuid() },
    intent with { ProfileRevision = 3 }, intent with { Task = Guid.NewGuid() },
    intent with { TaskRevision = "11:0" }, intent with { RequestDigest = sourceDigest },
    intent with { Imported = false }, intent with { Mode = WorkflowMode.Analyze },
    intent with { Policy = policy with { SourceKind = "local-directory" } },
    intent with { Policy = policy with { ExecutionPolicy = sourceDigest } },
    intent with { Policy = policy with { ImportedTask = null } }
})
    Require(!renewal.Matches(drift, source), "Changed intake authority");

foreach (var drift in new[] {
    source with { Digest = requestDigest }, source with { Run = Guid.NewGuid() }, source with { Workspace = Guid.NewGuid() },
    source with { Repository = Guid.NewGuid() }, source with { SourcePolicy = executionPolicy }
})
    Require(!renewal.Matches(intent, drift), "Changed seal authority");

var restored = JsonSerializer.Deserialize<AcceptedIntentExecutionRenewal>(JsonSerializer.Serialize(renewal))!;
Require(restored.Matches(intent, source) && restored.Bind(requestDigest) == renewal.Bind(requestDigest),
    "Restart preserves the exact grant revision");
Require(renewal.Bind(requestDigest) != requestDigest && renewal.Bind(executionPolicy) != renewal.Bind(requestDigest) &&
    (renewal with { ExpiresAt = renewal.ExpiresAt.AddSeconds(-1) }).Bind(requestDigest) != renewal.Bind(requestDigest),
    "Original authority and distinct renewal windows have separate revisions");
Console.WriteLine("Accepted intent renewal checks passed.");

static void Require(bool condition, string purpose)
{
    if (!condition) throw new InvalidOperationException(purpose);
}
