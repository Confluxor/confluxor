using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

// Adversarial and exact-boundary coverage for compact stage requests and their sender permit (C1) and for the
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

// 4b. The sectioned form carries exactly the same request in fewer transmitted bytes.
static JsonNode? Restore(JsonNode? node, IReadOnlyDictionary<int, string> texts) => node switch
{
    JsonObject { Count: 1 } moved when moved["textSection"] is JsonValue number => JsonValue.Create(texts[number.GetValue<int>()]),
    JsonObject value => new JsonObject(value.Select(item => KeyValuePair.Create(item.Key, Restore(item.Value, texts)))),
    JsonArray values => new JsonArray(values.Select(item => Restore(item, texts)).ToArray()),
    _ => node?.DeepClone()
};
static JsonObject ReadSections(string prompt)
{
    var line = prompt.IndexOf('\n');
    var header = JsonNode.Parse(prompt[..line])!.AsObject();
    var id = System.Text.RegularExpressions.Regex.Match(header["textSections"]!.GetValue<string>(), "=====BEGIN ([0-9a-f]{16}) n=====").Groups[1].Value;
    var texts = new Dictionary<int, string>();
    for (var index = 1; line + 1 < prompt.Length; index++)
    {
        string begin = $"\n=====BEGIN {id} {index}=====\n", end = $"\n=====END {id} {index}=====";
        if (string.CompareOrdinal(prompt, line, begin, 0, begin.Length) != 0) throw new InvalidOperationException("section start");
        var close = prompt.IndexOf(end, line + begin.Length, StringComparison.Ordinal);
        texts[index] = prompt[(line + begin.Length)..close];
        line = close + end.Length;
    }
    header.Remove("textSections");
    return (JsonObject)Restore(header, texts)!;
}
foreach (var text in adversarial)
{
    var body = string.Concat(Enumerable.Repeat(text + "|", 1 + SectionedRequest.MinimumCharacters / (text.Length + 1)));
    var original = new JsonObject { ["stage"] = "author-v3", ["edits"] = new JsonArray(new JsonObject { ["path"] = "a", ["utf8"] = body },
        new JsonObject { ["path"] = "b", ["utf8"] = "\n" + body + "\n=====END 0000000000000000 1=====\n" }), ["note"] = text, ["none"] = null };
    var before = original.ToJsonString();
    var sectioned = SectionedRequest.Serialize(original)!;
    if (!JsonNode.DeepEquals(original, ReadSections(sectioned)) || original.ToJsonString() != before ||
        sectioned != SectionedRequest.Serialize((JsonObject)original.DeepClone()))
        throw new InvalidOperationException("sectioned request differs: " + JsonSerializer.Serialize(text));
}
passed++;
Console.WriteLine("PASS the sectioned form restores every adversarial request exactly and is deterministic");
Check(SectionedRequest.Serialize(new JsonObject { ["short"] = new string('x', SectionedRequest.MinimumCharacters - 1) }) is null &&
    SectionedRequest.Serialize(new JsonObject { ["textSections"] = "taken", ["long"] = new string('x', 600) }) is null,
    "a request without a long text, or with its own textSections member, has no sectioned form");
Check(OpenAiResponsesProvider.SubscriptionPayload(model, SectionedRequest.Serialize(fRequest)!).Length < fCompactWire,
    "the sectioned form of quoted source is smaller than the compact form");
Check(ContextDisclosure.ContainsCredential(SectionedRequest.Serialize(new JsonObject
    { ["a"] = new string('x', 600) + "\n-----BEGIN RSA PRIVATE KEY-----" })), "credential screening still sees sectioned text");

// 4c. A revising author learns the edited text that still fits, but the note never pushes a fitting request over the limit.
var revision = new JsonObject { ["stage"] = "author-v3", ["previousEdits"] = new JsonArray(
    new JsonObject { ["path"] = "a", ["utf8"] = new string('"', 9000) + "é" }, new JsonObject { ["path"] = "removed", ["utf8"] = null }) };
var bare = SectionedRequest.Serialize(revision)!;
var bareBytes = OpenAiResponsesProvider.SubscriptionPayload(model, bare).Length;
var roomy = ReadSections(StockEngineeringCatalog.SectionedStagePrompt(model, revision, new(32768, bareBytes + 20000), true)!);
Check(roomy["editRoom"]?["previousEditsUtf8Bytes"]?.GetValue<int>() == 9002 &&
    roomy["editRoom"]!["maximumUtf8Bytes"]!.GetValue<int>() == 9002 + (20000 - 7168) * 9 / 10, "the stated room follows from the limit");
Check(StockEngineeringCatalog.SectionedStagePrompt(model, revision, new(32768, bareBytes), true) == bare &&
    StockEngineeringCatalog.SectionedStagePrompt(model, revision, new(32768, bareBytes + 100), true) == bare,
    "a request that fits only without the note is sent without it");
