using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Confluxor.Core.Workflows;

public readonly record struct BuildTextExcerpt(
    [property: JsonRequired] int ByteOffset, [property: JsonRequired] int ByteLength);

/// <summary>All policy fields come from the service and its exact captured tree.</summary>
public sealed record GeneratedBuildPolicy(EngineeringBuildJob Baseline, ImmutableHashSet<string> WritablePaths)
{
    public static int DefaultExcerptBytes => PersonalBuildLimits.Compatibility.WritableExcerptBytes;
    public static int DefaultResponseBytes => PersonalBuildLimits.Compatibility.FinalUtf8Bytes;
    public const int MaximumSupportedExcerptBytes = PersonalBuildTechnicalBounds.ArtifactBytes;
    public const int MaximumSupportedResponseBytes = PersonalBuildTechnicalBounds.ArtifactBytes;

    public int MaximumExcerptBytes { get; init; } = DefaultExcerptBytes;
    public int MaximumResponseBytes { get; init; } = DefaultResponseBytes;
    public SubscriptionInputLimits? EffectiveSubscriptionInputLimits { get; init; }
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    public const string ExcerptResponseContract =
        "Return version 3, the same baseRevision and policy, and edits. For a grant with byteOffset and byteLength, " +
        "copy its path and beforeSha256 and supply only the nonempty excerpt replacement in utf8. " +
        "Excerpt edits cannot rename or delete the file.";
    public const int MaximumReplacements = 256;
    public const string RevisionResponseContract =
        "For this revision, edits apply to the candidate in previousEdits: a file you omit keeps its previousEdits state. For a " +
        "file whose previousEdits utf8 is text, prefer an edit with exactly path, beforeSha256 copied from its grant, and " +
        "replacements: 1 to 256 objects with exactly find and replace. find is exact, nonempty text that occurs exactly once in " +
        "that previousEdits utf8, whitespace included; add surrounding text until it is unique. Every find is matched against " +
        "that text as supplied, so matches must not overlap, and replace must differ from find. One missing, repeated or " +
        "overlapping find discards the whole response. An edit with complete utf8 still works, and one that restores a file's " +
        "original content withdraws its change. Restate only what changes.";

    /// <summary>The revision contract of a run sealed with compact revisions.</summary>
    public const string CompactRevisionResponseContract =
        "For this revision, edits apply to the candidate in previousEdits: a file you omit keeps its previousEdits state. For a " +
        "file whose previousEdits utf8 is text, prefer an edit with exactly path, beforeSha256 copied from its grant, and " +
        "replacements: 1 to 256 objects with exactly find and replace. find is exact, nonempty text that occurs exactly once in " +
        "that previousEdits utf8, whitespace included; add surrounding text until it is unique. Every find is matched against " +
        "that text as supplied, so matches must not overlap. A replacement whose find is missing, repeated or overlapping is " +
        "left out while the others apply, and that candidate cannot be approved. unappliedEdits, when present, lists the " +
        "replacements of your previous revision that were left out; previousEdits is the candidate without them. An edit with " +
        "complete utf8 still works, and one that restores a file's original content withdraws its change. Restate only what changes.";

    public ImmutableHashSet<string> ParallelAuthorPaths { get; init; } = [];
    public int ProposalVersion { get; init; } = 1;
    public string VerificationPolicyDigest { get; init; } = "";
    public string? ExecutableCheckPolicyDigest { get; init; }
    public bool RemoteWorkspacePaths { get; init; }
    public ImmutableDictionary<string, BuildTextExcerpt> WritableExcerpts { get; init; } =
        ImmutableDictionary<string, BuildTextExcerpt>.Empty;

