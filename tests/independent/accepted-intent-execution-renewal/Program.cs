using System.Text.Json;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;
using Confluxor.Worker.Inference;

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
var qualification = new string('E', 64);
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
// The bound is the personal Build lease maximum (60 minutes), not the former 12 minutes, which could never cover a
// 900-second route's stage. One tick beyond it is still refused.
Require(AcceptedIntentExecutionRenewal.MaximumWindow == TimeSpan.FromHours(1), "Lease-bounded window");
Require((renewal with { ExpiresAt = starts.AddMinutes(12).AddTicks(1) }).Valid, "A 900-second route needs more than 12 minutes");
Require((renewal with { ExpiresAt = starts + AcceptedIntentExecutionRenewal.MaximumWindow }).Valid, "Longest renewal window");
Require(!(renewal with { ExpiresAt = starts + AcceptedIntentExecutionRenewal.MaximumWindow + TimeSpan.FromTicks(1) }).Valid,
    "Unbounded window");
Require(!(renewal with { StartsAt = starts.ToOffset(TimeSpan.FromHours(1)) }).Valid, "UTC required");
var admittedRevision = new string('f', 64);
Require((renewal with { AdmittedGrantRevision = admittedRevision }).Valid &&
    (renewal with { AdmittedGrantRevision = admittedRevision }).Matches(intent, source),
    "Admitted grant continuity remains bound to the sealed intent and source");
Require(!(renewal with { AdmittedGrantRevision = "invalid" }).Valid,
    "Reject an invalid admitted grant revision");
Require(renewal.Matches(intent with { Policy = policy with { ImportedTask = null } }, source),
    "An unpinned imported profile remains bound to the exact run and task identity");

foreach (var drift in new[] {
    intent with { Workspace = Guid.NewGuid() }, intent with { Principal = Guid.NewGuid() },
    intent with { Operation = Guid.NewGuid() }, intent with { Run = Guid.NewGuid() },
    intent with { Project = Guid.NewGuid() }, intent with { Profile = Guid.NewGuid() },
    intent with { ProfileRevision = 3 }, intent with { Task = Guid.NewGuid() },
    intent with { TaskRevision = "11:0" }, intent with { RequestDigest = sourceDigest },
    intent with { Imported = false }, intent with { Mode = WorkflowMode.Analyze },
    intent with { Policy = policy with { SourceKind = "local-directory" } },
    intent with { Policy = policy with { ExecutionPolicy = sourceDigest } }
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

if (OperatingSystem.IsWindows()) return;

var previousCredential = new string('A', 64);
var currentCredential = new string('B', 64);
var installation = new PersonalSenderInstallation(principal, "fixture");
var route = new NativeInferenceRoute("fixture", NativeInferenceRoute.ChatGpt, "model", "registered-oauth", 4096, 1024, 30);
var sender = new DedicatedProviderSender.Configuration(1, 501, 501, route, new string('C', 64), 4096,
    null, "fixture", null, null, previousCredential) { PersonalInstallation = installation };
var previousObservation = new PersonalSubscriptionQualification.Observation(PersonalSubscriptionQualification.EvidenceKind,
    installation, Guid.NewGuid(), route.Id, route.Model, "https://localhost:4321/fixture",
    Digest(sender), new string('D', 64), new string('E', 64), sender.AuthorizationKeySha256,
    new string('F', 64), previousCredential, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
var previousEpoch = Digest(previousObservation);
var currentSender = sender with { SubscriptionCredentialSha256 = currentCredential };
var currentObservation = previousObservation with
{
    SenderConfigurationSha256 = Digest(currentSender), ActivatedCredentialSha256 = currentCredential,
    ObservedUtc = starts, ExpiresUtc = starts.AddSeconds(60)
};
var verified = new PersonalSubscriptionQualification.Verified(currentObservation,
    Digest(currentObservation with { ObservedUtc = DateTimeOffset.UnixEpoch, ExpiresUtc = DateTimeOffset.UnixEpoch }),
    currentSender, starts.AddHours(1), [], starts);
Require(verified.MatchesCredentialPredecessor(previousEpoch, previousCredential), "Credential-only continuity");
Require(!verified.MatchesCredentialPredecessor(previousEpoch, currentCredential), "Unchanged credential");
Require(!verified.MatchesCredentialPredecessor(previousEpoch, new string('1', 64)), "Wrong predecessor credential");
Require(!(verified with { Evidence = currentObservation with { GrantBindingSha256 = new string('2', 64) } })
    .MatchesCredentialPredecessor(previousEpoch, previousCredential), "Different registered account binding");
Require(!(verified with { Evidence = currentObservation with { AuthorityEpoch = Guid.NewGuid() } })
    .MatchesCredentialPredecessor(previousEpoch, previousCredential), "Different receiver authority");
Require(!(verified with { Sender = currentSender with { Route = route with { OutputTokens = 512 } } })
    .MatchesCredentialPredecessor(previousEpoch, previousCredential), "Changed sender limits");
Console.WriteLine("Personal credential continuity checks passed.");

static string Digest<T>(T value) => DedicatedProviderSender.Digest(JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json));

static void Require(bool condition, string purpose)
{
    if (!condition) throw new InvalidOperationException(purpose);
}
