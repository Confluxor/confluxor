using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

/// <summary>Compact revision answers and the retired output-limited attempt that permits them.</summary>
internal static class RetiredOutputLimitChecks
{
    public static void Run()
    {
        CheckReplacements();
        CheckRetiredAttempt();
        CheckConfirmedOutputLimit();
    }

    private static void CheckReplacements()
    {
        const string code = "src/Code.cs", other = "src/Other.cs", added = "src/Added.cs", moved = "src/Moved.cs", notes = "README.md";
        static ImmutableArray<byte> Bytes(string text) => [.. Encoding.UTF8.GetBytes(text)];
        var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(code, Bytes("base code\n")).Add(other, Bytes("base other\n"))
            .Add(notes, Bytes("# Title\nkept head\nEXCERPT\nkept tail\n"));
        var excerpt = new BuildTextExcerpt("# Title\nkept head\n".Length, "EXCERPT\n".Length);
        var policy = new GeneratedBuildPolicy(new(Guid.NewGuid(), "revision",
            ImmutableDictionary<string, string>.Empty.Add(Guid.NewGuid().ToString("D"), new string('a', 64)), files, files,
            ["fixture-check"], TimeSpan.FromSeconds(30)), [code, other, added, moved, notes])
        {
            ProposalVersion = 3, RemoteWorkspacePaths = true, VerificationPolicyDigest = new string('b', 64), MaximumExcerptBytes = 64,
            MaximumResponseBytes = 4096, WritableExcerpts = ImmutableDictionary<string, BuildTextExcerpt>.Empty.Add(notes, excerpt)
        };
        Require(policy.Valid, "the replacement fixture is a valid policy");
        string Response(params JsonObject[] edits) => new JsonObject
        {
            ["version"] = 3, ["baseRevision"] = new string('a', 64), ["policy"] = policy.Digest(),
            ["edits"] = new JsonArray([.. edits])
        }.ToJsonString();
        JsonObject Edit(string path, string member, JsonNode? value) => new()
            { ["path"] = path, ["beforeSha256"] = policy.DescribeWriteGrant(path)["beforeSha256"]?.DeepClone(), [member] = value };
        JsonObject Full(string path, string? text) => Edit(path, "utf8", text);
        JsonObject Swap(string path, params (string Find, string Replace)[] list) => Edit(path, "replacements",
            new JsonArray([.. list.Select(item => (JsonNode)new JsonObject { ["find"] = item.Find, ["replace"] = item.Replace })]));

        const string first = "one two\nthree \"four\"\naaa\nCafé 😀 end\n";
        var previous = policy.Apply(Response(Full(code, first), Full(added, "created\n"), Full(notes, "new excerpt\n")))
            ?? throw new InvalidOperationException("The first proposal did not apply.");
        string? Text(EngineeringBuildJob? job, string path) => job is null ? "<refused>" :
            job.CandidateFiles.TryGetValue(path, out var bytes) ? Encoding.UTF8.GetString(bytes.AsSpan()) : null;
        EngineeringBuildJob? Revise(params JsonObject[] edits) => policy.ApplyRevision(Response(edits), previous);

        var revised = Revise(Swap(code, ("end\n", "END"), ("one", "1"), ("\"four\"\n", ""), ("😀", "<é>")));
        Require(Text(revised, code) == "1 two\nthree aaa\nCafé <é> END", "replacements apply to the previous text in any order");
        Require(Text(revised, added) == "created\n" && Text(revised, other) == "base other\n" &&
            Text(revised, notes) == "# Title\nkept head\nnew excerpt\nkept tail\n", "files the revision does not name keep their previous state");
        var complete = policy.Apply(Response(Full(code, "1 two\nthree aaa\nCafé <é> END"), Full(added, "created\n"), Full(notes, "new excerpt\n")));
        Require(EngineeringBuild.EncodeDiff(files, revised!.CandidateFiles).Bytes.Span.SequenceEqual(
                EngineeringBuild.EncodeDiff(files, complete!.CandidateFiles).Bytes.Span) &&
            EngineeringBuild.EncodeDiff(files, revised.CandidateFiles).Bytes.Span.SequenceEqual(EngineeringBuild.EncodeDiff(files,
                Revise(Swap(code, ("one", "1"), ("😀", "<é>"), ("end\n", "END"), ("\"four\"\n", "")))!.CandidateFiles).Bytes.Span),
            "a compact answer and the equivalent complete one give the same candidate, and replay gives it again");
        Require(Text(Revise(Swap(code, ("one ", "1 "), ("two", "2"))), code)!.StartsWith("1 2\n", StringComparison.Ordinal) &&
            Text(Revise(Swap(code, (first, "whole\n"))), code) == "whole\n" &&
            Text(Revise(Swap(code, ("one", "two"), ("two", "one"))), code)!.StartsWith("two one\n", StringComparison.Ordinal),
            "adjacent, complete and exchanged matches are located in the previous text only");
        Require(Text(Revise(Swap(notes, ("new", "newer"))), notes) == "# Title\nkept head\nnewer excerpt\nkept tail\n" &&
            Revise(Swap(notes, ("kept head", "changed"))) is null && Revise(Swap(notes, ("new excerpt\n", ""))) is null &&
            Revise(Swap(notes, ("new", new string('x', 65)))) is null && Revise(Swap(notes, ("new", new string('x', 55)))) is not null,
            "an excerpt is replaced only inside its grant and within its size limit");
        Require(Text(Revise(Swap(code, ("one", "1")), Full(other, "changed other\n")), other) == "changed other\n" &&
            Text(Revise(Full(code, "complete\n")), code) == "complete\n", "complete text stays allowed for any granted file");

        foreach (var (reason, edit) in new (string, JsonObject)[]
                 {
                     ("missing", Swap(code, ("absent", "x"))), ("repeated", Swap(code, ("two", "2"), ("e", "x"))),
                     ("repeated with overlap", Swap(code, ("aa", "b"))), ("empty find", Swap(code, ("", "x"))),
                     ("unchanged", Swap(code, ("one", "one"))), ("overlapping", Swap(code, ("one two", "x"), ("two\nthree", "y"))),
                     ("nested", Swap(code, ("one two", "x"), ("two", "y"))), ("duplicate", Swap(code, ("one", "x"), ("one", "y"))),
                     ("no replacement", Swap(code)), ("control character", Swap(code, ("one", "\u0007"))),
                     ("no net change", Swap(code, ("one", "one two"), (" two", ""))), ("base-only text", Swap(code, ("base code", "x"))),
                     ("a file without a previous edit", Swap(other, ("base", "x"))), ("a file that does not exist", Swap(moved, ("a", "b"))),
                     ("a list of another type", Edit(code, "replacements", "one")), ("a null list", Edit(code, "replacements", null)),
                     ("an item of another type", Edit(code, "replacements", new JsonArray("one"))),
                     ("an extra item member", Edit(code, "replacements", new JsonArray(new JsonObject { ["find"] = "one", ["replace"] = "1", ["all"] = true }))),
                     ("a null replacement", Edit(code, "replacements", new JsonArray(new JsonObject { ["find"] = "one", ["replace"] = null }))),
                     ("too many", Swap(code, [.. Enumerable.Range(0, 257).Select(n => ("m" + n, "x"))])),
                 })
            Require(Revise(edit) is null, "a replacement list is refused: " + reason);
        var many = string.Concat(Enumerable.Range(0, 256).Select(n => $"<{n}>"));
        var wide = policy with { MaximumResponseBytes = 65536 };
        var wideEdit = Response(Full(code, many)).Replace(policy.Digest(), wide.Digest(), StringComparison.Ordinal);
        var widePrevious = wide.Apply(wideEdit)!;
        Require(Text(wide.ApplyRevision(Response(Swap(code, [.. Enumerable.Range(0, 256).Select(n => ($"<{n}>", "."))]))
                .Replace(policy.Digest(), wide.Digest(), StringComparison.Ordinal), widePrevious), code) == new string('.', 256),
            "exactly 256 replacements are accepted");
        var mixed = Swap(code, ("one", "1")); mixed["utf8"] = "both";
        var wrongPreimage = Swap(code, ("one", "1")); wrongPreimage["beforeSha256"] = new string('0', 64);
        var outside = Swap(code, ("one", "1")); outside["path"] = "src/Elsewhere.cs";
        Require(Revise(mixed) is null && Revise(wrongPreimage) is null && Revise(outside) is null &&
            Revise(Swap(code, ("one", "1")), Swap(code, ("two", "2"))) is null && Revise() is null,
            "path, preimage, shape and single-edit rules apply to replacement edits");
        Require(policy.Apply(Response(Swap(code, ("one", "1")))) is null, "the earlier response contract still refuses replacements");
        Require(policy.ApplyRevision(Response(Swap(code, ("one", "1"))) + new string(' ', 4096), previous) is null,
            "the response limit applies to the answer itself");
        Require(Text(Revise(Swap(code, ("one", new string('y', 3000)))), code)!.Length > 3000 &&
            policy.ApplyRevision(Response(Swap(code, ("one", "\ud83d"))).Replace("\\uFFFD", "\\ud83d", StringComparison.Ordinal), previous) is null,
            "a lone surrogate is refused");

        // Withdrawing a change: the omitted form no longer means the original content, so an exact original does.
        var restored = Revise(Full(code, "base code\n"));
        Require(Text(restored, code) == "base code\n" && Text(restored, added) == "created\n" &&
            Text(Revise(Full(added, null)), added) is null && Revise(Full(added, null)) is not null && Revise(Full(moved, null)) is null &&
            Revise(Full(other, "base other\n")) is null && Text(Revise(Full(notes, "EXCERPT\n")), notes) == "# Title\nkept head\nEXCERPT\nkept tail\n",
            "original content withdraws an earlier change and is refused where there was none");
        Require(Revise(Full(code, "base code\n"), Full(added, null), Full(notes, "EXCERPT\n")) is null, "withdrawing every change proposes nothing");
        var removed = policy.Apply(Response(Full(code, null), Edit(other, "renameTo", moved)))!;
        EngineeringBuildJob? After(params JsonObject[] edits) => policy.ApplyRevision(Response(edits), removed);
        Require(Text(After(Swap(moved, ("base", "moved"))), moved) == "moved other\n" && After(Swap(code, ("base", "x"))) is null &&
            Text(After(Full(code, "base code\n")), code) == "base code\n" && Text(After(Full(moved, "x\n")), other) is null,
            "deleted and renamed files continue from their previous state");
        Require(policy.ApplyRevision(Response(Full(code, "x")), previous with { BaseFiles = files.Add("src/New.cs", Bytes("n")) }) is null &&
            (policy with { ProposalVersion = 1 }).ApplyRevision(Response(Full(code, "x")), previous) is null,
            "a revision needs the previous candidate of the same source and contract");
        Console.WriteLine("PASS compact revision answers");
    }

