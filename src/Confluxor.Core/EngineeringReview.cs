using System.Text;

namespace Confluxor.Core.Workflows;

public sealed record ReviewFileVersion(string Encoding, string Content);
public sealed record ReviewFileChange(string Path, ReviewFileVersion? Before, ReviewFileVersion? After);

public sealed record ReviewedBuild(EngineeringCandidate Candidate, ReadOnlyMemory<byte> Diff)
{
    public const int MaximumDiffBytes = 34 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    [System.Text.Json.Serialization.JsonIgnore]
    public string? CandidateReference { get; init; }

    /// <summary>Binds the displayed checks and risks to the existing version 1 publication report.</summary>
    public string ReportDigest => DraftReviewManifest.Report(Candidate);

    public bool HasBoundDiff() => Diff.Length is >= 8 and <= MaximumDiffBytes &&
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Diff.Span)) == Candidate.DiffDigest;

    public IReadOnlyList<ReviewFileChange> ReadChanges() => ReadChanges(escapeBidiControls: false);

    public IReadOnlyList<ReviewFileChange> ReadDisplayChanges() => ReadChanges(escapeBidiControls: true);

    private IReadOnlyList<ReviewFileChange> ReadChanges(bool escapeBidiControls)
    {
        if (Candidate.ChangedFiles.IsDefault || Candidate.ChangedFiles.Length > 4096 ||
            !HasBoundDiff())
            throw new InvalidDataException("Review content does not match the bound candidate.");
        using var stream = new MemoryStream(Diff.ToArray(), writable: false);
        using var reader = new BinaryReader(stream, Utf8);
        if (reader.ReadInt32() != 1 || reader.ReadInt32() != Candidate.ChangedFiles.Length)
            throw new InvalidDataException("Unexpected review diff header.");
        var changes = new List<ReviewFileChange>(Candidate.ChangedFiles.Length);
        string? previous = null;
        foreach (var expected in Candidate.ChangedFiles)
        {
            if (!EngineeringBuild.SafeFilePath(expected) || string.CompareOrdinal(previous, expected) >= 0 ||
                reader.ReadString() != expected) throw new InvalidDataException("Unexpected review path.");
            previous = expected;
            changes.Add(new(expected, ReadVersion(), ReadVersion()));
        }
        if (stream.Position != stream.Length) throw new InvalidDataException("Trailing review data.");
        return changes;

        ReviewFileVersion? ReadVersion()
        {
            var length = reader.ReadInt32();
            if (length == -1) return null;
            if (length < 0 || length > stream.Length - stream.Position)
                throw new InvalidDataException("Invalid review file length.");
            var bytes = reader.ReadBytes(length);
            try
            {
                var text = Utf8.GetString(bytes);
                if (!text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
                    return escapeBidiControls && text.Any(BidiControl) ? new("utf-8-escaped", EscapeBidiControls(text)) : new("utf-8", text);
            }
            catch (DecoderFallbackException) { /* Present binary content losslessly below. */ }
            return new("base64", Convert.ToBase64String(bytes));
        }
    }

    private static bool BidiControl(char c) => c is '\u061C' or '\u200E' or '\u200F' or
        (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    // Keep ordinary source legible, and distinguish literal escapes from
    // characters that would change the review's display order.
    private static string EscapeBidiControls(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (BidiControl(c)) result.Append("\\u").Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
            else if (c == '\\') result.Append("\\\\");
            else result.Append(c);
        }
        return result.ToString();
    }
}
