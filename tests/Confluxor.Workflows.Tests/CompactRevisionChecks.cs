using Confluxor.Worker.Workflows;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Workflows;

/// <summary>Runs sealed with compact revisions, and the unchanged identity of every run sealed without them.</summary>
internal static class CompactRevisionChecks
{
    public static void Run()
    {
        CheckSealedPolicy();
        CheckBounds();
        CheckPartialRevisions();
        CheckDescription();
        CheckWithheldApproval();
        CheckDetailedReviews();
    }

    private static BuildExecutionPolicy Policy()
    {
        var limits = new BuildStageLimits(60, 240, 600, 1, 2);
        return new(1, 3600, 3600, 262144, 45056, 360448, 131072, 12582912, 0, 0, 3,
            [.. Enumerable.Repeat(limits, Enum.GetValues<BuildStage>().Length)]);
    }

    private static void CheckSealedPolicy()
    {
        var policy = Policy();
        var stored = Encoding.UTF8.GetString(policy.CanonicalBytes());
        // Computed with the revision before this field and the larger request bound existed (2a1a14ff).
        Require(policy.Digest() == "a957cfb576f141c464afac444f1df938ba53241c1e1f3b2b5a2df0fa196f4049" && !stored.Contains("compact", StringComparison.OrdinalIgnoreCase),
            "a policy sealed without compact revisions keeps its bytes and digest: " + policy.Digest());
        var compact = policy with { CompactRevisions = true };
        Require(compact.Validate().IsEmpty && compact != policy && compact.Digest() != policy.Digest() &&
            Encoding.UTF8.GetString(compact.CanonicalBytes()) == stored[..^1] + ",\"compactRevisions\":true}",
            "compact revisions are part of the sealed policy identity");
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Require(JsonSerializer.Deserialize<BuildExecutionPolicy>(compact.CanonicalBytes(), options) == compact &&
            JsonSerializer.Deserialize<BuildExecutionPolicy>(JsonSerializer.Serialize(compact)) == compact &&
            JsonSerializer.Deserialize<BuildExecutionPolicy>(JsonSerializer.Serialize(policy)) == policy, "the sealed choice is durable");
        Require((compact with { MaximumRevisionRounds = 0 }).Validate().Contains(nameof(BuildExecutionPolicy.CompactRevisions)),
            "compact revisions need a sealed revision round");
        var continuing = compact with { ContinuePredecessor = true };
        Require(continuing.Validate().IsEmpty && continuing != compact && continuing.Digest() != compact.Digest() &&
            Encoding.UTF8.GetString(continuing.CanonicalBytes()) == stored[..^1] + ",\"compactRevisions\":true,\"continuePredecessor\":true}" &&
            JsonSerializer.Deserialize<BuildExecutionPolicy>(continuing.CanonicalBytes(), options) == continuing &&
            (continuing with { CompactRevisions = false }).Validate().Contains(nameof(BuildExecutionPolicy.ContinuePredecessor)),
            "continuing a rejected run is a sealed choice that needs compact revisions, and no other policy changes");
        var informed = continuing with { ReviewHistory = true };
        Require(informed.Validate().IsEmpty && informed != continuing && informed.Digest() != continuing.Digest() &&
            Encoding.UTF8.GetString(informed.CanonicalBytes()) == Encoding.UTF8.GetString(continuing.CanonicalBytes())[..^1] + ",\"reviewHistory\":true}" &&
            JsonSerializer.Deserialize<BuildExecutionPolicy>(informed.CanonicalBytes(), options) == informed &&
            (compact with { CompactRevisions = false, ReviewHistory = true }).Validate().Contains(nameof(BuildExecutionPolicy.ReviewHistory)),
            "the review history is a sealed choice that needs compact revisions");
        CheckReviewHistory();
        foreach (var (extended, name) in new[] { (informed with { CandidateChecks = true }, "candidateChecks"), (informed with { ExcerptContext = true }, "excerptContext") })
            Require(extended.Validate().IsEmpty && extended != informed && extended.Digest() != informed.Digest() &&
                Encoding.UTF8.GetString(extended.CanonicalBytes()) == Encoding.UTF8.GetString(informed.CanonicalBytes())[..^1] + $",\"{name}\":true}}" &&
                JsonSerializer.Deserialize<BuildExecutionPolicy>(extended.CanonicalBytes(), options) == extended &&
                !(extended with { CompactRevisions = false, ContinuePredecessor = false, ReviewHistory = false }).Validate().IsEmpty,
                name + " is a sealed choice that needs compact revisions, and no other policy changes");
        var advisory = informed with { CandidateChecks = true, WarningsDoNotBlock = true };
        Require(advisory.Validate().IsEmpty && advisory != informed with { CandidateChecks = true } &&
            Encoding.UTF8.GetString(advisory.CanonicalBytes()).EndsWith(",\"candidateChecks\":true,\"warningsDoNotBlock\":true}", StringComparison.Ordinal) &&
            JsonSerializer.Deserialize<BuildExecutionPolicy>(advisory.CanonicalBytes(), options) == advisory &&
            (advisory with { CandidateChecks = false }).Validate().Contains(nameof(BuildExecutionPolicy.WarningsDoNotBlock)),
            "accepting a candidate without errors is a sealed choice that needs the checks before the review");
        CheckCandidateChecks();
        var listing = advisory with { OpenErrorsFromRound = 0 };
        Require(listing.Validate().IsEmpty && listing != advisory && listing.AcceptsOpenErrors(0) && !advisory.AcceptsOpenErrors(8) &&
            Encoding.UTF8.GetString(listing.CanonicalBytes()).EndsWith(",\"warningsDoNotBlock\":true,\"openErrorsFromRound\":0}", StringComparison.Ordinal) &&
            JsonSerializer.Deserialize<BuildExecutionPolicy>(listing.CanonicalBytes(), options) == listing &&
            !(listing with { OpenErrorsFromRound = 1 }).AcceptsOpenErrors(0) && !(listing with { OpenErrorsFromRound = 1 }).AcceptsOpenErrors(null) &&
            new[] { listing with { OpenErrorsFromRound = -1 }, listing with { OpenErrorsFromRound = listing.MaximumRevisionRounds + 1 },
                listing with { WarningsDoNotBlock = false } }.All(policy => policy.Validate().Contains(nameof(BuildExecutionPolicy.OpenErrorsFromRound))),
            "listing open errors is a sealed choice of a round, and no other policy accepts one");
        CheckOpenFindings();
        Require(Sha(GeneratedBuildPolicy.RevisionResponseContract) == "fc76857d66277d0e49e123af781cb45a080fdc9ef94d95ba52558730a54eb4de",
            "the contract of a run without the field keeps its exact text");
        Console.WriteLine("PASS sealed compact revision policy");
    }

