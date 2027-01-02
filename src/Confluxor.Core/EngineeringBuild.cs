using Confluxor.Core.Observability;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Confluxor.Core.Workflows;

/// <summary>Engine-materialized source and proposed changes. Checks receive only this disposable tree.</summary>
public sealed record EngineeringBuildJob(Guid Run, string TaskRevision,
    ImmutableDictionary<string, string> BaseRevisions,
    ImmutableDictionary<string, ImmutableArray<byte>> BaseFiles,
    ImmutableDictionary<string, ImmutableArray<byte>> CandidateFiles,
    ImmutableHashSet<string> Checks, TimeSpan Timeout)
{
    public Guid Workspace { get; init; }
    public string? VerificationPolicyDigest { get; init; }
    public long? VerificationLeaseEpoch { get; init; }

    /// <summary>
    /// Names one execution that replays no earlier outcome, because its caller also needs the output, which is not kept.
    /// The caller records its own durable result.
    /// </summary>
    public Guid? VerificationAttempt { get; init; }

    /// <summary>
    /// Receives the bounded end of the output of a check that failed or exceeded the output limit. It never affects an
    /// outcome or a digest.
    /// </summary>
    public Action<string, string>? FailedCheckOutput { get; init; }

    /// <summary>How much of the end of each output stream <see cref="FailedCheckOutput"/> can receive.</summary>
    public int FailedCheckOutputBytes { get; init; } = 3072;

    /// <summary>
    /// The reservation from <see cref="IEngineeringBuildBackend.TryReserveCheck"/> under which these checks run. It never
    /// affects an outcome or a digest.
    /// </summary>
    public IDisposable? CheckReservation { get; init; }
}

public interface IEngineeringBuildBackend
{
    // Must be a trusted deployment capability covering filesystem, credentials, and egress.
    // Availability alone cannot establish containment.
    bool ContainmentApproved { get; }
    bool SupportsChecks(ImmutableHashSet<string> checks);
    Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken cancellationToken);

    /// <summary>
    /// Reserves the right to run checks now. Null means that the checks of another Build are running, so the caller keeps
    /// its Build queued without spending a claim. A backend that has no such limit always grants the reservation.
    /// </summary>
    IDisposable? TryReserveCheck() => UnlimitedCheckReservation.Instance;
}

/// <summary>The reservation of a backend that can run the checks of several Builds at the same time.</summary>
public sealed class UnlimitedCheckReservation : IDisposable
{
    public static UnlimitedCheckReservation Instance { get; } = new();

    private UnlimitedCheckReservation() { }

    public void Dispose() { }
}

/// <summary>Startup barrier for execution adapters that can outlive their host.</summary>
public interface IEngineeringExecutionRecovery
{
    Task<bool> ReconcileExecutionAsync(CancellationToken token);
}

public static class EngineeringBuild
{
    public static bool Valid(EngineeringBuildJob job) =>
        job.Run != Guid.Empty && !string.IsNullOrWhiteSpace(job.TaskRevision) &&
        job.BaseRevisions.Count > 0 && job.BaseRevisions.All(x => SafeSegment(x.Key) &&
            x.Value.Length is 40 or 64 && x.Value.All(char.IsAsciiHexDigit)) &&
        job.Checks.Count is > 0 and <= 16 && job.Checks.All(SafeSegment) &&
        job.Timeout >= TimeSpan.FromSeconds(BuildExecutionPolicyCeilings.MinimumVerificationSeconds) &&
        job.Timeout <= TimeSpan.FromSeconds(BuildExecutionPolicyCeilings.VerificationSeconds) &&
        job.VerificationLeaseEpoch is null or > 0 &&
        ValidTree(job.BaseFiles) && ValidTree(job.CandidateFiles);