    public bool Valid => MaximumExcerptBytes is > 0 and <= MaximumSupportedExcerptBytes &&
        MaximumResponseBytes is > 0 and <= MaximumSupportedResponseBytes &&
        EffectiveSubscriptionInputLimits is null or { ValidPersonalWire: true } && ProposalVersion is 1 or 2 or 3 &&
        (!RemoteWorkspacePaths || ProposalVersion == 3) &&
        (ExecutableCheckPolicyDigest is null || ExecutableCheckPolicyDigest is { Length: 64 } digest &&
            digest.All(char.IsAsciiHexDigit)) &&
        VerificationPolicyDigest.Length == 64 && VerificationPolicyDigest.All(char.IsAsciiHexDigit) &&
        EngineeringBuild.Valid(Baseline) && Baseline.BaseRevisions.Count == 1 &&
        Baseline.BaseFiles.Count == Baseline.CandidateFiles.Count &&
        Baseline.BaseFiles.All(f => Baseline.CandidateFiles.TryGetValue(f.Key, out var bytes) &&
            f.Value.AsSpan().SequenceEqual(bytes.AsSpan())) &&
        (ParallelAuthorPaths.IsEmpty || ProposalVersion is (2 or 3) && ParallelAuthorPaths.IsProperSubsetOf(WritablePaths)) &&
        WritablePaths.Count is > 0 and <= 32 &&
        (WritableExcerpts.IsEmpty || ProposalVersion == 3 && RemoteWorkspacePaths && ParallelAuthorPaths.IsEmpty &&
            WritableExcerpts.All(ValidExcerpt)) &&
        (ProposalVersion == 3 ? ValidWorkspaceGrants() :
            (ProposalVersion == 1 || Baseline.BaseFiles.Keys.All(IsSourcePath)) &&
            WritablePaths.All(path => Baseline.BaseFiles.Keys.Contains(path, StringComparer.Ordinal)));