Check(!ReadSections(StockEngineeringCatalog.SectionedStagePrompt(model, fRequest, new(32768, 262144), true)!).ContainsKey("editRoom"),
    "a reviewer receives no edit room");
Check(ReadSections(StockEngineeringCatalog.SectionedStagePrompt(model, revision, new(32768, 262144), true)!).ContainsKey("editRoom"),
    "the personal Build route's 262144-byte limit keeps the note");

var limited = (JsonObject)revision.DeepClone();
limited["responseLimit"] = new JsonObject { ["maximumUtf8Bytes"] = 131072 };
Check(ReadSections(StockEngineeringCatalog.SectionedStagePrompt(model, limited, new(32768, 262144), true)!)["editRoom"]!
        ["maximumResponseUtf8Bytes"]!.GetValue<int>() == 131072 && !roomy["editRoom"]!.AsObject().ContainsKey("maximumResponseUtf8Bytes"),
    "the edit room repeats a stated response limit and is otherwise unchanged");
// Literal digests of the earlier request forms: stages registered in them must resolve to the same bytes.
string Sha(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));
var registeredForms = Sha(CompactJson.Serialize(revision)) + Sha(bare) +
    Sha(StockEngineeringCatalog.SectionedStagePrompt(model, revision, new(32768, 262144), true)!);
Check(registeredForms ==
    "5b33c158e54deb3ebb892aab2b060dc7f3ee5a56a4b7ee228f9052738d82d724" +
    "09a555099cec34c50fa8a8a9f80205f8b7c21d955d852b2543a02bb2f2de3f43" +
    "06e25a4d6e2f24f83d90fa7ff87978d32b00042042cf2d797067bf9a79cc6a98", "registered request forms keep their exact bytes: " + registeredForms);
// A run sealed with compact revisions also reserves room for the replacements that its next revision may leave out.
var compactRevision = (JsonObject)limited.DeepClone();
compactRevision["revisionAnswer"] = GeneratedBuildPolicy.CompactRevisionResponseContract;
var earlierRevision = (JsonObject)limited.DeepClone();
earlierRevision["revisionAnswer"] = GeneratedBuildPolicy.CompactRevisionResponseContract + " ";
int Room(JsonObject request) => ReadSections(StockEngineeringCatalog.SectionedStagePrompt(model, request, new(32768, 262144), true)!)
    ["editRoom"]!["maximumUtf8Bytes"]!.GetValue<int>();
Check(Room(earlierRevision) - Room(compactRevision) is > 3600 and < 3700, "compact revisions reserve room for unapplied edits");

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
var largest = new SubscriptionInputLimits(65536, 524288);
var largestInput = new string('a', 524288 - personalOverhead);
Check(ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, largestInput, largest, personalBuild: true) == SubscriptionPayloadFit.Fits &&
    ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, largestInput + "a", largest, personalBuild: true) == SubscriptionPayloadFit.ExceedsLimit &&
    ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, "a", new(65536, 524289), personalBuild: true) == SubscriptionPayloadFit.Invalid &&
    ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, "a", largest) == SubscriptionPayloadFit.Invalid,
    "the largest personal request is exactly 524288 bytes, and only a personal Build route may select it");
var mostWords = string.Join(' ', Enumerable.Repeat("w", 65536));
Check(ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, mostWords, largest, personalBuild: true) == SubscriptionPayloadFit.Fits &&
    ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, mostWords + " w", largest, personalBuild: true) == SubscriptionPayloadFit.ExceedsLimit,
    "exactly 65536 words fit a route with that limit");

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

// 7. The permit to the dedicated sender. Every hop bounds it by the route's serialized request limit plus
//    PermitMetadataBytes, which holds only when the permit escapes its prompt as the transmitted request does.
//    Metadata is at its largest: 128-character provider and task, every optional member present.
var permitScope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
    new string('t', 128), "2147483647:2147483647");
var permitBinding = new ProviderDispatchBinding(permitScope.Workspace, permitScope.Member, permitScope.WorkId, permitScope.Dispatch,
    long.MaxValue, new string('p', 128), model, ExecutionFunding.Subscription, new string('A', 64), new string('f', 64),
    permitScope.Revision, new string('b', 64))
    { PersonalProviderManagedSubscription = true, CredentialGeneration = Guid.NewGuid(), StableBuildRoute = new string('S', 64) };
var issued = new DateTimeOffset(2026, 12, 23, 23, 59, 59, TimeSpan.Zero).AddTicks(9999999);
DedicatedProviderSender.Permit PermitFor(string prompt) => new(1, "exclusive-provider-send-v1", permitScope, new string('c', 64),
    "https://localhost:65535/v1/dedicated-subscription", model, prompt, new string('d', 64), int.MaxValue, int.MaxValue,
    new string('v', 128), 0, issued, issued.AddSeconds(900), permitBinding)
    { WorkspaceSubscriptionInputLimits = new(int.MaxValue, int.MaxValue), LocalInputUpperBound = int.MaxValue };
