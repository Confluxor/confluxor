using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;
using NativeMetadata = Confluxor.Persistence.PostgreSql.PostgreSqlMountedCredential.Native;

namespace Confluxor.Worker.Workflows;

internal sealed partial class LocalDirectorySourceCapture
{
    private const int MaxManifestSteps = 256;
    private const int MaxManifestReceiptBytes = 262144;

    private sealed record ManifestFile([property: JsonRequired] ulong Inode, [property: JsonRequired] uint Group,
        [property: JsonRequired] ushort Mode, [property: JsonRequired] string Provenance, [property: JsonRequired] string Digest)
    {
        internal bool Executable => (Mode & 0x40) != 0;
    }

    private sealed record ManifestTarget(string Path, byte[]? Before, byte[]? After);
    private sealed record ManifestPlan([property: JsonRequired] SortedDictionary<string, string> Parents,
        [property: JsonRequired] string[] NewParents, [property: JsonRequired] ManifestFile?[] Originals);
    private sealed record ManifestStep([property: JsonRequired] string? Directory, [property: JsonRequired] ManifestFile? Staged);
    private sealed record ManifestMarker([property: JsonRequired] string Plan);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
    [JsonSerializable(typeof(ManifestPlan))]
    [JsonSerializable(typeof(ManifestStep))]
    [JsonSerializable(typeof(ManifestMarker))]
    private sealed partial class ManifestWire : JsonSerializerContext;

    private static ManifestMarker ManifestCompletion(ManifestPlan plan) =>
        new(Digest(JsonSerializer.SerializeToUtf8Bytes(plan with { Parents = new(plan.Parents, StringComparer.Ordinal) },
            ManifestWire.Default.ManifestPlan)));

