using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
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

Console.WriteLine($"Model JSON fence checks: {passed} passed, 0 failed, 0 skipped.");
