using System.Text;

namespace Orchestrix.Core.Workflows;

public sealed record ReviewFileVersion(string Encoding, string Content);
public sealed record ReviewFileChange(string Path, ReviewFileVersion? Before, ReviewFileVersion? After);

public sealed record ReviewedBuild(EngineeringCandidate Candidate, ReadOnlyMemory<byte> Diff)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Binds the displayed checks and risks to the existing version 1 publication report.</summary>
    public string ReportDigest => DraftReviewManifest.Report(Candidate);

    public IReadOnlyList<ReviewFileChange> ReadChanges()
    {
        using var stream = new MemoryStream(Diff.ToArray(), writable: false);
        using var reader = new BinaryReader(stream, Utf8);
        if (reader.ReadInt32() != 1 || reader.ReadInt32() != Candidate.ChangedFiles.Length)
            throw new InvalidDataException("Unexpected review diff header.");
        var changes = new List<ReviewFileChange>(Candidate.ChangedFiles.Length);
        foreach (var expected in Candidate.ChangedFiles)
        {
            if (reader.ReadString() != expected) throw new InvalidDataException("Unexpected review path.");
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
                    return new("utf-8", text);
            }
            catch (DecoderFallbackException) { /* Present binary content losslessly below. */ }
            return new("base64", Convert.ToBase64String(bytes));
        }
    }
}
