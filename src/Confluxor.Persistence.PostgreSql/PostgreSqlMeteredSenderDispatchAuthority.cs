using System.Data;
using System.Diagnostics;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace Confluxor.Persistence.PostgreSql;

/// <summary>Connection identity for the opt-in sender. Its password is supplied separately.</summary>
public sealed record PostgreSqlMeteredSenderAuthorityOptions(string Host, int Port, string Database, string Username,
    string RootCertificateFile, string RootCertificateSha256, Guid AuthorityEpoch, Guid Deployment, Guid Workspace, string Qualification, string FundingAuthority)
{
    public override string ToString() => nameof(PostgreSqlMeteredSenderAuthorityOptions);
}

/// <summary>Uses only the scoped PostgreSQL authority entry point and the original scheduler lock.</summary>
public sealed class PostgreSqlMeteredSenderDispatchAuthority : IAsyncDisposable
{
    private static readonly TimeSpan LaunchBudget = TimeSpan.FromSeconds(2);
    private readonly NpgsqlDataSource source;
    private readonly X509Certificate2 root;
    private readonly PostgreSqlMeteredSenderAuthorityOptions options;

    public PostgreSqlMeteredSenderDispatchAuthority(PostgreSqlMeteredSenderAuthorityOptions options, string password)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (Uri.CheckHostName(options.Host) == UriHostNameType.Unknown || options.Port is < 1 or > 65535 ||
            !ValidName(options.Database) || !ValidName(options.Username) || options.AuthorityEpoch == Guid.Empty ||
            options.Deployment == Guid.Empty || options.Workspace == Guid.Empty ||
            !IsDigest(options.Qualification) || !IsDigest(options.FundingAuthority) ||
            !Path.IsPathFullyQualified(options.RootCertificateFile) ||
            Path.GetFullPath(options.RootCertificateFile) != options.RootCertificateFile ||
            options.RootCertificateSha256 is not { Length: 64 } ||
            !options.RootCertificateSha256.All(char.IsAsciiHexDigit) || string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Invalid dedicated sender PostgreSQL identity or trust binding.");

        var certificate = new byte[16385];
        using (var input = new FileStream(options.RootCertificateFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var count = input.ReadAtLeast(certificate, certificate.Length, throwOnEndOfStream: false);
            if (count == 0 || count == certificate.Length ||
                !Convert.ToHexString(SHA256.HashData(certificate.AsSpan(0, count)))
                    .Equals(options.RootCertificateSha256, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Dedicated sender PostgreSQL root does not match its pin.");
            root = X509Certificate2.CreateFromPem(Encoding.UTF8.GetString(certificate, 0, count));
        }

        this.options = options;
        try
        {
            var settings = new NpgsqlConnectionStringBuilder
            {
                Host = options.Host, Port = options.Port, Database = options.Database, Username = options.Username,
                ApplicationName = "ConfluxorMeteredSender", SslMode = SslMode.VerifyFull,
                GssEncryptionMode = GssEncryptionMode.Disable, RequireAuth = "ScramSHA256",
                PersistSecurityInfo = false, IncludeErrorDetail = false, LogParameters = false,
                Pooling = false, Enlist = false, Timeout = 2, CommandTimeout = 2, SearchPath = "pg_catalog, pg_temp"
            };
            source = new NpgsqlDataSourceBuilder(settings.ConnectionString)
                .UseLoggerFactory(NullLoggerFactory.Instance)
                .UseRootCertificates(new X509Certificate2Collection(root))
                .UseSslClientAuthenticationOptionsCallback(ssl => ssl.EnabledSslProtocols = SslProtocols.Tls13)
                .UsePasswordProvider(_ => password, (_, _) => ValueTask.FromResult(password))
                .Build();
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    /// <summary>Starts one effect stage under the scheduler lock. The callback token bounds the
    /// synchronous launch prefix. The caller owns cancellation of the subsequent asynchronous effect.</summary>
    public async Task<Task<T>?> BeginAsync<T>(ProviderDispatchBinding binding, string task, string promptSha256,
        decimal maximumUsd, string priceVersion, DateTimeOffset deadline, Func<CancellationToken, Task<T>> begin,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(begin);
        if (binding.Workspace != options.Workspace || binding.Funding != ExecutionFunding.MeteredMonetary ||
            binding.Qualification != options.Qualification || binding.FundingAuthority != options.FundingAuthority ||
            binding.LeaseEpoch <= 0 || !IsDigest(binding.ReservationDigest) || !IsDigest(promptSha256) ||
            maximumUsd <= 0 || maximumUsd > 1_000_000_000_000m || decimal.Round(maximumUsd, 6) != maximumUsd ||
            string.IsNullOrWhiteSpace(task) || priceVersion is not { Length: >= 1 and <= 128 })
            return null;

        var launchStartedAt = Stopwatch.GetTimestamp();
        using var launch = CancellationTokenSource.CreateLinkedTokenSource(token);
        launch.CancelAfter(LaunchBudget);
        try
        {
            await using var connection = await source.OpenConnectionAsync(launch.Token);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, launch.Token);
            await using (var budget = new NpgsqlCommand("""
                SET LOCAL lock_timeout = '2s';
                SET LOCAL statement_timeout = '2s';
                SET LOCAL idle_in_transaction_session_timeout = '5s';
                """, connection, transaction))
                await budget.ExecuteNonQueryAsync(launch.Token);

            var sampledAt = Stopwatch.GetTimestamp();
            await using var command = new NpgsqlCommand("""
                SELECT database_now, evidence::text
                FROM orchestration.read_metered_sender_dispatch($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17)
                """, connection, transaction);
            command.Parameters.AddRange(new NpgsqlParameter[]
            {
                Parameter(NpgsqlDbType.Uuid, options.Deployment), Parameter(NpgsqlDbType.Uuid, binding.Workspace),
                Parameter(NpgsqlDbType.Text, binding.Provider), Parameter(NpgsqlDbType.Text, binding.Qualification),
                Parameter(NpgsqlDbType.Uuid, options.AuthorityEpoch), Parameter(NpgsqlDbType.Uuid, binding.Job),
                Parameter(NpgsqlDbType.Bigint, binding.LeaseEpoch), Parameter(NpgsqlDbType.Uuid, binding.Dispatch),
                Parameter(NpgsqlDbType.Uuid, binding.Principal), Parameter(NpgsqlDbType.Text, binding.Model),
                Parameter(NpgsqlDbType.Text, task), Parameter(NpgsqlDbType.Text, binding.WorkRevision),
                Parameter(NpgsqlDbType.Text, binding.ReservationDigest), Parameter(NpgsqlDbType.Text, options.FundingAuthority),
                Parameter(NpgsqlDbType.Numeric, maximumUsd), Parameter(NpgsqlDbType.Text, priceVersion),
                Parameter(NpgsqlDbType.TimestampTz, deadline.ToUniversalTime())
            });
            MeteredSenderAuthorityEvidence? wire;
            DateTimeOffset databaseNow;
            await using (var reader = await command.ExecuteReaderAsync(launch.Token))
            {
                if (!await reader.ReadAsync(launch.Token))
                    return null;
                databaseNow = reader.GetFieldValue<DateTimeOffset>(0);
                var json = reader.GetString(1);
                wire = json.Length <= 262144 ? JsonSerializer.Deserialize(json, MeteredSenderAuthorityJsonContext.Default.MeteredSenderAuthorityEvidence) : null;
                if (await reader.ReadAsync(launch.Token))
                    return null;
            }

            var latestPossible = databaseNow + Stopwatch.GetElapsedTime(sampledAt);
            if (deadline <= latestPossible || deadline - databaseNow > TimeSpan.FromSeconds(30) ||
                wire?.Authority is not { } evidence || evidence.Latest.ProviderDispatch != binding ||
                evidence.Latest.Inputs.ContextReceipt?.PromptSha256 != promptSha256 ||
                evidence.Job is not { Lease: { } lease } || evidence.Job.Work.Id != binding.Job ||
                evidence.Job.Work.TaskId != task || lease.Epoch != binding.LeaseEpoch ||
                !SchedulingTransaction.MayBeginProviderHandoff(evidence, lease, binding.Dispatch, latestPossible) ||
                evidence.Registered.Inputs.UsageQuote is not { Enforceable: true } quote ||
                quote.MaximumUsd != maximumUsd || quote.PriceVersion != priceVersion || quote.ExpiresAt < deadline ||
                !PostgreSqlSenderDispatchAuthority.ImportedAuthorityCurrent(
                    evidence.Registered.Inputs.EngineeringIntent?.Intent, evidence, latestPossible) ||
                !PostgreSqlSenderDispatchAuthority.ImportedAuthorityCurrent(
                    evidence.ParentCheckpoint?.Inputs.EngineeringIntent?.Intent, evidence, latestPossible))
                return null;
            var launchRemaining = LaunchBudget - Stopwatch.GetElapsedTime(launchStartedAt);
            var deadlineRemaining = deadline - (databaseNow + Stopwatch.GetElapsedTime(sampledAt));
            var remaining = launchRemaining < deadlineRemaining ? launchRemaining : deadlineRemaining;
            if (remaining <= TimeSpan.Zero)
                return null;
            launch.Token.ThrowIfCancellationRequested();
            launch.CancelAfter(remaining);
            var pending = begin(launch.Token);
            await transaction.RollbackAsync(launch.Token);
            return pending;
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or JsonException)
        {
            throw new PostgreSqlPersistenceException("metered-sender-dispatch-authority", error, commitMayHaveSucceeded: false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        root.Dispose();
    }

    private static bool IsDigest(string? digest) =>
        digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit);

    private static bool ValidName(string? name) => name is { Length: >= 1 and <= 63 } &&
        char.IsAsciiLetterLower(name[0]) && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    private static NpgsqlParameter Parameter(NpgsqlDbType type, object value) => new() { NpgsqlDbType = type, Value = value };
}

internal sealed record MeteredSenderAuthorityEvidence(DispatchAuthorityEvidence Authority);

[JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(MeteredSenderAuthorityEvidence))]
internal sealed partial class MeteredSenderAuthorityJsonContext : JsonSerializerContext;
