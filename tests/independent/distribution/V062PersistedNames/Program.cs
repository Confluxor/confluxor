using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

// Independent vectors use the documented persisted wire formats in the Git
// parent of the technical rename commit 5a9bb4cc.
const string historicalStopRevision = "304edb6d6eb6853499b59ca01f2cc9926693be20e008980905e025210a9d081d";
const string otherStopRevision = "92b90da98f978a85a3203e0d569fd42363de3d23e6ca2b93d2dde135ec8eaa3d";
var stops = new InstallationStopPolicy(true, false, false, ["zulu", "alpha"]);
var proposal = new InstallationStopPolicy(false, false, false, ["alpha", "zulu"]);
var operation = Guid.NewGuid();
var actor = Guid.NewGuid();
var empty = new InstallationControlState(0, null, null);
var command = new InstallationControlCommand(operation, 0, historicalStopRevision, InstallationControlAction.Stage, 0, proposal);
var decision = InstallationStopPolicyTransitions.Decide(stops, empty, null, null, actor, command);
Require(stops.Revision == historicalStopRevision && decision is (201, { BaseRevision: historicalStopRevision } row)
    && row.Operation == operation && row.Value.DisabledProviders.SequenceEqual(["alpha", "zulu"]),
    "A retained pre-rename base revision must still select the exact scoped stop policy.");
Console.WriteLine("PASS current stop policy accepts the retained pre-rename base revision");

var changedStop = stops with { DispatchEnabled = true };
Require(changedStop.Revision == otherStopRevision &&
    InstallationStopPolicyTransitions.Decide(changedStop, empty, null, null, actor, command) is (409, null),
    "Preserving the historical format cannot allow a stale authorization to cross into a changed policy.");
Console.WriteLine("PASS changed stop-policy bits continue to invalidate a retained base revision");

var task = Guid.Parse("68bee781-136a-49a8-8584-d9018470287f");
var run = Guid.Parse("3e72635f-d2c5-4647-a9c6-04d6f2bd3f67");
var checkpoint = Guid.Parse("51442623-0c47-4961-9ba2-5286fac35947");
const string historicalContinuation = "de6359d17f32172ed55134ebd1f1c19d8775166d6d14daea4a6d6736cc6b9c15";
Require(IEngineeringContinuationAuthority.ResourceDigest(task, run, checkpoint) == historicalContinuation &&
    IEngineeringContinuationAuthority.ResourceDigest(run, task, checkpoint) != historicalContinuation &&
    IEngineeringContinuationAuthority.ResourceDigest(task, run, task) != historicalContinuation,
    "The retained continuation namespace must preserve historical exact resource identity and still bind each scope field.");
Console.WriteLine("PASS retained continuation format preserves exact scope binding");
Console.WriteLine("V06.2 persisted names: 3 passed, 0 failed, 0 skipped.");

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