    private static void CheckOpenFindings()
    {
        static SourceProposalReview Review(string disposition, params string[] severities) =>
            new(disposition, [.. severities.Select(severity => new SourceReviewFinding(severity, "a.cs", "wrong\n\there", "fix it"))]);
        Require(Review("revise", "warning", "info").AcceptWithoutErrors().Disposition == "accept" &&
            Review("revise", "warning", "error").AcceptWithoutErrors().Disposition == "revise" &&
            Review("reject", "warning").AcceptWithoutErrors().Disposition == "reject" &&
            Review("accept").AcceptWithoutErrors().OutstandingRisks().IsEmpty &&
            Review("reject", "error").AcceptWithOpenErrors().Disposition == "reject" &&
            Review("revise", "warning", "error").AcceptWithOpenErrors() is { Disposition: "accept" } open &&
            open.OutstandingRisks()[0].StartsWith("error:", StringComparison.Ordinal) &&
            GitHubDraftPublisher.DescribeRisks(open.OutstandingRisks()).StartsWith("This candidate passed the required checks, but", StringComparison.Ordinal),
            "only a revision request without an error is accepted; an explicit rejection stays");
        var risks = (Review("accept", "warning") with { Omitted = 3 }).OutstandingRisks();
        Require(risks.Length == 2 && risks[0] == "warning: a.cs: wrong here Requested change: fix it" && risks[1].StartsWith("3 further", StringComparison.Ordinal),
            "every open finding is one line, and findings beyond the kept ones are counted");
        var longest = new SourceProposalReview("accept", [new("warning", "a.cs", new string('x', 8192), new string('y', 8192))]).OutstandingRisks()[0];
        Require(longest.Length == 4000 && longest[^1] == '…', "a long finding is shortened visibly");

        var body = GitHubDraftPublisher.DescribeRisks(["one ~~~~ @someone\n<!-- x -->", new string('z', 300)]);
        Require(GitHubDraftPublisher.DescribeRisks([]) == "" && body.Contains("\n\n~~~~~text\n1. one ~~~~ @someone <!-- x -->\n2.", StringComparison.Ordinal) &&
            body.EndsWith("\n~~~~~\n\n", StringComparison.Ordinal) && body.Split("~~~~~").Length == 3, "reviewer text cannot close its code block");
        Require(GitHubDraftPublisher.DescribeRisks([.. Enumerable.Repeat(longest, 8)]).Length < 60000, "the longest list fits a pull request");
    }

