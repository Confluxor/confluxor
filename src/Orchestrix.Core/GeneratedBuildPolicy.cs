using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Orchestrix.Core.Workflows;

/// <summary>All policy fields come from the service and its exact committed tree.</summary>
public sealed record GeneratedBuildPolicy(EngineeringBuildJob Baseline, ImmutableHashSet<string> WritablePaths)
{
    public string VerificationPolicyDigest { get; init; } = "";

    public bool Valid => VerificationPolicyDigest.Length == 64 && VerificationPolicyDigest.All(char.IsAsciiHexDigit) && EngineeringBuild.Valid(Baseline) && Baseline.BaseRevisions.Count == 1 &&
        Baseline.BaseFiles.Count == Baseline.CandidateFiles.Count &&
        Baseline.BaseFiles.All(f => Baseline.CandidateFiles.TryGetValue(f.Key, out var bytes) &&
            f.Value.AsSpan().SequenceEqual(bytes.AsSpan())) &&
        WritablePaths.Count is > 0 and <= 32 &&
        WritablePaths.All(path => Baseline.BaseFiles.Keys.Contains(path, StringComparer.Ordinal));

    public string Digest()
    {
        using var data = new MemoryStream();
        using (var w = new BinaryWriter(data, Encoding.UTF8, true))
        {
            w.Write("orchestrix-generated-build-policy-v1");
            w.Write(VerificationPolicyDigest);
            w.Write(EngineeringBuild.InputDigest(Baseline));
            foreach (var p in WritablePaths.Order(StringComparer.Ordinal)) w.Write(p);
        }
        return Convert.ToHexString(SHA256.HashData(data.ToArray()));
    }

    // V1 only replaces existing regular-file bytes in the server's in-memory tree.
    // No model-supplied path ever reaches a filesystem operation.
    public EngineeringBuildJob? Apply(string response)
    {
        if (!Valid || response.Length is 0 or > 32768) return null;
        try
        {
            using var parsed = JsonDocument.Parse(response, new JsonDocumentOptions { MaxDepth = 5 });
            var root = parsed.RootElement;
            if (!Exact(root, "policy", "edits") || root.GetProperty("policy").GetString() != Digest()) return null;
            var edits = root.GetProperty("edits");
            if (edits.GetArrayLength() is 0 or > 32) return null;
            var tree = Baseline.BaseFiles.ToBuilder();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edit in edits.EnumerateArray())
            {
                if (!Exact(edit, "path", "beforeSha256", "utf8")) return null;
                var path = edit.GetProperty("path").GetString();
                if (path is null || !seen.Add(path) || !WritablePaths.Contains(path, StringComparer.Ordinal) ||
                    !Baseline.BaseFiles.TryGetValue(path, out var before) ||
                    edit.GetProperty("beforeSha256").GetString() != Convert.ToHexString(SHA256.HashData(before.AsSpan())) ||
                    edit.GetProperty("utf8").GetString() is not { } text ||
                    text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return null;
                var after = new UTF8Encoding(false, true).GetBytes(text);
                if (after.AsSpan().SequenceEqual(before.AsSpan())) return null;
                tree[path] = [.. after];
            }
            var result = Baseline with { CandidateFiles = tree.ToImmutable() };
            return EngineeringBuild.Valid(result) ? result : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    internal static bool Exact(JsonElement obj, params string[] keys) =>
        obj.ValueKind == JsonValueKind.Object && obj.EnumerateObject().Count() == keys.Length &&
        keys.All(key => obj.TryGetProperty(key, out _));
}

public interface IGeneratedEngineeringCatalog
{
    Task<GeneratedBuildPolicy?> ResolveBuildPolicyAsync(StepInputAuthority authority, Guid run, CancellationToken token);
}


// Only engine-owned, bounded and replay-safe verifiers with identified assertions implement this.
// A general command runner or an untrusted test-process exit code is insufficient.
public interface IGeneratedBuildVerifier : IEngineeringBuildBackend
{
    string PolicyDigest { get; }
}