    private static bool ValidTree(ImmutableDictionary<string, ImmutableArray<byte>> files) =>
        files.Count <= 2048 && files.Sum(file => file.Value.IsDefault ? 0L : file.Value.Length) <= 16 * 1024 * 1024 &&
        files.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).Count == files.Count &&
        files.All(file => !file.Value.IsDefault && SafeFilePath(file.Key) &&
            !files.Keys.Any(other => other.StartsWith(file.Key + "/", StringComparison.OrdinalIgnoreCase)));

    internal static bool SafeFilePath(string path) => path.Length is > 0 and <= 240 && path.Split('/').All(SafeSegment);

    private static bool SafeSegment(string part) =>
        part.Length > 0 && char.IsAsciiLetterOrDigit(part[0]) && part[^1] != '.' &&
        part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public static string InputDigest(EngineeringBuildJob job)
    {
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(1);
            writer.Write(job.Run.ToByteArray());
            writer.Write(job.TaskRevision);
            writer.Write(job.Timeout.Ticks);
            writer.Write(job.Checks.Count);
            foreach (var name in job.Checks.Order(StringComparer.Ordinal)) writer.Write(name);
            writer.Write(job.BaseRevisions.Count);
            foreach (var (repository, revision) in job.BaseRevisions.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                writer.Write(repository);
                writer.Write(revision);
            }
            WriteTree(job.BaseFiles);
            WriteTree(job.CandidateFiles);

            void WriteTree(ImmutableDictionary<string, ImmutableArray<byte>> tree)
            {
                writer.Write(tree.Count);
                foreach (var (path, data) in tree.OrderBy(x => x.Key, StringComparer.Ordinal))
                {
                    writer.Write(path);
                    writer.Write(data.Length);
                    writer.Write(data.AsSpan());
                }
            }
        }
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }

    public static async Task<EngineeringCandidate?> RunAsync(IEngineeringBuildBackend? backend,
        EngineeringBuildJob job, Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token) =>
        (await RunWithDiffAsync(backend, job, checkpoint, token))?.Candidate;

    public static Task<ReviewedBuild?> RunVerifiedReviewAsync(IEngineeringBuildBackend? backend,
        EngineeringBuildJob job, Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token) =>
        RunWithDiffAsync(backend, job, checkpoint, token);

    internal static async Task<ReviewedBuild?> RunWithDiffAsync(IEngineeringBuildBackend? backend,
        EngineeringBuildJob job, Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token)
    {
        using var verifySpan = EngineTrace.Start(EngineOperation.Verification, job.Run);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (backend?.ContainmentApproved != true || !Valid(job) || !backend.SupportsChecks(job.Checks) || token.IsCancellationRequested)
            return null;
        deadline.CancelAfter(job.Timeout);
        ImmutableArray<EngineeringCheckEvidence> observed;
        try
        {
            if (!await checkpoint(deadline.Token)) return null;
            using var toolsSpan = EngineTrace.Start(EngineOperation.ManagedTool, job.Run);
            observed = await backend.ExecuteAsync(job, checkpoint, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
        {
            observed = [];
        }
        token.ThrowIfCancellationRequested();
        if (!await checkpoint(token)) return null;

        var (changed, diff) = EncodeDiff(job.BaseFiles, job.CandidateFiles);
        var checks = job.Checks.Order(StringComparer.Ordinal).Select(name =>
        {
            EngineeringCheckEvidence[] matches = observed.IsDefault ? [] : observed.Where(check => check.Name == name).ToArray();
            return matches.Length == 1 ? matches[0] : new EngineeringCheckEvidence(name, null);
        }).ToImmutableArray();
        ImmutableArray<string> risks = checks.Any(check => check.Outcome != EngineeringCheckOutcome.Passed)
            ? ["Required verification failed or is incomplete."] : [];
        var candidate = EngineeringCandidate.Capture(job.Run, job.TaskRevision, job.BaseRevisions, changed,
            diff.Span, checks, risks);
        return new(candidate, diff);
    }

    /// <summary>Produces the exact v1 diff bytes that the Build evidence digest covers.</summary>
    public static (ImmutableArray<string> ChangedFiles, ReadOnlyMemory<byte> Bytes) EncodeDiff(
        ImmutableDictionary<string, ImmutableArray<byte>> baseFiles,
        ImmutableDictionary<string, ImmutableArray<byte>> candidateFiles)
    {
        var changed = baseFiles.Keys.Union(candidateFiles.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Where(path => !baseFiles.TryGetValue(path, out var before) ||
                !candidateFiles.TryGetValue(path, out var after) || !before.AsSpan().SequenceEqual(after.AsSpan()))
            .ToImmutableArray();
        // Canonical binary diff format v1: count, ordered paths, and length-framed before/after bytes.
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(1);
            writer.Write(changed.Length);
            foreach (var path in changed)
            {
                writer.Write(path);
                WriteVersion(baseFiles, path);
                WriteVersion(candidateFiles, path);
            }

            void WriteVersion(ImmutableDictionary<string, ImmutableArray<byte>> tree, string path)
            {
                if (!tree.TryGetValue(path, out var data))
                {
                    writer.Write(-1);
                    return;
                }
                writer.Write(data.Length);
                writer.Write(data.AsSpan());
            }
        }
        return (changed, stream.GetBuffer().AsMemory(0, checked((int)stream.Length)));
    }
}