    private static void CheckCandidateChecks()
    {
        ImmutableArray<EngineeringCheckEvidence> checks = [new("first", 0), new("second", 1)];
        var report = BuildVerificationFailure.Describe(checks, new Dictionary<string, string>
            { ["second"] = new string('x', 90000) + " last line" }, BuildCandidateChecks.MaximumReportBytes);
        var result = new BuildCandidateChecks(BuildStageRole.MaximumRevisionRounds, new string('a', 64), Guid.NewGuid(), false, report);
        Require(result.Valid && report.Length > BuildVerificationFailure.MaximumReportBytes && report.EndsWith(" last line", StringComparison.Ordinal) &&
            report.Contains("check first: Passed (exit 0)"), "the report keeps the end of a failed check within its own bound");
        Require(!(result with { Ordinal = BuildStageRole.MaximumRevisionRounds + 1 }).Valid && !(result with { AuthorDispatch = Guid.Empty }).Valid &&
            !(result with { Report = new string('z', BuildCandidateChecks.MaximumReportBytes + 1) }).Valid && !(result with { Report = "" }).Valid,
            "a late, unbound, oversized or empty result is refused");

        const string path = "src/File.cs";
        ImmutableArray<byte> source = [.. Encoding.UTF8.GetBytes("before\nEDIT\nafter é")];
        var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(path, source);
        var policy = new GeneratedBuildPolicy(new(Guid.NewGuid(), "revision",
            ImmutableDictionary<string, string>.Empty.Add(Guid.NewGuid().ToString("D"), new string('a', 64)), files, files, ["check"],
            TimeSpan.FromSeconds(30)), [path]) { ProposalVersion = 3, RemoteWorkspacePaths = true, VerificationPolicyDigest = new string('b', 64) };
        var shown = (policy with { WritableExcerpts = ImmutableDictionary<string, BuildTextExcerpt>.Empty.Add(path, new(7, 5)) })
            .DescribeExcerptContext()!["files"]!.AsArray().Single()!;
        Require((string?)shown["path"] == path && (string?)shown["before"] == "before\n" && (string?)shown["after"] == "after é" &&
            policy.DescribeExcerptContext() is null, "the context is exactly the text that no grant covers");
    }

    private static void CheckReviewHistory()
    {
        static SourceReviewFinding Finding(string text) => new("error", "src/a.cs", text, "change " + text);
        var none = BuildReviewHistory.Empty;
        Require(none.Describe("n") is null && none.Add(null) == none && none.Add([]) == none, "no findings, no history");
        var two = none.Add([Finding("first"), Finding("second")]).Add([Finding("third")]);
        var shown = two.Describe(BuildReviewHistory.ReviewerNotice)!;
        var reviews = shown["reviews"]!.AsArray();
        Require((int)shown["total"]! == 2 && reviews.Count == 2 && (int)reviews[0]!["review"]! == 1 &&
            (string?)reviews[0]!["findings"]![1]!["finding"] == "second" && (string?)reviews[1]!["findings"]![0]!["requestedChange"] == "change third" &&
            shown.ToJsonString() == two.Describe(BuildReviewHistory.ReviewerNotice)!.ToJsonString(), "every finding is listed once, oldest first");
        var large = none;
        for (var index = 0; index < 20; index++) large = large.Add([Finding(new string('x', 8000) + index)]);
        var bounded = large.Describe("n")!;
        var kept = bounded["reviews"]!.AsArray();
        Require((int)bounded["total"]! == 20 && kept.Count is > 0 and < 20 && (int)kept[^1]!["review"]! == 20 &&
            Encoding.UTF8.GetByteCount(kept.ToJsonString()) <= BuildReviewHistory.MaximumBytes + 64, "the latest reviews stay within the bound");
    }

