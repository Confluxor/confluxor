using System.Data;
using System.Diagnostics;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace Confluxor.Persistence.PostgreSql;

/// <summary>Connection identity for the opt-in sender. Its password is supplied separately.</summary>
public sealed record PostgreSqlSenderAuthorityOptions(string Host, int Port, string Database, string Username,
    string RootCertificateFile, string RootCertificateSha256, Guid AuthorityEpoch)
{
    public override string ToString() => nameof(PostgreSqlSenderAuthorityOptions);
}

/// <summary>Uses only the scoped PostgreSQL authority entry point and the original scheduler lock.</summary>
public sealed class PostgreSqlSenderDispatchAuthority : ISenderDispatchAuthority, IAsyncDisposable
{
    private readonly NpgsqlDataSource source;
    private readonly X509Certificate2 root;
    private readonly Guid authorityEpoch;

    /// <summary>Receives a scope-only reason for each refused launch: dispatch and a fixed code, never evidence.</summary>
    public Action<Guid, string>? Refused { get; init; }

    public PostgreSqlSenderDispatchAuthority(PostgreSqlSenderAuthorityOptions options, string password)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (Uri.CheckHostName(options.Host) == UriHostNameType.Unknown || options.Port is < 1 or > 65535 ||
            !ValidName(options.Database) || !ValidName(options.Username) || options.AuthorityEpoch == Guid.Empty ||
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

        authorityEpoch = options.AuthorityEpoch;
        try
        {
            var settings = new NpgsqlConnectionStringBuilder
            {
                Host = options.Host, Port = options.Port, Database = options.Database, Username = options.Username,
                ApplicationName = "ConfluxorSubscriptionSender", SslMode = SslMode.VerifyFull,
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

    public async Task<Task<T>?> BeginAsync<T>(ProviderDispatchBinding binding, string task,
        SubscriptionInputDispatchCheck check, DateTimeOffset deadline, Func<CancellationToken, Task<T>> begin,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(begin);
        if (check.Deployment == Guid.Empty || check.CommittedDispatch != binding || check.Provider != binding.Provider ||
            binding.Funding != Confluxor.Core.ExecutionFunding.Subscription || binding.FundingAuthority is not null ||
            check.PersonalBuild && !binding.PersonalProviderManagedSubscription ||
            check.PromptSha256 is not { Length: 64 } || !check.PromptSha256.All(char.IsAsciiHexDigit) ||
            !check.AllowedBy(check.Baseline) || string.IsNullOrWhiteSpace(task))
            return Refuse("binding-shape");

        using var launch = CancellationTokenSource.CreateLinkedTokenSource(token);
        launch.CancelAfter(TimeSpan.FromSeconds(2));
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
                FROM orchestration.read_subscription_sender_dispatch($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14)
                """, connection, transaction);
            command.Parameters.AddRange(new NpgsqlParameter[]
            {
                Parameter(NpgsqlDbType.Uuid, check.Deployment), Parameter(NpgsqlDbType.Uuid, binding.Workspace),
                Parameter(NpgsqlDbType.Text, binding.Provider), Parameter(NpgsqlDbType.Text, binding.Qualification),
                Parameter(NpgsqlDbType.Uuid, authorityEpoch), Parameter(NpgsqlDbType.Uuid, binding.Job),
                Parameter(NpgsqlDbType.Bigint, binding.LeaseEpoch), Parameter(NpgsqlDbType.Uuid, binding.Dispatch),
                Parameter(NpgsqlDbType.Uuid, binding.Principal), Parameter(NpgsqlDbType.Text, binding.Model),
                Parameter(NpgsqlDbType.Text, task), Parameter(NpgsqlDbType.Text, binding.WorkRevision),
                Parameter(NpgsqlDbType.Text, binding.ReservationDigest), Parameter(NpgsqlDbType.TimestampTz, deadline.ToUniversalTime())
            });
            SenderAuthorityEvidence? wire;
            DateTimeOffset databaseNow;
            await using (var reader = await command.ExecuteReaderAsync(launch.Token))
            {
                if (!await reader.ReadAsync(launch.Token))
                    return Refuse("database-authority");
                databaseNow = reader.GetFieldValue<DateTimeOffset>(0);
                var json = reader.GetString(1);
                wire = json.Length <= 262144 ? JsonSerializer.Deserialize(json, SenderAuthorityJsonContext.Default.SenderAuthorityEvidence) : null;
                if (await reader.ReadAsync(launch.Token))
                    return Refuse("database-authority-ambiguous");
            }

            var latestPossible = databaseNow + Stopwatch.GetElapsedTime(sampledAt);
            var sealedBudget = wire?.Authority?.Latest.Inputs.ContextReceipt?.SubscriptionBudget;
            var executionSeconds = Confluxor.Core.PersonalBuildLimits.Compatibility.ExecutionSeconds;
            if (check.PersonalBuild && sealedBudget is not null)
            {
                if (!binding.PersonalProviderManagedSubscription ||
                    sealedBudget is not { ExecutionSeconds: > 0 and <= Confluxor.Core.PersonalBuildTechnicalBounds.TransportSeconds })
                    return Refuse("sealed-budget");
                executionSeconds = sealedBudget.ExecutionSeconds;
            }
            if (deadline <= latestPossible || deadline - databaseNow > TimeSpan.FromSeconds(executionSeconds))
                return Refuse("deadline");
            if (wire?.Authority is not { } evidence || evidence.Latest.ProviderDispatch != binding)
                return Refuse("dispatch-binding");
            if (wire.VerifiedAuthorRecovery != evidence.ParentCheckpoint?.Inputs.EngineeringIntent?.AuthorRecovery)
                return Refuse("author-recovery");
            if (evidence.Latest.Inputs.ContextReceipt?.PromptSha256 != check.PromptSha256)
                return Refuse("prompt-digest");
            if (evidence.Job is not { Lease: { } lease } || evidence.Job.Work.Id != binding.Job ||
                evidence.Job.Work.TaskId != task || lease.Epoch != binding.LeaseEpoch)
                return Refuse("job-lease");
            if (!SchedulingTransaction.MayBeginProviderHandoff(evidence, lease, binding.Dispatch, latestPossible))
                return Refuse("provider-handoff");
            if (!ImportedAuthorityCurrent(evidence.Registered.Inputs.EngineeringIntent?.Intent, evidence, latestPossible))
                return Refuse("registered-source-authority");
            if (!ImportedAuthorityCurrent(evidence.ParentCheckpoint?.Inputs.EngineeringIntent?.Intent, evidence, latestPossible))
                return Refuse("parent-source-authority");
            var limits = wire.DeploymentCeiling is { } ceiling ? check.Baseline.Tighten(ceiling) : check.Baseline;
            if (!check.AllowsHandoff(evidence.ProviderPolicy?.EffectiveSubscriptionInputLimits(check.Provider, limits) ?? limits,
                    evidence.Latest.Inputs.ContextReceipt))
                return Refuse("input-limits");

            launch.Token.ThrowIfCancellationRequested();
            var pending = begin(launch.Token);
            await transaction.RollbackAsync(launch.Token);
            return pending;
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or JsonException)
        {
            throw new PostgreSqlPersistenceException("sender-dispatch-authority", error, commitMayHaveSucceeded: false);
        }

        Task<T>? Refuse(string reason)
        {
            Refused?.Invoke(binding.Dispatch, reason);
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        root.Dispose();
    }

    internal static bool ImportedAuthorityCurrent(EngineeringRunIntent? intent, DispatchAuthorityEvidence evidence,
        DateTimeOffset now)
    {
        if (intent is not { Imported: true })
            return true;
        if (intent.Policy.WorkSource is not { } sourceKey || evidence.TaskSource is not { } source ||
            source.Registration.Key != sourceKey)
            return false;
        var authority = SchedulingTransaction.ResolveBacklogAuthority(intent.Workspace, intent.Task, intent.Principal,
            source, evidence.Members, now, intent);
        return authority?.Scope.Revision == intent.TaskRevision && authority.MayAnswer(authority.Scope, intent.Principal);
    }

    private static bool ValidName(string? name) => name is { Length: >= 1 and <= 63 } &&
        char.IsAsciiLetterLower(name[0]) && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    private static NpgsqlParameter Parameter(NpgsqlDbType type, object value) => new() { NpgsqlDbType = type, Value = value };
}

internal sealed record SenderAuthorityEvidence(DispatchAuthorityEvidence Authority,
    Confluxor.Core.SubscriptionInputLimits? DeploymentCeiling, AcceptedAuthorRecovery? VerifiedAuthorRecovery = null);

[JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(SenderAuthorityEvidence))]
internal sealed partial class SenderAuthorityJsonContext : JsonSerializerContext;