    [UnsupportedOSPlatform("windows")]
    private static T? ReadManifestReceipt<T>(SafeFileHandle custody, string name,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> schema) where T : class
    {
        using var handle = PosixPrivateStorage.OpenReceipt(custody, name);
        if (handle is null) return null;
        using var input = new FileStream(handle, FileAccess.Read);
        var length = input.Length;
        if (length is < 1 or > MaxManifestReceiptBytes)
            throw new InvalidDataException("Invalid delivery receipt size.");
        var bytes = new byte[(int)length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Delivery receipt grew during reading.");
        return JsonSerializer.Deserialize(bytes, schema) ?? throw new InvalidDataException("Invalid delivery receipt.");
    }

    // The manifest is a durable sequence of individually verified filesystem effects.
    // Recovery only moves from an exact preimage to an exact postimage, or records
    // an already observed postimage. It never rolls back a completed path.
    [UnsupportedOSPlatform("windows")]
    internal async Task<LocalDeliveryOutcome> ApplyGuardedManifestAsync(EngineeringSourceBaseline baseline,
        ReviewedBuild build, Func<bool> currentAuthority, CancellationToken token)
    {
        if (!currentAuthority()) return LocalDeliveryOutcome.Denied;
        var hasEffectIntent = false;
        try
        {
            var policy = ReadPolicy(baseline.SourcePolicy);
            if (!policy.AllowGuardedDelivery || policy.Repository != baseline.Repository)
                return LocalDeliveryOutcome.Denied;
            var snapshot = await ReadAsync(baseline, token);
            if (snapshot is null) return LocalDeliveryOutcome.Retry;
            var targets = ReadTargets(snapshot, build);
            if (targets is null) return LocalDeliveryOutcome.Conflict;

            using var root = PosixPrivateStorage.OpenDirectory(policy.Directory);
            var rootIdentity = PosixPrivateStorage.Identity(root);
            if (Digest(Encoding.UTF8.GetBytes(policy.Directory + "\n" + rootIdentity)) != snapshot.RootIdentity)
                return LocalDeliveryOutcome.Conflict;
            using var mutex = PosixPrivateStorage.OpenLockFile(artifactDirectory, "delivery-" + rootIdentity + ".lock");
            if (!PosixPrivateStorage.TryLock(mutex)) return LocalDeliveryOutcome.Retry;
            using var custody = PosixPrivateStorage.OpenDirectory(artifactDirectory);
            var prefix = DeliveryReceiptPrefix("manifest-v1", baseline, build);
            var wire = ManifestWire.Default;
            hasEffectIntent = !PosixPrivateStorage.IsSourcePathAbsent(custody, prefix + ".manifest");
            var plan = ReadReceipt(".manifest", wire.ManifestPlan);
            // If the prepared manifest exists, a prior invocation may have written
            // an effect. Treat inspection errors conservatively from this point on.
            hasEffectIntent = plan is not null;
            if (plan is null)
            {
                if (!await CheckSelectionAsync(token)) return LocalDeliveryOutcome.Conflict;
                plan = await PrepareAsync(token);
                if (plan is null || !ValidPlan(plan)) return LocalDeliveryOutcome.Conflict;
                if (!currentAuthority()) return LocalDeliveryOutcome.Denied;
                await WriteReceiptAsync(".manifest", plan, wire.ManifestPlan, token);
            }

            if (!ValidPlan(plan)) return LocalDeliveryOutcome.Partial;
            plan = plan with { Parents = new(plan.Parents, StringComparer.Ordinal) };
            var marker = ManifestCompletion(plan);
            var complete = ReadReceipt(".complete", wire.ManifestMarker);
            if (complete is not null)
                return complete == marker && currentAuthority() ? LocalDeliveryOutcome.Delivered : LocalDeliveryOutcome.Partial;

            var directories = plan.NewParents;
            var count = directories.Length + targets.Length;
            var ready = new ManifestStep?[count];
            var applied = new bool[count];
            for (var i = 0; i < count; i++)
            {
                ready[i] = ReadReceipt(StepName(i, "started"), wire.ManifestStep);
                var result = ReadReceipt(StepName(i, "applied"), wire.ManifestStep);
                if (result is not null && result != ready[i] ||
                    ready[i] is { } step && (i > 0 && !applied[i - 1] || !ValidStep(i, step)))
                    return LocalDeliveryOutcome.Partial;
                applied[i] = result is not null;
            }
            hasEffectIntent |= ready.Any(step => step is not null);

            var effects = ReadReceipt(".effects", wire.ManifestMarker);
            if (effects is not null)
            {
                if (effects != marker || applied.Any(done => !done)) return LocalDeliveryOutcome.Partial;
                return await FinishAsync();
            }

            // Validate the entire untouched selection and all affected paths before
            // starting any new write, including when recovering a verified prefix.
            if (!await CheckSelectionAsync(token) || !await AllPathsMatchAsync(token)) return ConflictOrPartial();
            for (var i = 0; i < count; i++)
            {
                if (applied[i]) continue;
                if (!currentAuthority()) return hasEffectIntent ? LocalDeliveryOutcome.Partial : LocalDeliveryOutcome.Denied;
                if (i != 0 && (!await CheckSelectionAsync(token) || !await AllPathsMatchAsync(token)))
                    return ConflictOrPartial();
                var path = StepPath(i);
                using var parent = OpenManifestDirectory(Parent(path));
                var name = Leaf(path);
                var stage = StageName(i);
                var started = ready[i];
                if (started is null)
                {
                    hasEffectIntent = true;
                    started = i < directories.Length
                        ? StageDirectory(parent, stage)
                        : await StageFileAsync(parent, stage, targets[i - directories.Length], plan.Originals[i - directories.Length], token);
                    PosixPrivateStorage.Sync(parent);
                    await WriteReceiptAsync(StepName(i, "started"), started, wire.ManifestStep, token);
                    ready[i] = started;
                }

                var state = await InspectStepAsync(i, parent, token);
                if (state == StepState.Before)
                {
                    token.ThrowIfCancellationRequested();
                    if (!currentAuthority() || !ReadPolicy(baseline.SourcePolicy).AllowGuardedDelivery)
                        return LocalDeliveryOutcome.Partial;
                    // Reopen the parent at the authorized root before the syscall.
                    using var current = OpenManifestDirectory(Parent(path));
                    if (PosixPrivateStorage.Identity(current) != PosixPrivateStorage.Identity(parent) ||
                        await InspectStepAsync(i, current, token) != StepState.Before || !currentAuthority())
                        return LocalDeliveryOutcome.Partial;
                    var changed = i < directories.Length || targets[i - directories.Length].Before is null
                        ? MoveExclusive(parent, stage, name)
                        : targets[i - directories.Length].After is null
                            ? MoveExclusive(parent, name, stage)
                            : Exchange(parent, stage, name);
                    if (!changed) return LocalDeliveryOutcome.Partial;
                }
                else if (state != StepState.After) return LocalDeliveryOutcome.Partial;

                // Reconcile the native call without user-request cancellation.
                // If a late writer displaced the expected file, preserve both
                // entries for reconciliation and stop at this step.
                if (await InspectStepAsync(i, parent, CancellationToken.None) != StepState.After)
                    return LocalDeliveryOutcome.Partial;
                PosixPrivateStorage.Sync(parent);
                await WriteReceiptAsync(StepName(i, "applied"), started, wire.ManifestStep, CancellationToken.None);
                applied[i] = true;
            }
            if (!await CheckSelectionAsync(CancellationToken.None) || !await AllPathsMatchAsync(CancellationToken.None))
                return LocalDeliveryOutcome.Partial;
            await WriteReceiptAsync(".effects", marker, wire.ManifestMarker, CancellationToken.None);
            return await FinishAsync();

            LocalDeliveryOutcome ConflictOrPartial() =>
                hasEffectIntent ? LocalDeliveryOutcome.Partial : LocalDeliveryOutcome.Conflict;

            string StepPath(int i) => i < directories.Length ? directories[i] : targets[i - directories.Length].Path;
            string StageName(int i) => ".confluxor-" + prefix + "-" + i;
            static string StepName(int i, string state) => $".{i}.{state}";

            T? ReadReceipt<T>(string suffix, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> schema) where T : class =>
                ReadManifestReceipt(custody, prefix + suffix, schema);

            Task WriteReceiptAsync<T>(string suffix, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> schema,
                CancellationToken ct)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(value, schema);
                if (bytes.Length > MaxManifestReceiptBytes) throw new InvalidDataException("Delivery receipt is too large.");
                return artifacts.WriteImmutableAsync(Path.Combine(artifactDirectory, prefix + suffix),
                    bytes, baseline.Run, "local-guarded-delivery", ct);
            }

            async Task<ManifestPlan?> PrepareAsync(CancellationToken ct)
            {
                var originals = new ManifestFile?[targets.Length];
                var parents = new SortedDictionary<string, string>(StringComparer.Ordinal) { [""] = rootIdentity };
                var missing = new SortedSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < targets.Length; i++)
                {
                    var target = targets[i];
                    foreach (var parent in Ancestors(target.Path))
                    {
                        if (PosixPrivateStorage.IsSourcePathAbsent(root, parent))
                        {
                            if (target.Before is not null) return null;
                            missing.Add(parent);
                        }
                        else
                        {
                            using var held = PosixPrivateStorage.OpenDirectory(Path.Combine(policy.Directory, parent), requirePrivate: false);
                            var identity = PosixPrivateStorage.Identity(held);
                            if (parents.TryGetValue(parent, out var previous) && previous != identity) return null;
                            parents[parent] = identity;
                        }
                    }
                    if (target.Before is null)
                    {
                        if (!PosixPrivateStorage.IsSourcePathAbsent(root, target.Path)) return null;
                    }
                    else
                    {
                        var original = await ReadManifestFileAsync(root, target.Path, ct);
                        if (original is null || original.Digest != Digest(target.Before) ||
                            original.Executable != snapshot.Files.Single(entry => entry.Path == target.Path).Executable)
                            return null;
                        originals[i] = original;
                    }
                }
                return new(parents, [..missing.OrderBy(path => path.Count(c => c == '/')).ThenBy(path => path, StringComparer.Ordinal)], originals);
            }

            bool ValidPlan(ManifestPlan value)
            {
                if (value.Parents is null || value.NewParents is null || value.Originals?.Length != targets.Length ||
                    value.NewParents.Length + targets.Length > MaxManifestSteps ||
                    !value.Parents.TryGetValue("", out var identity) || identity != rootIdentity) return false;
                var expected = targets.SelectMany(target => Ancestors(target.Path)).ToHashSet(StringComparer.Ordinal);
                return value.NewParents.Distinct(StringComparer.Ordinal).Count() == value.NewParents.Length &&
                    value.NewParents.SequenceEqual(value.NewParents.OrderBy(path => path.Count(c => c == '/')).ThenBy(path => path, StringComparer.Ordinal)) &&
                    !value.NewParents.Any(value.Parents.ContainsKey) &&
                    expected.SetEquals(value.Parents.Keys.Where(path => path.Length > 0).Concat(value.NewParents)) &&
                    targets.Select((target, i) => target.Before is null ? value.Originals[i] is null :
                        value.Originals[i]?.Digest == Digest(target.Before)).All(valid => valid);
            }

            async Task<bool> CheckSelectionAsync(CancellationToken ct)
            {
                using var current = PosixPrivateStorage.OpenDirectory(policy.Directory);
                if (PosixPrivateStorage.Identity(current) != rootIdentity ||
                    !await MatchesGitMetadataAsync(policy, snapshot, ct)) return false;
                var changed = targets.Select(target => target.Path).ToHashSet(StringComparer.Ordinal);
                foreach (var other in snapshot.Files)
                {
                    if (changed.Contains(other.Path)) continue;
                    var actual = await ReadEntryAsync(current, other.Path, ct);
                    if (actual.Digest != other.Digest || actual.Executable != other.Executable) return false;
                }
                var absent = (snapshot.AbsentPaths ?? []).Concat(snapshot.Git?.Paths
                    .Where(entry => entry.WorkingDigest is null).Select(entry => entry.Path) ?? []);
                return absent.Where(path => !changed.Contains(path)).All(path => PosixPrivateStorage.IsSourcePathAbsent(current, path));
            }

            SafeFileHandle OpenManifestDirectory(string path)
            {
                var held = PosixPrivateStorage.OpenDirectory(path.Length == 0 ? policy.Directory : Path.Combine(policy.Directory, path),
                    requirePrivate: path.Length == 0);
                if (!plan.Parents.TryGetValue(path, out var identity))
                {
                    var index = Array.IndexOf(directories, path);
                    identity = index < 0 ? null : ready[index]?.Directory;
                }
                if (identity is not null && identity == PosixPrivateStorage.Identity(held)) return held;
                held.Dispose();
                throw new IOException("Delivery parent identity changed.");
            }

            async Task<bool> AllPathsMatchAsync(CancellationToken ct)
            {
                for (var i = 0; i < count; i++)
                {
                    var path = StepPath(i);
                    var ancestor = Parent(path);
                    if (ancestor.Length != 0 && PosixPrivateStorage.IsSourcePathAbsent(root, ancestor))
                    {
                        if (ready[i] is not null || applied[i] ||
                            !directories.Contains(ancestor, StringComparer.Ordinal)) return false;
                        continue;
                    }
                    using var parent = OpenManifestDirectory(ancestor);
                    var state = await InspectStepAsync(i, parent, ct);
                    if (state == StepState.Conflict || applied[i] && state != StepState.After) return false;
                }
                return true;
            }

            bool ValidStep(int i, ManifestStep step)
            {
                if (i < directories.Length)
                    return step.Directory is { Length: > 0 and <= 20 } identity &&
                        identity.All(char.IsAsciiDigit) && step.Staged is null;
                if (step.Directory is not null) return false;
                var target = targets[i - directories.Length];
                if (target.After is null) return step.Staged is null;
                if (step.Staged is not { Inode: > 0 } staged || staged.Digest != Digest(target.After)) return false;
                return plan.Originals[i - directories.Length] is { } original
                    ? staged.Inode != original.Inode && staged.Mode == original.Mode && staged.Group == original.Group &&
                        staged.Provenance == original.Provenance
                    : staged.Mode == 0x8180;
            }

            async Task<StepState> InspectStepAsync(int i, SafeFileHandle parent, CancellationToken ct)
            {
                var name = Leaf(StepPath(i));
                var stage = StageName(i);
                var intent = ready[i];
                if (i < directories.Length)
                {
                    var current = FindDirectory(parent, name);
                    var saved = FindDirectory(parent, stage);
                    if (intent is null) return State(current is null && saved is null, false);
                    return State(current is null && saved == intent.Directory, current == intent.Directory && saved is null);
                }
                var target = targets[i - directories.Length];
                var original = plan.Originals[i - directories.Length];
                var actual = await ReadManifestFileAsync(parent, name, ct);
                var retained = await ReadManifestFileAsync(parent, stage, ct);
                if (intent is null) return State(actual == original && retained is null, false);
                if (target.Before is null)
                    return State(actual is null && retained == intent.Staged, actual == intent.Staged && retained is null);
                if (target.After is null) return State(actual == original && retained is null, actual is null && retained == original);
                return State(actual == original && retained == intent.Staged, actual == intent.Staged && retained == original);

                static StepState State(bool before, bool after) => after ? StepState.After : before ? StepState.Before : StepState.Conflict;
            }

            async Task<LocalDeliveryOutcome> FinishAsync()
            {
                // Source effects are already durably observed. Cleanup only the
                // exact held preimages; a changed custody entry needs review.
                for (var j = 0; j < targets.Length; j++)
                {
                    if (plan.Originals[j] is not { } original) continue;
                    using var parent = OpenManifestDirectory(Parent(targets[j].Path));
                    var stage = StageName(j + directories.Length);
                    var retained = await ReadManifestFileAsync(parent, stage, CancellationToken.None);
                    if (retained is null) continue;
                    if (retained != original || !currentAuthority() || UnlinkAt(Fd(parent), stage, 0) != 0)
                        return LocalDeliveryOutcome.Partial;
                    PosixPrivateStorage.Sync(parent);
                }
                await WriteReceiptAsync(".complete", marker, wire.ManifestMarker, CancellationToken.None);
                return LocalDeliveryOutcome.Delivered;
            }
        }
        catch (OperationCanceledException)
        {
            return hasEffectIntent ? LocalDeliveryOutcome.Partial : LocalDeliveryOutcome.Retry;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException or
            EntryPointNotFoundException or DllNotFoundException)
        {
            return hasEffectIntent ? LocalDeliveryOutcome.Partial : LocalDeliveryOutcome.Conflict;
        }
    }

    private enum StepState { Before, After, Conflict }

    private static ManifestTarget[]? ReadTargets(Snapshot snapshot, ReviewedBuild build)
    {
        var source = snapshot.Files.ToDictionary(file => file.Path, StringComparer.Ordinal);
        var absent = (snapshot.AbsentPaths ?? []).ToHashSet(StringComparer.Ordinal);
        var changes = build.ReadChanges();
        if (changes.Count is < 1 or > MaxFiles) return null;
        var targets = new List<ManifestTarget>();
        foreach (var change in changes)
        {
            if (!GeneratedBuildPolicy.IsWorkspacePath(change.Path)) return null;
            var before = change.Before is { } prior ? Decode(prior) : null;
            var after = change.After is { } output ? Decode(output) : null;
            if (before is null ? after is null || !absent.Contains(change.Path) :
                !source.TryGetValue(change.Path, out var entry) || !entry.Content.AsSpan().SequenceEqual(before))
                return null;
            if (after is { Length: > MaxFileBytes } || before is not null && after is not null && before.AsSpan().SequenceEqual(after))
                return null;
            targets.Add(new(change.Path, before, after));
        }
        // Complete a rename destination before removing its source.
        return [.. targets.OrderBy(target => target.Before is null ? 0 : target.After is null ? 2 : 1)
            .ThenBy(target => target.Path, StringComparer.Ordinal)];
    }

    [UnsupportedOSPlatform("windows")]
    private static async Task<ManifestFile?> ReadManifestFileAsync(SafeFileHandle parent, string name, CancellationToken token)
    {
        if (PosixPrivateStorage.IsSourcePathAbsent(parent, name)) return null;
        using var file = PosixPrivateStorage.OpenSourceFile(parent, name);
        var metadata = DeliveryMetadata(file.SafeFileHandle);
        var provenance = ReadProvenance(file.SafeFileHandle);
        if (!Replaceable(metadata) || provenance is null) throw new IOException("Unsupported guarded file metadata.");
        var contents = await ReadReplacementBytesAsync(file, token);
        if (metadata != DeliveryMetadata(file.SafeFileHandle) || provenance != ReadProvenance(file.SafeFileHandle))
            throw new IOException("Guarded file metadata changed during inspection.");
        return new(metadata.Inode, metadata.Group, metadata.Mode, provenance, Digest(contents));
    }

    [UnsupportedOSPlatform("windows")]
    private static async Task<ManifestStep> StageFileAsync(SafeFileHandle parent, string stage, ManifestTarget target,
        ManifestFile? original, CancellationToken token)
    {
        if (target.After is null) return new(null, null);
        // A crash between creating the private stage and binding its identity
        // leaves it for reconciliation. Never adopt a name of unknown provenance.
        using var file = original is { } prior
            ? CreateTemporary(parent, stage, new(0, prior.Group, 1, prior.Mode, target.Before!.Length, prior.Inode), prior.Provenance, target.After)
            : CreatePrivateStage(parent, stage, target.After);
        var observed = await ReadManifestFileAsync(parent, stage, token) ?? throw new IOException("Guarded stage disappeared.");
        if (observed.Inode != DeliveryMetadata(file.SafeFileHandle).Inode || observed.Digest != Digest(target.After))
            throw new IOException("Guarded stage changed before its receipt.");
        return new(null, observed);
    }

    [UnsupportedOSPlatform("windows")]
    private static FileStream CreatePrivateStage(SafeFileHandle parent, string stage, byte[] data)
    {
        var flags = OperatingSystem.IsMacOS() ? 0xA00 : 0xC0;
        var fd = NativeMetadata.OpenAt(Fd(parent), stage, OpenFlags | flags | 2, 0x180);
        if (fd < 0) throw new IOException("Cannot stage a new guarded file.");
        var handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        FileStream? stream = null;
        try
        {
            stream = new FileStream(handle, FileAccess.ReadWrite);
            File.SetUnixFileMode(handle, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var metadata = DeliveryMetadata(handle);
            if (!Replaceable(metadata) || metadata.Mode != 0x8180)
                throw new IOException("The new guarded file is not private.");
            stream.Write(data);
            stream.Flush(flushToDisk: true);
            return stream;
        }
        catch
        {
            stream?.Dispose();
            handle.Dispose();
            throw;
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static ManifestStep StageDirectory(SafeFileHandle parent, string stage)
    {
        if (MakeDirectoryAt(Fd(parent), stage, 0x1C0) != 0) throw new IOException("Cannot stage a guarded directory.");
        return new(FindDirectory(parent, stage) ?? throw new IOException("Guarded directory stage disappeared."), null);
    }

    [UnsupportedOSPlatform("windows")]
    private static string? FindDirectory(SafeFileHandle parent, string name)
    {
        if (PosixPrivateStorage.IsSourcePathAbsent(parent, name)) return null;
        using var directory = PosixPrivateStorage.OpenChildDirectory(parent, name, requirePrivate: true);
        return PosixPrivateStorage.Identity(directory);
    }

    private static IEnumerable<string> Ancestors(string path)
    {
        for (var i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
            yield return path[..i];
    }

    private static string Parent(string path) => path.LastIndexOf('/') is var i && i >= 0 ? path[..i] : "";
    private static string Leaf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static bool MoveExclusive(SafeFileHandle parent, string from, string to) =>
        (OperatingSystem.IsMacOS() ? DarwinExchange(Fd(parent), from, Fd(parent), to, 4) :
            LinuxExchange(Fd(parent), from, Fd(parent), to, 1)) == 0;

    [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
    private static extern int MakeDirectoryAt(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, uint mode);
}
