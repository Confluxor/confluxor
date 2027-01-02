using Confluxor.Core.Observability;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Transport;

namespace Confluxor.Worker.WorkSources;

public sealed record WorkSourceAdapter(WorkSourceRegistration Registration, IWorkIssueSource Source);
public sealed record WorkSourceSyncResult(SchedulingStatus Status, DateTimeOffset? RetryAt = null,
    bool More = false, bool Unavailable = false);

public sealed class WorkSourceBacklog(IAtomicSchedulingStorage storage, IEnumerable<WorkSourceAdapter> adapters,
    TimeProvider clock) : ITaskSourceCheck
{
    internal Func<bool>? CredentialEpoch { get; init; }
    internal Func<IDisposable>? HoldCredentialEpoch { get; init; }
    internal bool RequireInvocationAuthority { get; init; }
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

    internal bool HasDurableDecisions => storage is IWorkSourceDecisionStore &&
        (!RequireInvocationAuthority || storage is IWorkSourceInvocationStorage);

    public async Task<WorkSourceSyncResult> SyncAsync(WorkSourceKey key, Guid actor, Func<bool> hasCurrentIdentity,
        CancellationToken token, bool reconcile = false, Func<bool>? mayStart = null)
    {
        bool Authorized() => mayStart?.Invoke() != false && CredentialEpoch?.Invoke() != false && hasCurrentIdentity();
        if (!Authorized() || !sources.TryGetValue(key, out var adapter)) return new(SchedulingStatus.Denied);
        if (!inFlight.TryAdd(key, 0)) return new(SchedulingStatus.Conflict);
        try
        {
            var durable = storage as IWorkSourceDecisionStore;
            var handoff = storage as IWorkSourceInvocationStorage;
            if (RequireInvocationAuthority && (durable == null || handoff == null ||
                adapter.Source is not (JiraIssueSource or GitHubIssueSource or SyntheticIssueSource)))
                return new(SchedulingStatus.Denied);

            async Task<WorkSourceCheckpoint?> ReadCheckpoint() => durable != null
                ? await durable.ReadWorkSourceCheckpointAsync(key, actor, adapter.Registration.Binding, token)
                : SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(token), clock).ReadWorkSource(key, actor);
            if (await ReadCheckpoint() is not { } checkpoint) return new(SchedulingStatus.Denied);
            if (checkpoint.RetryAt is { } retry && retry > clock.GetUtcNow()) return new(SchedulingStatus.Deferred, retry);

            var requestedAt = clock.GetUtcNow();
            // A fixed overlap tolerates indexing delay and boundary precision. Full inventory controls
            // freshness and is the only pass allowed to infer inaccessibility from absence.
            var since = checkpoint.Cursor is not null ? checkpoint.ScanSince :
                !reconcile && checkpoint.FreshUntil > requestedAt ? checkpoint.Watermark?.AddMinutes(-2) : null;
            var request = Guid.NewGuid();
            // Evidence identifies the approved connection and policy without copying the cursor,
            // raw source identifiers, response contents, or delegated credentials.
            var decision = new WorkSourceDecision(key, actor, checkpoint.Version, request, adapter.Registration.Binding,
                reconcile, requestedAt, since);
            if (durable != null)
            {
                var grant = await durable.DecideWorkSourceAsync(decision, null, Authorized, token);
                if (grant != SchedulingStatus.Applied) return new(grant);
            }
            else await RecordAsync(GovernanceOutcome.Allowed, null);
            if (durable == null && storage is IScopedGovernanceJournal)
            {
                var current = SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(token), clock)
                    .ReadWorkSource(key, actor);
                if (current?.Version != checkpoint.Version)
                {
                    await RecordAsync(GovernanceOutcome.Denied, SchedulingStatus.Conflict);
                    return new(SchedulingStatus.Conflict);
                }
            }
            if (!Authorized())
            {
                await RecordAsync(GovernanceOutcome.Denied, SchedulingStatus.Denied);
                return new(SchedulingStatus.Denied);
            }
            WorkSourcePage page;
            WorkSourceInvocation? invocation = null;
            try
            {
                if (handoff == null)
                    page = await adapter.Source.ReadPageAsync(checkpoint.Cursor, since, token);
                else
                {
                    invocation = new WorkSourceInvocation(handoff, decision, checkpoint, Authorized, HoldCredentialEpoch);
                    page = adapter.Source is HttpIssueSource source
                        ? await source.ReadPageAsync(checkpoint.Cursor, since, invocation, token)
                        : await invocation.StartAsync(ct => adapter.Source.ReadPageAsync(checkpoint.Cursor, since, ct), token);
                }
            }
            catch (WorkSourceInvocationDenied)
            {
                using var recording = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await RecordAsync(invocation?.HasStarted == true ? GovernanceOutcome.Unconfirmed : GovernanceOutcome.Denied,
                    SchedulingStatus.Denied, recording.Token);
                return new(SchedulingStatus.Denied);
            }
            catch (Exception)
            {
                using var recording = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await RecordAsync(GovernanceOutcome.Unconfirmed, null, recording.Token);
                throw;
            }
            using var import = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (invocation?.HasStarted == true && !Authorized())
            {
                await RecordAsync(GovernanceOutcome.Unconfirmed, SchedulingStatus.Denied, import.Token);
                return new(SchedulingStatus.Denied);
            }
            SchedulingStatus status;
            if (durable != null)
                status = await durable.DecideWorkSourceAsync(decision, page, Authorized, import.Token);
            else
            {
                status = await storage.TransactAsync(tx => decision.Import(tx, Authorized(), page), import.Token);
                await RecordAsync(status switch
                {
                    SchedulingStatus.Applied => GovernanceOutcome.Resolved,
                    SchedulingStatus.Denied => GovernanceOutcome.Denied,
                    _ => GovernanceOutcome.Conflict
                }, status, import.Token);
            }
            if (status != SchedulingStatus.Applied && invocation?.HasStarted == true)
                await RecordAsync(GovernanceOutcome.Unconfirmed, status, import.Token);
            if (!Authorized()) return new(SchedulingStatus.Denied);
            if (status != SchedulingStatus.Applied) return new(status);
            var committed = await ReadCheckpoint();
            if (committed == null || !Authorized()) return new(SchedulingStatus.Denied);
            if (page.RetryAt is { } retryAt) return new(SchedulingStatus.Deferred, retryAt);
            var unavailable = committed.Availability != IssueAvailability.Visible;
            // Finish a pending incremental scan at its original watermark. Its last page does
            // not satisfy an explicit full reconciliation. Keep the client on the reconcile loop.
            var fullScanPending = reconcile && since.HasValue && !unavailable;
            return new(status, More: committed.Cursor is not null || fullScanPending, Unavailable: unavailable);

            Task RecordAsync(GovernanceOutcome outcome, SchedulingStatus? result, CancellationToken? recording = null) =>
                storage is IScopedGovernanceJournal journal
                ? journal.AppendGovernanceAsync(decision.Evidence(outcome, result, clock.GetUtcNow()), recording ?? token)
                : Task.CompletedTask;
        }
        finally
        {
            inFlight.TryRemove(key, out _);
        }
    }

    internal async Task<SourceIssue?> ObserveGitHubLabelAsync(WorkSourceKey key, Guid reader,
        GitHubLabelIssue label, Func<bool> current, CancellationToken token)
    {
        bool Authorized() => CredentialEpoch?.Invoke() != false && current();
        if (!Authorized() || !sources.TryGetValue(key, out var adapter) || adapter.Source is not GitHubIssueSource github ||
            storage is not IWorkSourceDecisionStore decisions || storage is not IWorkSourceInvocationStorage invocationStorage)
            return null;
        var checkpoint = await decisions.ReadWorkSourceCheckpointAsync(key, reader, adapter.Registration.Binding, token);
        if (checkpoint is null || checkpoint.RetryAt > clock.GetUtcNow() || !Authorized()) return null;
        var request = new WorkSourceDecision(key, reader, checkpoint.Version, Guid.NewGuid(),
            adapter.Registration.Binding, false, clock.GetUtcNow(), checkpoint.ScanSince);
        return await ObserveIssueAsync(decisions, invocationStorage, request, checkpoint, Authorized,
            invocation => github.ReadCurrentLabeledIssueAsync(label, invocation, token), token);
    }

    public async Task<TaskSourceState> CheckAsync(Guid workspace, Guid task, Guid requester, EngineeringRunIntent? intent,
        Func<bool> current, CancellationToken token, Action<string>? confirmed = null)
    {
        bool Authorized() => CredentialEpoch?.Invoke() != false && current();
        if (storage is not IImportedIssueReader reader || storage is not IWorkSourceDecisionStore decisions ||
            storage is not IWorkSourceInvocationStorage invocationStorage) return TaskSourceState.Unavailable;
        if (await reader.ReadImportedIssueAsync(workspace, task, requester, intent, token) is not { } imported)
            return TaskSourceState.Current;
        if (!sources.TryGetValue(imported.Source, out var adapter)) return TaskSourceState.Unavailable;
        // Jira and the synthetic source still rely on their last sync.
        if (adapter.Source is not GitHubIssueSource github) return TaskSourceState.Current;
        if (imported.Issue is not { } synced) return TaskSourceState.Changed;
        if (!Authorized() || imported.Checkpoint.RetryAt > clock.GetUtcNow()) return TaskSourceState.Unavailable;

        var request = new WorkSourceDecision(imported.Source, requester, imported.Checkpoint.Version, Guid.NewGuid(),
            adapter.Registration.Binding, false, clock.GetUtcNow(), null) { Issue = new(task, synced.Id, intent) };
        try
        {
            var live = await ObserveIssueAsync(decisions, invocationStorage, request, imported.Checkpoint, Authorized,
                invocation => github.ReadCurrentIssueAsync(synced, invocation, token), token);
            // Comments and labels also move the update time. Only what the Build was asked to do is compared.
            if (live is null) return TaskSourceState.Unavailable;
            if (live.Title != synced.Title || live.Description != synced.Description || live.Status != synced.Status ||
                !live.Assignees.SequenceEqual(synced.Assignees, StringComparer.Ordinal)) return TaskSourceState.Changed;
            confirmed?.Invoke(github.Reference(live));
            return TaskSourceState.Current;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or FormatException or
            KeyNotFoundException or InvalidOperationException or IOException or WorkSourceInvocationDenied or
            WorkSourceInvocationUnconfirmed || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return TaskSourceState.Unavailable;
        }
    }

    private async Task<SourceIssue?> ObserveIssueAsync(IWorkSourceDecisionStore decisions,
        IWorkSourceInvocationStorage invocationStorage, WorkSourceDecision request, WorkSourceCheckpoint checkpoint,
        Func<bool> authorized, Func<WorkSourceInvocation, Task<SourceIssue?>> read, CancellationToken token)
    {
        if (await decisions.DecideWorkSourceAsync(request, null, authorized, token) != SchedulingStatus.Applied)
            return null;
        var invocation = new WorkSourceInvocation(invocationStorage, request, checkpoint, authorized, HoldCredentialEpoch);
        SourceIssue? observed = null;
        var finished = false;
        try
        {
            observed = await read(invocation);
            finished = true;
            return authorized() ? observed : null;
        }
        finally
        {
            if (storage is IScopedGovernanceJournal journal)
            {
                using var recording = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var allowed = observed is not null && authorized();
                await journal.AppendGovernanceAsync(request.Evidence(
                    allowed ? GovernanceOutcome.Resolved : !finished && invocation.HasStarted
                        ? GovernanceOutcome.Unconfirmed : GovernanceOutcome.Denied,
                    allowed ? SchedulingStatus.Applied : SchedulingStatus.Denied, clock.GetUtcNow()), recording.Token);
            }
        }
    }

    internal async Task<BacklogItem?> ResolveGitHubLabelAsync(WorkSourceKey key, Guid principal,
        string sender, SourceIssue exact, CancellationToken token)
    {
        var state = SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(token), clock);
        return state.ResolveTriggeredBacklogItem(key, principal, sender, exact);
    }

}

