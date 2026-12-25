using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

// Fixture provisions only synthetic prerequisites in an isolated loopback test database.
// The worker process owns every engineering transition following task import.
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
var port = int.Parse(args[1]);
var workspace = Guid.Parse(args[2]);
var owner = Guid.Parse(args[3]);
var admin = Guid.Parse(args[4]);
var key = new WorkSourceKey(workspace, Guid.Parse(args[5]), "team/release");
var password = Console.ReadLine() ?? throw new InvalidDataException();
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new PostgreSqlConnectionOptions(
    purpose, PostgreSqlTlsMode.DisableOnLoopback, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestRuntime ? identity.Test.Runtime : identity.Test.Migrator,
    ApplicationName = args[0] == "allocation-reserve" ? "V061FixtureAllocationReserve" : "EngineeringOrchestrator"
}, password);
if (args[0] == "initial")
{
    await using var migration = Connect(PostgreSqlConnectionPurpose.TestMigration);
    var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
        .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
    if (result.Error != MigrationError.None || !result.Committed.Select(row => row.Id).SequenceEqual(Enumerable.Range(1001, 61).Select(id => (long)id))) throw new Exception("Migration failed");
}
await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
var store = new PostgreSqlOrchestrationPersistence(connection);
if (args[0] == "v08-workspace" && args.Length == 6)
{
    Applied(await store.BootstrapDeclaredWorkspaceAsync(workspace, admin, CancellationToken.None));
    await store.TransactAsync(tx =>
    {
        Applied(tx.ChangeMembership(workspace, admin, owner, 0, MembershipChange.Invite));
        Applied(tx.ChangeMembership(workspace, owner, owner, 1, MembershipChange.Accept));
        Applied(tx.ChangeMemberCredit(workspace, admin, owner,
            new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 0, "Disposable isolated Build acceptance")));
        return true;
    });
    return;
}
if (args[0] == "v08-developer" && args.Length == 7)
{
    var developer = Guid.Parse(args[6]);
    await store.TransactAsync(tx =>
    {
        Applied(tx.ChangeMembership(workspace, admin, developer, 0, MembershipChange.Invite));
        Applied(tx.ChangeMembership(workspace, developer, developer, 1, MembershipChange.Accept));
        Applied(tx.ChangeMemberCredit(workspace, admin, developer,
            new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 0, "Disposable remote Build acceptance")));
        return true;
    });
    return;
}
if (args[0] == "allocation-prepare")
{
    await FundingAllocationFixture.PrepareAsync(store, owner, Guid.Parse(args[6]), Guid.Parse(args[7]), Guid.Parse(args[8]));
    return;
}
if (args[0] == "allocation-reserve")
{
    await FundingAllocationFixture.ReserveAsync(store, Guid.Parse(args[6]), args.Length == 8 && args[7] == "contend");
    return;
}
if (args[0] == "installation-evaluation")
{
    await InstalledEvaluationSource.RunAsync(store, workspace, owner, admin, args[6..]);
    return;
}
if (args[0] == "query-budget")
{
    foreach (var (rows, bytes) in new[] { (1, 16_777_216), (100_000, 1) })
    {
        try
        {
            await store.ReadOperationalSnapshotAsync(rows, bytes, default);
            throw new Exception("Over-budget snapshot returned data.");
        }
        catch (Confluxor.Core.Observability.OperationalQueryCapacityException) { }
    }
    if (!await store.HasOperationalGrantAsync(workspace, admin, true, default) ||
        await store.HasOperationalGrantAsync(workspace, owner, true, default) ||
        !await store.HasOperationalGrantAsync(workspace, owner, false, default))
        throw new Exception("Operational membership projection differs from seeded roles.");
    Console.WriteLine("Row and decoded-byte budgets rejected oversized queries; workspace grants matched.");
    return;
}
if (args[0] == "incident-delivery")
{
    await IncidentDeliveryChecks.RunAsync(store);
    return;
}
if (args[0] == "initial")
{
    var tasks = await store.TransactAsync(tx =>
    {
        Applied(tx.BootstrapWorkspace(workspace, admin));
        Applied(tx.ChangeMembership(workspace, admin, owner, 0, MembershipChange.Invite));
        Applied(tx.ChangeMembership(workspace, owner, owner, 1, MembershipChange.Accept));
        Applied(tx.ChangeMemberCredit(workspace, admin, owner, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 20, "Disposable acceptance")));
        foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
        foreach (var resource in new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens })
            Applied(tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Global ? null : "offline-rehearsal",
                new(resource), resource == ResourceKind.OutputTokens ? 1000000 : 10)).Status);
        tx.ConfigureWorkSources([new(key, """{"Kind":"synthetic","Cloud":null,"Site":null,"Owner":null,"Repository":null}""", TimeSpan.FromHours(1), [owner])]);
        var now = DateTimeOffset.UtcNow;
        Applied(tx.ApplyWorkSourcePage(key, admin, 0, new([new("1", "V02-1", "https://fixture.invalid/1", now, now,
            "v1", args[6], args[7], "open", ["synthetic-owner"]),
            new("2", "V028-2", "https://fixture.invalid/2", now, now, "v1", args[8], args[9], "open", ["synthetic-owner"])]), now, null));
        Applied(tx.SetSourceMapping(key, admin, "synthetic-owner", owner, tx.ReadWorkSource(key, admin)!.Version));
        return tx.ReadBacklog(workspace, owner, Guid.Empty, 10)!.Value.OrderBy(item => item.Issue!.Id).ToArray();
    });
    foreach (var item in tasks) Console.WriteLine(item.Id.ToString("D"));
}
else if (args[0] == "global-compute")
{
    // Final Build verification needs this account. It is mandatory for all work, so only journeys that need it add it.
    await store.TransactAsync(tx =>
    {
        Applied(tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null,
            new(ResourceKind.LocalComputeSlots), 4)).Status);
        return true;
    });
}
else if (args[0] == "routes")
{
    var revision = await store.TransactAsync(tx =>
    {
        foreach (string provider in new[] { "fixture-subscription", "fixture-metered", "fixture-local" })
        foreach (var kind in new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens, ResourceKind.LocalComputeSlots })
            Applied(tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, provider, new(kind),
                kind == ResourceKind.OutputTokens ? 1000000 : 4)).Status);
        foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
            Applied(tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? "fixture-metered" : null,
                new(ResourceKind.MonetarySpend, "USD"), 10)).Status);
        return tx.ResolveBacklogAuthority(workspace, Guid.Parse(args[6]), owner)!.Scope.Revision;
    });
    Console.WriteLine(revision);
}
else
{
    var run = Guid.Parse(args[6]);
    var state = await store.ReadAsync();
    var job = state.Jobs.Single(j => j.Work.Id == run);
    var settlements = state.Settlements.Where(s => s.Evidence.JobId == run).ToList();
    var children = state.Jobs.Where(j => j.Work.WorkReference.StartsWith($"v02-stage:{run:N}:", StringComparison.Ordinal)).ToArray();
    var ids = children.Select(j => j.Work.Id).Append(run).ToHashSet();
    var reservations = state.Reservations.Where(r => ids.Contains(r.JobId)).ToArray();
    var workload = children.Length > 0 ? children : [job];
    if (job.State == ScheduledState.Completed)
    {
        if (reservations.Length == 0 || reservations.Any(r => r.Held != 0 || r.Actual is null) ||
            workload.Any(j => j.State != ScheduledState.Completed || j.DispatchId is null ||
                state.Settlements.Count(s => s.Evidence.JobId == j.Work.Id && s.Evidence.TerminalConfirmed &&
                    s.Evidence.Observations.Any(o => o.Resource.Kind == ResourceKind.OutputTokens && o.Amount > 0)) != 1) ||
            workload.Select(j => j.DispatchId).Distinct().Count() != workload.Length)
            throw new Exception("Missing unique, settled nonzero execution evidence");
    }
    else if (job.State is ScheduledState.AwaitingClarification or ScheduledState.Cancelled &&
        (children.Length != 0 || job.DispatchId is not null || reservations.Any(r => r.Held != 0)))
        throw new Exception("Paused or cancelled before execution has unexpected effects");
    Console.WriteLine($"failedVerification={settlements.Count(s => s.Evidence.EvidenceReference.StartsWith("v02-verification-failed:", StringComparison.Ordinal))}");
    Console.WriteLine($"dispatches={workload.Count(j => j.DispatchId is not null)}");
    Console.WriteLine($"state={job.State} settlements={settlements.Count} terminal={settlements.Count(s => s.Evidence.TerminalConfirmed)}");
}
static void Applied(SchedulingStatus status)
{
    if (status != SchedulingStatus.Applied) throw new InvalidOperationException($"Fixture prerequisite failed: {status}");
}
