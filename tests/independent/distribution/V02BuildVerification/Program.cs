using System.Collections.Immutable;
using System.Text;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

const string path = "src/settings.json";
const string admitted = """{"status":"ready"}""";
var verifier = new JsonPropertyBuildVerifier(path, "status", "ready");
var baseline = new EngineeringBuildJob(Guid.NewGuid(), "recorded-revision",
    ImmutableDictionary<string, string>.Empty.Add("example", new string('a', 40)),
    ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(path, Bytes("""{"status":"old"}""")),
    ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(path, Bytes(admitted)),
    [JsonPropertyBuildVerifier.CheckName], TimeSpan.FromSeconds(5));

await RequireEvidence("exact property succeeds", baseline, 0);
foreach (var candidate in new[] { """{"status":"old","status":"ready"}""", """{"status":"ready","status":"old"}""" })
    await AssertEvidence(baseline with { CandidateFiles = baseline.CandidateFiles.SetItem(path, Bytes(candidate)) }, 1);
Console.WriteLine("PASS duplicate keys cannot establish successful verification");

await RequireEvidence("a different file does not satisfy the pinned check", baseline with
{
    CandidateFiles = baseline.CandidateFiles.Remove(path).Add("src/other.json", Bytes(admitted)),
}, 1);
await RequireEvidence("oversized valid JSON is rejected", baseline with
{
    CandidateFiles = baseline.CandidateFiles.SetItem(path, Bytes(admitted.PadRight(256 * 1024 + 1))),
}, 1);

var checkpointCalls = 0;
var denied = await verifier.ExecuteAsync(baseline, _ =>
{
    checkpointCalls++;
    return Task.FromResult(false);
}, default);
if (!denied.IsEmpty || checkpointCalls != 1)
    throw new InvalidOperationException("Lost authority must refuse verification without emitting check evidence.");
Console.WriteLine("PASS revoked authority cannot produce evidence");
Console.WriteLine("V02 Build verification: 5 passed, 0 failed, 0 skipped.");

async Task RequireEvidence(string description, EngineeringBuildJob job, int exit)
{
    await AssertEvidence(job, exit);
    Console.WriteLine("PASS " + description);
}

async Task AssertEvidence(EngineeringBuildJob job, int exit)
{
    var evidence = await verifier.ExecuteAsync(job, _ => Task.FromResult(true), default);
    if (evidence is not [{ Name: JsonPropertyBuildVerifier.CheckName } result] || result.ExitCode != exit)
        throw new InvalidOperationException("The independent check must preserve its exact name and decision.");
}

static ImmutableArray<byte> Bytes(string value) => ImmutableArray.CreateRange(Encoding.UTF8.GetBytes(value));
