#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Workflows;

const string cli = "tools/ConfluxorCli/Program.cs";
const string docs = "docs/deployment/personal-managed-engineering.md";
const string test = "tests/independent/clients/test_local_help.py";
const string source = "src/Example.cs";
var revision = new string('a', 40);
var old = ImmutableArray.CreateRange("original"u8.ToArray());
var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(cli, old).Add(docs, old).Add(source, old);
var baseline = new EngineeringBuildJob(Guid.NewGuid(), "synthetic-revision",
    ImmutableDictionary<string, string>.Empty.Add("repo", revision), files, files, ["protected-check"], TimeSpan.FromSeconds(10));
var policy = new GeneratedBuildPolicy(baseline, [cli, docs, test])
{
    ProposalVersion = 3, RemoteWorkspacePaths = true, VerificationPolicyDigest = new string('A', 64)
};
int passed = 0;
Check(policy.Valid, "remote policy accepts pinned CLI and documentation files and an absent additive test");
Check(!(policy with { RemoteWorkspacePaths = false }).Valid, "the ordinary workspace policy keeps its existing path scope");
Check(!(policy with { ProposalVersion = 2 }).Valid, "earlier proposal versions cannot enable remote grants");
var standard = policy with { Baseline = baseline with { BaseFiles = files.Clear().Add(source, old),
    CandidateFiles = files.Clear().Add(source, old) }, WritablePaths = [source] };
Check((standard with { RemoteWorkspacePaths = false }).Digest() != standard.Digest(), "the proposal digest seals the new path authority");
var preimage = Convert.ToHexString(SHA256.HashData(old.AsSpan()));
var candidate = Apply(new { path = cli, beforeSha256 = preimage, utf8 = "updated CLI" },
    new { path = docs, beforeSha256 = preimage, utf8 = "updated docs" },
    new { path = test, beforeSha256 = (string?)null, utf8 = "assert True\n" });
Check(candidate is not null && Encoding.UTF8.GetString(candidate.CandidateFiles[test].AsSpan()) == "assert True\n" &&
    candidate.CandidateFiles[source].SequenceEqual(old), "exact granted replacement and additive bytes preserve other files");
Check(Apply(new { path = source, beforeSha256 = preimage, utf8 = "out of scope" }) is null,
    "captured context is not writable without a grant");
Check(Apply(new { path = test, beforeSha256 = preimage, utf8 = "existing" }) is null,
    "additive creation requires the absent preimage");
Check(Apply(new { path = cli, beforeSha256 = preimage, renameTo = test }) is null,
    "an additive regression cannot be a renamed source file");
var existingTest = files.Add(test, old);
Check(!(policy with { Baseline = baseline with { BaseFiles = existingTest, CandidateFiles = existingTest } }).Valid,
    "a test captured from the base cannot be edited or deleted");
foreach (var forbidden in new[] { "tools/ConfluxorCli/ConfluxorCli.csproj", "tools/ConfluxorHost/tests/ProtectedChecks.cs",
    "docs/verification/evidence.md", "tests/independent/clients/runner.py", "tests/independent/CON/test_help.py",
    "tests/independent/con/test_help.py", "tests/independent/clients/test_help.py/extra.py" })
    Check(!GeneratedBuildPolicy.IsRemoteWorkspacePath(forbidden), "denied " + forbidden);

Console.WriteLine($"PASS Remote workspace proposal ({passed} checks)");
return 0;

EngineeringBuildJob? Apply(params object[] edits) => policy.Apply(JsonSerializer.Serialize(new
{
    version = 3, baseRevision = revision, policy = policy.Digest(), edits
}));

void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
    passed++;
}
