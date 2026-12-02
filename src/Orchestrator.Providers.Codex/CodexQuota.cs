using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orchestrator.Core;

namespace Orchestrator.Providers.Codex;

internal sealed class CodexQuota : IQuotaDiscovery, IDisposable
{
    // The account-wide bucket is identified as "codex" in the multi-bucket protocol.
    private const string DefaultLimitId = "codex";
    private static readonly Regex BalanceFormat = new(@"\A[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)\z", RegexOptions.NonBacktracking);
    private readonly ICodexRpc rpc;
    private QuotaSnapshot? latest;

    internal CodexQuota(ICodexRpc rpc)
    {
        this.rpc = rpc;
        rpc.NotificationReceived += OnNotification;
    }

    internal QuotaSnapshot? Latest
    {
        get
        {
            var snapshot = Volatile.Read(ref latest);
            return snapshot?.Observation is { } observation
                ? snapshot with { Observation = observation with { FromCache = true } }
                : snapshot;
        }
    }

    public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken cancellationToken = default) =>
        rpc.RequestAsync("account/rateLimits/read", null, (value, receivedAt) =>
        {
            var snapshot = ParseSnapshot(value) with
            {
                ObservedAt = receivedAt,
                Observation = new(QuotaObservationSource.ExplicitRead, receivedAt)
            };
            Volatile.Write(ref latest, snapshot);
            return snapshot;
        }, cancellationToken);

    private void OnNotification(string method, JsonElement parameters, DateTimeOffset receivedAt)
    {
        if (method == "account/updated")
        {
            Volatile.Write(ref latest, null);
            return;
        }

        if (method != "account/rateLimits/updated")
            return;

        var update = ParseBucket(CodexJson.Required(parameters, "rateLimits", JsonValueKind.Object));
        var current = Volatile.Read(ref latest) ?? new QuotaSnapshot(null, new(), EmptyBuckets(), null);
        var primary = current.RateLimits;
        var bucketId = update.LimitId ?? primary.LimitId ?? DefaultLimitId;
        var isPrimary = bucketId == (primary.LimitId ?? DefaultLimitId);
        var buckets = new Dictionary<string, RateLimitBucket>(current.RateLimitsByLimitId, StringComparer.Ordinal);

        if (isPrimary)
            primary = Merge(primary, update);
        if (buckets.TryGetValue(bucketId, out var previous))
            buckets[bucketId] = Merge(previous, update);
        else if (update.LimitId is not null)
            buckets[bucketId] = isPrimary ? primary : update;

        Volatile.Write(ref latest, current with
        {
            // Notifications omit ordinary-usage and reset-credit evidence. Keep the oldest
            // receipt for a mixed snapshot, and leave notification-only snapshots undated.
            ObservedAt = current.ObservedAt is { } oldest && receivedAt < oldest ? receivedAt : current.ObservedAt,
            Observation = new(QuotaObservationSource.ProviderNotification, receivedAt),
            RateLimits = primary,
            RateLimitsByLimitId = new ReadOnlyDictionary<string, RateLimitBucket>(buckets)
        });
    }

    private static QuotaSnapshot ParseSnapshot(JsonElement value)
    {
        var limits = CodexJson.Required(value, "rateLimits", JsonValueKind.Object);
        var byId = CodexJson.Optional(value, "rateLimitsByLimitId", JsonValueKind.Object);
        var resetCredits = CodexJson.Optional(value, "rateLimitResetCredits", JsonValueKind.Object);
        return new(
            CodexJson.Boolean(value, "ordinaryUsageAllowed"),
            ParseBucket(limits),
            byId is { } buckets ? ParseBuckets(buckets) : EmptyBuckets(),
            resetCredits is { } reset ? ParseResetCredits(reset) : null);
    }

    private static IReadOnlyDictionary<string, RateLimitBucket> EmptyBuckets() =>
        new ReadOnlyDictionary<string, RateLimitBucket>(new Dictionary<string, RateLimitBucket>(StringComparer.Ordinal));

    private static IReadOnlyDictionary<string, RateLimitBucket> ParseBuckets(JsonElement value)
    {
        var buckets = new Dictionary<string, RateLimitBucket>(StringComparer.Ordinal);
        foreach (var entry in value.EnumerateObject())
        {
            if (!buckets.TryAdd(entry.Name, ParseBucket(entry.Value)))
                throw CodexJson.Invalid("rateLimitsByLimitId");
        }
        return new ReadOnlyDictionary<string, RateLimitBucket>(buckets);
    }

    private static RateLimitBucket ParseBucket(JsonElement value) => new(
        CodexJson.String(value, "limitId"),
        CodexJson.String(value, "limitName"),
        CodexJson.String(value, "normalModelSlug"),
        ParseOptionalObject(value, "primary", ParseWindow),
        ParseOptionalObject(value, "secondary", ParseWindow),
        ParseOptionalObject(value, "credits", ParseCredits),
        CodexJson.Boolean(value, "spendControlReached"),
        ParseOptionalObject(value, "individualLimit", ParseSpendControl),
        CodexJson.String(value, "rateLimitReachedType"));

    private static T? ParseOptionalObject<T>(JsonElement value, string field, Func<JsonElement, T> parse)
        where T : class =>
        CodexJson.Optional(value, field, JsonValueKind.Object) is { } element ? parse(element) : null;

    private static RateLimitWindow ParseWindow(JsonElement value) => new(
        CodexJson.RequiredInt32(value, "usedPercent"),
        CodexJson.Integer(value, "windowDurationMins"),
        CodexJson.Timestamp(value, "resetsAt"));

    private static CreditBalance ParseCredits(JsonElement value)
    {
        var text = CodexJson.String(value, "balance");
        decimal? amount = null;
        if (text is not null)
        {
            const NumberStyles format = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (!BalanceFormat.IsMatch(text))
                throw CodexJson.Invalid("balance");
            if (decimal.TryParse(text, format, CultureInfo.InvariantCulture, out var parsed)
                && IsExactBalance(text, parsed))
                amount = parsed;
        }

        return new(
            amount,
            CodexJson.Boolean(value, "hasCredits") ?? throw CodexJson.Invalid("hasCredits"),
            CodexJson.Boolean(value, "unlimited") ?? throw CodexJson.Invalid("unlimited"))
        {
            ReportedAmount = text
        };
    }

    private static bool IsExactBalance(string reported, decimal amount)
    {
        // Decimal.TryParse rounds overprecision. Compare normalized text to reject that loss.
        var unsigned = reported.TrimStart('+', '-');
        var dot = unsigned.IndexOf('.');
        var whole = (dot < 0 ? unsigned : unsigned[..dot]).TrimStart('0');
        var fraction = dot < 0 ? "" : unsigned[(dot + 1)..].TrimEnd('0');
        var normalized = whole.Length == 0 ? "0" : whole;
        if (fraction.Length > 0)
            normalized += "." + fraction;
        if (reported[0] == '-' && normalized != "0")
            normalized = "-" + normalized;

        return normalized == amount.ToString("0.############################", CultureInfo.InvariantCulture);
    }

    private static SpendControlLimit ParseSpendControl(JsonElement value) => new(
        CodexJson.RequiredString(value, "limit"),
        CodexJson.RequiredString(value, "used"),
        CodexJson.RequiredInt32(value, "remainingPercent"),
        CodexJson.Timestamp(value, "resetsAt") ?? throw CodexJson.Invalid("resetsAt"));

    private static RateLimitResetCredits ParseResetCredits(JsonElement value)
    {
        var details = CodexJson.Optional(value, "credits", JsonValueKind.Array);
        return new(
            CodexJson.Integer(value, "availableCount") ?? throw CodexJson.Invalid("availableCount"),
            details is { } array ? CodexJson.ReadArray(array, ParseResetCredit) : null);
    }

    private static RateLimitResetCredit ParseResetCredit(JsonElement value) => new(
        CodexJson.RequiredString(value, "id"),
        CodexJson.RequiredString(value, "resetType") == "codexRateLimits"
            ? RateLimitResetType.CodexRateLimits : RateLimitResetType.Unknown,
        CodexJson.RequiredString(value, "status") switch
        {
            "available" => RateLimitResetCreditStatus.Available,
            "redeeming" => RateLimitResetCreditStatus.Redeeming,
            "redeemed" => RateLimitResetCreditStatus.Redeemed,
            _ => RateLimitResetCreditStatus.Unknown
        },
        CodexJson.Timestamp(value, "grantedAt") ?? throw CodexJson.Invalid("grantedAt"),
        CodexJson.Timestamp(value, "expiresAt"),
        CodexJson.String(value, "title"),
        CodexJson.String(value, "description"));

    private static RateLimitBucket Merge(RateLimitBucket previous, RateLimitBucket update) => new(
        update.LimitId ?? previous.LimitId,
        update.LimitName ?? previous.LimitName,
        update.NormalModelSlug ?? previous.NormalModelSlug,
        MergeWindow(previous.Primary, update.Primary),
        MergeWindow(previous.Secondary, update.Secondary),
        MergeCredits(previous.Credits, update.Credits),
        update.SpendControlReached ?? previous.SpendControlReached,
        update.IndividualLimit ?? previous.IndividualLimit,
        update.RateLimitReachedType ?? previous.RateLimitReachedType);

    private static RateLimitWindow? MergeWindow(RateLimitWindow? previous, RateLimitWindow? update) =>
        update is null ? previous : update with
        {
            WindowDurationMinutes = update.WindowDurationMinutes ?? previous?.WindowDurationMinutes,
            ResetsAt = update.ResetsAt ?? previous?.ResetsAt
        };

    private static CreditBalance? MergeCredits(CreditBalance? previous, CreditBalance? update)
    {
        if (update is null)
            return previous;
        if (update is { HasCredits: true, Unlimited: false, ReportedAmount: null }
            && previous is { HasCredits: true, Unlimited: false })
            return update with { Amount = previous.Amount, ReportedAmount = previous.ReportedAmount };
        return update;
    }

    public void Dispose() => rpc.NotificationReceived -= OnNotification;
}
