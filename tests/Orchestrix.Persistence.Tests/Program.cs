using Orchestrix.Persistence.PostgreSql;
using static ConfigurationTests;

if (args is ["--stage-audit-evidence"])
{
    Console.WriteLine(StageAuditTests.Evidence().ToJsonString());
    return 0;
}

if (args.Length != 0)
    return await LivePersistenceVerification.RunAsync(args, Console.IsInputRedirected, Console.OpenStandardInput);

var tests = ConfigurationTests.Cases.Select(test => (test.Name, Run: (Func<Task>)(() =>
{
    test.Run();
    return Task.CompletedTask;
}))).ToList();
tests.AddRange(
[
    (nameof(ConstructionValidatesBeforeBuilding), ConstructionValidatesBeforeBuilding),
    (nameof(ConstructionIsLazyEvenWithNonzeroMinimum), ConstructionIsLazyEvenWithNonzeroMinimum),
    (nameof(PreCancelledAcquisitionPreservesToken), PreCancelledAcquisitionPreservesToken),
    (nameof(DisposalIsIdempotentAndPoolsAreIndependentlyOwned), DisposalIsIdempotentAndPoolsAreIndependentlyOwned)
]);

tests.AddRange(MigrationCatalogTests.Cases.Select(test => (test.Name, Run: (Func<Task>)(() =>
{
    test.Run();
    return Task.CompletedTask;
}))));
tests.AddRange(MigrationRunnerTests.Cases);
tests.Add((nameof(StageAuditTests.GeneratedStageReplayKeepsItsParentRun), StageAuditTests.GeneratedStageReplayKeepsItsParentRun));
tests.Add((nameof(SecurityDecisionTests.ClassifiesReplaysAndKeepsUntrustedScopePrivate), SecurityDecisionTests.ClassifiesReplaysAndKeepsUntrustedScopePrivate));
tests.Add((nameof(SchedulingDiscoveryTests.IndependentlySummedHistoryMustBalance), SchedulingDiscoveryTests.IndependentlySummedHistoryMustBalance));
tests.Add((nameof(SchedulingDiscoveryTests.EmptyAndInvalidRequestsNeverOpenLedger), SchedulingDiscoveryTests.EmptyAndInvalidRequestsNeverOpenLedger));
tests.AddRange(MigratorCliTests.Cases);
tests.AddRange(PostgreSqlRepositoryTests.Cases);
tests.Add((nameof(OperationalEventTests.ProjectScopedParallelChanges), OperationalEventTests.ProjectScopedParallelChanges));
tests.Add((nameof(OperationalEventTests.ProjectReservationUnknownsAndCorrections), OperationalEventTests.ProjectReservationUnknownsAndCorrections));

var passed = 0;
foreach (var (name, run) in tests)
{
    try
    {
        await run();
        Console.WriteLine($"PERSISTENCE PASS {name}");
        passed++;
    }
    catch (Exception error)
    {
        // Avoid emitting driver or configuration details even if an assertion fails.
        Console.Error.WriteLine($"PERSISTENCE FAIL {name} ({error.GetType().Name})");
    }
}

Console.WriteLine($"{passed}/{tests.Count} persistence tests passed.");
return passed == tests.Count ? 0 : 1;

static Task ConstructionValidatesBeforeBuilding()
{
    var options = SyntheticEndpoint() with { Username = "orchestrator_app" };
    var error = ExpectArgument(() => new PostgreSqlConnectionSource(options, Password));
    Check(error.Message.Contains("connection purpose", StringComparison.Ordinal), "Expected purpose validation.");
    return Task.CompletedTask;
}

static async Task ConstructionIsLazyEvenWithNonzeroMinimum()
{
    var options = SyntheticEndpoint() with { MinPoolSize = 2 };
    options.Validate(Password);
    await using var source = new PostgreSqlConnectionSource(options, Password);
    Check(source.ToString() == typeof(PostgreSqlConnectionSource).FullName, "The pool text should contain only its type name.");
}

static async Task PreCancelledAcquisitionPreservesToken()
{
    await using var source = new PostgreSqlConnectionSource(SyntheticEndpoint(), Password);
    await ExpectCancellation(source);
}

static async Task DisposalIsIdempotentAndPoolsAreIndependentlyOwned()
{
    await using var first = new PostgreSqlConnectionSource(SyntheticEndpoint(), Password);
    await using var second = new PostgreSqlConnectionSource(SyntheticEndpoint(), Password);
    first.Dispose();
    await first.DisposeAsync();
    await ExpectDisposed(first);
    await ExpectCancellation(second);
    await second.DisposeAsync();
    second.Dispose();
    await ExpectDisposed(second);
}

static async Task ExpectCancellation(PostgreSqlConnectionSource source)
{
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    try
    {
        await using var connection = await source.OpenConnectionAsync(cancellation.Token);
    }
    catch (OperationCanceledException error) when (error.CancellationToken == cancellation.Token)
    {
        return;
    }

    throw new InvalidOperationException("Expected acquisition to preserve cancellation.");
}

static async Task ExpectDisposed(PostgreSqlConnectionSource source)
{
    // Even with a regression this attempt cannot use a real database or an uncancelled token.
    try
    {
        await using var connection = await source.OpenConnectionAsync(new CancellationToken(canceled: true));
    }
    catch (ObjectDisposedException)
    {
        return;
    }

    throw new InvalidOperationException("Expected the disposed source to reject acquisition.");
}

static PostgreSqlConnectionOptions SyntheticEndpoint() =>
    Create(PostgreSqlConnectionPurpose.TestRuntime) with { Host = "postgresql.example.invalid", Port = 1 };
