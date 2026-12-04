#:property PublishAot=false
#:property PackAsTool=false
#:property PackageLicenseExpression=Apache-2.0
#:include DeploymentConfiguration.cs
#:include HostComposition.cs
#:include DatabaseCredentials.cs
#:include ../DatabaseMigrator/MigratorCli.cs
#:project ../../src/Orchestrix.Core/Orchestrix.Core.csproj
#:project ../../src/Orchestrix.Providers.Codex/Orchestrix.Providers.Codex.csproj
#:project ../../src/Orchestrix.Providers.OpenAICompatible/Orchestrix.Providers.OpenAICompatible.csproj
#:project ../../src/Orchestrix.Persistence.PostgreSql/Orchestrix.Persistence.PostgreSql.csproj

using EngineeringOrchestrator.DatabaseMigrator;
using Orchestrix.Host;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

using var interrupted = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    interrupted.Cancel();
};

if (args is ["check-test-runtime", var runtimeConfig])
{
    try
    {
        var configuration = DeploymentConfiguration.Load(runtimeConfig);
        if (configuration.Database?.Lineage != PostgreSqlMigrationLineage.PortableV1)
            throw new ConfigurationException("The portable test runtime requires the portableV1 lineage.");
        await using var host = HostComposition.Create(configuration);
        await using var source = await host.CreateDatabaseSourceAsync(PostgreSqlConnectionPurpose.TestRuntime, interrupted.Token);
        await using var connection = await source.OpenConnectionAsync(interrupted.Token);
        Console.WriteLine("Portable test runtime identity and privilege boundary verified.");
        return 0;
    }
    catch (ConfigurationException error)
    {
        Console.Error.WriteLine(error.Message);
        return 2;
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine(MigrationError.Cancelled);
        return 3;
    }
    catch (Exception)
    {
        Console.Error.WriteLine("Portable test runtime verification failed.");
        return 1;
    }
}

if (args is ["check-keychain", var keychainConfig, var purposeName])
{
    try
    {
        var database = DeploymentConfiguration.Load(keychainConfig).Database;
        var purpose = purposeName switch
        {
            "testRuntime" => PostgreSqlConnectionPurpose.TestRuntime,
            "testMigration" => PostgreSqlConnectionPurpose.TestMigration,
            "productionRuntime" => PostgreSqlConnectionPurpose.ProductionRuntime,
            "productionMigration" => PostgreSqlConnectionPurpose.ProductionMigration,
            _ => throw new ConfigurationException("An explicit Keychain database purpose is required.")
        };
        if (database is null || database.Credentials != CredentialBackend.LegacyKeychain)
            throw new ConfigurationException("The selected configuration does not use legacy Keychain credentials.");
        _ = await new LegacyKeychainCredentials(database.Connections).ReadAsync(purpose, interrupted.Token);
        Console.WriteLine("Keychain credential format verified.");
        return 0;
    }
    catch (ConfigurationException error)
    {
        Console.Error.WriteLine(error.Message);
        return 3;
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine("Credential check cancelled.");
        return 3;
    }
    catch (Exception)
    {
        Console.Error.WriteLine("Credential check failed.");
        return 3;
    }
}

if (args is not ["migrate", var migrationConfig, _, ..])
{
    Console.Error.WriteLine("Usage: DatabaseOperations migrate <configuration> <action> --environment <test|production> [apply approvals]");
    Console.Error.WriteLine("       DatabaseOperations check-test-runtime <configuration>");
    Console.Error.WriteLine("       DatabaseOperations check-keychain <configuration> <database-purpose>");
    return 2;
}

var invalid = MigratorCli.Parse(args[2..], out var migrationPurpose, out var request);
if (invalid != MigrationError.None)
{
    Console.Error.WriteLine(invalid);
    return 2;
}

try
{
    var configuration = DeploymentConfiguration.Load(migrationConfig);
    var database = configuration.Database ?? throw new ConfigurationException("Database configuration is required.");
    var catalog = MigrationCatalog.LoadEmbedded(database.Lineage);
    await using var host = HostComposition.Create(configuration);
    await using var source = await host.CreateDatabaseSourceAsync(migrationPurpose, interrupted.Token);
    var result = await new MigrationRunner(catalog).RunAsync(source, request!, interrupted.Token);
    return await MigratorCli.WriteResultAsync(result, Console.Out, Console.Error);
}
catch (ConfigurationException error)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}
catch (MigrationValidationException error)
{
    Console.Error.WriteLine(error.Error);
    return 2;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine(MigrationError.Cancelled);
    return 3;
}
catch (Exception)
{
    Console.Error.WriteLine(MigrationError.ExecutionFailure);
    return 1;
}