internal static class WorkSourceConfiguration
{
    internal static bool SelectMacTlsBackend(Func<string, string?> environment)
    {
        var selection = environment("CONFLUXOR_MANAGEMENT_WORK_SOURCE_TLS_BACKEND");
        if (selection is null) return true;
        if (selection != "platform" || !OperatingSystem.IsMacOS() ||
            string.IsNullOrWhiteSpace(environment("CONFLUXOR_MANAGEMENT_WORK_SOURCES")) ||
            environment("CONFLUXOR_WORK_SOURCE_HTTPS_POLICY") is not (null or "compatible"))
            return false;
        // Select before initializing either the source TLS connection or PostgreSQL.
        // The guarded source write calls the database before emitting request bytes.
        AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", false);
        return true;
    }

    internal static HttpClient CreateClient() => Environment.GetEnvironmentVariable("CONFLUXOR_WORK_SOURCE_HTTPS_POLICY") switch
    {
        null or "compatible" => new WorkSourceTransport.CompatibleClient(CreateClassicalHandler()),
        "hybrid-required" => CreateGuardedHybridClient(),
        _ => throw new InvalidOperationException("Unsupported work source HTTPS policy.")
    };

    internal static HttpClient CreateFixtureClient(WorkSourceLoopbackFixture fixture)
    {
        if (Environment.GetEnvironmentVariable("CONFLUXOR_WORK_SOURCE_HTTPS_POLICY") is not (null or "compatible"))
            throw new InvalidOperationException("The authorized GitHub fixture requires the compatible WorkSources HTTPS policy.");
        return new WorkSourceTransport.CompatibleClient(CreateClassicalHandler(fixture.ConnectAsync, fixture.Tls()));
    }

