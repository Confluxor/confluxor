using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using Orchestrix.Worker.Management;

internal static class ExceptionLifecycleChecks
{
    internal static async Task RunAsync(string phase, string lineage, string port, string registryPath)
    {
        if (!int.TryParse(port, out int assignedPort) || lineage is not ("legacy" or "portable"))
            throw new InvalidOperationException("An exact disposable database profile is required.");
        var password = Console.ReadLine() ?? throw new InvalidOperationException("Fixture input is unavailable.");
        bool legacy = lineage == "legacy";
        var identity = legacy ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
        bool migrate = phase == "migrate";
        await using var source = new PostgreSqlConnectionSource(new(
            migrate ? PostgreSqlConnectionPurpose.TestMigration : PostgreSqlConnectionPurpose.TestRuntime,
            PostgreSqlTlsMode.DisableOnLoopback, identity,
            legacy ? PostgreSqlMigrationLineage.Legacy : PostgreSqlMigrationLineage.PortableV1)
        {
            Host = "127.0.0.1", Port = assignedPort, Database = identity.Test.Database,
            Username = migrate ? identity.Test.Migrator : identity.Test.Runtime
        }, password);
        if (migrate)
        {
            var catalog = MigrationCatalog.LoadEmbedded(legacy ? PostgreSqlMigrationLineage.Legacy : PostgreSqlMigrationLineage.PortableV1);
            var result = await new MigrationRunner(catalog).RunAsync(source, new(MigrationAction.Apply, AllowMigration: true));
            if (result.Error != MigrationError.None)
                throw new InvalidOperationException($"Exception fixture migration failed: {result.Error}, id {result.FailedMigrationId}.");
            var expected = Enumerable.Range(legacy ? 1 : 1001, 35).Select(id => (long)id);
            if (!result.Committed.Select(entry => entry.Id).SequenceEqual(expected))
                throw new InvalidOperationException("Exception fixture did not apply the complete expected migration lineage.");
            return;
        }

        var store = new PostgreSqlOrchestrationPersistence(source);
        var owner = new ApiActor(Guid.NewGuid(), ApiIdentityKind.User);
        var workspace = Guid.NewGuid();
        var target = new ExceptionResource(ExceptionResourceKind.Task, Guid.NewGuid(), "fixture-v1");
        var effect = new SyntheticOperation(owner, workspace, target);
        var policy = new EligibleOperation(effect.Rule, 1, effect.Operation, target.Kind, ExceptionExposure.Internal,
            0, 1, "Only a disposable fixture counter can change.", 120, ExceptionRestoration.ExpiryOrOwnerWithdrawal);
        var registry = new ExceptionEligibility(1, 1, [policy]);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(registry, OperationExceptionJson.Default.ExceptionEligibility);
        await File.WriteAllBytesAsync(registryPath, bytes);
        var gate = new OperationExceptions(new(registryPath, Convert.ToHexStringLower(SHA256.HashData(bytes)), [effect]),
            store, TimeProvider.System);
        var preview = new ExceptionOperationRequest("preview", workspace, Guid.NewGuid(), Guid.Empty, effect.Operation,
            [target], ExceptionExposure.Internal, 0, "Disposable proof.", DateTimeOffset.UtcNow.AddSeconds(90), null);
        Task<ExceptionOperationDecision?> Decide(ExceptionOperationRequest request, Func<bool>? current = null) =>
            gate.DecideAsync(effect.Rule, owner, current ?? (() => true), request, default);

        if (phase == "journal-refusal")
        {
            try
            {
                await Decide(preview);
                Check(false);
            }
            catch (PostgreSqlPersistenceException) { Check(effect.Count == 0); }
            Console.WriteLine("PASS synthetic exception journal refusal");
            return;
        }

        Check(await Decide(preview, () => false) is null && effect.Count == 0);
        Check(await Decide(preview with { Workspace = Guid.NewGuid(), Request = Guid.NewGuid() }) is null);
        var approved = await Decide(preview);
        Check(approved is { Allowed: true, Acknowledgement: not null });
        var activate = preview with { Action = "activate", Request = approved!.Grant, Grant = approved.Grant,
            Acknowledgement = approved.Acknowledgement };
        var active = await Decide(activate);
        Check(active is { Allowed: true });
        Check((await Decide(activate))?.Allowed == false);

        var use = activate with { Action = "use", Request = Guid.NewGuid(), Grant = active!.Grant };
        var invoke = Decide(use);
        await effect.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
        var restore = Decide(activate with { Action = "restore", Grant = active.Grant, Request = active.Grant });
        try
        {
            await Task.WhenAny(restore, Task.Delay(TimeSpan.FromMilliseconds(100)));
            Check(!restore.IsCompleted);
        }
        finally { effect.Release.TrySetResult(); }
        Check((await invoke)?.Allowed == true);
        Check((await restore)?.Allowed == true);
        Check(effect.Count == 1 && (await Decide(use))?.Allowed == false);
        Check((await Decide(use with { Action = "observe" })) is { Observation: ExceptionEffectObservation.Applied });
        Check(effect.Count == 1);
        await File.WriteAllBytesAsync(registryPath, JsonSerializer.SerializeToUtf8Bytes(registry with { Epoch = 2 },
            OperationExceptionJson.Default.ExceptionEligibility));
        Check(await Decide(use with { Action = "observe" }) is null && effect.Count == 1);
        Console.WriteLine("PASS synthetic exception authority, restoration, replay and observation");
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Synthetic exception invariant failed.");
    }

    private sealed class SyntheticOperation(ApiActor owner, Guid workspace, ExceptionResource resource) : IExceptionOperation
    {
        internal int Count;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Rule => "synthetic-exception";
        public string Operation => "increment-fixture";
        public string Scope => "synthetic:operate";
        public Task<bool> HasOrdinaryAuthorityAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token) =>
            Task.FromResult(actor == owner && request.Workspace == workspace && request.Resources.SequenceEqual([resource]));
        public async Task InvokeAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(token);
            Interlocked.Increment(ref Count);
        }
        public Task<bool> MayDiscloseAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token) =>
            HasOrdinaryAuthorityAsync(actor, request, token);
        public Task<ExceptionEffectObservation> ObserveAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token) =>
            Task.FromResult(Volatile.Read(ref Count) == 1 ? ExceptionEffectObservation.Applied : ExceptionEffectObservation.Absent);
    }
}
