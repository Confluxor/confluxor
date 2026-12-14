using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

const string implementation = "src/range.py";
const string second = "src/bounds.py";
const string unchanged = "src/unchanged.py";
var old = Bytes("# original");
var firstRevision = Bytes("def in_range(value, lower, upper):\n    return lower <= value < upper\n");
var secondRevision = Bytes("value = 42\n");
var original = ImmutableDictionary<string, ImmutableArray<byte>>.Empty
    .Add(implementation, old).Add(second, old).Add(unchanged, old);
var updated = original.SetItem(implementation, firstRevision).SetItem(second, secondRevision);
var approved = new Dictionary<string, string> { [implementation] = Sha(firstRevision), [second] = Sha(secondRevision) };
var verifier = new SourceDigestBuildVerifier(approved);
var job = new EngineeringBuildJob(Guid.NewGuid(), "pinned-task",
    ImmutableDictionary<string, string>.Empty.Add("example", new string('a', 40)), original, updated,
    [SourceDigestBuildVerifier.CheckName], TimeSpan.FromSeconds(4));

await Check("both independently approved digests pass", job, 0);
await Check("one approved digest cannot hide a stale second source", job with { CandidateFiles = updated.SetItem(second, old) }, 1);
await Check("approved bytes do not authorize an unrelated modification", job with { CandidateFiles = updated.SetItem(unchanged, secondRevision) }, 1);
await Check("same file count does not authorize a rename", job with { CandidateFiles = updated.Remove(unchanged).Add("src/renamed.py", old) }, 1);
var pinned = verifier.PolicyDigest;
var reordered = new SourceDigestBuildVerifier(approved.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value.ToLowerInvariant()));
if (reordered.PolicyDigest != pinned ||
    new SourceDigestBuildVerifier(new Dictionary<string, string>(approved) { [second] = Sha(old) }).PolicyDigest == pinned)
    throw new InvalidOperationException("Verification policy identity must bind the approved digests independently of enumeration order.");
approved[second] = Sha(old);
await Check("mutating a caller-owned dictionary does not change the pinned verification policy", job, 0);
if (verifier.PolicyDigest != pinned)
    throw new InvalidOperationException("An input mutation changed the accepted policy digest.");
Console.WriteLine("V02.8 source verification: 5 passed, 0 failed, 0 skipped.");

async Task Check(string description, EngineeringBuildJob proposal, int expected)
{
    var evidence = await verifier.ExecuteAsync(proposal, _ => Task.FromResult(true), default);
    if (evidence is not [{ Name: SourceDigestBuildVerifier.CheckName } result] || result.ExitCode != expected)
        throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
}
static ImmutableArray<byte> Bytes(string value) => ImmutableArray.CreateRange(Encoding.UTF8.GetBytes(value));
static string Sha(ImmutableArray<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes.AsSpan()));
