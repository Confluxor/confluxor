using System.Security.Cryptography;
using System.Text;

namespace Orchestrix.Context.LocalFiles;

/// <summary>Reads only explicitly granted files in an operator-controlled, stable local snapshot.</summary>
internal sealed class RepositorySnapshot
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly DirectoryInfo root;
    private readonly Stack<DirectoryInfo> rootAncestors = new();
    private readonly HashSet<string> allowedPaths;

    internal RepositorySnapshot(string rootPath, IEnumerable<string> allowedPaths)
    {
        if (!Path.IsPathFullyQualified(rootPath))
            throw new ArgumentException("An absolute snapshot directory is required.", nameof(rootPath));
        root = new DirectoryInfo(Path.GetFullPath(rootPath));
        for (DirectoryInfo? ancestor = root; ancestor is not null; ancestor = ancestor.Parent)
            rootAncestors.Push(ancestor);
        this.allowedPaths = new(StringComparer.Ordinal);
        foreach (var path in allowedPaths)
        {
            if (!IsRelativeFile(path))
                throw new ArgumentException("An invalid snapshot grant was supplied.", nameof(allowedPaths));
            this.allowedPaths.Add(path);
            if (this.allowedPaths.Count > LocalContext.MaximumSources)
                throw new ArgumentException("Too many snapshot grants.", nameof(allowedPaths));
        }
    }

    internal async ValueTask<(string Text, DateTimeOffset ObservedAt, string Version)?> ReadAsync(
        string path, CancellationToken cancellationToken)
    {
        if (path is null || !allowedPaths.Contains(path))
            return null;

        try
        {
            foreach (var ancestor in rootAncestors)
            {
                if (!IsSafe(ancestor, directory: true))
                    return null;
            }

            var segments = path.Split('/');
            var current = root.FullName;
            foreach (var segment in segments[..^1])
            {
                current = Path.Combine(current, segment);
                if (!IsSafe(new DirectoryInfo(current), directory: true))
                    return null;
            }

            var file = new FileInfo(Path.Combine(current, segments[^1]));
            if (!IsSafe(file, directory: false))
                return null;
            var expectedLength = file.Length;
            if (expectedLength is < 1 or > LocalContext.MaximumSourceBytes)
                return null;

            var observedAt = new DateTimeOffset(file.LastWriteTimeUtc);
            await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var bytes = new byte[(int)expectedLength + 1];
            var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (length != bytes.Length - 1)
                return null;

            var content = bytes.AsSpan(0, length);
            var text = Utf8.GetString(content);
            if (text.StartsWith('\uFEFF'))
                text = text[1..];
            if (string.IsNullOrWhiteSpace(text) || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                return null;

            return (text, observedAt, "sha256:" + Convert.ToHexString(SHA256.HashData(content)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static bool IsSafe(FileSystemInfo entry, bool directory)
    {
        var attributes = File.GetAttributes(entry.FullName);
        return (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
            attributes.HasFlag(FileAttributes.Directory) == directory && entry.LinkTarget is null;
    }

    private static bool IsRelativeFile(string path) =>
        !string.IsNullOrEmpty(path) && path.Length <= 1024 &&
        path.Split('/').All(segment => segment.Length > 0 && char.IsAsciiLetterOrDigit(segment[0]) &&
            segment[^1] != '.' && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') &&
            !IsReserved(segment.Split('.')[0]));

    private static bool IsReserved(string stem)
    {
        var upper = stem.ToUpperInvariant();
        return upper is "CON" or "PRN" or "AUX" or "NUL" ||
            upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) ||
                upper.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(upper[3]);
    }
}