    private static void CheckBounds()
    {
        const int request = 786432, stored = 262144, response = 262144;
        var policy = Policy();
        Require((policy with { MaximumInputBytes = request, MaximumFinalOutputBytes = response }).Validate().IsEmpty &&
            (policy with { MaximumInputBytes = request + 1 }).Validate().Contains("MaximumInputBytes") &&
            (policy with { MaximumFinalOutputBytes = response + 1 }).Validate().Contains("MaximumFinalOutputBytes"),
            "the sealed policy accepts each technical bound exactly");
        Require(new SubscriptionInputLimits(request, request).ValidPersonalWire &&
            !new SubscriptionInputLimits(request, request + 1).ValidPersonalWire && !new SubscriptionInputLimits(request + 1, request).ValidPersonalWire,
            "a personal route accepts the request bound exactly");
        Require(new SubscriptionInputLimits(stored, stored).ValidStoredOverride && !new SubscriptionInputLimits(stored, stored + 1).ValidStoredOverride &&
            !new SubscriptionInputLimits(stored + 1, stored).ValidStoredOverride && !new SubscriptionInputLimits(0, 1).ValidStoredOverride,
            "a stored override stays within its database range");
        var installed = new PersonalBuildLimits(new(65536, request), 45056, 900, 960, 1020, response, 120000, 12582912);
        Require(installed.Valid && !(installed with { Input = new(65536, request + 1) }).Valid && !(installed with { FinalUtf8Bytes = response + 1 }).Valid,
            "an installation budget accepts the bounds exactly");
        // The larger bound belongs to personal Build routes only.
        Require(SubscriptionInputLimits.MaximumStored == 65536 && SubscriptionInputLimits.Default == new SubscriptionInputLimits(2000, 16384) &&
            !new SubscriptionInputLimits(1, 65537).Valid && PersonalBuildLimits.Compatibility.Input == SubscriptionInputLimits.Default &&
            PersonalBuildLimits.Compatibility.FinalUtf8Bytes == 32768 && PersonalBuildLimits.PilotCeilings.Input == new SubscriptionInputLimits(65536, 65536) &&
            GeneratedBuildPolicy.DefaultResponseBytes == 32768 && PersonalBuildTechnicalBounds.ArtifactBytes == response,
            "no default or non-personal limit changes");
        Console.WriteLine("PASS personal Build technical bounds");
    }

