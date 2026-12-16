#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj
#:include ../../../src/Confluxor.Worker/Workflows/GeneratedRehearsalResponses.cs
#:include ../../../src/Confluxor.Worker/Workflows/SourceCandidateReview.cs

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

const string path = "tools/ConfluxorCli/Program.cs";
const string regression = "tests/independent/clients/test_excerpt.py";
const string rename = "tools/ConfluxorCli/Other.cs";
const string excerpt = "var greeting = \"héllo\";\r\n";
const string proposed = "var greeting = \"bonjour\";\r\n";
var prefix = "é outside the granted bytes\r\n" + new string('p', 20000);
var suffix = "\r\nunchanged context outside the grant";
var original = Bytes(prefix + excerpt + suffix);
var expectedFile = Bytes(prefix + proposed + suffix);
var offset = Encoding.UTF8.GetByteCount(prefix);
var length = Encoding.UTF8.GetByteCount(excerpt);
var revision = new string('a', 40);
var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(path, original);
var baseline = new EngineeringBuildJob(Guid.NewGuid(), "synthetic-task",
    ImmutableDictionary<string, string>.Empty.Add("repo", revision),
    files, files, ["protected-check"], TimeSpan.FromSeconds(10));
var ranges = ImmutableDictionary<string, BuildTextExcerpt>.Empty.Add(path, new(offset, length));
var policy = new GeneratedBuildPolicy(baseline, [path, regression, rename])
{
    ProposalVersion = 3, RemoteWorkspacePaths = true, WritableExcerpts = ranges,
    VerificationPolicyDigest = new string('A', 64)
};
int passed = 0;
Check(policy.Valid && policy.ReadAuthorText(path) == excerpt, "the author sees the pinned UTF-8 excerpt only");
var grant = policy.DescribeWriteGrant(path);
var hash = Convert.ToHexString(SHA256.HashData(Bytes(excerpt).AsSpan()));
Check(grant["byteOffset"]!.GetValue<int>() == offset && grant["byteLength"]!.GetValue<int>() == length &&
      grant["beforeSha256"]!.GetValue<string>() == hash, "the author grant binds byte geometry and exact excerpt preimage");
Check((policy with { WritableExcerpts = ranges.SetItem(path, new(offset + 1, length - 1)) }).Digest() != policy.Digest(),
    "a differently pinned excerpt requires a different policy digest");
Check(!(policy with { WritableExcerpts = ranges.SetItem(path, new(1, length)) }).Valid,
    "an excerpt cannot start in the middle of a UTF-8 character");
Check(!(policy with { WritableExcerpts = ranges.SetItem(path, new(0, 1)) }).Valid,
    "an excerpt cannot end in the middle of a UTF-8 character");
Check(!(policy with { WritableExcerpts = ranges.SetItem(path, new(offset, int.MaxValue)) }).Valid,
    "an overlong excerpt fails closed");
Check(!(policy with { WritableExcerpts = ranges.Add(regression, new(0, 10)) }).Valid,
    "an absent new regression cannot be given an excerpt grant");
Check(!(policy with { RemoteWorkspacePaths = false }).Valid &&
      !(policy with { ParallelAuthorPaths = [path] }).Valid, "excerpt policy requires remote scope and serial authoring");

var result = Apply(new { path, beforeSha256 = hash, utf8 = proposed },
    new { path = regression, beforeSha256 = (string?)null, utf8 = "assert True\n" });
Check(result is not null && result.CandidateFiles[path].SequenceEqual(expectedFile) &&
    result.CandidateFiles[regression].SequenceEqual(Bytes("assert True\n")), "exact splice and additive regression share one verified candidate");
Check(policy.ReadReviewText(path, result!.CandidateFiles[path]) == proposed,
    "the reviewer sees the reconstructed candidate excerpt only");
try
{
    _ = policy.ReadReviewText(path, Bytes("X" + prefix[1..] + proposed + suffix));
    Check(false, "review rejects modified bytes outside the excerpt");
}
catch (ArgumentException) { Check(true, "review rejects modified bytes outside the excerpt"); }
Check(Apply(new { path, beforeSha256 = Convert.ToHexString(SHA256.HashData(original.AsSpan())), utf8 = proposed }) is null,
    "a whole-file digest cannot stand in for the excerpt preimage");
Check(Apply(new { path, beforeSha256 = hash, utf8 = (string?)null }) is null &&
      Apply(new { path, beforeSha256 = hash, utf8 = "" }) is null &&
      Apply(new { path, beforeSha256 = hash, renameTo = rename }) is null,
    "excerpt proposals cannot delete or rename the containing file");
Check(Apply(new { path, beforeSha256 = hash, byteOffset = 0, utf8 = proposed }) is null,
    "a proposal cannot redefine the configured byte offset");

var review = await EngineeringBuild.RunVerifiedReviewAsync(new ExactFileVerifier(path, expectedFile), result!,
    _ => Task.FromResult(true), default);
Check(review is not null && review.Candidate.RequiredChecksPassed(baseline.Checks) &&
      review.HasBoundDiff() && review.ReadChanges().Single(change => change.Path == path).After?.Content == prefix + proposed + suffix,
    "protected verification and the sealed export receive the complete reconstructed file");

var task = new JsonObject
{
    ["description"] = JsonSerializer.Serialize(new { operations = new[] { new { path, utf8 = proposed } } }),
    ["files"] = new JsonArray(new JsonObject { ["path"] = path, ["text"] = policy.ReadAuthorText(path) })
};
var request = new JsonObject
{
    ["stage"] = "author-v3", ["policy"] = policy.Digest(), ["baseRevision"] = revision,
    ["writable"] = new JsonArray(grant), ["task"] = task
};
Check(GeneratedRehearsalResponses.TryRespond(request.ToJsonString(), out var response) &&
      policy.Apply(response)?.CandidateFiles[path].SequenceEqual(expectedFile) == true,
    "offline author accepts the exact excerpt wire grant");
request["stage"] = "review-v3";
request["diff"] = review!.Candidate.DiffDigest;
request["edits"] = new JsonArray(new JsonObject { ["path"] = path, ["utf8"] = policy.ReadReviewText(path, expectedFile) });
Check(GeneratedRehearsalResponses.TryRespond(request.ToJsonString(), out response) &&
      JsonNode.Parse(response)!["accepted"]!.GetValue<bool>(), "offline reviewer accepts the excerpt-only candidate evidence");
Console.WriteLine($"PASS Remote Build excerpts ({passed} checks)");
return 0;

EngineeringBuildJob? Apply(params object[] edits) => policy.Apply(JsonSerializer.Serialize(new
    { version = 3, baseRevision = revision, policy = policy.Digest(), edits }));

static ImmutableArray<byte> Bytes(string text) => [.. Encoding.UTF8.GetBytes(text)];

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    passed++;
}

sealed class ExactFileVerifier(string path, ImmutableArray<byte> expected) : IEngineeringBuildBackend
{
    public bool ContainmentApproved => true;
    public bool SupportsChecks(ImmutableHashSet<string> checks) => checks.SetEquals(["protected-check"]);
    public Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken cancellationToken) =>
        Task.FromResult<ImmutableArray<EngineeringCheckEvidence>>(
            [new("protected-check", job.CandidateFiles[path].SequenceEqual(expected) ? 0 : 1)]);
}
