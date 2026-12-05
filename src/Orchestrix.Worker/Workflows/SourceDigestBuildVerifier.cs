using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Workflows;

/// <summary>Checks independently approved source bytes without loading or executing the candidate.</summary>
public sealed class SourceDigestBuildVerifier : IPureSourceBuildVerifier
{
    public const string CheckName = "source-sha256";
    private readonly ImmutableSortedDictionary<string, string> expected;
    public string PolicyDigest { get; }
    public bool ContainmentApproved => true;

    public SourceDigestBuildVerifier(IReadOnlyDictionary<string, string> expected)
    {
        if (expected.Count is 0 or > 32 || expected.Any(pair => !GeneratedBuildPolicy.IsSourcePath(pair.Key) ||
            pair.Value is not { Length: 64 } || !pair.Value.All(char.IsAsciiHexDigit)))
            throw new ArgumentException("Each source assertion requires a permitted path and a SHA-256 digest.");
        this.expected = expected.ToImmutableSortedDictionary(pair => pair.Key, pair => pair.Value.ToUpperInvariant(),
            StringComparer.Ordinal);
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
        {
            writer.Write("orchestrix-source-sha256-v1");
            foreach (var (path, digest) in this.expected)
            {
                writer.Write(path);
                writer.Write(digest);
            }
        }
        PolicyDigest = Convert.ToHexString(SHA256.HashData(data.ToArray()));
    }

    public JsonObject DescribeChecks()
    {
        var assertions = new JsonObject();
        foreach (var (name, hash) in expected) assertions[name] = hash;
        return new JsonObject { ["name"] = CheckName, ["expectedSourceSha256"] = assertions };
    }

    public bool SupportsChecks(ImmutableHashSet<string> checks) => checks.SetEquals([CheckName]);

    public async Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!EngineeringBuild.Valid(job) || !SupportsChecks(job.Checks) || !await checkpoint(token)) return [];
        var passed = expected.Keys.All(job.CandidateFiles.ContainsKey) &&
            job.BaseFiles.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(job.CandidateFiles.Keys) &&
            job.CandidateFiles.All(pair => expected.TryGetValue(pair.Key, out var digest)
                ? Convert.ToHexString(SHA256.HashData(pair.Value.AsSpan())) == digest
                : pair.Value.AsSpan().SequenceEqual(job.BaseFiles[pair.Key].AsSpan()));
        return [new(CheckName, passed ? 0 : 1)];
    }
}
