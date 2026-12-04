using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Workflows;

/// <summary>A fixed, in-process data check for JSON engineering tasks. Never executes candidate code.</summary>
public sealed class JsonPropertyBuildVerifier : IGeneratedBuildVerifier
{
    public const string CheckName = "json-property";
    private readonly string path;
    private readonly string property;
    private readonly string expected;
    public string PolicyDigest { get; }
    public bool ContainmentApproved => true;

    public JsonPropertyBuildVerifier(string path, string property, string expected)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 240 ||
            string.IsNullOrWhiteSpace(property) || property.Length > 256 || expected is null || expected.Length > 2048)
            throw new ArgumentException("Invalid JSON verification policy.");
        this.path = path;
        this.property = property;
        this.expected = expected;
        using var policy = new MemoryStream();
        using (var writer = new BinaryWriter(policy, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("v02-json-property-v1");
            writer.Write(path);
            writer.Write(property);
            writer.Write(expected);
        }
        PolicyDigest = Convert.ToHexString(SHA256.HashData(policy.ToArray()));
    }

    public bool SupportsChecks(ImmutableHashSet<string> checks) => checks.SetEquals([CheckName]);

    public async Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token)
    {
        if (!EngineeringBuild.Valid(job) || !SupportsChecks(job.Checks) || !await checkpoint(token))
            return [];
        if (!job.CandidateFiles.TryGetValue(path, out var bytes) || bytes.Length > 256 * 1024)
            return [new(CheckName, 1)];
        token.ThrowIfCancellationRequested();
        try
        {
            using var document = JsonDocument.Parse(bytes.AsMemory(), new JsonDocumentOptions
            {
                MaxDepth = 32, AllowDuplicateProperties = false
            });
            var passed = document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.String && value.GetString() == expected;
            return [new(CheckName, passed ? 0 : 1)];
        }
        catch (JsonException) { return [new(CheckName, 1)]; }
    }
}
