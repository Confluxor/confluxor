using System.Security.Cryptography;
using System.Text;
using Orchestrix.Core.Observability;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Transport;

namespace Orchestrix.Worker.WorkSources;

public sealed record WorkSourceAdapter(WorkSourceRegistration Registration, IWorkIssueSource Source);
public sealed record WorkSourceSyncResult(SchedulingStatus Status, DateTimeOffset? RetryAt = null,
    bool More = false, bool Unavailable = false);

public sealed class WorkSourceBacklog(IAtomicSchedulingStorage storage, IEnumerable<WorkSourceAdapter> adapters,
    TimeProvider clock)
{
    internal Func<bool>? CredentialEpoch { get; init; }
    private readonly Dictionary<WorkSourceKey, WorkSourceAdapter> sources =
        adapters.ToDictionary(adapter => adapter.Registration.Key);
    private readonly ConcurrentDictionary<WorkSourceKey, byte> inFlight = new();

    public Task InitializeAsync(CancellationToken token) =>
        storage.TransactAsync(tx =>
        {
            tx.ConfigureWorkSources(sources.Values.Select(adapter => adapter.Registration));
            return true;
        }, token);

    public Task<WorkSourceSyncResult> SyncAsync(WorkSourceKey key, Guid actor, CancellationToken token, bool reconcile = false) =>
        SyncAsync(key, actor, () => true, token, reconcile);

    public async Task<WorkSourceSyncResult> SyncAsync(WorkSourceKey key, Guid actor, Func<bool> hasCurrentIdentity,
        CancellationToken token, bool reconcile = false, Func<bool>? mayStart = null)
    {
        if (mayStart?.Invoke() == false || CredentialEpoch?.Invoke() == false ||
            !hasCurrentIdentity() || !sources.TryGetValue(key, out var adapter)) return new(SchedulingStatus.Denied);
        if (!inFlight.TryAdd(key, 0)) return new(SchedulingStatus.Conflict);
        try
        {
            var tx = SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(token), clock);
            if (tx.ReadWorkSource(key, actor) is not { } checkpoint) return new(SchedulingStatus.Denied);
            if (checkpoint.RetryAt is { } retry && retry > clock.GetUtcNow()) return new(SchedulingStatus.Deferred, retry);

            var requestedAt = clock.GetUtcNow();
            // A fixed overlap tolerates indexing delay and boundary precision. Full inventory controls
            // freshness and is the only pass allowed to infer inaccessibility from absence.
            var since = checkpoint.Cursor is not null ? checkpoint.ScanSince :
                !reconcile && checkpoint.FreshUntil > requestedAt ? checkpoint.Watermark?.AddMinutes(-2) : null;
            var request = Guid.NewGuid();
            // Evidence identifies the approved connection and policy without copying the cursor,
            // raw source identifiers, response contents, or delegated credentials.
            var policy = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(adapter.Registration.Binding)));
            await RecordAsync(GovernanceOutcome.Allowed, null);
            if (storage is IScopedGovernanceJournal)
            {
                var current = SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(token), clock)
                    .ReadWorkSource(key, actor);
                if (current?.Version != checkpoint.Version)
                {
                    await RecordAsync(GovernanceOutcome.Denied, SchedulingStatus.Conflict);
                    return new(SchedulingStatus.Conflict);
                }
            }
            if (mayStart?.Invoke() == false || CredentialEpoch?.Invoke() == false || !hasCurrentIdentity())
            {
                await RecordAsync(GovernanceOutcome.Denied, SchedulingStatus.Denied);
                return new(SchedulingStatus.Denied);
            }
            WorkSourcePage page;
            try { page = await adapter.Source.ReadPageAsync(checkpoint.Cursor, since, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                using var recording = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await RecordAsync(GovernanceOutcome.Unconfirmed, null, recording.Token);
                throw;
            }
            using var import = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var status = await storage.TransactAsync(transaction =>
            {
                if (!hasCurrentIdentity()) return SchedulingStatus.Denied;
                var result = transaction.ApplyWorkSourcePage(key, actor, checkpoint.Version, page, requestedAt, since);
                // A malformed provider page must not preserve apparently actionable work.
                return result == SchedulingStatus.Denied && transaction.ReadWorkSource(key, actor) is not null
                    ? transaction.ApplyWorkSourcePage(key, actor, checkpoint.Version,
                        new([], Availability: IssueAvailability.Inaccessible), requestedAt, since)
                    : result;
            }, import.Token);
            await RecordAsync(status switch
            {
                SchedulingStatus.Applied => GovernanceOutcome.Resolved,
                SchedulingStatus.Denied => GovernanceOutcome.Denied,
                _ => GovernanceOutcome.Conflict
            }, status, import.Token);
            if (status != SchedulingStatus.Applied) return new(status);
            if (page.RetryAt is { } retryAt) return new(SchedulingStatus.Deferred, retryAt);
            var committed = SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(token), clock)
                .ReadWorkSource(key, actor);
            return committed is null ? new(SchedulingStatus.Denied) :
                new(status, More: committed.Cursor is not null,
                    Unavailable: committed.Availability != IssueAvailability.Visible);

            Task RecordAsync(GovernanceOutcome outcome, SchedulingStatus? result, CancellationToken? recording = null) =>
                storage is IScopedGovernanceJournal journal
                ? journal.AppendGovernanceAsync(new OperationalEvent(0, 1, "source-authority", key.Workspace, null, null, null,
                    null, null, key.Connection, checkpoint.Version, null, (int?)result, clock.GetUtcNow(), default, null, null)
                    { Governance = new(GovernanceRule.SourceAuthority, outcome, request, actor, PolicyDigest: policy) }, recording ?? token)
                : Task.CompletedTask;
        }
        finally
        {
            inFlight.TryRemove(key, out _);
        }
    }
}

