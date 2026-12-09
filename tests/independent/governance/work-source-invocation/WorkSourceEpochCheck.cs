using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.WorkSources;

[UnsupportedOSPlatform("windows")]
internal static class WorkSourceEpochCheck
{
    internal static async Task RunAsync(CancellationToken token)
    {
        var directory = Directory.CreateTempSubdirectory("work-source-epoch-");
        try
        {
            var path = Path.Combine(directory.FullName, "credential-epoch.json");
            var signed = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, generation = 1, phase = "active",
                artifacts = new Dictionary<string, string> { ["management-tls"] = new('A', 64) }
            });
            File.WriteAllBytes(path, signed);
            var pin = Convert.ToHexStringLower(SHA256.HashData(signed));
            var coordinated = new CredentialEpochFence(path, pin);
            using (PosixPrivateStorage.OpenLockFile(directory.FullName, "rotation.lock")) { }

            await CheckAsync(coordinated, true, () =>
            {
                using var competing = PosixPrivateStorage.OpenLockFile(directory.FullName, "rotation.lock");
                if (PosixPrivateStorage.TryLock(competing))
                    throw new InvalidOperationException("Exclusive rotation acquired while the bounded socket write owned a shared lease.");
            });

            using (var rotation = PosixPrivateStorage.OpenLockFile(directory.FullName, "rotation.lock"))
            {
                PosixPrivateStorage.Lock(rotation);
                await CheckAsync(coordinated, false, null);
            }
            var marker = Path.Combine(directory.FullName, "legacy-marker.json");
            File.WriteAllBytes(marker, signed);
            await CheckAsync(new CredentialEpochFence(marker, pin), false, null);
        }
        finally { directory.Delete(recursive: true); }

        async Task CheckAsync(CredentialEpochFence epoch, bool allowed, Action? observe)
        {
            var workspace = Guid.NewGuid();
            var admin = Guid.NewGuid();
            var key = new WorkSourceKey(workspace, Guid.NewGuid(), "epoch-fixture");
            var storage = new Boundary(null);
            var registration = new WorkSourceRegistration(key, "epoch-binding", TimeSpan.FromMinutes(5), [admin]);
            await storage.TransactAsync(tx => { tx.BootstrapWorkspace(workspace, admin); return true; }, token);
            using var handler = new PhysicalHttp(storage, false) { ObserveWrite = observe };
            using var http = new WorkSourceTransport.CompatibleClient(handler);
            var source = new GitHubIssueSource(http, new AuthenticationHeaderValue("Bearer", "synthetic-epoch"),
                TimeProvider.System, "synthetic", "fixture", "43");
            var backlog = new WorkSourceBacklog(storage, [new(registration, source)], TimeProvider.System)
            {
                RequireInvocationAuthority = true, CredentialEpoch = epoch.Current, HoldCredentialEpoch = epoch.HoldActiveEpoch
            };
            await backlog.InitializeAsync(token);
            handler.Proceed.SetResult();
            var result = await backlog.SyncAsync(key, admin, token);
            var outcome = allowed ? GovernanceOutcome.Resolved : GovernanceOutcome.Denied;
            if (handler.Writes != (allowed ? 3 : 0) || storage.Events.Count != 2 ||
                storage.Events[^1].Governance?.Outcome != outcome ||
                result.Status != (allowed ? SchedulingStatus.Applied : SchedulingStatus.Denied))
                throw new InvalidOperationException("Source send failed to preserve exact coordinated credential epoch custody.");
        }
    }
}