    private bool ValidWorkspaceGrants()
    {
        var paths = Baseline.BaseFiles.Keys.Concat(WritablePaths).ToHashSet(StringComparer.Ordinal);
        var portablePaths = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (paths.Count != portablePaths.Count ||
            !paths.All(path => RemoteWorkspacePaths ? IsRemoteWorkspacePath(path) : IsWorkspacePath(path)) ||
            Baseline.BaseFiles.Keys.Any(IsIndependentTestPath)) return false;
        var directories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                var prefix = path[..slash];
                if (portablePaths.Contains(prefix) || !directories.TryAdd(prefix, prefix) && directories[prefix] != prefix)
                    return false;
            }
        return true;
    }

    public string Digest()
    {
        using var data = new MemoryStream();
        using (var w = new BinaryWriter(data, Encoding.UTF8, true))
        {
            w.Write(ProposalVersion switch
            {
                1 => "orchestrix-generated-build-policy-v1",
                3 => "orchestrix-workspace-proposal-policy-v3",
                _ => "orchestrix-source-proposal-policy-v2"
            });
            w.Write(VerificationPolicyDigest);
            w.Write(EngineeringBuild.InputDigest(Baseline));
            foreach (var p in WritablePaths.Order(StringComparer.Ordinal)) w.Write(p);
            if (!ParallelAuthorPaths.IsEmpty)
            {
                w.Write("parallel-author-partition-v1");
                foreach (var p in ParallelAuthorPaths.Order(StringComparer.Ordinal)) w.Write(p);
            }
            if (ExecutableCheckPolicyDigest is not null)
            {
                w.Write("supplemental-executable-check-v1");
                w.Write(ExecutableCheckPolicyDigest);
            }
            if (MaximumExcerptBytes != DefaultExcerptBytes || MaximumResponseBytes != DefaultResponseBytes)
            {
                w.Write("personal-build-byte-limits-v1");
                w.Write(MaximumExcerptBytes);
                w.Write(MaximumResponseBytes);
            }
            if (EffectiveSubscriptionInputLimits is { } limits)
            {
                w.Write("personal-build-subscription-input-v1");
                w.Write(limits.MaximumWords);
                w.Write(limits.MaximumSerializedBytes);
            }
            if (RemoteWorkspacePaths) w.Write("remote-workspace-paths-v1");
            if (!WritableExcerpts.IsEmpty)
            {
                w.Write("remote-workspace-excerpts-v1");
                w.Write(WritableExcerpts.Count);
                foreach (var (path, excerpt) in WritableExcerpts.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                {
                    w.Write(path);
                    w.Write(excerpt.ByteOffset);
                    w.Write(excerpt.ByteLength);
                }
            }
        }
        return Convert.ToHexString(SHA256.HashData(data.ToArray()));
    }

    internal bool AcceptsResponse(string? response) => ResponseFits(response, MaximumResponseBytes);

    /// <summary>Re-evaluate a retained author proposal under a successor run without changing its stored bytes.</summary>
    public string? RebindVerifiedAuthorResponse(string response, string? predecessorRevision = null)
    {
        if (!Valid || !AcceptsResponse(response) || !ModelJsonResponse.TryNormalize(response, out var normalizedInput)) return null;
        try
        {
            using var parsed = JsonDocument.Parse(normalizedInput,
                new JsonDocumentOptions { MaxDepth = 5, AllowDuplicateProperties = false });
            var root = parsed.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("policy", out var recorded) ||
                recorded.ValueKind != JsonValueKind.String || recorded.GetString() is not { Length: 64 } prior ||
                !prior.All(char.IsAsciiHexDigit) ||
                (ProposalVersion == 1 ? !Exact(root, "policy", "edits") :
                    !Exact(root, "version", "baseRevision", "policy", "edits"))) return null;
            if (ProposalVersion != 1 &&
                (root.GetProperty("baseRevision").GetString() is not { Length: 64 } priorRevision ||
                 !priorRevision.All(char.IsAsciiHexDigit) ||
                 predecessorRevision is not null && priorRevision != predecessorRevision)) return null;
            var rebound = JsonNode.Parse(normalizedInput) as JsonObject;
            if (rebound is null) return null;
            rebound["policy"] = Digest();
            if (ProposalVersion != 1) rebound["baseRevision"] = Baseline.BaseRevisions.Single().Value;
            var normalized = rebound.ToJsonString();
            return Apply(normalized) is not null ? normalized : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// A stored workspace answer of an earlier run, naming this policy and source instead of its own. The caller applies or
    /// parses it under every current rule and proves the resulting diff.
    /// </summary>
    public string? RebindResponse(string response, string? priorRevision)
    {
        if (!Valid || ProposalVersion != 3 || !AcceptsResponse(response) ||
            !ModelJsonResponse.TryNormalize(response, out var normalizedInput)) return null;
        try
        {
            if (JsonNode.Parse(normalizedInput, null, new() { MaxDepth = 5, AllowDuplicateProperties = false }) is not JsonObject answer ||
                answer["policy"] is not JsonValue named || !named.TryGetValue<string>(out var prior) ||
                prior.Length != 64 || !prior.All(char.IsAsciiHexDigit)) return null;
            answer["policy"] = Digest();
            if (priorRevision is not null)
            {
                if (answer["baseRevision"] is not JsonValue recorded || !recorded.TryGetValue<string>(out var revision) ||
                    revision != priorRevision) return null;
                answer["baseRevision"] = Baseline.BaseRevisions.Single().Value;
            }
            return CompactJson.Serialize(answer);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    public static bool ResponseFits(string? response, int maximumUtf8Bytes)
    {
        if (response is not { Length: > 0 } || response.Length > maximumUtf8Bytes) return false;
        try { return StrictUtf8.GetByteCount(response) <= maximumUtf8Bytes; }
        catch (EncoderFallbackException) { return false; }
    }

    // Apply proposed edits to the service-owned in-memory tree. The accepted tree
    // still requires materialization, preventive containment and verification.
    public EngineeringBuildJob? Apply(string response) => Apply(response, null);

    /// <summary>
    /// Apply a revision to the previous candidate. An edit may list exact replacements in the text the author was shown
    /// for a previously edited file, and a file the revision does not name keeps its previous state. The resulting files
    /// meet the same path, preimage, excerpt and text rules as a complete proposal.
    /// </summary>
    public EngineeringBuildJob? ApplyRevision(string response, EngineeringBuildJob previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        return ProposalVersion == 3 && previous.BaseFiles == Baseline.BaseFiles ? Apply(response, previous) : null;
    }

    /// <summary>
    /// Apply a revision as <see cref="ApplyRevision"/> does, but leave out each replacement whose find does not occur, occurs
    /// more than once or overlaps another match, and report it. Nothing is matched approximately, and every other rule still
    /// refuses the whole response. The candidate equals the previous one when no replacement applies.
    /// </summary>
    public RevisedBuildCandidate? ApplyCompactRevision(string response, EngineeringBuildJob previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        var unapplied = ImmutableArray.CreateBuilder<UnappliedBuildEdit>();
        return ProposalVersion == 3 && previous.BaseFiles == Baseline.BaseFiles &&
            Apply(response, previous, unapplied) is { } candidate ? new(candidate, unapplied.ToImmutable()) : null;
    }

    private EngineeringBuildJob? Apply(string response, EngineeringBuildJob? previous,
        ImmutableArray<UnappliedBuildEdit>.Builder? unapplied = null)
    {
        if (!Valid || !AcceptsResponse(response) || !ModelJsonResponse.TryNormalize(response, out var normalized)) return null;
        try
        {
            using var parsed = JsonDocument.Parse(normalized, new JsonDocumentOptions { MaxDepth = 5, AllowDuplicateProperties = false });
            var root = parsed.RootElement;
            if (ProposalVersion == 1)
            {
                if (!Exact(root, "policy", "edits")) return null;
            }
            else if (!Exact(root, "version", "baseRevision", "policy", "edits") ||
                root.GetProperty("version").ValueKind != JsonValueKind.Number ||
                !root.GetProperty("version").TryGetInt32(out var version) || version != ProposalVersion ||
                root.GetProperty("baseRevision").GetString() != Baseline.BaseRevisions.Single().Value)
                return null;
            if (root.GetProperty("policy").GetString() != Digest()) return null;
            var edits = root.GetProperty("edits");
            if (edits.GetArrayLength() is 0 or > 32) return null;
            if (ProposalVersion == 3) return ApplyWorkspaceEdits(edits, previous, unapplied);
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

    private EngineeringBuildJob? ApplyWorkspaceEdits(JsonElement edits, EngineeringBuildJob? previous,
        ImmutableArray<UnappliedBuildEdit>.Builder? unapplied)
    {
        var tree = (previous?.CandidateFiles ?? Baseline.BaseFiles).ToBuilder();
        var touched = new HashSet<string>(StringComparer.Ordinal);
        // A qualified personal author may repeat a file it leaves alone. That edit changes nothing, so it is ignored.
        var ignoresUnchanged = unapplied is not null || previous is null && EffectiveSubscriptionInputLimits is not null;
        foreach (var edit in edits.EnumerateArray())
        {
            var rename = Exact(edit, "path", "beforeSha256", "renameTo");
            var replaces = previous is not null && Exact(edit, "path", "beforeSha256", "replacements");
            if (!rename && !replaces && !Exact(edit, "path", "beforeSha256", "utf8")) return null;
            if (edit.GetProperty("path").GetString() is not { } path || !Authorize(path)) return null;

            var exists = Baseline.BaseFiles.TryGetValue(path, out var before);
            var excerpted = WritableExcerpts.TryGetValue(path, out var excerpt);
            var preimage = edit.GetProperty("beforeSha256").GetString();
            if (preimage != (exists ? BeforeSha256(path) : null)) return null;

            if (rename)
            {
                if (!exists || excerpted || edit.GetProperty("renameTo").GetString() is not { } destination ||
                    !Authorize(destination) || Baseline.BaseFiles.ContainsKey(destination) || IsIndependentTestPath(destination))
                    return null;
                tree.Remove(path);
                tree[destination] = before;
                continue;
            }

            string? content;
            if (replaces)
            {
                var text = PreviousText(path);
                var replacements = edit.GetProperty("replacements");
                if (unapplied is not null)
                {
                    if (ReplaceMatching(path, text, replacements, unapplied) is not { } matched) return null;
                    if (text is null || matched == text) continue;
                    content = matched;
                }
                else if (text is null || Replace(text, replacements) is not { } replaced) return null;
                else content = replaced;
            }
            else content = edit.GetProperty("utf8").GetString();
            if (content is null)
            {
                // A revision may also withdraw a file that only the previous candidate created.
                if (excerpted || !exists && previous?.CandidateFiles.ContainsKey(path) != true) return null;
                tree.Remove(path);
                continue;
            }
            if (content.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return null;
            var after = StrictUtf8.GetBytes(content);
            if (excerpted)
            {
                if (after.Length == 0 || after.Length > MaximumExcerptBytes) return null;
                if (after.AsSpan().SequenceEqual(before.AsSpan(excerpt.ByteOffset, excerpt.ByteLength)))
                {
                    if (!Withdraw(path, before)) return null;
                    continue;
                }
                var end = excerpt.ByteOffset + excerpt.ByteLength;
                tree[path] = [.. before.AsSpan(0, excerpt.ByteOffset), .. after, .. before.AsSpan()[end..]];
                continue;
            }
            if (exists && after.AsSpan().SequenceEqual(before.AsSpan()))
            {
                if (!Withdraw(path, before)) return null;
                continue;
            }
            tree[path] = [.. after];
        }
        var result = Baseline with { CandidateFiles = tree.ToImmutable() };
        // An answer that withdraws or repeats everything proposes nothing.
        if ((previous is not null || ignoresUnchanged) && result.CandidateFiles.Count == Baseline.BaseFiles.Count &&
            result.CandidateFiles.All(file => Baseline.BaseFiles.TryGetValue(file.Key, out var original) &&
                original.AsSpan().SequenceEqual(file.Value.AsSpan()))) return null;
        return EngineeringBuild.Valid(result) ? result : null;

        // Restoring the original content is an edit only where the previous candidate changed it.
        bool Withdraw(string path, ImmutableArray<byte> original)
        {
            if (previous is null || previous.CandidateFiles.TryGetValue(path, out var changed) &&
                changed.AsSpan().SequenceEqual(original.AsSpan())) return ignoresUnchanged;
            tree[path] = original;
            return true;
        }

        // Exactly the text that previousEdits supplied: only a file the previous candidate changed and kept has one.
        string? PreviousText(string path)
        {
            if (!previous!.CandidateFiles.TryGetValue(path, out var bytes) ||
                Baseline.BaseFiles.TryGetValue(path, out var original) && original.AsSpan().SequenceEqual(bytes.AsSpan())) return null;
            _ = StrictUtf8.GetCharCount(bytes.AsSpan());
            return ReadReviewText(path, bytes);
        }

        bool Authorize(string path) => WritablePaths.Contains(path, StringComparer.Ordinal) && touched.Add(path);
    }

    // Every find is located in the original text, so the order of the list has no effect.
    private static string? Replace(string text, JsonElement replacements)
    {
        if (replacements.ValueKind != JsonValueKind.Array || replacements.GetArrayLength() is 0 or > MaximumReplacements) return null;
        var found = new List<(int Start, int End, string Text)>();
        foreach (var replacement in replacements.EnumerateArray())
        {
            if (!Exact(replacement, "find", "replace") || replacement.GetProperty("find").GetString() is not { Length: > 0 } find ||
                replacement.GetProperty("replace").GetString() is not { } replace || find == replace) return null;
            var start = text.IndexOf(find, StringComparison.Ordinal);
            if (start < 0 || text.IndexOf(find, start + 1, StringComparison.Ordinal) >= 0) return null;
            found.Add((start, start + find.Length, replace));
        }
        found.Sort((left, right) => left.Start.CompareTo(right.Start));
        var result = new StringBuilder();
        var position = 0;
        foreach (var (start, end, replace) in found)
        {
            if (start < position) return null;
            result.Append(text, position, start - position).Append(replace);
            position = end;
        }
        var changed = result.Append(text, position, text.Length - position).ToString();
        return changed == text ? null : changed;
    }

    // Text the author was not shown has no match, so every replacement in such a file is missing.
    private static string? ReplaceMatching(string path, string? text, JsonElement replacements,
        ImmutableArray<UnappliedBuildEdit>.Builder unapplied)
    {
        if (replacements.ValueKind != JsonValueKind.Array || replacements.GetArrayLength() > MaximumReplacements) return null;
        var source = text ?? "";
        var found = new List<(int Index, int Start, int End, string Find, string Text)>();
        var refused = new SortedDictionary<int, UnappliedBuildEdit>();
        var index = -1;
        foreach (var replacement in replacements.EnumerateArray())
        {
            index++;
            if (!Exact(replacement, "find", "replace") || replacement.GetProperty("find").GetString() is not { Length: > 0 } find ||
                replacement.GetProperty("replace").GetString() is not { } replace || HasControl(find) || HasControl(replace)) return null;
            var start = source.IndexOf(find, StringComparison.Ordinal);
            if (start < 0) refused.Add(index, new(path, index, "missing", find));
            else if (source.IndexOf(find, start + 1, StringComparison.Ordinal) >= 0) refused.Add(index, new(path, index, "repeated", find));
            else found.Add((index, start, start + find.Length, find, replace));
        }
        found.Sort((left, right) => (left.Start, left.Index).CompareTo((right.Start, right.Index)));
        // Neither side of an overlap applies: choosing one would guess what the author meant.
        var end = -1;
        for (var item = 0; item < found.Count; item++)
        {
            var match = found[item];
            if (match.Start < end || item + 1 < found.Count && found[item + 1].Start < match.End)
                refused.Add(match.Index, new(path, match.Index, "overlapping", match.Find));
            end = Math.Max(end, match.End);
        }
        var result = new StringBuilder();
        var position = 0;
        foreach (var match in found.Where(match => !refused.ContainsKey(match.Index)))
        {
            result.Append(source, position, match.Start - position).Append(match.Text);
            position = match.End;
        }
        unapplied.AddRange(refused.Values);
        return result.Append(source, position, source.Length - position).ToString();

        static bool HasControl(string value) => value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
    }

    private bool ValidExcerpt(KeyValuePair<string, BuildTextExcerpt> entry)
    {
        var (path, excerpt) = entry;
        if (!WritablePaths.Contains(path, StringComparer.Ordinal) || !Baseline.BaseFiles.TryGetValue(path, out var bytes) ||
            excerpt.ByteOffset < 0 || (excerpt.ByteLength <= 0 || excerpt.ByteLength > MaximumExcerptBytes) ||
            excerpt.ByteOffset > bytes.Length - excerpt.ByteLength) return false;
        try
        {
            return !StrictUtf8.GetString(bytes.AsSpan(excerpt.ByteOffset, excerpt.ByteLength))
                .Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
        }
        catch (DecoderFallbackException) { return false; }
    }

    public string ReadAuthorText(string path) => StrictUtf8.GetString(AuthorBytes(path));

    public string ReadReviewText(string path, ImmutableArray<byte> proposed)
    {
        if (!WritableExcerpts.TryGetValue(path, out var excerpt)) return Encoding.UTF8.GetString(proposed.AsSpan());
        var original = Baseline.BaseFiles[path].AsSpan();
        var after = proposed.AsSpan();
        var replacementLength = after.Length - (original.Length - excerpt.ByteLength);
        if ((replacementLength <= 0 || replacementLength > MaximumExcerptBytes) || !after.StartsWith(original[..excerpt.ByteOffset]) ||
            !after.EndsWith(original[(excerpt.ByteOffset + excerpt.ByteLength)..]))
            throw new ArgumentException("Candidate bytes exceed the pinned excerpt grant.", nameof(proposed));
        return StrictUtf8.GetString(after.Slice(excerpt.ByteOffset, replacementLength));
    }

    private ReadOnlySpan<byte> AuthorBytes(string path)
    {
        var original = Baseline.BaseFiles[path].AsSpan();
        return WritableExcerpts.TryGetValue(path, out var excerpt)
            ? original.Slice(excerpt.ByteOffset, excerpt.ByteLength) : original;
    }

    private string BeforeSha256(string path) => Convert.ToHexString(SHA256.HashData(AuthorBytes(path)));

    /// <summary>The original text before and after every writable excerpt. No grant covers it. Null without excerpts.</summary>
    public JsonObject? DescribeExcerptContext()
    {
        if (WritableExcerpts.IsEmpty) return null;
        var files = new JsonArray();
        foreach (var (path, excerpt) in WritableExcerpts.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var original = Baseline.BaseFiles[path].AsSpan();
            files.Add(new JsonObject
            {
                ["path"] = path,
                ["before"] = StrictUtf8.GetString(original[..excerpt.ByteOffset]),
                ["after"] = StrictUtf8.GetString(original[(excerpt.ByteOffset + excerpt.ByteLength)..])
            });
        }
        return new JsonObject
        {
            ["notice"] = "The original text directly before and after each writable excerpt. It is read-only and stays in the file " +
                "unchanged: rely on its actual behavior, never edit or repeat it. Every edit of the path replaces or changes " +
                "only the excerpt between the two parts.",
            ["files"] = files
        };
    }

    public JsonObject DescribeWriteGrant(string path)
    {
        var grant = new JsonObject { ["path"] = path,
            ["beforeSha256"] = Baseline.BaseFiles.ContainsKey(path) ? BeforeSha256(path) : null };
        if (WritableExcerpts.TryGetValue(path, out var excerpt))
        {
            grant["byteOffset"] = excerpt.ByteOffset;
            grant["byteLength"] = excerpt.ByteLength;
        }
        return grant;
    }

    // Reconcile isolated full-tree proposals only against their own immutable path grants.
    // The combined tree still requires independent review and all mandatory deterministic checks.
    public EngineeringBuildJob? Reconcile(string authorResponse, string coauthorResponse)
    {
        if (ParallelAuthorPaths.IsEmpty || Apply(authorResponse) is not { } author ||
            Apply(coauthorResponse) is not { } coauthor) return null;
        var result = Baseline.BaseFiles.ToBuilder();
        foreach (var path in WritablePaths)
        {
            var before = Baseline.BaseFiles.GetValueOrDefault(path);
            var left = author.CandidateFiles.GetValueOrDefault(path);
            var right = coauthor.CandidateFiles.GetValueOrDefault(path);
            var assignedToCoauthor = ParallelAuthorPaths.Contains(path);
            var outsideGrant = assignedToCoauthor ? left : right;
            if (outsideGrant.IsDefault != before.IsDefault || !outsideGrant.AsSpan().SequenceEqual(before.AsSpan())) return null;
            var after = assignedToCoauthor ? right : left;
            if (after.IsDefault) result.Remove(path);
            else result[path] = after;
        }
        var combined = Baseline with { CandidateFiles = result.ToImmutable() };
        return EngineeringBuild.Valid(combined) ? combined : null;
    }

    // A v2 catalog grants individual ordinary source files. Reject common sensitive,
    // executable and verifier locations even when a deployment accidentally lists them.
    public static bool IsSourcePath(string? path) =>
        path is { Length: > 4 and <= 240 } && path.StartsWith("src/", StringComparison.Ordinal) &&
        SafeWorkspacePath(path) &&
        Path.GetExtension(path) is ".py" or ".cs" or ".go" or ".rs" or ".java" or ".js" or ".ts" or
            ".tsx" or ".jsx" or ".cpp" or ".c" or ".h" or ".hpp";

    public static bool IsWorkspacePath(string? path)
    {
        if (IsSourcePath(path)) return true;
        if (path is not { Length: > 0 and <= 240 } || path.Contains('/') && !path.StartsWith("src/", StringComparison.Ordinal) ||
            !SafeWorkspacePath(path))
            return false;
        var name = path[(path.LastIndexOf('/') + 1)..];
        return name is "package.json" or "package-lock.json" or "pyproject.toml" or "requirements.txt" ||
            name.EndsWith(".csproj", StringComparison.Ordinal);
    }

    public static bool IsRemoteWorkspacePath(string? path) =>
        IsWorkspacePath(path) || IsRemoteDeliveryPath(path);

    public static bool IsRemoteDeliveryPath(string? path)
    {
        if (IsIndependentTestPath(path)) return true;
        if (path is not { Length: > 0 and <= 240 }) return false;
        const string cli = "tools/ConfluxorCli/";
        if (path.StartsWith(cli, StringComparison.Ordinal))
            return (path == cli + "README.md" || path.EndsWith(".cs", StringComparison.Ordinal)) &&
                SafeWorkspacePath(path[cli.Length..]);
        return path == "README.md" ||
            ((path.StartsWith("docs/deployment/", StringComparison.Ordinal) ||
                path.StartsWith("docs/getting-started/", StringComparison.Ordinal)) &&
                path.EndsWith(".md", StringComparison.Ordinal) && SafeWorkspacePath(path[5..]));
    }

    private static bool IsIndependentTestPath(string? path)
    {
        if (path is not { Length: > 0 and <= 240 }) return false;
        var parts = path.Split('/');
        if (parts is not ["tests", "independent", var suite, var file] ||
            !file.StartsWith("test_", StringComparison.Ordinal) || !file.EndsWith(".py", StringComparison.Ordinal) ||
            file.Length is <= 8 or > 128 || suite.Length is 0 or > 128) return false;
        return char.IsAsciiLetterOrDigit(suite[0]) && suite.All(c => IsTestNameCharacter(c) || c == '-') &&
            IsPortableSegment(suite) && file[5..^3].All(IsTestNameCharacter);

        static bool IsTestNameCharacter(char c) => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_';
    }

    private static bool SafeWorkspacePath(string path)
    {
        var parts = path.Split('/');
        if (!parts.All(part => part.Length is > 0 and <= 128 && char.IsAsciiLetterOrDigit(part[0]) &&
            part[^1] != '.' && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
            return false;
        foreach (var part in parts)
        {
            var name = part.ToLowerInvariant();
            if (new[] { "credential", "secret", "password", "privatekey", "private_key", "id_rsa",
                "id_ed25519", "token", "governance", "verif", "test", "spec.", "check", "fixture" }
                .Any(name.Contains) || name is "scripts" or "tools" or "build" or "obj" or "bin" or
                "node_modules" or "vendor" or "deploy" or "ci")
                return false;
            if (!IsPortableSegment(name)) return false;
        }
        return true;
    }

    private static bool IsPortableSegment(string name)
    {
        var stem = name.Split('.')[0];
        return stem is not ("con" or "prn" or "aux" or "nul") &&
            !(stem.Length == 4 && (stem.StartsWith("com", StringComparison.Ordinal) ||
                stem.StartsWith("lpt", StringComparison.Ordinal)) && char.IsAsciiDigit(stem[3]));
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


// The declarative verifier and exact candidate review remain prerequisites.
// Only trusted deployment composition can bind a preventive executable backend.
public interface IEngineeringExecutableCheck
{
    const string EvidenceName = "isolated-execution";
    string PolicyDigest { get; }
    Task<bool> ReadyAsync(CancellationToken token);
    Task<int?> ExecuteAsync(EngineeringBuildJob job, Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token);

    /// <inheritdoc cref="IEngineeringBuildBackend.TryReserveCheck"/>
    IDisposable? TryReserveCheck() => UnlimitedCheckReservation.Instance;
}