    private static void CheckRetiredAttempt()
    {
        var run = Guid.NewGuid();
        var digest = new string('c', 64);
        var operation = Guid.NewGuid();
        var retired = new RetiredBuildStage(1, "author-revision-3", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, operation);
        Require(retired is { Valid: true, Stage: BuildStage.AuthorRevision, Ordinal: 3 } && !(retired with { Role = "coauthor" }).Valid &&
            !(retired with { Version = 2 }).Valid && !(retired with { Attempt = 0 }).Valid && !(retired with { Dispatch = Guid.Empty }).Valid &&
            !(retired with { Job = Guid.Empty }).Valid && !(retired with { Checkpoint = Guid.Empty }).Valid &&
            !(retired with { Operation = Guid.Empty }).Valid, "a retired attempt names one exact attempt and its renewal");
        var next = BuildStageAttempt.First(run, retired.Role, digest)! with { Number = 2, Retired = retired };
        Require(next.MatchesReference(run, retired.Role, digest) && !(next with { Number = 3 }).MatchesReference(run, retired.Role, digest) &&
            !(next with { Number = 1 }).MatchesReference(run, retired.Role, digest) &&
            !(next with { Retired = null }).MatchesReference(run, retired.Role, digest) &&
            !(next with { Retired = retired with { Role = "author-revision-2" } }).MatchesReference(run, retired.Role, digest),
            "only the attempt right after the retired one continues its stage round");
        var recovery = new BuildStageRecovery(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), 2, DateTimeOffset.MaxValue);
        Require(!(next with { Recovery = recovery }).MatchesReference(run, retired.Role, digest), "a recovery and a retirement never combine");

