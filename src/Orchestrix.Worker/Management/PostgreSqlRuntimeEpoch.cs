using System.Security.Cryptography.X509Certificates;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static class PostgreSqlRuntimeEpoch
{
    internal static PostgreSqlConnectionSource Create(PostgreSqlConnectionOptions options, string password, CredentialEpochFence? epoch)
    {
        Func<IDisposable>? hold = null;
        if (epoch != null && (epoch.Selects("postgres-trust") || epoch.Selects("postgres-login")))
        {
            using var initial = epoch.HoldActiveEpoch();
            hold = () =>
            {
                try { return epoch.HoldActiveEpoch(); }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException)
                { throw new InvalidOperationException("PostgreSQL runtime credential custody is unavailable."); }
            };
        }
        if (epoch?.Selects("postgres-trust") != true)
            return new(options, password, epoch is null ? null : epoch.Current, null, hold);
        if (options.TlsMode != PostgreSqlTlsMode.VerifyFull || options.RootCertificateFile is not { } rootFile)
            throw new InvalidOperationException("A PostgreSQL trust epoch requires its approved VerifyFull root bundle.");
        var roots = new X509Certificate2Collection();
        try
        {
            using var approved = epoch.OpenApprovedPublicArtifact("postgres-trust", rootFile, 256 * 1024);
            using var pem = new StreamReader(approved, new System.Text.UTF8Encoding(false,true), detectEncodingFromByteOrderMarks:false);
            roots.ImportFromPem(pem.ReadToEnd());
            return new(options, password, epoch.Current, roots, hold);
        }
        catch
        {
            foreach (var root in roots) root.Dispose();
            throw;
        }
    }

    internal static CredentialEpochMonitor Monitor(CredentialEpochFence epoch, IHostApplicationLifetime lifetime,
        PostgreSqlConnectionSource? source) => new(epoch, lifetime, source is null ? null : source.WithdrawPool);
}