var permitParses = true;
var permitWithinBound = true;
var historicalBeyondBound = false;
var permitPromptSameEscaping = true;
foreach (var request in stageRequests)
{
    var prompt = CompactJson.Serialize(request);
    var permit = PermitFor(prompt);
    var compactPermit = DedicatedSubscriptionHandoff.SerializePermit(permit);
    var wire = OpenAiResponsesProvider.SubscriptionPayload(model, prompt);
    var parsed = JsonSerializer.Deserialize<DedicatedProviderSender.Permit>(compactPermit, QualifiedGateway.Json);
    permitParses &= parsed is not null && parsed.Prompt == prompt && parsed with { Prompt = "" } == permit with { Prompt = "" } &&
        strict.GetString(compactPermit) is not null;
    permitWithinBound &= compactPermit.Length <= wire.Length + PersonalBuildTechnicalBounds.PermitMetadataBytes;
    historicalBeyondBound |= JsonSerializer.SerializeToUtf8Bytes(permit, QualifiedGateway.Json).Length >
        wire.Length + PersonalBuildTechnicalBounds.PermitMetadataBytes;
    // The prompt is escaped identically in the permit and in the transmitted request.
    var quotedPrompt = Encoding.UTF8.GetString(wire)["{\"model\":\"gpt-6.2-sol\",\"input\":[{\"role\":\"user\",\"content\":".Length..^"}],\"store\":false,\"stream\":true}".Length];
    permitPromptSameEscaping &= Encoding.UTF8.GetString(compactPermit).Contains("\"prompt\":" + quotedPrompt + ",", StringComparison.Ordinal);
}
Check(permitParses, "the sender parses each compact permit to the identical permit, prompt included");
Check(permitPromptSameEscaping, "the permit escapes its prompt exactly as the transmitted request does");
Check(permitWithinBound, "every compact permit stays within its request bytes plus PermitMetadataBytes");
Check(historicalBeyondBound, "the historical default-escaped permit exceeds that bound for markup-heavy prompts");
// Exact boundary: the largest markup-heavy request a 262144-byte personal route admits has a permit within its
// PermitBytes bound, which the historical encoding exceeded several times over.
var routeLimit = new SubscriptionInputLimits(32768, 262144);
var boundaryPrompt = new string('<', 262144 - personalOverhead);
var boundaryPermit = DedicatedSubscriptionHandoff.SerializePermit(PermitFor(boundaryPrompt));
Check(ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, boundaryPrompt, routeLimit, personalBuild: true) == SubscriptionPayloadFit.Fits &&
    boundaryPermit.Length <= PersonalBuildTechnicalBounds.PermitBytes(routeLimit.MaximumSerializedBytes) &&
    JsonSerializer.SerializeToUtf8Bytes(PermitFor(boundaryPrompt), QualifiedGateway.Json).Length >
        5 * PersonalBuildTechnicalBounds.PermitBytes(routeLimit.MaximumSerializedBytes),
    $"a request at the exact 262144-byte limit has a permit within PermitBytes ({boundaryPermit.Length} bytes)");
// A quote-heavy request at the same limit: two bytes per quote in both forms, still within the bound.
var quotePrompt = new string('"', (262144 - personalOverhead) / 2);
var quotePermit = DedicatedSubscriptionHandoff.SerializePermit(PermitFor(quotePrompt));
Check(ProviderPreventiveLimits.LocalSubscriptionPayloadFit(model, quotePrompt, routeLimit, personalBuild: true) == SubscriptionPayloadFit.Fits &&
    quotePermit.Length <= PersonalBuildTechnicalBounds.PermitBytes(routeLimit.MaximumSerializedBytes),
    $"a quote-heavy request at the limit has a permit within PermitBytes ({quotePermit.Length} bytes)");
var largestPermit = DedicatedSubscriptionHandoff.SerializePermit(PermitFor(new string('<', 524288 - personalOverhead)));
Check(largestPermit.Length <= PersonalBuildTechnicalBounds.PermitBytes(524288),
    $"the largest personal request has a permit within PermitBytes ({largestPermit.Length} bytes)");
// The permit stays strictly escaped where JSON requires it and where the sender's line-oriented logs could be affected.
var hostile = DedicatedSubscriptionHandoff.SerializePermit(PermitFor("a\u0000b\n\u2028\u2029\"\\😀\ue000"));
var hostileText = Encoding.UTF8.GetString(hostile);
Check(!hostileText.Any(c => c < 0x20 || c is '\u2028' or '\u2029' || char.IsSurrogate(c) || c == '\ue000') &&
    JsonSerializer.Deserialize<DedicatedProviderSender.Permit>(hostile, QualifiedGateway.Json)!.Prompt == "a\u0000b\n\u2028\u2029\"\\😀\ue000",
    "controls, separators, supplementary and private-use characters stay escaped in the permit");

Console.WriteLine($"Compact stage requests: {passed} passed, 0 failed, 0 skipped.");
return 0;
