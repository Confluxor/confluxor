using Npgsql;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using System.Security.Authentication;

if (args is not [var action,var name,var portText,var root] || !int.TryParse(portText,out var port) ||
    port is < 1024 or > 65535 || !Path.IsPathFullyQualified(root) || !Console.IsInputRedirected ||
    action is not ("migrate" or "checkout" or "hold" or "owned" or "standby" or "handshake") || name is not ("legacy" or "portable")) return 2;
var password = Console.ReadLine();
if (password is not {Length:64}) return 2;
var lineage = name == "legacy" ? PostgreSqlMigrationLineage.Legacy : PostgreSqlMigrationLineage.PortableV1;
var identity = name == "legacy" ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
var purpose = action == "migrate" ? PostgreSqlConnectionPurpose.TestMigration : PostgreSqlConnectionPurpose.TestRuntime;
var options = new PostgreSqlConnectionOptions(purpose, PostgreSqlTlsMode.VerifyFull, identity, lineage)
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
    Username = action == "migrate" ? identity.Test.Migrator : identity.Test.Runtime,
    RootCertificateFile = root, TransportPolicy = PostgreSqlTransportPolicy.Tls13,
    ApplicationName = action is "owned" or "standby" or "handshake" ? "Orchestrix fixture trust " + action : "Orchestrix fixture SQL"
};
try
{
    if (action is "owned" or "standby" or "handshake") return await EnrolledCheckout.Run(action,options,password);
    await using var source = new PostgreSqlConnectionSource(options,password);
    if (action == "migrate")
    {
        var catalog = MigrationCatalog.LoadEmbedded(lineage);
        var applied = await new MigrationRunner(catalog).RunAsync(source,new(MigrationAction.Apply,AllowMigration:true));
        return applied.Error == MigrationError.None ? 0 : 3;
    }
    await using var connection = await source.OpenConnectionAsync();
    await using var check = new NpgsqlCommand("""
        SELECT current_user::text=$1 AND session_user=current_user AND current_database()::text=$2
            AND EXISTS(SELECT FROM pg_stat_ssl WHERE pid=pg_backend_pid() AND ssl AND version='TLSv1.3')
        """,connection);
    check.Parameters.Add(new NpgsqlParameter<string>{TypedValue=identity.Test.Runtime});
    check.Parameters.Add(new NpgsqlParameter<string>{TypedValue=identity.Test.Database});
    if (await check.ExecuteScalarAsync() is not true) return 3;
    if (action == "hold")
    {
        await using var identityCheck = new NpgsqlCommand("SELECT pg_backend_pid()", connection);
        Console.WriteLine(await identityCheck.ExecuteScalarAsync());
        Console.Out.Flush();
        if (Console.ReadLine() != "verify closed") return 2;
        try
        {
            await identityCheck.ExecuteScalarAsync();
            return 3;
        }
        catch (PostgresException error) when (error.SqlState == "57P01") { return 0; }
        catch (NpgsqlException error) when (error.InnerException is IOException) { return 0; }
    }
    return 0;
}
catch(PostgresException e) when(e.SqlState=="28P01"){return 4;}
catch(PostgresException e) when(e.SqlState=="28000"){return 6;}
catch(NpgsqlException e) when(e.GetBaseException() is AuthenticationException || e.InnerException is AuthenticationException){return 5;}
