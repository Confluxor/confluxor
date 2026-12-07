using Npgsql;
using Orchestrix.Persistence.PostgreSql;

var mount = args is [_, _, _, "mounted", var directory] ? directory : null;
if (mount is not null) args = args[..4];
if (args is not [var portText, "localhost" or "127.0.0.1", var trust, var mode] ||
    !int.TryParse(portText, out var port) || port is < 1024 or > 65535) return 2;
string? password;
try { password = mount is null ? Console.ReadLine() : PostgreSqlMountedCredential.Read(mount, "test-runtime"); }
catch (InvalidOperationException) when (mount is not null) { return 6; }
if (password is null || password.Length != 64) return 2;
var identity = PostgreSqlDeploymentIdentity.Legacy;
var settings = new PostgreSqlConnectionOptions(PostgreSqlConnectionPurpose.TestRuntime, PostgreSqlTlsMode.VerifyFull)
{
    Database = identity.Test.Database, Username = identity.Test.Runtime, Host = args[1], Port = port,
    RootCertificateFile = trust, TransportPolicy = mode switch
    {
        "hybrid-required" => PostgreSqlTransportPolicy.HybridRequired,
        "tls13" => PostgreSqlTransportPolicy.Tls13,
        _ => PostgreSqlTransportPolicy.Compatible
    }
};
try
{
    await using var pool = new PostgreSqlConnectionSource(settings, password);
    await using var connection = await pool.OpenConnectionAsync();
    using var command = new NpgsqlCommand(
        "SELECT version FROM pg_stat_ssl WHERE pid = pg_backend_pid() AND ssl AND current_user = $1",
        connection);
    command.Parameters.AddWithValue(identity.Test.Runtime);
    var protocol = await command.ExecuteScalarAsync();
    if (protocol is not ("TLSv1.2" or "TLSv1.3") || mode == "tls13" && !Equals(protocol, "TLSv1.3")) return 2;
    Console.WriteLine(protocol);
    return 0;
}
catch (ArgumentException) when (mode == "hybrid-required") { return 3; }
catch (PostgresException e) when (e.SqlState == "28P01") { return 4; }
catch (NpgsqlException e) when (e.GetBaseException() is System.Security.Authentication.AuthenticationException ||
    e.InnerException is System.Security.Authentication.AuthenticationException) { return 5; }
