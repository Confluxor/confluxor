using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Workflows;

public sealed record RangeExample([property: JsonRequired] int Value, [property: JsonRequired] int Lower,
    [property: JsonRequired] int Upper, [property: JsonRequired] bool Expected);

public sealed record PythonRangeCheck(string Path, string Function, RangeExample[] Cases)
{
    public bool IsValid() => GeneratedBuildPolicy.IsSourcePath(Path) && Path.EndsWith(".py", StringComparison.Ordinal) &&
        Function is { Length: > 3 and <= 64 } && Function.StartsWith("in_", StringComparison.Ordinal) &&
        Function.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && Cases is { Length: > 0 and <= 64 } &&
        Cases.All(example => example is not null) &&
        Cases.Select(example => (example.Value, example.Lower, example.Upper)).Distinct().Count() == Cases.Length;
}

/// <summary>Interpret a complete two-line Python module in a bounded grammar. Neither candidate bytes
/// nor a candidate-controlled checker are ever given to an interpreter or compiler.</summary>
public sealed class PythonRangeBuildVerifier : IPureSourceBuildVerifier
{
    public const string CheckName = "python-range-cases";
    // Python chained integer comparisons and 'and' between two comparisons have the
    // same exact truth conditions over these three integer arguments. Reject every other form.
    private const string Operand = "(value|lower|upper)";
    private const string Operator = "[ ]*(<=|>=|==|!=|<|>)[ ]*";
    private static readonly Regex Expression = new(
        @"\A[ ]+return[ ]+" + Operand + Operator + Operand + "(?:[ ]+and[ ]+" + Operand + ")?" + Operator + Operand + @"[ ]*\z",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private readonly string path;
    private readonly string signature;
    private readonly ImmutableArray<RangeExample> examples;
    public string PolicyDigest { get; }
    public bool ContainmentApproved => true;

    public PythonRangeBuildVerifier(PythonRangeCheck rule)
    {
        if (!rule.IsValid()) throw new ArgumentException("Invalid Python range check.");
        path = rule.Path;
        signature = $"def {rule.Function}(value, lower, upper):";
        examples = [.. rule.Cases];
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
        {
            writer.Write("orchestrix-python-range-cases-v1");
            writer.Write(path);
            writer.Write(signature);
            foreach (var example in examples)
            {
                writer.Write(example.Value);
                writer.Write(example.Lower);
                writer.Write(example.Upper);
                writer.Write(example.Expected);
            }
        }
        PolicyDigest = Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }

    public JsonObject DescribeChecks()
    {
        var tests = new JsonArray();
        foreach (var example in examples)
            tests.Add(new JsonObject { ["value"] = example.Value, ["lower"] = example.Lower,
                ["upper"] = example.Upper, ["expected"] = example.Expected });
        return new JsonObject { ["name"] = CheckName, ["path"] = path, ["signature"] = signature, ["cases"] = tests };
    }

    public bool SupportsChecks(ImmutableHashSet<string> checks) => checks.SetEquals([CheckName]);

    public async Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!EngineeringBuild.Valid(job) || !SupportsChecks(job.Checks) || !await checkpoint(token)) return [];
        var passed = job.CandidateFiles.Count == job.BaseFiles.Count && job.BaseFiles.ContainsKey(path) &&
            job.BaseFiles.All(entry => job.CandidateFiles.TryGetValue(entry.Key, out var bytes) &&
                (entry.Key == path || bytes.AsSpan().SequenceEqual(entry.Value.AsSpan()))) &&
            MatchesCases(job.CandidateFiles[path]);
        return [new(CheckName, passed ? 0 : 1)];
    }

    private bool MatchesCases(ImmutableArray<byte> bytes)
    {
        if (bytes.Length > 1024 || bytes.Any(b => b >= 128)) return false;
        var text = Encoding.ASCII.GetString(bytes.AsSpan()).Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = text.Split('\n');
        if (lines.Length is not (2 or 3) || lines.Length == 3 && lines[2] != "" || lines[0] != signature) return false;
        var match = Expression.Match(lines[1]);
        if (!match.Success) return false;
        foreach (var example in examples)
        {
            int OperandAt(int index) => match.Groups[index].Value switch
            {
                "value" => example.Value, "lower" => example.Lower, "upper" => example.Upper,
                _ => throw new InvalidOperationException("Unknown operand in the verifier grammar.")
            };
            var first = Compare(OperandAt(1), match.Groups[2].Value, OperandAt(3));
            var second = Compare(OperandAt(match.Groups[4].Success ? 4 : 3), match.Groups[5].Value, OperandAt(6));
            if ((first && second) != example.Expected) return false;
        }
        return true;
    }

    private static bool Compare(int left, string operation, int right) => operation switch
    {
        "<" => left < right, "<=" => left <= right, "==" => left == right, "!=" => left != right,
        ">" => left > right, ">=" => left >= right,
        _ => throw new InvalidOperationException("Unknown operator in the verifier grammar.")
    };
}
