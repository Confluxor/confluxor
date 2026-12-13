using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;
using NativeMetadata = Confluxor.Persistence.PostgreSql.PostgreSqlMountedCredential.Native;
using PosixEntry = Confluxor.Persistence.PostgreSql.PostgreSqlMountedCredential.Entry;

namespace Confluxor.Worker.Workflows;

internal enum LocalDeliveryOutcome { Delivered, Conflict, Retry, Denied, Partial }

internal sealed class LocalEngineeringDelivery(LocalDirectorySourceCapture capture)
{
    internal static bool Matches(EngineeringRunIntent intent, EngineeringSourceBaseline baseline, ReviewedBuild build) =>
        LocalDirectorySourceCapture.Supports(intent.Policy.SourceKind) && MatchesBuild(intent, baseline, build);

    internal static bool MatchesBuild(EngineeringRunIntent intent, EngineeringSourceBaseline baseline, ReviewedBuild build)
    {
        var candidate = build.Candidate;
        return intent.Mode == WorkflowMode.Build &&
            baseline.Valid && baseline.Workspace == intent.Workspace && baseline.Run == intent.Run &&
            baseline.Repository == intent.Policy.Repository && baseline.SourcePolicy == intent.Policy.SourcePolicy &&
            candidate.Run == intent.Run && candidate.TaskRevision == intent.TaskRevision &&
            candidate.BaseRevisions.Count == 1 &&
            candidate.BaseRevisions.TryGetValue(baseline.Repository.ToString("D"), out var revision) &&
            revision == baseline.Digest && !candidate.Checks.IsDefaultOrEmpty &&
            candidate.Checks.All(check => check.Outcome == EngineeringCheckOutcome.Passed) && build.HasBoundDiff();
    }

    internal bool? ReadCompletion(EngineeringSourceBaseline baseline, ReviewedBuild build) =>
        OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() ? capture.ReadDeliveryCompletion(baseline, build) : null;

    internal Task<LocalDeliveryOutcome> ApplyAsync(EngineeringSourceBaseline baseline, ReviewedBuild build,
        Func<bool> currentAuthority, CancellationToken token) =>
        OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
            ? ApplySupportedChangeAsync(baseline, build, currentAuthority, token)
            : Task.FromResult(LocalDeliveryOutcome.Denied);

    [UnsupportedOSPlatform("windows")]
    private Task<LocalDeliveryOutcome> ApplySupportedChangeAsync(EngineeringSourceBaseline baseline, ReviewedBuild build,
        Func<bool> currentAuthority, CancellationToken token) =>
        build.ReadChanges() is [{ Before: not null, After: not null }]
            ? capture.ApplyGuardedReplacementAsync(baseline, build, currentAuthority, token)
            : capture.ApplyGuardedManifestAsync(baseline, build, currentAuthority, token);
}

internal sealed partial class LocalDirectorySourceCapture
{
    // Read the exact historical completion receipt without opening a write lock or inspecting mutable source files.
    [UnsupportedOSPlatform("windows")]
    internal bool? ReadDeliveryCompletion(EngineeringSourceBaseline baseline, ReviewedBuild build)
    {
        try
        {
            using var custody = PosixPrivateStorage.OpenDirectory(artifactDirectory);
            if (build.ReadChanges() is [{ Before: not null, After: not null }])
            {
                var prefix = DeliveryReceiptPrefix("1", baseline, build);
                var completed = ReadReplacementPlan(custody, prefix + ".complete");
                return completed is null ? false : ReadReplacementPlan(custody, prefix + ".prepared") == completed ? true : null;
            }
            var manifest = DeliveryReceiptPrefix("manifest-v1", baseline, build);
            var marker = ReadManifestReceipt(custody, manifest + ".complete", ManifestWire.Default.ManifestMarker);
            if (marker is null) return false;
            var plan = ReadManifestReceipt(custody, manifest + ".manifest", ManifestWire.Default.ManifestPlan);
            return plan is not null && ManifestCompletion(plan) == marker ? true : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or ArgumentException or NotSupportedException or EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    private static string DeliveryReceiptPrefix(string version, EngineeringSourceBaseline baseline, ReviewedBuild build) =>
        "delivery-" + Digest(Encoding.UTF8.GetBytes(
            $"{version}\n{baseline.Workspace:D}\n{baseline.Run:D}\n{baseline.Digest}\n{build.Candidate.DiffDigest}\n{build.ReportDigest}"));

    [UnsupportedOSPlatform("windows")]
    private static DeliveryPlan? ReadReplacementPlan(SafeFileHandle custody, string file)
    {
        using var handle = PosixPrivateStorage.OpenReceipt(custody, file);
        if (handle is null) return null;
        using var stream = new FileStream(handle, FileAccess.Read);
        Span<byte> bytes = stackalloc byte[54];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Delivery receipt framing changed.");
        return new(BinaryPrimitives.ReadUInt64LittleEndian(bytes), BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]), BinaryPrimitives.ReadUInt16LittleEndian(bytes[20..]),
            Convert.ToHexStringLower(bytes[22..]));
    }

