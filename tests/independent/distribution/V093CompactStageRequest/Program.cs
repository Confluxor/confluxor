using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;

// Adversarial and exact-boundary coverage for compact stage requests (C1) and for the
// classification that lets a Build block with InputLimitExceeded instead of a deadline (C2).
const string model = "gpt-6.2-sol";
var passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    passed++;
    Console.WriteLine("PASS " + name);
}

var strict = new UTF8Encoding(false, true);
string[] adversarial =
[
    "",
    "plain ascii letters and digits 0123456789",
    "<script>alert('x')</script> & a+b=c `tick`",
    "\"quoted\" \\back\\slash\\ \"\\\"\"",
    "line\nfeed\r\ncarriage\ttab\fform\bback",
    string.Concat(Enumerable.Range(0, 32).Select(c => (char)c)) + "\u007f",
    "\u2028line separator\u2029paragraph separator",
    "\ufeffbyte order mark and \u200b zero width and \u202e right-to-left override",
    "é ü ß ñ Ω Ж ع ש",
    "中文 日本語 한국어 ไทย",
    "😀🚀 𐐷 𝄞 supplementary",
    "\ue000\uf8ff private use and \u0378 unassigned",
    "e\u0301 combining and \u0915\u094d\u0937 conjunct",
    "public static string F() => \"<a href=\\\"x\\\">\" + '\\'' + \"&amp;\";\n// comment <T>\n",
    "{\"nested\":\"json \\\"inside\\\" <a> & \\u003C\"}",
    "\\u003C literal escape text \\u0022 and \\\\u0041",
    new string('<', 4096) + new string('"', 4096) + new string('\\', 4096) + new string('é', 2048),
    "ends with backslash \\",
];

var stageRequests = adversarial.Select(text => (JsonObject)JsonNode.Parse("""
    {"stage":"review-v3","policy":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
     "numbers":[0,-1,1.5,-2.25e-7,12345678901234567890,1E+300],"flags":[true,false,null],
     "edits":[{"path":"src/A.cs","utf8":""},{"path":"README.md","utf8":null}],"task":{"title":"","body":""}}
    """)!).ToArray();
for (var index = 0; index < adversarial.Length; index++)
{
    var request = stageRequests[index];
    request["edits"]![0]!["utf8"] = adversarial[index];
    request["task"]!["title"] = adversarial[index];
    request["task"]!["body"] = adversarial[(index + 1) % adversarial.Length];
    request[adversarial[index] is { Length: > 0 and < 200 } key ? key : "key"] = adversarial[index];
}

// 1. Semantics: the compact text parses to exactly the same JSON value, and re-encoding it with the
//    historical default encoder reproduces the historical bytes exactly.
var semantic = true;
var legacyReproduced = true;
var neverLarger = true;
var strictlySmaller = 0;
var noRawSeparators = true;
var validUtf8 = true;
foreach (var request in stageRequests)
{
    var legacy = request.ToJsonString();
    var compact = CompactJson.Serialize(request);
    var parsed = JsonNode.Parse(compact);
    semantic &= JsonNode.DeepEquals(parsed, request) && JsonNode.DeepEquals(parsed, JsonNode.Parse(legacy));
    legacyReproduced &= parsed!.ToJsonString() == legacy;
    var compactBytes = Encoding.UTF8.GetByteCount(compact);
    var legacyBytes = Encoding.UTF8.GetByteCount(legacy);
    neverLarger &= compactBytes <= legacyBytes;
    if (compactBytes < legacyBytes) strictlySmaller++;
    noRawSeparators &= !compact.Any(c => c < 0x20 || c is '\u2028' or '\u2029' || char.IsSurrogate(c));
    validUtf8 &= strict.GetString(CompactJson.SerializeToUtf8Bytes(request)) == compact;
}
Check(semantic, "compact stage requests parse to the identical JSON value for every adversarial class");
Check(legacyReproduced, "re-encoding the compact text with the default encoder reproduces the historical bytes");
Check(neverLarger && strictlySmaller >= 10, "compact text is never larger and shrinks every escaped class");
Check(noRawSeparators, "controls, line separators and supplementary characters stay escaped");
Check(validUtf8, "compact bytes are strict UTF-8 and equal the string form");