    private static void CheckPartialRevisions()
    {
        const string code = "src/Code.cs", other = "src/Other.cs", notes = "README.md";
        static ImmutableArray<byte> Bytes(string text) => [.. Encoding.UTF8.GetBytes(text)];
        var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(code, Bytes("base code\n")).Add(other, Bytes("base other\n"))
            .Add(notes, Bytes("# Title\nkept head\nEXCERPT\nkept tail\n"));
        var policy = new GeneratedBuildPolicy(new(Guid.Parse("11111111-2222-3333-4444-555555555555"), "revision",
            ImmutableDictionary<string, string>.Empty.Add("66666666-7777-8888-9999-aaaaaaaaaaaa", new string('a', 64)), files, files,
            ["fixture-check"], TimeSpan.FromSeconds(30)), [code, other, notes])
        {
            ProposalVersion = 3, RemoteWorkspacePaths = true, VerificationPolicyDigest = new string('b', 64), MaximumExcerptBytes = 64,
            MaximumResponseBytes = 4096, EffectiveSubscriptionInputLimits = new(32768, 262144),
            WritableExcerpts = ImmutableDictionary<string, BuildTextExcerpt>.Empty
                .Add(notes, new("# Title\nkept head\n".Length, "EXCERPT\n".Length))
        };
        Require(policy.Valid && policy.Digest() == "88CFCEDCC24711F0469CE4C15DC58FA068C9805657FED67A730919ADBEDBDC31", "a proposal policy sealed at the earlier limits keeps its digest: " + policy.Digest());
        string Response(params JsonObject[] edits) => new JsonObject
        {
            ["version"] = 3, ["baseRevision"] = new string('a', 64), ["policy"] = policy.Digest(), ["edits"] = new JsonArray([.. edits])
        }.ToJsonString();
        JsonObject Edit(string path, string member, JsonNode? value) => new()
            { ["path"] = path, ["beforeSha256"] = policy.DescribeWriteGrant(path)["beforeSha256"]?.DeepClone(), [member] = value };
        JsonObject Full(string path, string? text) => Edit(path, "utf8", text);
        JsonObject Swap(string path, params (string Find, string Replace)[] list) => Edit(path, "replacements",
            new JsonArray([.. list.Select(item => (JsonNode)new JsonObject { ["find"] = item.Find, ["replace"] = item.Replace })]));
        const string first = "one two\nthree \"four\"\naaa\nend\n";
        var previous = policy.Apply(Response(Full(code, first), Full(notes, "new excerpt\n")))!;
        string Text(RevisedBuildCandidate? revised, string path) => revised is null ? "<refused>" :
            Encoding.UTF8.GetString(revised.Candidate.CandidateFiles[path].AsSpan());
        RevisedBuildCandidate? Revise(params JsonObject[] edits) => policy.ApplyCompactRevision(Response(edits), previous);
        string Left(RevisedBuildCandidate? revised) => revised is null ? "<refused>" :
            string.Join(' ', revised.Unapplied.Select(edit => $"{edit.Path}#{edit.Index}:{edit.Reason}"));

        var whole = Response(Swap(code, ("one", "1"), ("end\n", "END")));
        var strict = policy.ApplyRevision(whole, previous)!;
        var complete = policy.ApplyCompactRevision(whole, previous)!;
        Require(complete.Unapplied.IsEmpty && Same(complete.Candidate, strict), "a revision that applies completely gives today's candidate");

        // An answer stored by an earlier run names that run's policy and source. Only those two members change.
        var stored = Response(Swap(code, ("one", "\u003c1\u003e"))).Replace(policy.Digest(), new string('C', 64)).Replace(new string('a', 64), new string('d', 64));
        Require(policy.ApplyCompactRevision(stored, previous) is null &&
            policy.RebindResponse(stored, new string('d', 64)) is { } rebound &&
            Text(policy.ApplyCompactRevision(rebound, previous), code) == "<1> two\nthree \"four\"\naaa\nend\n" &&
            JsonNode.DeepEquals(JsonNode.Parse(rebound), JsonNode.Parse(Response(Swap(code, ("one", "<1>"))))) &&
            policy.RebindResponse(stored, new string('e', 64)) is null && policy.RebindResponse(stored, "") is null &&
            policy.RebindResponse(stored.Replace("\"policy\"", "\"other\""), new string('d', 64)) is null &&
            policy.RebindResponse(stored[..^1], new string('d', 64)) is null,
            "a stored answer is rebound only from its exact recorded source");

        var partial = Response(Swap(code, ("absent", "x"), ("one", "1"), ("two", "2"), ("e", "x"), ("aa", "b")), Swap(notes, ("nwe", "x"), ("new", "newer")));
        var revised = policy.ApplyCompactRevision(partial, previous)!;
        Require(Text(revised, code) == "1 2\nthree \"four\"\naaa\nend\n" && Text(revised, notes) == "# Title\nkept head\nnewer excerpt\nkept tail\n" &&
            Left(revised) == "src/Code.cs#0:missing src/Code.cs#3:repeated src/Code.cs#4:repeated README.md#0:missing" &&
            policy.ApplyRevision(partial, previous) is null, "each exact match applies, the others are reported and a run without the field still refuses");
        var replay = policy.ApplyCompactRevision(partial, policy.Apply(Response(Full(code, first), Full(notes, "new excerpt\n")))!)!;
        Require(Same(revised.Candidate, replay.Candidate) && revised.Unapplied.SequenceEqual(replay.Unapplied) &&
            CompactJson.Serialize(RevisedBuildCandidate.Describe(revised.Unapplied)!) == CompactJson.Serialize(RevisedBuildCandidate.Describe(replay.Unapplied)!),
            "a replay from the stored answers gives the same candidate, list and request bytes");

        foreach (var (list, text, left) in new ((string, string)[], string, string)[]
                 {
                     ([("one two", "x"), ("two\nthree", "y"), ("end", "END")], "one two\nthree \"four\"\naaa\nEND\n", "src/Code.cs#0:overlapping src/Code.cs#1:overlapping"),
                     ([("two\nthree", "y"), ("end", "END"), ("one two", "x")], "one two\nthree \"four\"\naaa\nEND\n", "src/Code.cs#0:overlapping src/Code.cs#2:overlapping"),
                     ([("one two\nthree", "x"), ("one", "y"), ("three", "z"), ("four", "4")], "one two\nthree \"4\"\naaa\nend\n",
                         "src/Code.cs#0:overlapping src/Code.cs#1:overlapping src/Code.cs#2:overlapping"),
                     ([("one", "x"), ("one", "y")], first, "src/Code.cs#0:overlapping src/Code.cs#1:overlapping"),
                     ([("One", "x"), ("one  two", "y"), ("end\r\n", "z")], first, "src/Code.cs#0:missing src/Code.cs#1:missing src/Code.cs#2:missing"),
                     ([("base code", "x")], first, "src/Code.cs#0:missing"), ([], first, ""),
                     ([("one ", "1 "), ("two", "2")], "1 2\nthree \"four\"\naaa\nend\n", ""),
                     ([("one", "one")], first, "")
                 })
        {
            var result = Revise(Swap(code, list));
            Require(Text(result, code) == text && Left(result) == left, $"{left}: {Left(result)}");
        }
        var untouched = Revise(Swap(other, ("base", "x")));
        Require(Same(untouched!.Candidate, previous) && Left(untouched) == "src/Other.cs#0:missing",
            "text that previousEdits did not supply is never matched, and the previous candidate stays");

        // A repeated original file or an empty list changes nothing. An answer that holds nothing else still proposes nothing.
        var repeated = Revise(Full(other, "base other\n"), Swap(code, ("one", "1")), Swap(notes));
        Require(Text(repeated, code) == "1 two\nthree \"four\"\naaa\nend\n" && Text(repeated, other) == "base other\n" &&
            Text(repeated, notes) == Text(new(previous, []), notes) && Left(repeated) == "" &&
            Same(Revise(Full(other, "base other\n"))!.Candidate, previous) &&
            policy.ApplyRevision(Response(Full(other, "base other\n"), Swap(code, ("one", "1"))), previous) is null,
            "a compact revision may repeat a file it leaves alone");
        Require(Same(policy.Apply(Response(Full(code, first), Full(notes, "new excerpt\n"), Full(other, "base other\n")))!, previous) &&
            policy.Apply(Response(Full(other, "base other\n"), Full(notes, "EXCERPT\n"))) is null, "so may a first proposal that changes something");

        var wrongPreimage = Swap(code, ("one", "1")); wrongPreimage["beforeSha256"] = new string('0', 64);
        var outside = Swap(code, ("one", "1")); outside["path"] = "src/Elsewhere.cs";
        var mixed = Swap(code, ("one", "1")); mixed["utf8"] = "both";
        var extra = Edit(code, "replacements", new JsonArray(new JsonObject { ["find"] = "one", ["replace"] = "1", ["all"] = true }));
        foreach (var (reason, response) in new (string, string)[]
                 {
                     ("a wrong preimage", Response(wrongPreimage)), ("an unauthorized path", Response(outside)), ("two edit forms", Response(mixed)),
                     ("an extra member", Response(extra)), ("an empty find", Response(Swap(code, ("", "x")))),
                     ("a null list", Response(Edit(code, "replacements", null))), ("too many", Response(Swap(code, [.. Enumerable.Range(0, 257).Select(n => ("m" + n, "x"))]))),
                     ("a control character", Response(Swap(code, ("one", "\u0007")))), ("a control character that would not apply", Response(Swap(code, ("absent", "\u0007")))),
                     ("two edits of one path", Response(Swap(code, ("one", "1")), Swap(code, ("two", "2")))), ("no edit", Response()),
                     ("an excerpt above its limit", Response(Swap(notes, ("new", new string('x', 65))))), ("an emptied excerpt", Response(Swap(notes, ("new excerpt\n", "")))),
                     ("another policy", Response(Swap(code, ("one", "1"))).Replace(policy.Digest(), new string('C', 64), StringComparison.Ordinal)),
                     ("another base", Response(Swap(code, ("one", "1"))).Replace(new string('a', 64), new string('d', 64), StringComparison.Ordinal)),
                     ("another version", Response(Swap(code, ("one", "1"))).Replace("\"version\":3", "\"version\":2", StringComparison.Ordinal)),
                     ("a response above its limit", Response(Swap(code, ("one", "1"))) + new string(' ', 4096)),
                     ("a lone surrogate", Response(Swap(code, ("one", "1"), ("absent", "Q"))).Replace("\"Q\"", "\"\\ud83d\"", StringComparison.Ordinal)),
                     ("malformed JSON", Response(Swap(code, ("one", "1")))[..^1]),
                     ("withdrawing every change", Response(Full(code, "base code\n"), Full(notes, "EXCERPT\n")))
                 })
            Require(policy.ApplyCompactRevision(response, previous) is null, "a compact revision still refuses " + reason);
        Require(policy.ApplyCompactRevision(whole, previous with { BaseFiles = files.Add("src/New.cs", Bytes("n")) }) is null &&
            Text(Revise(Full(code, "complete\n")), code) == "complete\n", "a revision needs the same source, and complete text stays allowed");
        Console.WriteLine("PASS partially applied compact revisions");

        bool Same(EngineeringBuildJob left, EngineeringBuildJob right) => EngineeringBuild.EncodeDiff(files, left.CandidateFiles).Bytes.Span
            .SequenceEqual(EngineeringBuild.EncodeDiff(files, right.CandidateFiles).Bytes.Span);
    }