        var inputs = new ScheduledStepInputs(null, new(new("workspace", "task", "revision"), Guid.NewGuid(), Guid.NewGuid(), []), "fixture", []);
        Require(EngineeringStageGraph.Roles(false, 8).All(role => !inputs.StatesResponseLimit(role)) &&
            !JsonSerializer.Serialize(inputs).Contains("Retired", StringComparison.Ordinal) &&
            !JsonSerializer.Serialize(BuildStageAttempt.First(run, "author", digest)).Contains("Retired", StringComparison.Ordinal),
            "a run without a retired attempt keeps its stored form and every request form");
        var renewed = inputs with { RetiredBuildStages = [retired] };
        Require(EngineeringStageGraph.Roles(false, 8).Where(renewed.StatesResponseLimit)
                .SequenceEqual(EngineeringStageGraph.Roles(false, 8).SkipWhile(role => role != retired.Role)),
            "only the retired round and the stages after it use the new request form");
        var later = renewed with { RetiredBuildStages = [retired, retired with { Role = "review-revision-4", Operation = Guid.NewGuid() }] };
        Require(EngineeringStageGraph.Roles(false, 8).All(role => later.StatesResponseLimit(role) == renewed.StatesResponseLimit(role)),
            "a later retirement changes no request form that is already in use");
        Require(renewed.DispatchNamedBy(operation) == retired.Dispatch && renewed.DispatchNamedBy(Guid.NewGuid()) is null &&
            (renewed with { RenewedUncertainDispatch = run }).DispatchNamedBy(Guid.NewGuid()) == run && inputs.DispatchNamedBy(operation) is null,
            "a replayed renewal is recognised by the attempt its own operation named");
        var restored = JsonSerializer.Deserialize<ScheduledStepInputs>(JsonSerializer.Serialize(renewed))!;
        Require(restored.RetiredStage(retired.Role) == retired && restored.RetiredStage("author-revision-2") is null, "the record is durable");
        Console.WriteLine("PASS retired output-limited attempts");
    }

    private static void CheckConfirmedOutputLimit()
    {
        var dispatch = Guid.NewGuid();
        var job = new ScheduledJob(new ScheduledWork(Guid.NewGuid(), "fixture", "task", null, "stage", "revision",
            ExecutionFunding.Subscription, [], DateTimeOffset.UnixEpoch), ScheduledState.Completed, DateTimeOffset.UnixEpoch,
            null, 1, 3, DispatchId: dispatch, TerminalConfirmed: true, Governed: true);
        var limited = new EngineeringRunEvidence(job, null, false, false, $"build-output-limit:{dispatch:N}");
        Require(limited.ConfirmedOutputLimited(dispatch) && !limited.SentOutcomeUnresolved(dispatch) && !limited.SenderConfirmedNotSent(dispatch),
            "a confirmed output limit is neither unresolved nor unsent");
        foreach (var wrong in new[]
                 {
                     limited with { Job = null }, limited with { Job = job with { State = ScheduledState.ReconciliationRequired } },
                     limited with { Job = job with { State = ScheduledState.Dispatching } }, limited with { Job = job with { TerminalConfirmed = false } },
                     limited with { Job = job with { Reason = SchedulingReason.ResourceOverrun } }, limited with { Job = job with { Governed = false } },
                     limited with { Job = job with { Claims = 2 } }, limited with { Job = job with { DispatchId = Guid.NewGuid() } },
                     limited with { HasExactReceipt = true }, limited with { HasConflictingReceipt = true }, limited with { LastTerminalReference = null },
                     limited with { LastTerminalReference = $"execution:{dispatch:N}" }, limited with { LastTerminalReference = $"build-not-sent:{dispatch:N}" },
                     limited with { LastTerminalReference = $"v02-invalid-output:{dispatch:N}" },
                     limited with { LastTerminalReference = $"build-output-limit:{Guid.NewGuid():N}" }
                 })
            Require(!wrong.ConfirmedOutputLimited(dispatch), "any other outcome is not a confirmed output limit: " + wrong.LastTerminalReference);
        Console.WriteLine("PASS confirmed output limits");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
