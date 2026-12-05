using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static class SourceProposalChecks
{
    internal static async Task RunAsync()
    {
        const string path = "src/accounting/range.py";
        const string other = "src/common.py";
        const string old = "def predicate(a, b):\n    return a > b\n";
        const string fix = "def predicate(a, b):\n    return a >= b\n";
        static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var contents = ImmutableDictionary<string, ImmutableArray<byte>>.Empty
            .Add(path, [.. Encoding.UTF8.GetBytes(old)]).Add(other, [.. "# unchanged"u8]);
        var revision = new string('a', 40);
        var baseline = new EngineeringBuildJob(Guid.NewGuid(), "task-revision",
            ImmutableDictionary<string, string>.Empty.Add("repository", revision), contents, contents,
            [SourceDigestBuildVerifier.CheckName], TimeSpan.FromSeconds(10));
        var verifier = new SourceDigestBuildVerifier(new Dictionary<string, string> { [path] = Hash(fix) });
        var policy = new GeneratedBuildPolicy(baseline, [path]) { VerificationPolicyDigest = verifier.PolicyDigest, ProposalVersion = 2 };
        var edit = new JsonObject { ["path"] = path, ["beforeSha256"] = Hash(old), ["utf8"] = fix };
        var proposal = new JsonObject { ["version"] = 2, ["policy"] = policy.Digest(), ["baseRevision"] = revision,
            ["edits"] = new JsonArray(edit) };
        var job = policy.Apply(proposal.ToJsonString()) ?? throw new Exception("Version 2 source proposal did not apply.");
        var checks = await verifier.ExecuteAsync(job, _ => Task.FromResult(true), default);
        if (!checks.SequenceEqual([new EngineeringCheckEvidence("source-sha256", 0)])) throw new Exception("Missing exact source receipt.");
        foreach (var protectedPath in new[] { "../range.py", "/src/range.py", "src/../range.py", "src/C:a.py",
            "src/aux.py", "src/keys/credentials.py", "src/governance/release.cs", "src/verification/runner.py",
            "src/module/TestSuite.cs", "src/range.sh", "src/.git/hooks/post-commit", "src\u005C\u005Crange.py" })
        {
            if (GeneratedBuildPolicy.IsSourcePath(protectedPath)) throw new Exception("Unsafe source grant " + protectedPath);
            var bad = (JsonObject)proposal.DeepClone();
            bad["edits"]![0]!["path"] = protectedPath;
            Deny(bad);
        }
        foreach (var (name, value) in new (string, JsonNode?)[] { ("version", 1), ("version", "2"),
            ("baseRevision", new string('b', 40)), ("policy", new string('0',64)), ("publish", true),
            ("checks", new JsonArray()), ("spend", 2), ("reviewer", "other") })
        {
            var bad = (JsonObject)proposal.DeepClone();
            bad[name] = value;
            Deny(bad);
        }
        foreach (var (name, value) in new (string, string)[] { ("path", other), ("beforeSha256", new string('0', 64)),
            ("utf8", old), ("utf8", "embedded\0nul"), ("utf8", new string('界',12000)), ("command", "dummy") })
        {
            var bad = (JsonObject)proposal.DeepClone();
            bad["edits"]![0]![name] = value;
            Deny(bad);
        }
        var duplicate = (JsonObject)proposal.DeepClone();
        duplicate["edits"]!.AsArray().Add(edit.DeepClone());
        Deny(duplicate);
        var canonical = proposal.ToJsonString();
        foreach (var bad in new[] { canonical.Replace("\"version\":2", "\"version\":2,\"version\":2"), canonical + " extra",
            "{", "[]", "null", "{}", canonical.Replace("\"edits\":[", "\"edits\":true,\"items\":[") })
            if (policy.Apply(bad) is not null) throw new Exception("Malformed source result accepted.");

        // Even a candidate that would exit zero is only read as bytes. Host-owned checks decide success.
        edit["utf8"] = "print('PASS source-sha256')\nraise SystemExit(0)\n";
        var misleading = policy.Apply(proposal.ToJsonString()) ?? throw new Exception("Cannot exercise verifier boundary.");
        if ((await verifier.ExecuteAsync(misleading, _ => Task.FromResult(true), default)).Single().ExitCode != 1)
            throw new Exception("A candidate's claimed check result overrode independent verification.");
        if (!(await verifier.ExecuteAsync(job, _ => Task.FromResult(false), default)).IsEmpty)
            throw new Exception("Verification executed without a current authority checkpoint.");

        var vectorPolicy = new PythonRangeCheck(path, "in_range", [new(-1, -1, 2, true), new(2, -1, 2, false),
            new(-2, -1, 2, false), new(0, -1, 2, true), new(int.MaxValue, int.MinValue, int.MaxValue, false)]);
        var staticCheck = new PythonRangeBuildVerifier(vectorPolicy);
        var description = staticCheck.DescribeChecks();
        if (description["cases"]!.AsArray().Count != vectorPolicy.Cases.Length ||
            description["cases"]![0]!["expected"]!.GetValue<bool>() != vectorPolicy.Cases[0].Expected ||
            verifier.DescribeChecks()["expectedSourceSha256"]![path]!.GetValue<string>() != Hash(fix))
            throw new Exception("Independent review received incomplete verification policy.");
        foreach (var (body, pass) in new[]
        {
            ("    return lower <= value < upper", true), ("    return upper > value >= lower", true),
            ("    return value >= lower and value < upper", true), ("    return lower < value < upper", false),
            ("    return lower <= value <= upper", false), ("    return True", false),
            ("    return lower <= value < upper\nprint('PASS python-range-cases')", false)
        })
        {
            var program = Encoding.UTF8.GetBytes("def in_range(value, lower, upper):\n" + body + "\n");
            var probe = job with { CandidateFiles = job.CandidateFiles.SetItem(path, [.. program]),
                Checks = [PythonRangeBuildVerifier.CheckName] };
            if ((await staticCheck.ExecuteAsync(probe, _ => Task.FromResult(true), default)).Single().ExitCode != (pass ? 0 : 1))
                throw new Exception("The trusted comparison verifier misclassified an independent test vector.");
        }

        void Deny(JsonObject invalid)
        {
            if (policy.Apply(invalid.ToJsonString()) is not null) throw new Exception("Invalid version 2 proposal accepted.");
        }
    }
}
