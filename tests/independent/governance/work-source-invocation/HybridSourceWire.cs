using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.Transport;
using Orchestrix.Worker.WorkSources;

[UnsupportedOSPlatform("windows")]
internal static class HybridSourceWire
{
    internal static async Task RunAsync(int port, string root, string mode,
        PostgreSqlOrchestrationPersistence? database, NpgsqlConnection? observer, CancellationToken token)
    {
        var github = mode is "github" or "between";
        if (!github && mode is not ("jira" or "actor" or "epoch" or "host" or "group" or "drop"))
            throw new ArgumentException("Unknown source TLS case.");

        using var scratch = new ScratchDirectory();
        var marker = Path.Combine(scratch.Path, "credential-epoch.json");
        var active = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, generation = 1, phase = "active",
            artifacts = new Dictionary<string, string> { ["management-tls"] = new('A', 64) } });
        File.WriteAllBytes(marker, active);
        var epoch = new CredentialEpochFence(marker, Convert.ToHexStringLower(SHA256.HashData(active)));
        using var exclusive = PosixPrivateStorage.OpenLockFile(scratch.Path, "rotation.lock");
        if (mode == "epoch") PosixPrivateStorage.Lock(exclusive);

        using var configured = WorkSourceConfiguration.CreateClient();
        if (configured is not WorkSourceTransport.HybridClient)
            throw new InvalidOperationException("Stock configuration did not select the split ABI.");
        var storage = new Boundary(database);
        var owner = Guid.NewGuid();
        var key = new WorkSourceKey(Guid.NewGuid(), Guid.NewGuid(), "synthetic");
        await storage.TransactAsync(tx => { tx.BootstrapWorkspace(key.Workspace, owner); return true; }, token);
        var registration = new WorkSourceRegistration(key, "hybrid-binding", TimeSpan.FromMinutes(5), [owner]);
        var curl = HybridCurlTransport.RequireConfigured().Source ?? throw new InvalidOperationException("No split ABI.");
        var trust = File.ReadAllBytes(root);
        var current = true;
        var connections = 0;
        var leases = 0;
        using var http = new WorkSourceTransport.HybridClient(new WorkSourceHybridHandler(Connect));
        var bearer = new AuthenticationHeaderValue("Bearer", "synthetic-typed-source");
        IWorkIssueSource source = github
            ? new GitHubIssueSource(http, bearer, TimeProvider.System, "synthetic", "fixture", "43")
            : new JiraIssueSource(http, bearer, TimeProvider.System, Guid.NewGuid(), "synthetic", "17");
        var backlog = new WorkSourceBacklog(storage, [new(registration, source)], TimeProvider.System)
        {
            RequireInvocationAuthority = true,
            CredentialEpoch = epoch.Current,
            HoldCredentialEpoch = ObserveExclusiveRefusal
        };
        await backlog.InitializeAsync(token);

        if ((await backlog.SyncAsync(key, Guid.NewGuid(), token)).Status != SchedulingStatus.Denied || connections != 0)
            throw new InvalidOperationException("A nonmember reached hybrid connection setup.");

        SchedulingStatus status;
        try { status = (await backlog.SyncAsync(key, owner, () => current, token)).Status; }
        catch (WorkSourceInvocationUnconfirmed) when (mode == "drop") { status = SchedulingStatus.Deferred; }
        var expected = mode switch
        {
            "github" => (3, 3, SchedulingStatus.Applied, GovernanceOutcome.Resolved),
            "jira" => (1, 1, SchedulingStatus.Applied, GovernanceOutcome.Resolved),
            "drop" => (1, 1, SchedulingStatus.Deferred, GovernanceOutcome.Unconfirmed),
            "between" => (2, 1, SchedulingStatus.Denied, GovernanceOutcome.Unconfirmed),
            _ => (1, 0, SchedulingStatus.Denied, GovernanceOutcome.Denied)
        };
        if ((connections, leases, status, storage.Events.Last().Governance?.Outcome) != expected ||
            storage.Events.Count != 2 || storage.Events[0].Governance is not { Outcome: GovernanceOutcome.Allowed, Actor: var actor } ||
            actor != owner)
            throw new InvalidOperationException($"Unexpected scoped hybrid source outcome for {mode}: {connections}, {leases}, {status}, {storage.Events.Last().Governance?.Outcome}.");
        Console.WriteLine($"PASS strict typed source {mode}");

        async Task<HybridCurlSource.Connection> Connect(Uri origin, CancellationToken ct)
        {
            connections++;
            var expectedServer = github ? "api.github.com" : "api.atlassian.com";
            if (origin.Scheme != "https" || origin.IdnHost != expectedServer || origin.Port != 443)
                throw new InvalidOperationException("The internal framing URI reached the transport boundary.");
            var connection = await curl.ConnectAsync(origin, ct, trust, $"{expectedServer}:443:127.0.0.1:{port}");
            if (mode == "actor" || mode == "between" && connections == 2) current = false;
            return connection;
        }

        IDisposable ObserveExclusiveRefusal()
        {
            var held = epoch.HoldActiveEpoch();
            try
            {
                using var rival = PosixPrivateStorage.OpenLockFile(scratch.Path, "rotation.lock");
                if (PosixPrivateStorage.TryLock(rival))
                    throw new InvalidOperationException("The physical write lacked its credential lease.");
                if (storage.Events.Single().Governance is not { Outcome: GovernanceOutcome.Allowed, Actor: var actor }
                    || actor != owner)
                    throw new InvalidOperationException("The physical write lacked matching durable admission.");
                if (observer is not null)
                {
                    using var lockProbe = new NpgsqlCommand(
                        "SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR UPDATE NOWAIT", observer);
                    try
                    {
                        lockProbe.ExecuteScalar();
                        throw new InvalidOperationException("The native source write lacked the scheduler writer lock.");
                    }
                    catch (PostgresException failure) when (failure.SqlState == PostgresErrorCodes.LockNotAvailable) { }
                }
                leases++;
                return held;
            }
            catch
            {
                held.Dispose();
                throw;
            }
        }
    }

    private sealed class ScratchDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("typed-hybrid-");
        internal string Path => directory.FullName;
        public void Dispose() => directory.Delete(recursive: true);
    }
}
