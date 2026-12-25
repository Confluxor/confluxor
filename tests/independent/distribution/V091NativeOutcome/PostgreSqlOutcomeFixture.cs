using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

sealed class PostgreSqlOutcomeFixture(Func<PostgreSqlConnectionPurpose, PostgreSqlConnectionSource> connect) : IAsyncDisposable
{
    private PostgreSqlConnectionSource runtime = connect(PostgreSqlConnectionPurpose.TestRuntime);
    private PostgreSqlOrchestrationPersistence Store => new(runtime);

    public static async Task<PostgreSqlOutcomeFixture> OpenAsync(string[] args)
    {
        if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) || port <= 0 ||
            !Path.IsPathFullyQualified(ca) || !OperatingSystem.IsMacOS())
            throw new ArgumentException("Supply the disposable macOS PostgreSQL 17 fixture port and exact TLS certificate.");
        string password = Console.ReadLine() ?? throw new InvalidDataException("Fixture credential must be provided on stdin.");
        AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
        var identity = PostgreSqlDeploymentIdentity.Orchestrix;
        PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new(purpose,
            PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
        {
            Host = "127.0.0.1", Port = port, Database = identity.Test.Database, RootCertificateFile = ca,
            Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime
        }, password);
        await using var migration = Connect(PostgreSqlConnectionPurpose.TestMigration);
        var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
            .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
        // The exact portable inventory: 1054-1055 (Build lifecycle), 1056 (sender refusal reasons), 1057 (900 s sender window)
        // 1058 (input-limit Build reason), 1059 (Build revision rounds), 1060 (failed checks) and 1061 (candidate checks) followed 1053.
        if (result.Error != MigrationError.None || result.Committed.Length != 61)
            throw new InvalidOperationException("A fresh disposable database and the exact 61 portable migrations are required.");
        return new(Connect);
    }

    public async Task<ProviderDispatchBinding> DispatchAsync(ProviderDispatchBinding binding, ScheduledWork work,
        ScheduledStepInputs inputs, Guid administrator, CapacityDefinition[] original, DateTimeOffset now, bool retainsEngineeringOutput)
    {
        var store = Store;
        var scope = inputs.Authority.Scope;
        var spent = new ResourceKey(ResourceKind.MonetarySpend, "USD");
        var concurrent = new ResourceKey(ResourceKind.ConcurrentExecutions);
        await store.TransactAsync(tx =>
        {
            Applied(tx.BootstrapWorkspace(binding.Workspace, administrator));
            Applied(tx.ChangeMembership(binding.Workspace, administrator, binding.Principal, 0, MembershipChange.Invite));
            Applied(tx.ChangeMembership(binding.Workspace, binding.Principal, binding.Principal, 1, MembershipChange.Accept));
            Applied(tx.ChangeMemberCredit(binding.Workspace, administrator, binding.Principal,
                new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 0.5m, "Exact disposable recovery allowance")));
            foreach (var account in original)
                Applied(tx.Configure(account).Status);
            Applied(tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrent, 1)).Status);
            Applied(tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, binding.Provider, concurrent, 1)).Status);
            Applied(tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, spent, 0.5m)).Status);
            Applied(tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), binding.Workspace, spent, 0.5m)).Status);
            return true;
        });
        var definition = new StepInputDefinition(1, "fixture", "native", WorkflowMode.Analyze,
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
            [new("approved", "Confirmed synthetic fixture", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]);
        inputs = inputs with
        {
            Definition = definition,
            EngineeringPolicyDigest = new string('D', 64),
            Evidence = [new(scope, "approved", "yes", new(ContextOrigin.Repository, "fixture", now, work.WorkVersion))],
            UsageQuote = new("fixture-price-v1", now.AddMinutes(-1), now.AddMinutes(1), 0.5m, true)
        };
        var scheduler = new DurableScheduling(store);
        Applied((await scheduler.EnqueueWorkspaceAsync(work, inputs)).Status);
        var acquired = await scheduler.AcquireAsync(binding.Job, "fixture-worker", Guid.NewGuid(), TimeSpan.FromMinutes(1));
        Applied(acquired.Status);
        var licensed = new SchedulingMutation.GovernedDispatch(acquired.Job!, binding.Dispatch, inputs);
        // Supply fixture metadata to the same pre-effect production mutation as ScheduledExecution.
        typeof(SchedulingMutation.GovernedDispatch).GetProperty("Provider",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(licensed,
            binding with { ReservationDigest = "" });
        typeof(SchedulingMutation.GovernedDispatch).GetProperty("RetainsEngineeringOutput",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(licensed, retainsEngineeringOutput);
        Applied((await store.ApplyAsync(licensed, default)).Status);
        var exact = (await store.ReadCheckpointAsync(binding.Job, 1, default)).Current?.ProviderDispatch;
        return exact is { ReservationDigest.Length: 64 } && exact.Dispatch == binding.Dispatch ? exact :
            throw new InvalidOperationException("Production storage did not return the exact durable dispatch binding.");
    }

    public async Task<ScheduledJob> InterruptAsync(Guid job)
    {
        var result = await new DurableScheduling(Store).CancelAsync(job);
        Applied(result.Status);
        await runtime.DisposeAsync();
        return result.Job is { State: ScheduledState.ReconciliationRequired } pending ? pending :
            throw new InvalidOperationException("The interrupted attempt must retain its original holds.");
    }

    public PostgreSqlOrchestrationPersistence Restart()
    {
        runtime = connect(PostgreSqlConnectionPurpose.TestRuntime);
        return Store;
    }

    private static void Applied(SchedulingStatus status)
    {
        if (status != SchedulingStatus.Applied) throw new InvalidOperationException($"Fixture setup denied: {status}.");
    }

    public ValueTask DisposeAsync() => runtime.DisposeAsync();
}
