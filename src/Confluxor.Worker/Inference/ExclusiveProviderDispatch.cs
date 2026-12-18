using System.Security.Cryptography;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>A durable, non-reclaimable permit for a single sender and its private state directory.</summary>
internal sealed class ExclusiveProviderDispatch(string directory, TimeProvider clock)
{
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static bool ConfirmsConsumedWorkPermit(DedicatedProviderSender.Configuration sender,
        Confluxor.Core.Scheduling.AcceptedAuthorRecovery recovery)
    {
        if (!recovery.Valid || sender.PersonalInstallation is null || !sender.RequireCommittedHandoff ||
            sender.Route.Protocol != NativeInferenceRoute.ChatGpt || sender.Route.SubscriptionInputLimits is null ||
            sender.PermitLedgerDirectory is not { Length: > 0 } root)
            return false;
        try
        {
            using var ledger = PosixPrivateStorage.OpenDirectory(root);
            PosixPrivateStorage.RequireExclusiveAcl(ledger);
            if (PosixPrivateStorage.Identity(ledger) != sender.PermitLedgerIdentity) return false;
            using var claim = PosixPrivateStorage.OpenChildDirectory(ledger, $"{recovery.Job:N}.inference-permit", requirePrivate: true);
            PosixPrivateStorage.RequireExclusiveAcl(claim);
            var permit = DedicatedProviderSender.Read(claim, "request.sha256", 32);
            return permit.Length == 32 &&
                DedicatedProviderSender.Digest(permit).Equals(recovery.PermitSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    internal Task<T> SendAsync<T>(Guid dispatch, DateTimeOffset deadline, ReadOnlyMemory<byte> request,
        Func<bool> current, Func<CancellationToken, Task<T>> send, CancellationToken token) =>
        StartAsync(dispatch, "inference", deadline, request, current, send, token);

    internal Task<T> SendCountAsync<T>(Guid dispatch, DateTimeOffset deadline, ReadOnlyMemory<byte> request,
        Func<bool> current, Func<CancellationToken, Task<T>> send, CancellationToken token) =>
        StartAsync(dispatch, "count", deadline, request, current, send, token);

    internal Task<T> SendMandateAsync<T>(Guid dispatch, DateTimeOffset deadline, ReadOnlyMemory<byte> request,
        Func<bool> current, Func<CancellationToken, Task<T>> send, CancellationToken token) =>
        StartAsync(dispatch, "mandate", deadline, request, current, send, token);

    private Task<T> StartAsync<T>(Guid dispatch, string operation, DateTimeOffset deadline,
        ReadOnlyMemory<byte> request, Func<bool> current, Func<CancellationToken, Task<T>> send, CancellationToken token)
    {
        if (OperatingSystem.IsWindows() || dispatch == Guid.Empty || request.IsEmpty)
            throw new InvalidOperationException("A qualified private dispatch store and exact request are required.");
        RequireCurrent();
        using var parent = PosixPrivateStorage.OpenDirectory(directory);
        var name = $"{dispatch:N}.{operation}-permit";
        using var claim = PosixPrivateStorage.CreateExclusiveDirectory(parent, name);
        if (claim is null)
            throw new InvalidOperationException("The dispatch permit has already been consumed. Reconcile the original effect.");
        // Never remove this marker, including when the write is interrupted, sync
        // fails, or the response is unknown. The name alone fences later attempts.
        const string digestName = "request.sha256";
        byte[] digest = SHA256.HashData(request.Span);
        using (var file = new FileStream(Path.Combine(directory, name, digestName), new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        }))
        {
            file.Write(digest);
            file.Flush(flushToDisk: true);
        }
        using var readback = PosixPrivateStorage.OpenReceipt(claim, digestName)
            ?? throw new InvalidOperationException("The private dispatch digest is unavailable.");
        Span<byte> verified = stackalloc byte[32];
        if (RandomAccess.GetLength(readback) != digest.Length ||
            RandomAccess.Read(readback, verified, 0) != digest.Length || !verified.SequenceEqual(digest))
            throw new InvalidOperationException("The private dispatch digest differs.");
        PosixPrivateStorage.Sync(claim);
        PosixPrivateStorage.Sync(parent);
        RequireCurrent();
        return send(token);

        void RequireCurrent()
        {
            token.ThrowIfCancellationRequested();
            if (!current() || clock.GetUtcNow() >= deadline)
                throw new InvalidOperationException("The dispatch authority has expired or been withdrawn.");
            token.ThrowIfCancellationRequested();
        }
    }
}