// 2. The transmitted envelope: the provider receives exactly the stage request as its content.
var exactContent = true;
var memberOrder = true;
var envelopeSmaller = true;
foreach (var request in stageRequests)
{
    var prompt = CompactJson.Serialize(request);
    var wire = OpenAiResponsesProvider.SubscriptionPayload(model, prompt);
    using var document = JsonDocument.Parse(wire);
    var root = document.RootElement;
    exactContent &= root.GetProperty("model").GetString() == model &&
        root.GetProperty("input").GetArrayLength() == 1 &&
        root.GetProperty("input")[0].GetProperty("role").GetString() == "user" &&
        root.GetProperty("input")[0].GetProperty("content").GetString() == prompt &&
        root.GetProperty("store").GetBoolean() == false && root.GetProperty("stream").GetBoolean();
    memberOrder &= root.EnumerateObject().Select(p => p.Name).SequenceEqual(["model", "input", "store", "stream"]) &&
        root.GetProperty("input")[0].EnumerateObject().Select(p => p.Name).SequenceEqual(["role", "content"]);
    var legacyWire = JsonSerializer.SerializeToUtf8Bytes(new { model, input = new[] { new { role = "user", content = request.ToJsonString() } },
        store = false, stream = true });
    envelopeSmaller &= wire.Length <= legacyWire.Length;
}
Check(exactContent, "the envelope content is exactly the compact stage request");
Check(memberOrder, "the envelope keeps the historical member order");
Check(envelopeSmaller, "compact envelopes never exceed the historical double-escaped envelopes");
var asciiPrompt = "plain request without escaped characters 123";
Check(OpenAiResponsesProvider.SubscriptionPayload(model, asciiPrompt).SequenceEqual(
        JsonSerializer.SerializeToUtf8Bytes(new { model, input = new[] { new { role = "user", content = asciiPrompt } },
            store = false, stream = true })),
    "an unescaped prompt keeps the historical envelope bytes");

// 3. F-scale shape: a quote- and markup-heavy C# review subject is materially smaller.
var csharp = string.Concat(Enumerable.Repeat(
    "        Check(help.Contains(\"<workspace> <task>\") && args[0] == \"--json\" && x < y && a + b > c, \"usage\");\n", 600));
var fRequest = new JsonObject { ["stage"] = "review-v3", ["edits"] = new JsonArray(new JsonObject { ["path"] = "src/X.cs", ["utf8"] = csharp }) };
var fLegacyWire = JsonSerializer.SerializeToUtf8Bytes(new { model, input = new[] { new { role = "user", content = fRequest.ToJsonString() } },
    store = false, stream = true }).Length;
var fCompactWire = OpenAiResponsesProvider.SubscriptionPayload(model, CompactJson.Serialize(fRequest)).Length;
Check(fCompactWire * 100 < fLegacyWire * 75, $"markup-heavy source shrinks by more than a quarter ({fLegacyWire} -> {fCompactWire} bytes)");

// 4. Credential screening still sees the compact text.
var credentialRequest = new JsonObject { ["edits"] = new JsonArray(new JsonObject
    { ["utf8"] = "<x>\n-----BEGIN RSA PRIVATE KEY-----\n\"" + "Authorization: Bearer abc</x>" }) };
Check(ContextDisclosure.ContainsCredential(CompactJson.Serialize(credentialRequest)) &&
    ContextDisclosure.ContainsCredential(credentialRequest.ToJsonString()), "credential screening is unchanged by compaction");

// 5. Exact byte and word boundaries are measured on the compact transmitted bytes.
var limits = new SubscriptionInputLimits(2000, 16384);
var overhead = OpenAiResponsesProvider.SubscriptionPayload(model, "").Length;
SubscriptionPayloadFit Fit(string text, SubscriptionInputLimits? bound = null) =>
    ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, text, bound ?? limits);
var asciiLimit = new string('x', 16384 - overhead);
Check(Fit(asciiLimit) == SubscriptionPayloadFit.Fits &&
    ProviderPreventiveLimits.LocalSubscriptionPayload(model, asciiLimit, limits)?.Length == 16384, "exactly 16384 envelope bytes fit");
Check(Fit(asciiLimit + "x") == SubscriptionPayloadFit.ExceedsLimit &&
    ProviderPreventiveLimits.LocalSubscriptionPayload(model, asciiLimit + "x", limits) is null, "16385 envelope bytes exceed the limit");
// '<' is one byte in compact text, six in the historical encoding.
var markupLimit = new string('<', 16384 - overhead);
Check(Fit(markupLimit) == SubscriptionPayloadFit.Fits && Fit(markupLimit + "<") == SubscriptionPayloadFit.ExceedsLimit,
    "markup is measured at its compact size at the exact boundary");
