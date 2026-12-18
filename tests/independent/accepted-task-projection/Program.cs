using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var task = Guid.NewGuid();
var source = new WorkSourceKey(workspace, Guid.NewGuid(), "repository");
const string originalRevision = "10:0";
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), "profile-binding"), Guid.NewGuid(),
    "remote-git", new('a', 64), new('b', 64), source, new(task, originalRevision));
const string instruction = "  Preserve the complete instruction.\n";
var issue = new SourceIssue("42", "#42", "https://example.invalid/issues/42", DateTimeOffset.UnixEpoch,
    DateTimeOffset.UnixEpoch, "provider-revision", "Title", instruction, "open", []);
var observation = new BacklogItem(task, source, IssueAvailability.Visible, TaskOwnerState.Assigned, owner, null,
    "12:0", issue);
var proof = new AcceptedTaskProjection(observation.Revision, issue.Revision,
    Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(instruction))), new('c', 64));
var intent = new EngineeringRunIntent(workspace, owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
    task, originalRevision, true, Guid.NewGuid(), WorkflowMode.Build, policy, new('d', 64))
    { AcceptedProjection = proof };
var restored = JsonSerializer.Deserialize<EngineeringRunIntent>(JsonSerializer.Serialize(intent))!;
Require(restored == intent && restored.TaskRevision == originalRevision, "both revisions survive persistence");
Require(SchedulingTransaction.MatchesImportedAuthority(intent.DirectAuthority(), observation, restored),
    "the exact refreshed projection authorizes the original revision");
Require(!SchedulingTransaction.MatchesImportedAuthority(intent.DirectAuthority(), observation),
    "the ordinary revision check still refuses drift");
Require(!SchedulingTransaction.MatchesImportedAuthority(intent.DirectAuthority() with { Requester = Guid.NewGuid() },
    observation, restored), "another caller cannot use the proof");
foreach (var changed in new[]
{
    observation with { Revision = "13:0" },
    observation with { Id = Guid.NewGuid() },
    observation with { Owner = Guid.NewGuid() },
    observation with { Delegate = Guid.NewGuid() },
    observation with { Source = source with { Connection = Guid.NewGuid() } },
    observation with { Availability = IssueAvailability.Inaccessible },
    observation with { Ownership = TaskOwnerState.Stale },
    observation with { Issue = issue with { Revision = "new-provider-revision" } },
    observation with { Issue = issue with { Description = instruction.Trim() } },
    observation with { Issue = issue with { Availability = IssueAvailability.Deleted } }
})
    Require(!proof.Matches(intent, changed), "changed or unavailable source projection is denied");
Console.WriteLine("14 accepted task projection checks passed.");
SealedIntentContinuity.Verify(restored, proof);

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
