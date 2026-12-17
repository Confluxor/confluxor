namespace Confluxor.Worker.Workflows;

internal static class GitTreePaths
{
    // Read the full pinned tree, including directory entries, to catch conflicts outside the selected files.
    internal static bool AllowsCreations(string listing, string[] creations)
    {
        if (listing.Length > 0 && !listing.EndsWith('\0')) return false;
        var existing = new Dictionary<string, (string Spelling, bool Directory)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in listing.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab <= 0 || tab == entry.Length - 1) return false;
            var path = entry[(tab + 1)..];
            if (!existing.TryAdd(path, (path, entry.StartsWith("040000 tree ", StringComparison.Ordinal))))
                existing[path] = ("", false);
        }

        foreach (var path in creations)
        {
            if (existing.ContainsKey(path)) return false;
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                var parent = path[..slash];
                if (existing.TryGetValue(parent, out var directory) && (!directory.Directory || directory.Spelling != parent))
                    return false;
            }
        }
        return true;
    }
}
