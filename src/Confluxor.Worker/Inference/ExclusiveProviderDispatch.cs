using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.Worker.Inference;

/// <summary>A durable, non-reclaimable permit for a single sender and its private state directory.</summary>
internal sealed class ExclusiveProviderDispatch(string directory, TimeProvider clock)
{
    private const string TerminalSubscriptionReceipt = "subscription-outcome.json";
    private sealed record SubscriptionOutcome(int Version, ProviderDispatchBinding Binding,
        string RequestSha256, DedicatedSubscriptionHandoff.Receipt Receipt);

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static void RecordSubscriptionOutcome(DedicatedProviderSender.Configuration sender,
        ProviderDispatchBinding binding, string requestSha256, DedicatedSubscriptionHandoff.Receipt receipt, int maximumBytes)
    {
        if (maximumBytes <= 0 ||
            !DedicatedSubscriptionHandoff.ValidJournalObservation(receipt) || receipt.Dispatch != binding.Dispatch ||
            !QualifiedGateway.ValidDigest(requestSha256) || !QualifiedGateway.ValidDigest(receipt.PermitSha256))
            throw new InvalidDataException("The observed subscription outcome has no exact durable permit.");
        using var claim = OpenSubscriptionClaim(sender, binding);
        if (ReadRequestDigest(claim) != requestSha256)
            throw new InvalidDataException("The subscription outcome request differs from the consumed permit.");
        var contents = JsonSerializer.SerializeToUtf8Bytes(new SubscriptionOutcome(1, binding, requestSha256, receipt), QualifiedGateway.Json);
        if (contents.Length > maximumBytes)
            throw new InvalidDataException("The subscription outcome exceeds its approved receipt size.");
        using var existing = PosixPrivateStorage.OpenReceipt(claim, TerminalSubscriptionReceipt);
        if (existing is null) PosixPrivateStorage.PublishReceipt(claim, TerminalSubscriptionReceipt, contents);
        if (!DedicatedProviderSender.Read(claim, TerminalSubscriptionReceipt, maximumBytes).AsSpan().SequenceEqual(contents))
            throw new InvalidDataException("The saved subscription outcome differs from the observed receipt.");
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static DedicatedSubscriptionHandoff.Receipt? ReadSubscriptionOutcome(DedicatedProviderSender.Configuration sender,
        ProviderDispatchBinding binding, int maximumBytes)
    {
        if (maximumBytes <= 0) return null;
        try
        {
            using var claim = OpenSubscriptionClaim(sender, binding);
            var value = JsonSerializer.Deserialize<SubscriptionOutcome>(
                DedicatedProviderSender.Read(claim, TerminalSubscriptionReceipt, maximumBytes), QualifiedGateway.Json);
            return value is { Version: 1, Receipt: { } receipt } && value.Binding == binding &&
                value.RequestSha256 == ReadRequestDigest(claim) && receipt.Dispatch == binding.Dispatch &&
                QualifiedGateway.ValidDigest(receipt.PermitSha256) && Enum.IsDefined(receipt.Status) &&
                DedicatedSubscriptionHandoff.ValidJournalObservation(receipt) ? receipt : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static SafeFileHandle OpenSubscriptionClaim(
        DedicatedProviderSender.Configuration sender, ProviderDispatchBinding binding)
    {
        RequireClaimBinding(sender, binding);
        using var ledger = OpenLedger(sender);
        var claim = PosixPrivateStorage.OpenChildDirectory(ledger, $"{binding.Job:N}.inference-permit", requirePrivate: true);
        try
        {
            PosixPrivateStorage.RequireExclusiveAcl(claim);
            return claim;
        }
        catch
        {
            claim.Dispose();
            throw;
        }
    }

    private static void RequireClaimBinding(DedicatedProviderSender.Configuration sender, ProviderDispatchBinding binding)
    {
        if (sender.PermitLedgerDirectory is null || sender.PermitLedgerIdentity is null ||
            sender.PersonalInstallation is null || !sender.RequireCommittedHandoff ||
            sender.Route.Protocol != NativeInferenceRoute.ChatGpt || sender.Route.SubscriptionInputLimits is null ||
            binding.Job == Guid.Empty || binding.Dispatch == Guid.Empty || binding.LeaseEpoch <= 0 ||
            binding.Funding != ExecutionFunding.Subscription || !binding.PersonalProviderManagedSubscription ||
            binding.Provider != sender.Route.Id || binding.Model != sender.Route.Model)
            throw new InvalidDataException("The subscription outcome cannot be bound to the sender.");
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static SafeFileHandle OpenLedger(DedicatedProviderSender.Configuration sender)
    {
        var ledger = PosixPrivateStorage.OpenDirectory(sender.PermitLedgerDirectory!);
        try
        {
            PosixPrivateStorage.RequireExclusiveAcl(ledger);
            if (PosixPrivateStorage.Identity(ledger) != sender.PermitLedgerIdentity)
                throw new InvalidDataException("The subscription outcome ledger no longer has its approved identity.");
            return ledger;
        }
        catch
        {
            ledger.Dispose();
            throw;
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static string ReadRequestDigest(SafeFileHandle claim)
    {
        var digest = DedicatedProviderSender.Read(claim, "request.sha256", 32);
        return digest.Length == 32 ? Convert.ToHexString(digest)
            : throw new InvalidDataException("The consumed subscription permit digest is invalid.");
    }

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
        Func<bool> current, Func<CancellationToken, Task<T>> send, CancellationToken token, Action? recordNotSent = null) =>
        StartAsync(dispatch, "inference", deadline, request, current, send, token, recordNotSent);

    internal Task<T> SendCountAsync<T>(Guid dispatch, DateTimeOffset deadline, ReadOnlyMemory<byte> request,
        Func<bool> current, Func<CancellationToken, Task<T>> send, CancellationToken token) =>
        StartAsync(dispatch, "count", deadline, request, current, send, token);

    internal Task<T> SendMandateAsync<T>(Guid dispatch, DateTimeOffset deadline, ReadOnlyMemory<byte> request,
        Func<bool> current, Func<CancellationToken, Task<T>> send, CancellationToken token) =>
        StartAsync(dispatch, "mandate", deadline, request, current, send, token);

    private Task<T> StartAsync<T>(Guid dispatch, string operation, DateTimeOffset deadline,
        ReadOnlyMemory<byte> request, Func<bool> current, Func<CancellationToken, Task<T>> send, CancellationToken token,
        Action? recordNotSent = null)
    {
        if (OperatingSystem.IsWindows() || dispatch == Guid.Empty || request.IsEmpty)
            throw new InvalidOperationException("A qualified private dispatch store and exact request are required.");
        RequireCurrent();
        using var parent = PosixPrivateStorage.OpenDirectory(directory);
        using var claim = CreateClaim(directory, parent, $"{dispatch:N}.{operation}-permit", SHA256.HashData(request.Span))
            ?? throw new InvalidOperationException("The dispatch permit has already been consumed. Reconcile the original effect.");
        try
        {
            RequireCurrent();
        }
        catch (Exception error) when (recordNotSent is not null && error is InvalidOperationException or OperationCanceledException)
        {
            recordNotSent();
            throw;
        }
        return send(token);

        void RequireCurrent()
        {
            token.ThrowIfCancellationRequested();
            if (!current() || clock.GetUtcNow() >= deadline)
                throw new InvalidOperationException("The dispatch authority has expired or been withdrawn.");
            token.ThrowIfCancellationRequested();
        }
    }

    // Creates the durable claim, or returns null when it already exists. Never remove this
    // marker, including when the write is interrupted, sync fails, or the response is unknown.
    // The name alone fences later attempts.
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static SafeFileHandle? CreateClaim(string directory, SafeFileHandle parent, string name, byte[] digest)
    {
        var claim = PosixPrivateStorage.CreateExclusiveDirectory(parent, name);
        if (claim is null) return null;
        try
        {
            const string digestName = "request.sha256";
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
            return claim;
        }
        catch
        {
            claim.Dispose();
            throw;
        }
    }

    /// <summary>Fences a personal Build work permit that no send claimed, then attests that it was not sent.</summary>
    /// <remarks>Every subscription send creates this claim exclusively before its transport starts, and the
    /// claim is never removed. Winning its creation therefore proves that no send for the work occurred
    /// and that none can follow. Returns null when the claim already exists: its own journal decides.</remarks>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static DedicatedSubscriptionHandoff.Receipt? FenceUnclaimedSubscription(DedicatedProviderSender.Configuration sender,
        ProviderDispatchBinding binding, string requestSha256, string permitSha256, int maximumBytes)
    {
        RequireClaimBinding(sender, binding);
        if (sender.Route.PersonalBuildBudget is null ||
            !QualifiedGateway.ValidDigest(requestSha256) || !QualifiedGateway.ValidDigest(permitSha256))
            throw new InvalidDataException("Only an exact personal Build permit can be fenced as not sent.");
        using (var ledger = OpenLedger(sender))
        {
            if (!PosixPrivateStorage.TryLock(ledger, shared: true))
                throw new IOException("The subscription permit ledger is unavailable.");
            using var claim = CreateClaim(sender.PermitLedgerDirectory!, ledger, $"{binding.Job:N}.inference-permit",
                Convert.FromHexString(requestSha256));
            if (claim is null) return null;
        }
        var receipt = new DedicatedSubscriptionHandoff.Receipt(binding.Dispatch, permitSha256.ToUpperInvariant(),
            ExecutionStatus.PolicyUnavailable, null, null) { NotSent = true };
        RecordSubscriptionOutcome(sender, binding, requestSha256.ToUpperInvariant(), receipt, maximumBytes);
        return receipt;
    }

    /// <summary>The request identity recorded when a reconciliation read, not a send, fences a binding.</summary>
    internal static string UnclaimedFenceDigest(ProviderDispatchBinding binding) => Convert.ToHexString(SHA256.HashData(
        [.. "confluxor-unclaimed-subscription-fence-v1\n"u8, .. JsonSerializer.SerializeToUtf8Bytes(binding, QualifiedGateway.Json)]));
}