    // This adapter requires service-owned custody and cooperating writers. The lock
    // serializes all Confluxor applies to this root; other writers must be quiescent.
    [UnsupportedOSPlatform("windows")]
    internal async Task<LocalDeliveryOutcome> ApplyGuardedReplacementAsync(EngineeringSourceBaseline baseline,
        ReviewedBuild build, Func<bool> currentAuthority, CancellationToken token)
    {
        if (!currentAuthority()) return LocalDeliveryOutcome.Denied;
        try
        {
            var policy = ReadPolicy(baseline.SourcePolicy);
            if (!policy.AllowGuardedDelivery || policy.Repository != baseline.Repository)
                return LocalDeliveryOutcome.Denied;
            var snapshot = await ReadAsync(baseline, token);
            if (snapshot is null) return LocalDeliveryOutcome.Retry;
            if (build.Candidate.ChangedFiles.Length != 1 ||
                build.ReadChanges() is not [ { Before: { } before, After: { } after } change ] ||
                snapshot.Files.SingleOrDefault(file => file.Path == change.Path) is not { } prior ||
                !prior.Content.AsSpan().SequenceEqual(Decode(before)))
                return LocalDeliveryOutcome.Conflict;
            var replacement = Decode(after);
            if (replacement.Length > MaxFileBytes || replacement.AsSpan().SequenceEqual(prior.Content))
                return LocalDeliveryOutcome.Conflict;

            using var root = PosixPrivateStorage.OpenDirectory(policy.Directory);
            var rootIdentity = PosixPrivateStorage.Identity(root);
            if (!MatchesRoot(rootIdentity) || snapshot.Git is null && HasGitMetadata(policy.Directory))
                return LocalDeliveryOutcome.Conflict;
            using var mutex = PosixPrivateStorage.OpenLockFile(artifactDirectory, "delivery-" + rootIdentity + ".lock");
            if (!PosixPrivateStorage.TryLock(mutex)) return LocalDeliveryOutcome.Retry;

            var prefix = DeliveryReceiptPrefix("1", baseline, build);
            var temporary = ".confluxor-" + prefix;
            var prepared = prefix + ".prepared";
            var verified = prefix + ".verified";
            var completed = prefix + ".complete";
            using var custody = PosixPrivateStorage.OpenDirectory(artifactDirectory);
            var plan = ReadReplacementPlan(custody, prepared);
            if (ReadReplacementPlan(custody, completed) is { } receipt)
                return plan == receipt && currentAuthority() ? LocalDeliveryOutcome.Delivered : LocalDeliveryOutcome.Retry;

            var destination = Path.Combine(policy.Directory, prior.Path);
            var parentPath = Path.GetDirectoryName(destination)!;
            var name = Path.GetFileName(destination);
            using var parent = PosixPrivateStorage.OpenDirectory(parentPath, requirePrivate: false);
            var parentIdentity = PosixPrivateStorage.Identity(parent);
            var selection = await ReadSelectionAsync(token);
            if (selection is null) return plan is null ? LocalDeliveryOutcome.Conflict : LocalDeliveryOutcome.Retry;
            var (current, currentEntry, currentProvenance) = selection.Value;

            if (plan is { } existing && currentEntry.Inode == existing.Staged)
            {
                if (!currentAuthority()) return LocalDeliveryOutcome.Denied;
                return await FinishExchangeAsync(existing);
            }

            if (current.Digest != prior.Digest || current.Executable != prior.Executable ||
                plan is { } previous && (currentEntry.Inode != previous.Original ||
                    currentEntry.Group != previous.Group || currentEntry.Mode != previous.Mode || currentProvenance != previous.Provenance))
                return plan is null ? LocalDeliveryOutcome.Conflict : LocalDeliveryOutcome.Retry;
            if (!currentAuthority()) return LocalDeliveryOutcome.Denied;
            token.ThrowIfCancellationRequested();

            using var stage = OpenTemporary(parent, temporary) ??
                (plan is null ? CreateTemporary(parent, temporary, currentEntry, currentProvenance, replacement) : null);
            if (stage is null || !StagedMatches(stage, currentEntry, currentProvenance, replacement, out var staged))
                return LocalDeliveryOutcome.Retry;
            var exact = new DeliveryPlan(currentEntry.Inode, staged.Inode, currentEntry.Group, currentEntry.Mode, currentProvenance);
            if (plan is not null && exact != plan) return LocalDeliveryOutcome.Retry;
            PosixPrivateStorage.Sync(parent);
            await WritePlanAsync(prepared, exact, token);

            using var verifyStage = OpenTemporary(parent, temporary);
            if (verifyStage is null || !StagedMatches(verifyStage, currentEntry, currentProvenance, replacement, out var verifiedStage) ||
                verifiedStage != staged)
                return LocalDeliveryOutcome.Retry;
            selection = await ReadSelectionAsync(token);
            if (selection is null || selection.Value.Metadata != currentEntry || selection.Value.File.Digest != prior.Digest ||
                selection.Value.File.Executable != prior.Executable || selection.Value.Provenance != currentProvenance)
                return LocalDeliveryOutcome.Conflict;
            token.ThrowIfCancellationRequested();
            if (!currentAuthority() || !ReadPolicy(baseline.SourcePolicy).AllowGuardedDelivery)
                return LocalDeliveryOutcome.Denied;
            if (!Exchange(parent, temporary, name)) return LocalDeliveryOutcome.Retry;

            // Once exchange starts, preserve and verify the displaced file before
            // completing. A disconnect must leave a recoverable on-disk state.
            return await FinishExchangeAsync(exact);

            async Task<LocalDeliveryOutcome> FinishExchangeAsync(DeliveryPlan guarded)
            {
                var installed = await ReadAtAsync(name, CancellationToken.None);
                if (installed is not { } result || result.Metadata.Inode != guarded.Staged ||
                    result.Metadata.Mode != guarded.Mode || result.Metadata.Group != guarded.Group ||
                    result.Provenance != guarded.Provenance || !result.File.Content.AsSpan().SequenceEqual(replacement))
                    return LocalDeliveryOutcome.Retry;

                var displaced = await ReadAtAsync(temporary, CancellationToken.None);
                if (ReadReplacementPlan(custody, verified) != guarded)
                {
                    if (!IsOriginal(displaced, guarded))
                    {
                        // An editor can win the last race before exchange. Swap back
                        // only while the candidate and observed displacement still
                        // match. A subsequent race leaves both entries recoverable.
                        if (displaced is not { } observed ||
                            !SameFile(await ReadAtAsync(temporary, CancellationToken.None), observed) ||
                            !SameFile(await ReadAtAsync(name, CancellationToken.None), result) ||
                            !Exchange(parent, temporary, name))
                            return LocalDeliveryOutcome.Retry;
                        PosixPrivateStorage.Sync(parent);
                        return SameFile(await ReadAtAsync(name, CancellationToken.None), observed) &&
                            SameFile(await ReadAtAsync(temporary, CancellationToken.None), result)
                                ? LocalDeliveryOutcome.Conflict : LocalDeliveryOutcome.Retry;
                    }

                    PosixPrivateStorage.Sync(parent);
                    await WritePlanAsync(verified, guarded, CancellationToken.None);
                }

                // The verified receipt makes recovery possible if cleanup itself
                // is interrupted. Only unlink the exact displaced original.
                if (OpenTemporary(parent, temporary) is { } retained)
                {
                    using (retained)
                    {
                        if (!IsOriginal(await ReadAtAsync(temporary, CancellationToken.None), guarded) ||
                            UnlinkAt(Fd(parent), temporary, 0) != 0)
                            return LocalDeliveryOutcome.Retry;
                    }
                }
                await CompleteAsync(guarded);
                return LocalDeliveryOutcome.Delivered;
            }

            bool IsOriginal((Entry File, PosixEntry Metadata, string Provenance)? observed, DeliveryPlan value) =>
                observed is { } file && file.Metadata.Inode == value.Original && file.Metadata.Mode == value.Mode &&
                file.Metadata.Group == value.Group && file.Provenance == value.Provenance && file.File.Digest == prior.Digest;

            static bool SameFile((Entry File, PosixEntry Metadata, string Provenance)? observed,
                (Entry File, PosixEntry Metadata, string Provenance) expected) =>
                observed is { } file && file.Metadata == expected.Metadata && file.Provenance == expected.Provenance &&
                file.File.Digest == expected.File.Digest;

            bool MatchesRoot(string identity) =>
                Digest(Encoding.UTF8.GetBytes(policy.Directory + "\n" + identity)) == snapshot.RootIdentity;

            async Task<(Entry File, PosixEntry Metadata, string Provenance)?> ReadSelectionAsync(CancellationToken readToken)
            {
                try
                {
                    using var checkRoot = PosixPrivateStorage.OpenDirectory(policy.Directory);
                    using var checkParent = PosixPrivateStorage.OpenDirectory(parentPath, requirePrivate: false);
                    if (!MatchesRoot(PosixPrivateStorage.Identity(checkRoot)) ||
                        PosixPrivateStorage.Identity(checkParent) != parentIdentity ||
                        !await MatchesGitMetadataAsync(policy, snapshot, readToken) ||
                        !ConfirmAbsentPaths(checkRoot, snapshot.AbsentPaths)) return null;
                    foreach (var file in snapshot.Files)
                    {
                        readToken.ThrowIfCancellationRequested();
                        if (file.Path == prior.Path) continue;
                        var observed = await ReadEntryAsync(checkRoot, file.Path, readToken);
                        if (observed.Digest != file.Digest || observed.Executable != file.Executable) return null;
                    }
                    if (snapshot.Git is { } git)
                        foreach (var deleted in git.Paths.Where(path => path.WorkingDigest is null))
                            if (await ReadWorkingFileAsync(policy, checkRoot, deleted.Path, readToken) is not null)
                                return null;
                    return await ReadAtAsync(name, readToken);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
                {
                    return null;
                }
            }

            async Task<(Entry File, PosixEntry Metadata, string Provenance)?> ReadAtAsync(string leaf, CancellationToken readToken)
            {
                try
                {
                    using var target = PosixPrivateStorage.OpenSourceFile(parent, leaf);
                    var metadata = DeliveryMetadata(target.SafeFileHandle);
                    if (!Replaceable(metadata) || ReadProvenance(target.SafeFileHandle) is not { } provenance) return null;
                    var bytes = await ReadReplacementBytesAsync(target, readToken);
                    return metadata == DeliveryMetadata(target.SafeFileHandle) && provenance == ReadProvenance(target.SafeFileHandle)
                        ? (new(leaf, (metadata.Mode & 0x40) != 0, Digest(bytes), bytes), metadata, provenance)
                        : null;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
                {
                    return null;
                }
            }

            Task WritePlanAsync(string file, DeliveryPlan value, CancellationToken writeToken)
            {
                var bytes = new byte[54];
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, value.Original);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), value.Staged);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), value.Group);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), value.Mode);
                Convert.FromHexString(value.Provenance).CopyTo(bytes, 22);
                return artifacts.WriteImmutableAsync(Path.Combine(artifactDirectory, file), bytes, baseline.Run,
                    "local-guarded-delivery", writeToken);
            }

            async Task CompleteAsync(DeliveryPlan value)
            {
                PosixPrivateStorage.Sync(parent);
                await WritePlanAsync(completed, value, CancellationToken.None);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
            JsonException or ArgumentException or NotSupportedException or EntryPointNotFoundException or DllNotFoundException)
        {
            return LocalDeliveryOutcome.Retry;
        }
    }

    private sealed record DeliveryPlan(ulong Original, ulong Staged, uint Group, ushort Mode, string Provenance);

    private static byte[] Decode(ReviewFileVersion version) =>
        version.Encoding == "base64" ? Convert.FromBase64String(version.Content) : Encoding.UTF8.GetBytes(version.Content);

    private static async Task<byte[]> ReadReplacementBytesAsync(FileStream stream, CancellationToken token)
    {
        if (stream.Length is < 0 or > MaxFileBytes) throw new InvalidDataException("Delivery file exceeds its bound.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token);
        if (stream.ReadByte() != -1) throw new IOException("Delivery file changed while reading.");
        return bytes;
    }

    [UnsupportedOSPlatform("windows")]
    private static FileStream CreateTemporary(SafeFileHandle parent, string name, PosixEntry original, string provenance,
        byte[] replacement)
    {
        var mac = OperatingSystem.IsMacOS();
        var createExclusive = mac ? 0xA00 : 0xC0;
        var descriptor = NativeMetadata.OpenAt(Fd(parent), name, OpenFlags | createExclusive | 2, 0x180);
        if (descriptor < 0) throw new IOException("Cannot securely stage a replacement.");
        var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        FileStream? stream = null;
        try
        {
            stream = new FileStream(handle, FileAccess.ReadWrite);
            if (DeliveryMetadata(handle).Group != original.Group)
                throw new IOException("Replacement cannot preserve the approved file group.");
            File.SetUnixFileMode(handle, (UnixFileMode)(original.Mode & 0x1FF));
            stream.Write(replacement);
            stream.Flush(flushToDisk: true);
            if (ReadProvenance(handle) != provenance)
                throw new IOException("Replacement cannot preserve the approved file metadata.");
            return stream;
        }
        catch
        {
            stream?.Dispose();
            handle.Dispose();
            throw;
        }
    }

    private static FileStream? OpenTemporary(SafeFileHandle directory, string name)
    {
        var fd = NativeMetadata.OpenAt(Fd(directory), name, OpenFlags, 0);
        if (fd < 0 && Marshal.GetLastPInvokeError() == 2) return null;
        if (fd < 0) throw new IOException("Cannot open the guarded replacement.");
        var handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        try { return new FileStream(handle, FileAccess.Read); }
        catch { handle.Dispose(); throw; }
    }

    private static bool StagedMatches(FileStream stage, PosixEntry original, string provenance, byte[] replacement,
        out PosixEntry metadata)
    {
        metadata = DeliveryMetadata(stage.SafeFileHandle);
        if (!Replaceable(metadata) || metadata.Inode == original.Inode || metadata.Group != original.Group ||
            metadata.Mode != original.Mode || metadata.Size != replacement.Length || ReadProvenance(stage.SafeFileHandle) != provenance)
            return false;
        stage.Position = 0;
        var bytes = new byte[replacement.Length];
        stage.ReadExactly(bytes);
        return stage.ReadByte() == -1 && bytes.AsSpan().SequenceEqual(replacement) &&
            metadata == DeliveryMetadata(stage.SafeFileHandle) && provenance == ReadProvenance(stage.SafeFileHandle);
    }

    private static bool Replaceable(PosixEntry value) =>
        value.Owner == NativeMetadata.EffectiveUser() && value.Links == 1 && (value.Mode & 0xFE12) == 0x8000 &&
        (value.Mode & 0x180) == 0x180;

    private static PosixEntry DeliveryMetadata(SafeFileHandle handle) => OperatingSystem.IsMacOS()
        ? NativeMetadata.ReadMac(Fd(handle), RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        : NativeMetadata.ReadLinux(Fd(handle));

    private static string? ReadProvenance(SafeFileHandle handle)
    {
        var descriptor = Fd(handle);
        if (!OperatingSystem.IsMacOS())
            return LinuxListXattr(descriptor, IntPtr.Zero, 0) == 0 ? Digest([]) : null;

        var acl = GetFileAcl(descriptor, 0x100);
        if (acl != IntPtr.Zero)
        {
            FreeFileAcl(acl);
            return null;
        }
        if (Marshal.GetLastPInvokeError() != 2) return null;

        // APFS may assign its own provenance attribute. We never write it or
        // replace a file unless the staged file has the same provenance.
        const string provenanceName = "com.apple.provenance";
        var names = new byte[provenanceName.Length + 1];
        var length = MacListXattr(descriptor, names, (nuint)names.Length, 0);
        if (length == 0) return Digest([]);
        if (length != names.Length || !names.AsSpan().SequenceEqual("com.apple.provenance\0"u8)) return null;
        var provenance = new byte[256];
        length = MacGetXattr(descriptor, provenanceName, provenance, (nuint)provenance.Length, 0, 0);
        return length > 0 && length <= provenance.Length ? Digest(provenance.AsSpan(0, (int)length)) : null;
    }

    private static int Fd(SafeFileHandle handle) => handle.DangerousGetHandle().ToInt32();

    private static int OpenFlags => OperatingSystem.IsMacOS()
        ? 0x100 | 0x1000000 | 0x4 | 0x20000 // no-follow, close-on-exec, nonblock, no controlling terminal
        : (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000) | 0x80000 | 0x800 | 0x100;

    private static bool Exchange(SafeFileHandle parent, string stage, string destination)
    {
        var descriptor = Fd(parent);
        const uint ExchangeNames = 2; // RENAME_SWAP on Darwin, RENAME_EXCHANGE on Linux
        return (OperatingSystem.IsMacOS()
            ? DarwinExchange(descriptor, stage, descriptor, destination, ExchangeNames)
            : LinuxExchange(descriptor, stage, descriptor, destination, ExchangeNames)) == 0;
    }

    [DllImport("libc", EntryPoint = "renameatx_np", SetLastError = true)]
    private static extern int DarwinExchange(int from, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldName,
        int to, [MarshalAs(UnmanagedType.LPUTF8Str)] string newName, uint flags);

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int LinuxExchange(int from, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldName,
        int to, [MarshalAs(UnmanagedType.LPUTF8Str)] string newName, uint flags);

    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnlinkAt(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);

    [DllImport("libc", EntryPoint = "flistxattr", SetLastError = true)]
    private static extern nint LinuxListXattr(int descriptor, IntPtr list, nuint size);

    [DllImport("libc", EntryPoint = "flistxattr", SetLastError = true)]
    private static extern nint MacListXattr(int descriptor, [Out] byte[] list, nuint size, int options);

    [DllImport("libc", EntryPoint = "fgetxattr", SetLastError = true)]
    private static extern nint MacGetXattr(int descriptor, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [Out] byte[] value, nuint size, uint position, int options);

    [DllImport("libc", EntryPoint = "acl_get_fd_np", SetLastError = true)]
    private static extern IntPtr GetFileAcl(int descriptor, int type);

    [DllImport("libc", EntryPoint = "acl_free")]
    private static extern int FreeFileAcl(IntPtr acl);
}