    private static void CheckDescription()
    {
        Require(RevisedBuildCandidate.Describe([]) is null, "a complete revision adds nothing to a request");
        var many = Enumerable.Range(0, 300).Select(n => new UnappliedBuildEdit("src/Code.cs", n, "missing", "m" + n)).ToImmutableArray();
        var listed = RevisedBuildCandidate.Describe(many)!;
        Require(listed["total"]!.GetValue<int>() == 300 && listed["edits"]!.AsArray().Count == 16 && listed["edits"]![15]!["index"]!.GetValue<int>() == 15,
            "the list is bounded and states how many were left out");
        var wide = Enumerable.Range(0, 16).Select(n => new UnappliedBuildEdit(new string('p', 240), n, "overlapping",
            new string('x', 119) + string.Concat(Enumerable.Repeat("😀", 400)))).ToImmutableArray();
        var bounded = RevisedBuildCandidate.Describe(wide)!;
        var entry = bounded["edits"]![0]!;
        Require(entry["find"]!.GetValue<string>() == new string('x', 119) && entry["findCharacters"]!.GetValue<int>() == 919 &&
            bounded["edits"]!.AsArray().Count is > 0 and < 16 && CompactJson.SerializeToUtf8Bytes(bounded).Length <= 3072 + 1024,
            "a long find is shortened without splitting a character, within the reserved size");
        Console.WriteLine("PASS bounded unapplied edit reports");
    }