    private static HttpClient CreateGuardedHybridClient()
    {
        var source = HybridCurlTransport.RequireConfigured().Source;
        return source == null ? new WorkSourceTransport.UnsupportedHybridClient() :
            new WorkSourceTransport.HybridClient(new WorkSourceHybridHandler(source.ConnectAsync));
    }

    private static SocketsHttpHandler CreateClassicalHandler(
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect = null,
        System.Net.Security.SslClientAuthenticationOptions? tls = null) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.Zero,
        ActivityHeadersPropagator = null,
        SslOptions = tls ?? new() { AllowTlsResume = false },
        ConnectCallback = connect ?? WorkSourceTransport.ConnectAsync,
        PlaintextStreamFilter = WorkSourceTransport.AuthorizePlaintextAsync
    };

    internal static IEnumerable<WorkSourceAdapter> Load(string json, HttpClient http, Func<string, string?> credential,
        TimeProvider clock, bool githubFixture = false)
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
            if (entry is null || githubFixture && entry.Kind is not ("github" or "synthetic"))
                throw new InvalidOperationException("Invalid work source configuration.");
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
            if (entry.Credential is not { } name || !name.StartsWith("CONFLUXOR_WORK_SOURCE_TOKEN_", StringComparison.Ordinal) ||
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
