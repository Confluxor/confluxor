using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

const string PathKey = "src/ranges.py";
const string OtherPath = "src/common.py";
const string OldSource = "def in_window(value, lower, upper):\n    return lower < value < upper\n";
const string NewSource = "def in_window(value, lower, upper):\n    return lower <= value < upper\n";

static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

var contents = ImmutableDictionary<string, ImmutableArray<byte>>.Empty
    .Add(PathKey, [.. Encoding.UTF8.GetBytes(OldSource)])
    .Add(OtherPath, [.. "# unchanged"u8]);
var revision = new string('a', 40);
var baseline = new EngineeringBuildJob(Guid.NewGuid(), "task-revision",
    ImmutableDictionary<string, string>.Empty.Add("repository", revision),
    contents, contents, ["source-sha256"], TimeSpan.FromSeconds(10));
var policy = new GeneratedBuildPolicy(baseline, [PathKey])
{
    VerificationPolicyDigest = new string('B', 64),
    ProposalVersion = 2
};

JsonObject ValidProposalNode() => new()
{
    ["version"] = 2,
    ["baseRevision"] = revision,
    ["policy"] = policy.Digest(),
    ["edits"] = new JsonArray(new JsonObject
    {
        ["path"] = PathKey,
        ["beforeSha256"] = Sha256Hex(OldSource),
        ["utf8"] = NewSource
    })
};

var rawProposal = ValidProposalNode().ToJsonString();
var diffDigest = new string('d', 64);

JsonObject ValidReviewNode(string disposition = "accept", JsonArray? findings = null) => new()
{
    ["version"] = 3,
    ["policy"] = policy.Digest(),
    ["diff"] = diffDigest,
    ["disposition"] = disposition,
    ["findings"] = findings ?? new JsonArray()
};

var rawReview = ValidReviewNode().ToJsonString();
var rawAssist = new JsonObject
{
    ["nextAction"] = "Verify the range boundary unit test.",
    ["risks"] = new JsonArray("Existing callers may rely on exclusive lower bound.")
}.ToJsonString();
var rawAnalysis = new JsonObject
{
    ["findings"] = new JsonArray("Lower bound check is exclusive."),
    ["breakdown"] = new JsonArray("Update predicate in src/ranges.py."),
    ["reproduction"] = new JsonArray("Call in_window(1, 1, 5)."),
    ["acceptance"] = new JsonArray("in_window(1, 1, 5) returns True."),
    ["risks"] = new JsonArray(),
    ["automationVersusAssistance"] = "Automate bounded code edit and verification."
}.ToJsonString();

static string Fence(string body, string label = "json", string nl = "\n") =>
    $"```{label}{nl}{body}{nl}```";