// '"' is two bytes in the envelope; 'é' is two raw UTF-8 bytes.
var quoteBudget = 16384 - overhead;
var quotes = new string('"', quoteBudget / 2) + (quoteBudget % 2 == 1 ? "x" : "");
Check(Fit(quotes) == SubscriptionPayloadFit.Fits && Fit(quotes + "x") == SubscriptionPayloadFit.ExceedsLimit,
    "escaped quotes count two envelope bytes at the exact boundary");
var accents = new string('é', quoteBudget / 2) + (quoteBudget % 2 == 1 ? "x" : "");
Check(Fit(accents, new(65536, 16384)) == SubscriptionPayloadFit.Fits &&
    Fit(accents + "x", new(65536, 16384)) == SubscriptionPayloadFit.ExceedsLimit, "literal non-ASCII counts its UTF-8 bytes at the exact boundary");
var emoji = string.Concat(Enumerable.Repeat("😀", (16384 - overhead) / 12));
var emojiBytes = OpenAiResponsesProvider.SubscriptionPayload(model, emoji).Length;
Check(emojiBytes == overhead + 12 * ((16384 - overhead) / 12) && Fit(emoji) == SubscriptionPayloadFit.Fits &&
    Fit(emoji + new string('x', 16384 - emojiBytes + 1)) == SubscriptionPayloadFit.ExceedsLimit,
    "escaped supplementary characters still count their escaped bytes");
var words = string.Join(' ', Enumerable.Repeat("word", 2000));
Check(Fit(words) == SubscriptionPayloadFit.Fits && Fit(words + " last") == SubscriptionPayloadFit.ExceedsLimit,
    "exactly 2000 words fit and 2001 exceed the limit");
Check(Fit(new string('x', 16385)) == SubscriptionPayloadFit.ExceedsLimit, "an input longer than the byte limit exceeds it");
Check(Fit("\ud800") == SubscriptionPayloadFit.Invalid && Fit("  ") == SubscriptionPayloadFit.Invalid &&
    Fit("text", new(0, 16384)) == SubscriptionPayloadFit.Invalid, "invalid text or limits are refusals, not limit excesses");
var personal = new SubscriptionInputLimits(32768, 262144);
var personalOverhead = OpenAiResponsesProvider.SubscriptionPayload(model, "").Length;
var personalLimit = new string('a', 262144 - personalOverhead);
Check(ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, personalLimit, personal, personalBuild: true) == SubscriptionPayloadFit.Fits &&
    ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, personalLimit + "a", personal, personalBuild: true) ==
        SubscriptionPayloadFit.ExceedsLimit, "the personal 262144-byte wire limit is exact");

// 6. Carried author evidence bounds.
var evidence = "regression-and-docs exit 1: test_parser_contract_and_coverage failed <mismatch> \"route\"";
Check(BuildAuthorCarryover.AcceptsReviewEvidence(evidence) && BuildAuthorCarryover.AcceptsReviewEvidence(new string('e', 4096)) &&
    !BuildAuthorCarryover.AcceptsReviewEvidence(new string('e', 4097)) &&
    !BuildAuthorCarryover.AcceptsReviewEvidence(new string('é', 2049)) && BuildAuthorCarryover.AcceptsReviewEvidence(new string('é', 2048)) &&
    !BuildAuthorCarryover.AcceptsReviewEvidence("") && !BuildAuthorCarryover.AcceptsReviewEvidence(" \n") &&
    !BuildAuthorCarryover.AcceptsReviewEvidence("nul\0byte") && !BuildAuthorCarryover.AcceptsReviewEvidence("\ud800") &&
    !BuildAuthorCarryover.AcceptsReviewEvidence("Authorization: Bearer abcdef"), "review evidence is non-empty strict UTF-8 of at most 4096 bytes without credentials");
var carried = new BuildAuthorCarryover(1, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('a', 64), new string('b', 64));
var withEvidence = carried.WithReviewEvidence(evidence);
Check(carried.Valid && withEvidence.Valid && withEvidence.ReviewEvidenceSha256 == BuildAuthorCarryover.Sha256(evidence) &&
    !(withEvidence with { ReviewEvidence = evidence + "!" }).Valid && !(carried with { OutputDigest = new string('A', 64) }).Valid &&
    !(carried with { Version = 2 }).Valid && !(carried with { Dispatch = Guid.Empty }).Valid &&
    withEvidence.WithReviewEvidence(null) == carried, "a carried author record validates its identity and evidence digest");
var roundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(withEvidence), typeof(BuildAuthorCarryover)) as BuildAuthorCarryover;
Check(roundTrip == withEvidence, "a carried author record round-trips through JSON");

Console.WriteLine($"Compact stage requests: {passed} passed, 0 failed, 0 skipped.");
return 0;