    private static void CheckWithheldApproval()
    {
        var accepted = new SourceProposalReview("accept", [.. Enumerable.Repeat(new SourceReviewFinding("info", "a", "b", "c"), 8)]);
        var withheld = accepted.WithholdApproval("src/Code.cs");
        Require(withheld is { Disposition: "revise", Findings.Count: 8 } && withheld.Findings[^1] is { Severity: "error", Path: "src/Code.cs" } &&
            new SourceProposalReview("accept", []).WithholdApproval("x").Findings.Count == 1,
            "an approval the engine withholds is recorded as a revision request with a finding");
        Console.WriteLine("PASS withheld approvals");
    }

    // Run H ended because one finding of a revision request had 518 characters, a limit its reviewer was never told.
    private static void CheckDetailedReviews()
    {
        const string changed = "src/Code.cs", unchanged = "src/Other.cs", readOnly = "src/Client.cs";
        ImmutableArray<byte> bytes = [.. "base\n"u8];
        var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(changed, bytes).Add(unchanged, bytes);
        var qualified = new GeneratedBuildPolicy(new(Guid.Parse("11111111-2222-3333-4444-555555555555"), "revision",
            ImmutableDictionary<string, string>.Empty.Add("66666666-7777-8888-9999-aaaaaaaaaaaa", new string('a', 64)),
            files.Add(readOnly, bytes), files.Add(readOnly, bytes), ["fixture-check"], TimeSpan.FromSeconds(30)), [changed, unchanged])
        {
            ProposalVersion = 3, RemoteWorkspacePaths = true, VerificationPolicyDigest = new string('b', 64),
            MaximumResponseBytes = 262144, EffectiveSubscriptionInputLimits = new(65536, 524288)
        };
        var ordinary = qualified with { MaximumResponseBytes = GeneratedBuildPolicy.DefaultResponseBytes, EffectiveSubscriptionInputLimits = null };
        Require(qualified.Valid && ordinary.Valid, "the review fixtures are valid policies");
        var diff = new string('D', 64);
        static JsonObject Finding(string severity = "error", string path = changed, string text = "wrong", string change = "correct it") =>
            new() { ["severity"] = severity, ["path"] = path, ["finding"] = text, ["requestedChange"] = change };
        SourceProposalReview? Read(GeneratedBuildPolicy policy, string disposition, params JsonObject[] findings) =>
            SourceProposalReview.ParseWorkspace(new JsonObject { ["version"] = 3, ["policy"] = policy.Digest(), ["diff"] = diff,
                ["disposition"] = disposition, ["findings"] = new JsonArray([.. findings.Select(item => item.DeepClone())]) }.ToJsonString(), policy, diff, [changed]);
        bool Kept(string disposition, params JsonObject[] findings) => Read(qualified, disposition, findings) is { } review &&
            review.Disposition == disposition && review.Findings.Count == findings.Length;

        Require(Kept("accept") && Kept("revise", Finding()) && Kept("reject", Finding()) && Kept("revise", Finding(text: new string('x', 512))),
            "answers that were read before keep their meaning");
        foreach (var (reason, finding) in new (string, JsonObject)[]
                 {
                     ("a text of 518 characters", Finding(text: new string('x', 518))), ("a long request", Finding(change: new string('x', 8192))),
                     ("lines and tabs", Finding(text: "first\r\n\tsecond")), ("a writable file the candidate left alone", Finding(path: unchanged)),
                     ("a supplied read-only file", Finding(path: readOnly))
                 })
            Require(Kept("revise", finding) && Read(ordinary, "revise", finding) is null, "only a qualified personal review may contain " + reason);
        foreach (var (reason, finding) in new (string, JsonObject)[]
                 {
                     ("an empty text", Finding(text: " ")), ("a text above the bound", Finding(text: new string('x', 8193))),
                     ("another control character", Finding(text: "a\u0007b")), ("a file outside the grant", Finding(path: "src/Elsewhere.cs")),
                     ("another severity", Finding("fatal"))
                 })
            Require(Read(qualified, "revise", finding) is null, "a qualified personal review still refuses " + reason);

        var many = Read(qualified, "revise", [.. Enumerable.Range(0, 9).Select(n => Finding("info", text: "note " + n)), Finding(text: "last")])!;
        Require(many.Findings.Count == 8 && many.Findings[0] is { Severity: "error", Finding: "last" } &&
            many.Findings[1].Finding == "note 0" && Read(ordinary, "revise", [.. Enumerable.Repeat(0, 9).Select(_ => Finding())]) is null,
            "the most severe eight findings stand for a longer list");
        Require(Read(qualified, "accept", Finding()) is { Disposition: "revise", Findings.Count: 1 } && Read(ordinary, "accept", Finding()) is null &&
            Read(qualified, "accept", [.. Enumerable.Range(0, 9).Select(_ => Finding("info")), Finding()]) is { Disposition: "revise" } &&
            Kept("accept", Finding("warning")) && Read(qualified, "revise") is null, "an acceptance that reports an error is never an approval");

        string Contract(bool stated) => SourceProposalReview.WorkspaceRequest(qualified, diff, [], [], true, stated)["responseContract"]!.GetValue<string>();
        Require(Sha(Contract(false)) == "8d91f4e9016a7cf2aafb025de2539b98538b8c4fc927342320667db25be1f329" && Contract(true) == Contract(false).Replace("a changed path", "a path copied from writable", StringComparison.Ordinal) +
            SourceProposalReview.LimitsContract,
            "the limits are stated only in a run sealed with compact revisions: " + Sha(Contract(false)));
        Console.WriteLine("PASS detailed reviews");
    }

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