internal static class WorkSourceConfiguration
{
    internal static HttpClient CreateClient() => Environment.GetEnvironmentVariable("ORCHESTRIX_WORK_SOURCE_HTTPS_POLICY") switch
    {
        null or "compatible" => new(CreateClassicalHandler()),
        "hybrid-required" => new(HybridCurlTransport.RequireConfigured().Handler(uri =>
            uri.IsDefaultPort && uri.IdnHost is "api.github.com" or "api.atlassian.com", maximumResponse: 8 * 1024 * 1024)),
        _ => throw new InvalidOperationException("Unsupported work source HTTPS policy.")
    };

    private static SocketsHttpHandler CreateClassicalHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    internal static IEnumerable<WorkSourceAdapter> Load(string json, HttpClient http, Func<string, string?> credential,
        TimeProvider clock)
    {
        var entries = JsonSerializer.Deserialize<Connection[]>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false
        }) ?? throw new InvalidOperationException("Missing work source configuration.");
        // Resolve all credential bindings before reading a single secret. One reference can
        // serve multiple containers on the same workspace connection and upstream tenant.
        var bindings = new Dictionary<string, (Guid Workspace, Guid Connection, string Kind, Guid? Cloud, string? Owner)>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null) throw new InvalidOperationException("Missing work source configuration.");
            if (entry.Credential is not { } name) continue;
            var binding = (entry.Workspace, entry.ConnectionId, entry.Kind, entry.Cloud, entry.Owner?.ToUpperInvariant());
            if (!bindings.TryAdd(name, binding) && bindings[name] != binding)
                throw new InvalidOperationException("A work source credential must be isolated to its workspace connection.");
        }
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Container) || entry.Container.Length > 128 ||
                entry.Readers.IsDefault || entry.FreshnessMinutes is < 1 or > 60)
                throw new InvalidOperationException("Invalid work source configuration.");
            var key = new WorkSourceKey(entry.Workspace, entry.ConnectionId, entry.Container);
            var binding = JsonSerializer.Serialize(new { entry.Kind, entry.Cloud, entry.Site, entry.Owner, entry.Repository });
            var source = entry.Kind switch
            {
                "jira" when entry.Cloud is { } cloud && cloud != Guid.Empty && entry.Site is not null =>
                    (IWorkIssueSource)new JiraIssueSource(http, Token(entry), clock, cloud, entry.Site, entry.Container),
                "github" when entry.Owner is not null && entry.Repository is not null =>
                    new GitHubIssueSource(http, Token(entry), clock, entry.Owner, entry.Repository, entry.Container),
                "synthetic" when entry.Credential is null => new SyntheticIssueSource(
                    new WorkSourcePage([Example("1", "Review synthetic work item", ["synthetic-assignee"])]),
                    new WorkSourcePage([Example("2", "Review unassigned synthetic item", [])])),
                _ => throw new InvalidOperationException("Unsupported work source configuration.")
            };
            yield return new(new(key, binding, TimeSpan.FromMinutes(entry.FreshnessMinutes), entry.Readers), source);
        }

        AuthenticationHeaderValue Token(Connection entry)
        {
            if (entry.Credential is not { } name || !name.StartsWith("ORCHESTRIX_WORK_SOURCE_TOKEN_", StringComparison.Ordinal) ||
                !name.All(ch => char.IsAsciiLetterUpper(ch) || char.IsAsciiDigit(ch) || ch == '_') ||
                credential(name) is not { Length: > 0 and <= 8192 } value ||
                !value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' or '+' or '/' or '=' or '~'))
                throw new InvalidOperationException("Work source credential is unavailable.");
            return new("Bearer", value);
        }
    }

    private static SourceIssue Example(string id, string title, ImmutableArray<string> assignees) =>
        new(id, $"SYN-{id}", $"https://example.invalid/issues/{id}", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, "1", title, null, "open", assignees);

    private sealed record Connection(Guid Workspace, Guid ConnectionId, string Container, string Kind,
        ImmutableArray<Guid> Readers, int FreshnessMinutes, string? Credential, Guid? Cloud,
        string? Site, string? Owner, string? Repository);
}
