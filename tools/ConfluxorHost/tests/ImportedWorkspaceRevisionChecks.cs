#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj
#:include ../../../src/Confluxor.Worker/Workflows/GeneratedRehearsalResponses.cs
#:include ../../../src/Confluxor.Worker/Workflows/SourceCandidateReview.cs

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

const string cli = "tools/ConfluxorCli/HelpText.cs";
const string docs = "docs/getting-started/help.md";
const string regression = "tests/independent/cli/test_fixture_help.py";
const string proposedCli = "const string Help = \"Fixture help\";\n";
const string proposedDocs = "# Fixture help\n";
const string proposedTest = "from pathlib import Path\n\ndef test_fixture_help():\n    text = Path('tools/ConfluxorCli/HelpText.cs').read_text()\n    assert 'Fixture help' in text\n";
var revision = new string('a', 64);
var baselineFiles = ImmutableDictionary<string, ImmutableArray<byte>>.Empty
    .Add(cli, [.."const string Help = \"About\";\n"u8.ToArray()])
    .Add(docs, [.."# About\n"u8.ToArray()]);
var baseline = new EngineeringBuildJob(Guid.NewGuid(), "fixture-issue-revision",
    ImmutableDictionary<string, string>.Empty.Add("fixture", revision),
    baselineFiles, baselineFiles, ["protected-fixture"], TimeSpan.FromSeconds(10));
var policy = new GeneratedBuildPolicy(baseline, [cli, docs, regression])
    { ProposalVersion = 3, RemoteWorkspacePaths = true, VerificationPolicyDigest = new string('b', 64) };
var script = new JsonArray(Edit(cli, proposedCli), Edit(docs, proposedDocs), Edit(regression, proposedTest));
var task = new JsonObject { ["description"] = new JsonObject { ["operations"] = script }.ToJsonString() };
var grants = new JsonArray(policy.WritablePaths.Order(StringComparer.Ordinal).Select(policy.DescribeWriteGrant).ToArray());
var request = new JsonObject { ["stage"] = "author-v3", ["policy"] = policy.Digest(),
    ["baseRevision"] = revision, ["writable"] = grants, ["task"] = task };

int passed = 0;
Check(policy.Valid && !baselineFiles.ContainsKey(regression), "pinned workspace grants allow an absent additive regression");
var full = Respond(request);
var initial = (JsonObject)full.DeepClone();
var initialEdits = initial["edits"]!.AsArray();
initialEdits.Remove(initialEdits.Single(edit => edit!["path"]!.GetValue<string>() == regression));
var (firstReview, firstPaths, firstDiff) = PrepareReview(initial);
var requested = Respond(firstReview);
Check(Parse(requested, firstPaths, firstDiff) is { Disposition: "revise", Findings.Count: 1 },
    "structured reviewer requests revision when the proposal omits an authorized regression");
var legacy = (JsonObject)firstReview.DeepClone();
legacy.Remove("structuredReview");
Check(Respond(legacy)["accepted"]!.GetValue<bool>() == false,
    "legacy reviewer retains its verdict-only format");
Check(Parse(Respond(legacy), firstPaths, firstDiff) is null,
    "verdict-only replies cannot bypass structured review");

request["previousEdits"] = firstReview["edits"]!.DeepClone();
request["review"] = requested.DeepClone();
var (finalReview, finalPaths, finalDiff) = PrepareReview(Respond(request));
Check(firstDiff != finalDiff && finalPaths.ToHashSet(StringComparer.Ordinal).SetEquals([cli, docs, regression]),
    "the revised proposal changes the diff to include the CLI, docs and new regression");
var accepted = Respond(finalReview);
Check(Parse(accepted, finalPaths, finalDiff) is { Disposition: "accept", Findings.Count: 0 },
    "independent structured review accepts the complete revised diff");
Check(Parse(requested, finalPaths, finalDiff) is null, "the original decision cannot approve a revised diff");
var foreign = (JsonObject)requested.DeepClone();
foreign["findings"]![0]!["path"] = "scripts/verify.sh";
Check(Parse(foreign, firstPaths, firstDiff) is null, "a finding cannot grant writes to a verifier path");
var contradictory = (JsonObject)requested.DeepClone();
contradictory["disposition"] = "accept";
Check(Parse(contradictory, firstPaths, firstDiff) is null, "acceptance with an error is invalid");
var missing = (JsonObject)requested.DeepClone();
missing["findings"] = new JsonArray();
Check(Parse(missing, firstPaths, firstDiff) is null, "revision requires a concrete finding");
var unbound = (JsonObject)accepted.DeepClone();
unbound["policy"] = revision;
Check(Parse(unbound, finalPaths, finalDiff) is null, "review from another policy is refused");
var protectedFiles = baselineFiles.Add(regression, [.."# existing test\n"u8.ToArray()]);
Check(!(policy with { Baseline = baseline with { BaseFiles = protectedFiles, CandidateFiles = protectedFiles } }).Valid,
    "the same grant cannot modify an existing independent regression");
Console.WriteLine($"PASS Imported workspace revision ({passed} checks)");
return 0;

static JsonObject Edit(string path, string text) => new() { ["path"] = path, ["utf8"] = text };

static JsonObject Respond(JsonObject prompt) =>
    GeneratedRehearsalResponses.TryRespond(prompt.ToJsonString(), out var response) && JsonNode.Parse(response) is JsonObject value
        ? value : throw new InvalidOperationException("Expected a deterministic response.");

(JsonObject Prompt, ImmutableArray<string> Paths, string Diff) PrepareReview(JsonObject proposed)
{
    var candidate = policy.Apply(proposed.ToJsonString()) ?? throw new InvalidOperationException("Fixture proposal was invalid.");
    var (changed, bytes) = EngineeringBuild.EncodeDiff(baseline.BaseFiles, candidate.CandidateFiles);
    var diff = Convert.ToHexString(SHA256.HashData(bytes.Span));
    var edits = new JsonArray(changed.Select(path =>
        Edit(path, System.Text.Encoding.UTF8.GetString(candidate.CandidateFiles[path].AsSpan()))).ToArray());
    return (new() { ["stage"] = "review-v3", ["policy"] = policy.Digest(), ["baseRevision"] = revision,
        ["diff"] = diff, ["structuredReview"] = true, ["writable"] = grants.DeepClone(),
        ["edits"] = edits, ["task"] = task.DeepClone() }, changed, diff);
}

SourceProposalReview? Parse(JsonObject response, ImmutableArray<string> paths, string diff) =>
    SourceProposalReview.ParseWorkspace(response.ToJsonString(), policy.Digest(), diff, paths);

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    passed++;
    Console.WriteLine("PASS " + label);
}