var passed = 0;
void RunCheck(string name, Action body)
{
    body();
    passed++;
    Console.WriteLine($"PASS {name}");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

// --- Positive cases ---

RunCheck("RawJsonBuildApply", () =>
{
    var applied = policy.Apply(rawProposal);
    Require(applied is not null && Encoding.UTF8.GetString(applied.CandidateFiles[PathKey].AsSpan()) == NewSource,
        "Valid raw JSON author proposal must apply.");
});

RunCheck("LabeledJsonFenceBuildApply", () =>
{
    var applied = policy.Apply(Fence(rawProposal, "json"));
    Require(applied is not null && Encoding.UTF8.GetString(applied.CandidateFiles[PathKey].AsSpan()) == NewSource,
        "Valid JSON inside a single ```json fence must apply.");
});

RunCheck("UnlabeledFenceBuildApply", () =>
{
    var applied = policy.Apply(Fence(rawProposal, ""));
    Require(applied is not null && Encoding.UTF8.GetString(applied.CandidateFiles[PathKey].AsSpan()) == NewSource,
        "Valid JSON inside a single unlabeled ``` fence must apply.");
});

RunCheck("UppercaseLabelCrlfAndSurroundingWhitespaceBuildApply", () =>
{
    var payload = $"\r\n  {Fence(rawProposal, "JSON", "\r\n")}  \r\n";
    var applied = policy.Apply(payload);
    Require(applied is not null && Encoding.UTF8.GetString(applied.CandidateFiles[PathKey].AsSpan()) == NewSource,
        "Valid JSON inside a clean ```JSON CRLF fence with surrounding whitespace must apply.");
});

RunCheck("FencedRebindVerifiedAuthorResponse", () =>
{
    var priorRevision = new string('1', 64);
    var nextRevision = new string('2', 64);
    var successorBaseline = baseline with
    {
        BaseRevisions = ImmutableDictionary<string, string>.Empty.Add("repository", nextRevision)
    };
    var successorPolicy = new GeneratedBuildPolicy(successorBaseline, [PathKey])
    {
        VerificationPolicyDigest = new string('B', 64),
        ProposalVersion = 2
    };
    var priorProposal = new JsonObject
    {
        ["version"] = 2,
        ["baseRevision"] = priorRevision,
        ["policy"] = new string('c', 64),
        ["edits"] = new JsonArray(new JsonObject
        {
            ["path"] = PathKey,
            ["beforeSha256"] = Sha256Hex(OldSource),
            ["utf8"] = NewSource
        })
    }.ToJsonString();

    var rebound = successorPolicy.RebindVerifiedAuthorResponse(Fence(priorProposal, "json"), priorRevision);
    Require(rebound is not null && !rebound.TrimStart().StartsWith("```", StringComparison.Ordinal) &&
            successorPolicy.Apply(rebound) is not null,
        "RebindVerifiedAuthorResponse must unwrap a single clean fence and produce valid raw JSON.");
});

RunCheck("FencedSourceProposalReviewParse", () =>
{
    Require(SourceProposalReview.ParseWorkspace(rawReview, policy, diffDigest, [PathKey])?.Disposition == "accept",
        "Raw review JSON must parse.");
    Require(SourceProposalReview.ParseWorkspace(Fence(rawReview, "json"), policy, diffDigest, [PathKey])?.Disposition == "accept",
        "Labeled fenced review JSON must parse.");
    Require(SourceProposalReview.ParseWorkspace(Fence(rawReview, ""), policy, diffDigest, [PathKey])?.Disposition == "accept",
        "Unlabeled fenced review JSON must parse.");
});

RunCheck("FencedEngineeringModeOutputParse", () =>
{
    Require(EngineeringModeOutput.Parse(WorkflowMode.Assist, rawAssist) is EngineeringModeOutput.Assistance,
        "Raw Assist JSON must parse.");
    Require(EngineeringModeOutput.Parse(WorkflowMode.Assist, Fence(rawAssist, "json")) is EngineeringModeOutput.Assistance,
        "Labeled fenced Assist JSON must parse.");
    Require(EngineeringModeOutput.Parse(WorkflowMode.Assist, Fence(rawAssist, "")) is EngineeringModeOutput.Assistance,
        "Unlabeled fenced Assist JSON must parse.");
    Require(EngineeringModeOutput.Parse(WorkflowMode.Analyze, Fence(rawAnalysis, "json")) is EngineeringModeOutput.Analysis,
        "Labeled fenced Analyze JSON must parse.");
});

// --- Negative & ambiguous cases ---

RunCheck("RejectLeadingExplanatoryText", () =>
{
    var withPreamble = "Here is the requested edit:\n" + Fence(rawProposal, "json");
    Require(policy.Apply(withPreamble) is null, "Leading explanatory text before fence must be rejected.");
    Require(SourceProposalReview.ParseWorkspace("Review result:\n" + Fence(rawReview, "json"), policy, diffDigest, [PathKey]) is null,
        "Leading explanatory text before review fence must be rejected.");
    Require(EngineeringModeOutput.Parse(WorkflowMode.Assist, "Answer:\n" + Fence(rawAssist, "json")) is null,
        "Leading explanatory text before assist fence must be rejected.");
});

RunCheck("RejectTrailingExplanatoryText", () =>
{
    var withTrailing = Fence(rawProposal, "json") + "\nI updated the lower bound check.";
    Require(policy.Apply(withTrailing) is null, "Trailing explanatory text after fence must be rejected.");
    Require(SourceProposalReview.ParseWorkspace(Fence(rawReview, "json") + "\nLooks good.", policy, diffDigest, [PathKey]) is null,
        "Trailing explanatory text after review fence must be rejected.");
    Require(EngineeringModeOutput.Parse(WorkflowMode.Assist, Fence(rawAssist, "json") + "\nDone.") is null,
        "Trailing explanatory text after assist fence must be rejected.");
});

RunCheck("RejectMultipleFences", () =>
{
    var twoFences = Fence(rawProposal, "json") + "\n\n" + Fence(rawProposal, "json");
    Require(policy.Apply(twoFences) is null, "Multiple fences must be rejected.");
    var extraClosingFence = Fence(rawProposal, "json") + "\n```";
    Require(policy.Apply(extraClosingFence) is null, "Ambiguous extra closing fence must be rejected.");
    var nestedFence = $"```json\n```json\n{rawProposal}\n```\n```";
    Require(policy.Apply(nestedFence) is null, "Nested fences must be rejected.");
});

RunCheck("RejectUnsupportedFenceInfoStrings", () =>
{
    foreach (var badLabel in new[] { "jsonc", "javascript", "js", "json5", "json extra", "`json" })
    {
        Require(policy.Apply(Fence(rawProposal, badLabel)) is null,
            $"Unsupported fence label '{badLabel}' must be rejected.");
    }
    var fourBackticks = $"````json\n{rawProposal}\n````";
    Require(policy.Apply(fourBackticks) is null, "Four-backtick fence must be rejected.");
});

RunCheck("RejectMalformedAndAmbiguousFences", () =>
{
    var unclosed = $"```json\n{rawProposal}";
    var inlineAll = $"```json {rawProposal}```";
    var inlineClose = $"```json\n{rawProposal}```";
    var trailingOnClose = $"```json\n{rawProposal}\n``` trailing";
    var emptyFence = "```json\n   \n```";
    var singleLineFence = "```json```";

    foreach (var candidate in new[] { unclosed, inlineAll, inlineClose, trailingOnClose, emptyFence, singleLineFence })
    {
        Require(policy.Apply(candidate) is null, $"Malformed fence candidate must be rejected: {candidate}");
    }
});

RunCheck("RejectMalformedJsonInsideCleanFenceWithoutRepair", () =>
{
    // Trailing comma, duplicate key, single quotes, truncated object
    var trailingComma = rawProposal[..^1] + ",}";
    var duplicateKey = rawProposal.Replace("\"edits\"", "\"policy\":\"dup\",\"edits\"", StringComparison.Ordinal);
    var singleQuotes = rawProposal.Replace("\"", "'", StringComparison.Ordinal);
    var truncated = rawProposal[..^10];

    foreach (var badJson in new[] { trailingComma, duplicateKey, singleQuotes, truncated })
    {
        Require(policy.Apply(Fence(badJson, "json")) is null,
            $"Malformed JSON inside clean fence must be rejected without repair: {badJson[..Math.Min(40, badJson.Length)]}");
    }
});

RunCheck("RejectAuthorSchemaAndSemanticFailuresInsideCleanFence", () =>
{
    var wrongPolicy = ValidProposalNode();
    wrongPolicy["policy"] = new string('0', 64);
    Require(policy.Apply(Fence(wrongPolicy.ToJsonString(), "json")) is null, "Wrong policy digest must be rejected.");

    var wrongBase = ValidProposalNode();
    wrongBase["baseRevision"] = new string('f', 40);
    Require(policy.Apply(Fence(wrongBase.ToJsonString(), "json")) is null, "Wrong baseRevision must be rejected.");

    var extraField = ValidProposalNode();
    extraField["unexpected"] = true;
    Require(policy.Apply(Fence(extraField.ToJsonString(), "json")) is null, "Unexpected property must be rejected.");

    var protectedPath = ValidProposalNode();
    protectedPath["edits"]![0]!["path"] = "../ranges.py";
    Require(policy.Apply(Fence(protectedPath.ToJsonString(), "json")) is null, "Protected path must be rejected.");

    var wrongBeforeSha = ValidProposalNode();
    wrongBeforeSha["edits"]![0]!["beforeSha256"] = new string('0', 64);
    Require(policy.Apply(Fence(wrongBeforeSha.ToJsonString(), "json")) is null, "Wrong beforeSha256 must be rejected.");
});

RunCheck("RejectReviewSchemaAndSemanticFailuresInsideCleanFence", () =>
{
    var wrongDiff = ValidReviewNode();
    wrongDiff["diff"] = new string('0', 64);
    Require(SourceProposalReview.ParseWorkspace(Fence(wrongDiff.ToJsonString(), "json"), policy, diffDigest, [PathKey]) is null,
        "Wrong review diff must be rejected.");

    var extraField = ValidReviewNode();
    extraField["extra"] = "no";
    Require(SourceProposalReview.ParseWorkspace(Fence(extraField.ToJsonString(), "json"), policy, diffDigest, [PathKey]) is null,
        "Extra review field must be rejected.");

    var invalidAcceptWithError = ValidReviewNode("accept", new JsonArray(new JsonObject
    {
        ["severity"] = "error",
        ["path"] = PathKey,
        ["finding"] = "Boundary bug remains.",
        ["requestedChange"] = "Use <= on lower bound."
    }));
    Require(SourceProposalReview.ParseWorkspace(Fence(invalidAcceptWithError.ToJsonString(), "json"), policy, diffDigest, [PathKey]) is null,
        "Accept disposition with error finding must still be rejected.");
});

RunCheck("RejectOversizedFencedPayloadBeforeParsing", () =>
{
    var padBytes = policy.MaximumResponseBytes - Encoding.UTF8.GetByteCount(rawProposal) - 4;
    var paddedRaw = rawProposal + new string(' ', padBytes);
    Require(policy.Apply(paddedRaw) is not null, "Raw proposal within byte limit must apply.");
    Require(policy.Apply(Fence(paddedRaw, "json")) is null, "Fenced proposal exceeding byte limit must be rejected.");
});


RunCheck("FencedRebindResponseV3", () =>
{
    var priorRev = new string('c', 40);
    var nextRev = new string('e', 40);
    var priorPolicy = new string('f', 64);
    var v3Baseline = new EngineeringBuildJob(Guid.NewGuid(), "task-revision-v3",
        ImmutableDictionary<string, string>.Empty.Add("repository", nextRev),
        contents, contents, ["source-sha256"], TimeSpan.FromSeconds(10));
    var v3Policy = new GeneratedBuildPolicy(v3Baseline, [PathKey])
    {
        VerificationPolicyDigest = new string('B', 64),
        ProposalVersion = 3
    };
    var priorAnswer = new JsonObject
    {
        ["version"] = 3,
        ["baseRevision"] = priorRev,
        ["policy"] = priorPolicy,
        ["edits"] = new JsonArray(new JsonObject
        {
            ["path"] = PathKey,
            ["beforeSha256"] = Sha256Hex(OldSource),
            ["utf8"] = NewSource
        })
    }.ToJsonString();

    var reboundRaw = v3Policy.RebindResponse(priorAnswer, priorRev);
    var reboundFenced = v3Policy.RebindResponse(Fence(priorAnswer, "json"), priorRev);
    var reboundUpperCrlf = v3Policy.RebindResponse(Fence(priorAnswer, "JSON", "\r\n"), priorRev);
    Require(reboundRaw is not null, "Raw v3 RebindResponse must succeed.");
    Require(reboundFenced == reboundRaw, "Labeled fenced v3 RebindResponse must match raw.");
    Require(reboundUpperCrlf == reboundRaw, "Uppercase CRLF fenced v3 RebindResponse must match raw.");
    Require(v3Policy.Apply(reboundFenced!) is not null, "Rebound fenced v3 response must apply.");
    Require(v3Policy.RebindResponse("Note:\n" + Fence(priorAnswer, "json"), priorRev) is null,
        "Prose-wrapped v3 RebindResponse must be rejected.");
});

RunCheck("WorkflowReviseRoundRawAndFencedDeliverIdenticalFindings", () =>
{
    const string MidSource = "def in_window(value, lower, upper):\n    return lower < value <= upper\n";
    var finding = new JsonObject
    {
        ["severity"] = "error",
        ["path"] = PathKey,
        ["finding"] = "Lower bound is still exclusive.",
        ["requestedChange"] = "Use <= on lower bound and < on upper bound."
    };

    var sharedRunId = Guid.NewGuid();
    (string CapturedReview, string CapturedFindings, string StoredReview, int Calls) ExecuteReviseFlow(Func<string, string> wrapReview)
    {
        string? capturedReview = null;
        string? capturedFindings = null;
        string? expectedStoredReview = null;
        var result = WorkflowFenceHarness.RunBuildAsync(
            proposalVersion: 2,
            oldSource: OldSource,
            responder: (prompt, pol, callIndex) =>
            {
                var stage = prompt["stage"]!.GetValue<string>();
                if (stage == "author-v2")
                {
                    if (prompt["review"] is { } deliveredReview)
                    {
                        capturedReview = deliveredReview.ToJsonString();
                        capturedFindings = deliveredReview["findings"]!.ToJsonString();
                        return new JsonObject
                        {
                            ["version"] = 2,
                            ["baseRevision"] = revision,
                            ["policy"] = pol.Digest(),
                            ["edits"] = new JsonArray(new JsonObject
                            {
                                ["path"] = PathKey,
                                ["beforeSha256"] = Sha256Hex(OldSource),
                                ["utf8"] = NewSource
                            })
                        }.ToJsonString();
                    }
                    return new JsonObject
                    {
                        ["version"] = 2,
                        ["baseRevision"] = revision,
                        ["policy"] = pol.Digest(),
                        ["edits"] = new JsonArray(new JsonObject
                        {
                            ["path"] = PathKey,
                            ["beforeSha256"] = Sha256Hex(OldSource),
                            ["utf8"] = MidSource
                        })
                    }.ToJsonString();
                }

                var reviewDiff = prompt["diff"]!.GetValue<string>();
                var reviewReport = prompt["report"]!.GetValue<string>();
                if (expectedStoredReview is null)
                {
                    var rawRevise = new JsonObject
                    {
                        ["version"] = 2,
                        ["policy"] = pol.Digest(),
                        ["diff"] = reviewDiff,
                        ["report"] = reviewReport,
                        ["disposition"] = "revise",
                        ["findings"] = new JsonArray(finding.DeepClone())
                    }.ToJsonString();
                    expectedStoredReview = wrapReview(rawRevise);
                    return expectedStoredReview;
                }

                var rawAccept = new JsonObject
                {
                    ["version"] = 2,
                    ["policy"] = pol.Digest(),
                    ["diff"] = reviewDiff,
                    ["report"] = reviewReport,
                    ["disposition"] = "accept",
                    ["findings"] = new JsonArray()
                }.ToJsonString();
                return wrapReview(rawAccept);
            },
            runId: sharedRunId).GetAwaiter().GetResult();

        Require(result.FinalState == ScheduledState.Completed,
            $"Expected completed build after revision round, got {result.FinalState}/{result.Reason}.");
        Require(result.Calls == 4, $"Expected 4 stage calls (author, review, author-revision, review-revision), got {result.Calls}.");
        Require(capturedReview is not null && capturedFindings is not null, "author-revision did not receive parsed review JSON.");
        Require(expectedStoredReview is not null && result.StagedOutputs.Values.Contains(expectedStoredReview),
            "Stored stage output must preserve the original raw/fenced review response verbatim.");
        return (capturedReview!, capturedFindings!, expectedStoredReview!, result.Calls);
    }

    var rawRun = ExecuteReviseFlow(s => s);
    var labeledRun = ExecuteReviseFlow(s => Fence(s, "json"));
    var unlabeledRun = ExecuteReviseFlow(s => Fence(s, ""));
    var upperCrlfRun = ExecuteReviseFlow(s => Fence(s, "JSON", "\r\n"));

    Require(labeledRun.CapturedReview == rawRun.CapturedReview,
        "Labeled fenced revise review must deliver identical review JSON to author-revision.");
    Require(unlabeledRun.CapturedReview == rawRun.CapturedReview,
        "Unlabeled fenced revise review must deliver identical review JSON to author-revision.");
    Require(upperCrlfRun.CapturedReview == rawRun.CapturedReview,
        "Uppercase CRLF fenced revise review must deliver identical review JSON to author-revision.");
    Require(labeledRun.CapturedFindings == rawRun.CapturedFindings,
        "Labeled fenced revise review must deliver identical findings to author-revision.");
    Require(unlabeledRun.CapturedFindings == rawRun.CapturedFindings,
        "Unlabeled fenced revise review must deliver identical findings to author-revision.");
    Require(upperCrlfRun.CapturedFindings == rawRun.CapturedFindings,
        "Uppercase CRLF fenced revise review must deliver identical findings to author-revision.");
    Require(!rawRun.StoredReview.StartsWith("```", StringComparison.Ordinal),
        "Stored evidence for raw review must keep the original raw JSON bytes.");
    Require(labeledRun.StoredReview.StartsWith("```json\n", StringComparison.Ordinal) &&
            labeledRun.StoredReview.EndsWith("\n```", StringComparison.Ordinal),
        "Stored evidence for fenced review must keep the original fenced bytes.");
});

RunCheck("WorkflowReviewAcceptsV1RawAndFenced", () =>
{
    WorkflowFenceResult ExecuteV1(Func<string, string> wrapReview) =>
        WorkflowFenceHarness.RunBuildAsync(
            proposalVersion: 1,
            oldSource: OldSource,
            responder: (prompt, pol, _) =>
            {
                var stage = prompt["stage"]!.GetValue<string>();
                if (stage == "author-v1")
                {
                    return new JsonObject
                    {
                        ["policy"] = pol.Digest(),
                        ["edits"] = new JsonArray(new JsonObject
                        {
                            ["path"] = PathKey,
                            ["beforeSha256"] = Sha256Hex(OldSource),
                            ["utf8"] = NewSource
                        })
                    }.ToJsonString();
                }

                var rawAccept = new JsonObject
                {
                    ["policy"] = pol.Digest(),
                    ["diff"] = prompt["diff"]!.GetValue<string>(),
                    ["accepted"] = true
                }.ToJsonString();
                return wrapReview(rawAccept);
            }).GetAwaiter().GetResult();

    string? rawPayload = null;
    var rawV1 = ExecuteV1(s => rawPayload = s);
    Require(rawV1.FinalState == ScheduledState.Completed && rawV1.Calls == 2,
        $"Raw v1 ReviewAccepts should complete in 2 calls, got {rawV1.FinalState}/{rawV1.Calls}.");
    Require(rawPayload is not null && rawV1.StagedOutputs.Values.Contains(rawPayload),
        "Stored raw v1 review output must preserve original raw response.");

    string? fencedPayload = null;
    var fencedV1 = ExecuteV1(s => fencedPayload = Fence(s, "json"));
    Require(fencedV1.FinalState == ScheduledState.Completed && fencedV1.Calls == 2,
        $"Fenced v1 ReviewAccepts should complete in 2 calls, got {fencedV1.FinalState}/{fencedV1.Calls}.");
    Require(fencedPayload is not null && fencedV1.StagedOutputs.Values.Contains(fencedPayload),
        "Stored v1 review output must preserve original fenced response.");

    var proseV1 = ExecuteV1(s => "Looks good:\n" + Fence(s, "json"));
    Require(proseV1.FinalState == ScheduledState.Rejected,
        $"Prose-wrapped v1 ReviewAccepts must be rejected, got {proseV1.FinalState}.");
});

Console.WriteLine($"Model JSON fence checks: {passed} passed, 0 failed, 0 skipped.");


internal sealed record WorkflowFenceResult(
    ScheduledState FinalState,
    SchedulingReason Reason,
    int Calls,
    IReadOnlyDictionary<Guid, string> StagedOutputs);

internal static class WorkflowFenceHarness
{
    public static async Task<WorkflowFenceResult> RunBuildAsync(
        int proposalVersion,
        string oldSource,
        Func<JsonObject, GeneratedBuildPolicy, int, string> responder,
        Guid? runId = null)
    {
        const string pathKey = "src/ranges.py";
        var now = new DateTimeOffset(2026, 12, 30, 18, 0, 0, TimeSpan.Zero);
        var clock = new HarnessClock(now);
        var store = new HarnessStore(now);
        var persistence = new HarnessPersistence();
        var workspace = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var requester = Guid.NewGuid();
        var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
        const string providerId = "fixture-local";

        var task = await store.TransactAsync(tx =>
        {
            if (tx.BootstrapWorkspace(workspace, admin) != SchedulingStatus.Applied) throw new Exception("bootstrap");
            if (tx.ChangeMembership(workspace, admin, requester, 0, MembershipChange.Invite) != SchedulingStatus.Applied) throw new Exception("invite");
            if (tx.ChangeMembership(workspace, requester, requester, 1, MembershipChange.Accept) != SchedulingStatus.Applied) throw new Exception("accept");
            tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromHours(1), [admin, requester])]);
            if (tx.ApplyWorkSourcePage(source, admin, 0, new([
                new("1", "FIX-48", "https://fixture.invalid/48", now, now, "rev1", "Fix range bound", null, "open", ["owner"])
            ]), now, null) != SchedulingStatus.Applied) throw new Exception("import");
            if (tx.SetSourceMapping(source, admin, "owner", requester, tx.ReadWorkSource(source, admin)!.Version) != SchedulingStatus.Applied)
                throw new Exception("mapping");
            tx.ChangeMemberCredit(workspace, admin, requester, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 1, "fixture"));
            var slot = new ResourceKey(ResourceKind.ConcurrentExecutions);
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, slot, 2));
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, providerId, slot, 2));
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, new(ResourceKind.OutputTokens), 100000));
            return tx.ReadBacklog(workspace, requester, Guid.Empty, 10)!.Value.Single();
        });

        var run = runId ?? Guid.NewGuid();
        var revision = new string('a', 40);
        var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty
            .Add(pathKey, [.. Encoding.UTF8.GetBytes(oldSource)]);
        var baseline = new EngineeringBuildJob(run, task.Revision,
            ImmutableDictionary<string, string>.Empty.Add("repository", revision),
            files, files, ["source-sha256"], TimeSpan.FromSeconds(10));
        var verifier = new HarnessVerifier();
        var policy = new GeneratedBuildPolicy(baseline, [pathKey])
        {
            VerificationPolicyDigest = verifier.PolicyDigest,
            ProposalVersion = proposalVersion
        };

        var caps = new ProviderCapabilities(
            providerId,
            ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
            CapabilitySupport.Supported,
            CapabilitySupport.Supported,
            CapabilitySupport.Supported,
            CapabilitySupport.Supported,
            CapabilitySupport.Supported,
            ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
            ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
                .Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported)
                .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, CapabilitySupport.Supported)
                .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, CapabilitySupport.Supported))
        {
            InferenceLocation = InferenceLocation.InsideDeployment,
            Funding = ExecutionFunding.Local,
            PreventsAdditionalUsageCredits = CapabilitySupport.Supported
        };
        var provider = new HarnessProvider(caps, policy, responder);
        await using var registry = new ProviderRegistry();
        registry.Register(caps, true, _ => Task.FromResult<IProviderCapabilitySource>(provider));

        var plans = new HarnessPlans(now, providerId, policy);
        var outputs = new HarnessOutputs();
        var candidates = new HarnessCandidates();
        var service = new EngineeringWorkflowService(store, persistence, registry, plans, plans, clock,
            backend: verifier, outputs: outputs, generatedCandidates: candidates);

        var submitted = await service.SubmitAsync(workspace, task.Id, requester, run, WorkflowMode.Build, default);
        if (submitted.Status != SchedulingStatus.Applied || submitted.Job is null)
            throw new Exception($"Submit failed: {submitted.Status}/{submitted.Reason}");
        if (submitted.Job.State == ScheduledState.AwaitingClarification)
        {
            var q = store.Snapshot.Clarifications.Last(e => e.JobId == run);
            await store.TransactAsync(tx => tx.AnswerQuestion(run, q.Version, q.Inputs.Authority.Scope, requester,
                new Dictionary<string, string> { ["acceptance"] = "regression" }));
        }

        var (done, _) = await service.ContinueAsync(workspace, task.Id, requester, run, default);
        var finalJob = done.Job ?? store.Snapshot.Jobs.Single(j => j.Work.Id == run);
        return new(finalJob.State, finalJob.Reason, provider.Calls, outputs.Staged);
    }

    private sealed class HarnessClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class HarnessStore(DateTimeOffset now) : IAtomicSchedulingStorage, IDispatchHandoffStorage
    {
        private readonly object gate = new();
        public SchedulingSnapshot Snapshot { get; private set; } = SchedulingSnapshot.Empty;

        public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default)
        {
            lock (gate) return Task.FromResult(Snapshot);
        }

        public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
        {
            lock (gate)
            {
                var tx = new SchedulingTransaction(Snapshot, now);
                var result = transition(tx);
                Snapshot = tx.Snapshot;
                return Task.FromResult(result);
            }
        }

        public Task<Task<T>?> BeginDispatchHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
            Func<CancellationToken, Task<T>> begin, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                var authority = new SchedulingTransaction(Snapshot, now);
                return Task.FromResult(authority.MayBeginProviderHandoff(lease, dispatch) ? begin(token) : null);
            }
        }
    }

    private sealed class HarnessPersistence : IOrchestrationPersistence
    {
        private readonly ConcurrentDictionary<Guid, ExecutionRecord> records = new();

        public Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord execution, CancellationToken token) =>
            Task.FromResult(records.TryAdd(execution.ExecutionId, execution)
                ? PersistenceWriteResult.Applied : PersistenceWriteResult.AlreadyApplied);

        public Task<PersistenceWriteResult> StartExecutionAsync(Guid id, long version, Guid attemptId, DateTimeOffset at,
            ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken token)
        {
            records[id] = records[id].Start(version, attemptId, at);
            return Task.FromResult(PersistenceWriteResult.Applied);
        }

        public Task<PersistenceWriteResult> FinishExecutionAsync(Guid id, long version, DateTimeOffset at,
            ExecutionCompletion completion, ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken token)
        {
            records[id] = records[id].Finish(version, at, completion);
            return Task.FromResult(PersistenceWriteResult.Applied);
        }

        public Task<ExecutionRecord?> GetExecutionAsync(Guid id, CancellationToken token) =>
            Task.FromResult(records.GetValueOrDefault(id));
        public Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata project, CancellationToken token) => throw new NotSupportedException();
        public Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata task, CancellationToken token) => throw new NotSupportedException();
        public Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation observation, CancellationToken token) => throw new NotSupportedException();
        public Task<HistoryPage<ExecutionRecord, HistoryCursor>> ReadExecutionHistoryAsync(string taskId, string? projectId, HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
        public Task<HistoryPage<PersistedStageEvidence, StageHistoryQuery>> ReadStageHistoryAsync(Guid id, StageHistoryQuery query, CancellationToken token) => throw new NotSupportedException();
        public Task<HistoryPage<ProviderQuotaObservation, HistoryCursor>> ReadQuotaHistoryAsync(string providerId, HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class HarnessVerifier : IPureSourceBuildVerifier
    {
        public string PolicyDigest { get; } = new string('B', 64);
        public bool ContainmentApproved => true;
        public bool SupportsChecks(ImmutableHashSet<string> checks) => checks.SetEquals(["source-sha256"]);
        public JsonObject DescribeChecks() => new() { ["source-sha256"] = "synthetic-check" };
        public Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
            Func<CancellationToken, Task<bool>> checkpoint, CancellationToken cancellationToken) =>
            Task.FromResult(ImmutableArray.Create(new EngineeringCheckEvidence("source-sha256", 0)));
    }

    private sealed class HarnessOutputs : IEngineeringOutputStore
    {
        public ConcurrentDictionary<Guid, string> Staged { get; } = new();
        public Task StageAsync(Guid dispatch, string response, CancellationToken token)
        {
            Staged[dispatch] = response;
            return Task.CompletedTask;
        }
        public Task<string?> ReadAsync(Guid dispatch, CancellationToken token) =>
            Task.FromResult(Staged.GetValueOrDefault(dispatch));
    }

    private sealed class HarnessCandidates : IEngineeringReviewStore
    {
        private readonly ConcurrentDictionary<Guid, ReviewedBuild> reviews = new();
        public Task<string> StageAsync(EngineeringCandidate candidate, CancellationToken token) =>
            Task.FromResult($"t04-candidate:{candidate.DiffDigest}");
        public Task<string> StageReviewAsync(ReviewedBuild build, CancellationToken token)
        {
            reviews[build.Candidate.Run] = build;
            return Task.FromResult($"t04-candidate:{build.Candidate.DiffDigest}");
        }
        public Task<EngineeringCandidate?> ReadAcceptedAsync(SchedulingSnapshot snapshot, Guid run, CancellationToken token) =>
            Task.FromResult(reviews.TryGetValue(run, out var r) ? r.Candidate : null);
        public Task<ReviewedBuild?> ReadReviewAsync(EngineeringCandidate accepted, CancellationToken token) =>
            Task.FromResult(reviews.GetValueOrDefault(accepted.Run));
    }

    private sealed class HarnessProvider(
        ProviderCapabilities capabilities,
        GeneratedBuildPolicy policy,
        Func<JsonObject, GeneratedBuildPolicy, int, string> responder)
        : IProviderCapabilitySource, IExecutionProvider, IProviderHealthCheck
    {
        public int Calls { get; private set; }
        public ProviderCapabilities Capabilities => capabilities;
        public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));

        public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            var prompt = JsonNode.Parse(request.Prompt)!.AsObject();
            var answer = responder(prompt, policy, Calls);
            return Task.FromResult(new ExecutionResult(ExecutionStatus.Succeeded, null, answer,
                new(10, 0, null, 20, null), TimeSpan.Zero, null) { LocalComputeSlotsUsed = 1 });
        }
    }

    private sealed class HarnessPlans(
        DateTimeOffset now,
        string providerId,
        GeneratedBuildPolicy policy)
        : IEngineeringWorkflowPlans, IEngineeringStagePlans, IGeneratedEngineeringCatalog, IEngineeringWorkflowEstimate
    {
        private readonly ConcurrentDictionary<Guid, EngineeringSubmissionPlan> plans = new();

        public Task<GeneratedBuildPolicy?> ResolveBuildPolicyAsync(StepInputAuthority authority, Guid run, CancellationToken token) =>
            Task.FromResult<GeneratedBuildPolicy?>(policy);

        public MemberUsageQuote? Find(ScheduledWork work) =>
            new("fixture-v1", now, now.AddHours(1), 0, true);

        public Task<EngineeringSubmissionPlan?> PrepareAsync(StepInputAuthority requester, WorkflowMode mode, Guid run,
            CancellationToken token)
        {
            var isBuild = mode == WorkflowMode.Build;
            var repo = new StepInputSource(ContextOrigin.Repository, "fixture");
            var req = new StepInputRequirement("ready", "Ready?", TimeSpan.FromHours(1), [repo], ["yes"]);
            var ev = new StepInputEvidence(requester.Scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, "v1"));
            var step = new EngineeringWorkflowStep(
                new(1, "v1", isBuild ? "build" : "stage", mode, Enum.GetValues<WorkflowBoundary>().ToImmutableArray(), [req]),
                ["repository"], [], [providerId], [], 2048, 0m, isBuild ? ["source-sha256"] : []);
            var action = new EngineeringWorkflowAction(
                mode, providerId, ExecutionMode.PureInference,
                ["repository"], [], isBuild ? ["source-sha256"] : [], 512, isBuild, false)
            {
                BuildInputDigest = isBuild ? policy.Digest() : null
            };
            var work = new ScheduledWork(run, providerId, requester.Scope.Task, null,
                $"fixture:{run:N}", requester.Scope.Revision, ExecutionFunding.Local,
                [new(new(ResourceKind.ConcurrentExecutions), 1), new(new(ResourceKind.OutputTokens), 512)], now);
            var plan = new EngineeringSubmissionPlan(work, step, action, [ev]);
            plans[run] = plan;
            return Task.FromResult<EngineeringSubmissionPlan?>(plan);
        }

        public Task<EngineeringInferencePlan?> ResolveAsync(ScheduledWork work, ScheduledStepInputs current, CancellationToken token)
        {
            if (!plans.TryGetValue(work.Id, out var plan)) return Task.FromResult<EngineeringInferencePlan?>(null);
            var route = new RouteIdentity(work.ProviderId, "fixture-model");
            var requirements = new TaskExecutionRequirements(ExecutionMode.PureInference);
            var authorization = new ExecutionAuthorisation { AllowedModes = [ExecutionMode.PureInference] };
            var spending = new SpendingAuthorisation { RequireNoUsageCreditConsumption = true };
            var budget = new BudgetPolicy { MaximumOutputTokens = 512 };
            var estimate = new EstimatedExecutionResources { LocalComputeSlots = 1, OutputTokens = 512 };
            var routing = new RoutingRequest(work.TaskId, "fixture-bug", now, requirements, authorization, budget,
                spending, new("fixture-preferences"),
                [new(route, "fixture-snapshot", now, true, true, true, true, estimate) { LocalComputeSlotsAvailable = 1 }],
                new("fixture-comparison", "fixture-bug", ExecutionMode.PureInference, ["one", "two"],
                    [new(route, "one", "fixture-review", now, true, TimeSpan.FromSeconds(1), 15),
                     new(route, "two", "fixture-review", now, true, TimeSpan.FromSeconds(1), 20)]));
            var execution = new CoordinatedExecutionRequest(work.ProviderId, work.TaskId,
                ExecutionRequest.ForPureInference("{}", route.Model), requirements, authorization, budget,
                spending, estimate, TimeSpan.FromSeconds(10)) { LocalComputeSlotsAvailable = 1 };
            return Task.FromResult<EngineeringInferencePlan?>(new(plan.Step, plan.Action, routing, execution));
        }

        public Task<EngineeringSubmissionPlan?> PrepareStageAsync(StepInputAuthority authority, Guid child, Guid parent,
            CancellationToken token) => PrepareAsync(authority, WorkflowMode.Analyze, child, token);

        public Task<EngineeringInferencePlan?> ResolveStageAsync(ScheduledWork child, ScheduledStepInputs inputs,
            Guid parent, CancellationToken token) => ResolveAsync(child, inputs, token);
    }
}
