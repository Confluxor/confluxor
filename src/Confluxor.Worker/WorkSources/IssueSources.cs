using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core.Scheduling;

namespace Confluxor.Worker.WorkSources;

public interface IWorkIssueSource
{
    Task<WorkSourcePage> ReadPageAsync(string? cursor, DateTimeOffset? since, CancellationToken token);
}

public sealed class SyntheticIssueSource(params WorkSourcePage[] pages) : IWorkIssueSource
{
    public Task<WorkSourcePage> ReadPageAsync(string? cursor, DateTimeOffset? since, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var index = cursor is null ? 0 : int.Parse(cursor, CultureInfo.InvariantCulture);
        var page = pages[index];
        return Task.FromResult(page with
        {
            Next = index + 1 < pages.Length ? (index + 1).ToString(CultureInfo.InvariantCulture) : null
        });
    }
}

public abstract class HttpIssueSource(HttpClient http, AuthenticationHeaderValue credential, TimeProvider clock)
    : IWorkIssueSource
{
    public Task<WorkSourcePage> ReadPageAsync(string? cursor, DateTimeOffset? since, CancellationToken token) =>
        ReadPageCoreAsync(() => ReadAsync(cursor, since, token), token);

    internal Task<WorkSourcePage> ReadPageAsync(string? cursor, DateTimeOffset? since, WorkSourceInvocation invocation, CancellationToken token) =>
        ReadPageCoreAsync(() => ReadAuthorizedAsync(cursor, since, invocation, token), token);

    private async Task<WorkSourcePage> ReadPageCoreAsync(Func<Task<WorkSourcePage>> read, CancellationToken token)
    {
        try
        {
            return await read();
        }
        catch (SourceUnavailable failure)
        {
            ReportFixtureFailure("upstream-status");
            return new([], RetryAt: failure.RetryAt, Availability: IssueAvailability.Inaccessible,
                Restart: failure.Restart);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or FormatException or
            KeyNotFoundException or InvalidOperationException or IOException ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            ReportFixtureFailure(ClassifyFixtureFailure(error));
            return new([], Availability: IssueAvailability.Inaccessible);
        }
    }

    protected static string ClassifyFixtureFailure(Exception error) => error switch
    {
        OperationCanceledException => "deadline",
        WorkSourceInvocationDenied => "authority",
        WorkSourceInvocationUnconfirmed => "uncertain",
        HttpRequestException request => ClassifyTransportFailure(request),
        JsonException => "json",
        FormatException => "format",
        KeyNotFoundException => "missing-field",
        InvalidOperationException => "invalid-operation",
        IOException => "io",
        _ => "other"
    };

    private static string ClassifyTransportFailure(HttpRequestException error)
    {
        var socket = error.InnerException switch
        {
            SocketException direct => direct,
            IOException { InnerException: SocketException nested } => nested,
            _ => null
        };
        if (socket is not null)
            return socket.SocketErrorCode switch
            {
                SocketError.WouldBlock => "transport-would-block",
                SocketError.ConnectionReset => "transport-reset",
                SocketError.TimedOut => "transport-timeout",
                _ => "transport-socket"
            };
        return error.HttpRequestError switch
        {
            HttpRequestError.ConnectionError => "transport-connection",
            HttpRequestError.SecureConnectionError => "transport-tls",
            HttpRequestError.ResponseEnded => "transport-response-ended",
            HttpRequestError.HttpProtocolError or HttpRequestError.InvalidResponse => "transport-response",
            _ => "transport-other"
        };
    }

    protected void ReportFixtureFailure(string category)
    {
        // The selected loopback fixture records a fixed class only. No upstream body,
        // exception message, request target or credential enters retained diagnostics.
        if (http is WorkSourceTransport.CompatibleClient &&
            Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WORK_SOURCE_FIXTURE_FILE") is not null)
        {
            try { Console.Error.WriteLine($"V08 source read failure [{category}]."); }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            { /* Fixture diagnostics cannot alter source availability. */ }
        }
    }

    protected abstract Task<WorkSourcePage> ReadAsync(string? cursor, DateTimeOffset? since, CancellationToken token);

    private protected virtual Task<WorkSourcePage> ReadAuthorizedAsync(string? cursor, DateTimeOffset? since,
        WorkSourceInvocation invocation, CancellationToken token) => throw new WorkSourceInvocationDenied();

    protected Task<(JsonElement Body, bool Next)> GetAsync(string url, bool continuing,
        CancellationToken token, string? version = null) => GetAsync(url, continuing, token, version, null);

    private protected async Task<(JsonElement Body, bool Next)> GetAsync(string url, bool continuing,
        CancellationToken token, string? version, WorkSourceInvocation? invocation)
    {
        // This installed client has no supported physical send. Refuse before entering
        // the generic adapter handoff, whose possibly-started operations remain uncertain.
        if (http is WorkSourceTransport.UnsupportedHybridClient) throw new WorkSourceInvocationDenied();
        using var request = new HttpRequestMessage(HttpMethod.Get, url)
        {
            Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.ConnectionClose = true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var ownsPhysicalWrite = http is WorkSourceTransport.CompatibleClient or WorkSourceTransport.HybridClient;
        var transport = new WorkSourceTransport(ownsPhysicalWrite ? invocation : null, deadline.Token);
        request.Options.Set(WorkSourceTransport.Connection, transport);
        request.Headers.Authorization = credential;
        request.Headers.UserAgent.ParseAdd("Confluxor-WorkSources");
        request.Headers.Accept.ParseAdd(version is null ? "application/json" : "application/vnd.github+json");
        if (version is not null) request.Headers.Add("X-GitHub-Api-Version", version);
        Task<HttpResponseMessage> Send(CancellationToken authorized) =>
            http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, authorized);
        using var response = await SendRequestAsync();
        if (http is WorkSourceTransport.CompatibleClient)
            await transport.ConfirmRequestWriteAsync(deadline.Token);
        async Task<HttpResponseMessage> SendRequestAsync()
        {
            if (!ownsPhysicalWrite)
                return await (invocation == null ? Send(deadline.Token) : invocation.StartAsync(Send, deadline.Token));
            if (invocation == null) throw new WorkSourceInvocationDenied();
            invocation.PrepareRequest();
            try { return await Send(deadline.Token); }
            catch
            {
                await deadline.CancelAsync();
                if (transport.Denial is { } denial) throw denial;
                throw;
            }
        }
        if (!response.IsSuccessStatusCode)
        {
            var now = clock.GetUtcNow();
            var delay = response.Headers.RetryAfter;
            var limited = response.StatusCode == HttpStatusCode.TooManyRequests ||
                response.StatusCode == HttpStatusCode.Forbidden && (delay is not null ||
                    response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0"));
            DateTimeOffset? retry = null;
            if (limited)
            {
                retry = delay?.Date ?? (delay?.Delta is { } delta ? now + delta : null);
                if (retry is null && response.Headers.TryGetValues("X-RateLimit-Reset", out var reset) &&
                    long.TryParse(reset.FirstOrDefault(), CultureInfo.InvariantCulture, out var seconds) &&
                    seconds is >= 0 and <= 253402300799L)
                    retry = DateTimeOffset.FromUnixTimeSeconds(seconds);
                if (retry is null || retry <= now) retry = now.AddMinutes(1);
            }
            throw new SourceUnavailable(retry, continuing && response.StatusCode == HttpStatusCode.BadRequest);
        }

        const int maximumBytes = 8 * 1024 * 1024;
        await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), deadline.Token)) != 0)
        {
            if (output.Length + read > maximumBytes) throw new SourceUnavailable(null, false);
            output.Write(buffer, 0, read);
        }
        using var json = JsonDocument.Parse(output.GetBuffer().AsMemory(0, (int)output.Length), new() { AllowDuplicateProperties = false });
        var next = response.Headers.TryGetValues("Link", out var links) &&
            links.SelectMany(value => value.Split(',')).Any(link => link.TrimEnd().EndsWith("; rel=\"next\"", StringComparison.Ordinal));
        return (json.RootElement.Clone(), next);
    }

    protected static string Required(JsonElement value) => value.GetString() is { Length: > 0 } text
        ? text : throw new FormatException("Missing source issue field.");

    protected static string NumericId(JsonElement value)
    {
        var id = value.GetInt64();
        return id > 0 ? id.ToString(CultureInfo.InvariantCulture) : throw new FormatException("Invalid source identifier.");
    }

    protected static string PositiveId(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 &&
        id.ToString(CultureInfo.InvariantCulture) == value ? value : throw new FormatException("Invalid source identifier.");

    protected static string Segment(string value) => value.Length is > 0 and <= 128 &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.') && value is not ("." or "..")
            ? value : throw new FormatException("Invalid source path segment.");

    protected static SourceIssue Version(SourceIssue issue) => issue with
    {
        Revision = Convert.ToHexStringLower(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(issue, IssueSourceJsonContext.Default.SourceIssue)))
    };

    private protected sealed class SourceUnavailable(DateTimeOffset? retryAt, bool restart) : Exception
    {
        public DateTimeOffset? RetryAt { get; } = retryAt;
        public bool Restart { get; } = restart;
    }
}

public sealed class JiraIssueSource(HttpClient http, AuthenticationHeaderValue credential, TimeProvider clock,
    Guid cloud, string site, string projectId) : HttpIssueSource(http, credential, clock)
{
    private readonly string project = PositiveId(projectId);
    private readonly string browse = "https://" + SiteLabel(site) + ".atlassian.net/browse/";

    private static string SiteLabel(string site) => site.Length is > 0 and <= 63 &&
        site.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-') &&
        char.IsAsciiLetterOrDigit(site[0]) && char.IsAsciiLetterOrDigit(site[^1])
            ? site : throw new FormatException("Invalid Jira site label.");

    protected override Task<WorkSourcePage> ReadAsync(string? cursor, DateTimeOffset? since, CancellationToken token) =>
        ReadAsync(cursor, since, null, token);

    private protected override Task<WorkSourcePage> ReadAuthorizedAsync(string? cursor, DateTimeOffset? since,
        WorkSourceInvocation invocation, CancellationToken token) => ReadAsync(cursor, since, invocation, token);

    private async Task<WorkSourcePage> ReadAsync(string? cursor, DateTimeOffset? since, WorkSourceInvocation? invocation, CancellationToken token)
    {
        // Enhanced JQL search is a read-only request. Status and description are source evidence.
        var updated = since is { } watermark
            ? FormattableString.Invariant($" AND updated >= {watermark.ToUnixTimeMilliseconds()}") : "";
        var query = Uri.EscapeDataString($"project = {project}{updated} ORDER BY created ASC, key ASC");
        var url = $"https://api.atlassian.com/ex/jira/{cloud:D}/rest/api/3/search/jql?jql={query}" +
            "&maxResults=50&fields=project,summary,description,status,assignee,created,updated";
        if (cursor is not null) url += "&nextPageToken=" + Uri.EscapeDataString(cursor);
        var (body, _) = await GetAsync(url, cursor is not null, token, null, invocation);
        var next = body.TryGetProperty("nextPageToken", out var nextToken) && nextToken.ValueKind != JsonValueKind.Null
            ? Required(nextToken) : null;
        if (body.TryGetProperty("isLast", out var last) && last.GetBoolean() != (next is null))
            throw new FormatException("Contradictory Jira pagination.");
        var issues = ImmutableArray.CreateBuilder<SourceIssue>();
        foreach (var issue in body.GetProperty("issues").EnumerateArray())
        {
            var fields = issue.GetProperty("fields");
            if (Required(fields.GetProperty("project").GetProperty("id")) != project)
                throw new FormatException("Unexpected Jira project.");
            var assignee = fields.GetProperty("assignee");
            var description = fields.GetProperty("description");
            var key = Segment(Required(issue.GetProperty("key")));
            issues.Add(Version(new(PositiveId(Required(issue.GetProperty("id"))), key, browse + key,
                JiraTime(fields.GetProperty("created")), JiraTime(fields.GetProperty("updated")), "",
                Required(fields.GetProperty("summary")), description.ValueKind == JsonValueKind.Null ? null : description.GetRawText(),
                Required(fields.GetProperty("status").GetProperty("name")),
                assignee.ValueKind == JsonValueKind.Null ? [] : [Required(assignee.GetProperty("accountId"))])));
        }
        return new(issues.ToImmutable(), next);
    }

    private static DateTimeOffset JiraTime(JsonElement field)
    {
        var value = Required(field);
        if (value.Length >= 5 && value[^5] is '+' or '-') value = value.Insert(value.Length - 2, ":");
        if (value.EndsWith('Z') || value.Length >= 6 && (value[^6] is '+' or '-') && value[^3] == ':')
            return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.None);
        throw new FormatException("Missing Jira timestamp offset.");
    }
}

internal sealed record GitHubLabelIssue(string Repository, long RepositoryId, long Number, long IssueId,
    string Actor, long ActorId, long LabelId, string Label, JsonElement Issue);

internal sealed record GitHubIssueContent(int Format, string RepositoryId, string Number, string Title, string? Body,
    string State, ImmutableArray<GitHubContentLabel> Labels, ImmutableArray<string> Assignees, DateTimeOffset UpdatedAtUtc);
internal sealed record GitHubContentLabel(string Id, string Name);

public sealed class GitHubIssueSource(HttpClient http, AuthenticationHeaderValue credential, TimeProvider clock,
    string owner, string repository, string repositoryId) : HttpIssueSource(http, credential, clock)
{
    private const string ApiVersion = "2022-11-28";
    private readonly string path = $"{Segment(owner)}/{Segment(repository)}";
    private readonly string repositoryIdentity = PositiveId(repositoryId);

    protected override Task<WorkSourcePage> ReadAsync(string? cursor, DateTimeOffset? since, CancellationToken token) =>
        ReadAsync(cursor, since, null, token);

    private protected override Task<WorkSourcePage> ReadAuthorizedAsync(string? cursor, DateTimeOffset? since,
        WorkSourceInvocation invocation, CancellationToken token) => ReadAsync(cursor, since, invocation, token);

    private async Task<WorkSourcePage> ReadAsync(string? cursor, DateTimeOffset? since, WorkSourceInvocation? invocation, CancellationToken token)
    {
        var page = cursor is null ? 1 : int.Parse(cursor, NumberStyles.None, CultureInfo.InvariantCulture);
        var endpoint = "https://api.github.com/repos/" + path;
        var (repositoryInfo, _) = await GetAsync(endpoint, false, token, ApiVersion, invocation);
        if (NumericId(repositoryInfo.GetProperty("id")) != repositoryIdentity)
            throw new FormatException("Unexpected GitHub repository.");
        var updated = since is { } watermark
            ? "&since=" + Uri.EscapeDataString(watermark.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)) : "";
        var (body, more) = await GetAsync(endpoint + "/issues?state=all&sort=created&direction=asc&per_page=50" + updated + "&page=" +
            page.ToString(CultureInfo.InvariantCulture), cursor is not null, token, ApiVersion, invocation);
        var issues = ImmutableArray.CreateBuilder<SourceIssue>();
        foreach (var issue in body.EnumerateArray())
        {
            if (!string.Equals(Required(issue.GetProperty("repository_url")), endpoint, StringComparison.OrdinalIgnoreCase))
                throw new FormatException("Unexpected issue repository.");
            if (issue.TryGetProperty("pull_request", out _)) continue;
            issues.Add(ReadIssue(issue));
        }
        var (confirmed, _) = await GetAsync(endpoint, false, token, ApiVersion, invocation);
        if (NumericId(confirmed.GetProperty("id")) != repositoryIdentity)
            throw new FormatException("GitHub repository changed during import.");
        return new(issues.ToImmutable(), more ? checked(page + 1).ToString(CultureInfo.InvariantCulture) : null);
    }
    internal Task<SourceIssue?> ReadCurrentLabeledIssueAsync(GitHubLabelIssue trigger,
        WorkSourceInvocation invocation, CancellationToken token) =>
        ReportAsync(() => ObserveAsync(trigger, invocation, token));

    internal string Reference(SourceIssue issue) => $"{path}#{issue.Key}";

    /// <summary>Reads one imported issue again, or returns null when GitHub does not answer with it.</summary>
    internal Task<SourceIssue?> ReadCurrentIssueAsync(SourceIssue imported, WorkSourceInvocation invocation,
        CancellationToken token) => ReportAsync(async () =>
    {
        var endpoint = "https://api.github.com/repos/" + path;
        var (repository, _) = await GetAsync(endpoint, false, token, ApiVersion, invocation);
        if (NumericId(repository.GetProperty("id")) != repositoryIdentity) return null;
        var (issue, _) = await GetAsync(endpoint + "/issues/" + PositiveId(imported.Key), false, token, ApiVersion, invocation);
        return issue.TryGetProperty("pull_request", out _) || NumericId(issue.GetProperty("id")) != imported.Id ||
            NumericId(issue.GetProperty("number")) != imported.Key ||
            !string.Equals(Required(issue.GetProperty("repository_url")), endpoint, StringComparison.OrdinalIgnoreCase)
            ? null : ReadIssue(issue);
    });

    private async Task<SourceIssue?> ReportAsync(Func<Task<SourceIssue?>> read)
    {
        try { return await read(); }
        catch (SourceUnavailable)
        {
            ReportFixtureFailure("upstream-status");
            return null;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or FormatException or
            KeyNotFoundException or InvalidOperationException or IOException or WorkSourceInvocationDenied or
            WorkSourceInvocationUnconfirmed or OperationCanceledException)
        {
            ReportFixtureFailure(ClassifyFixtureFailure(error));
            throw;
        }
    }

    private async Task<SourceIssue?> ObserveAsync(GitHubLabelIssue trigger, WorkSourceInvocation invocation, CancellationToken token)
    {
        if (trigger.Repository != path || trigger.RepositoryId.ToString(CultureInfo.InvariantCulture) != repositoryIdentity)
            return null;

        var endpoint = "https://api.github.com/repos/" + path;
        var (repository, _) = await GetAsync(endpoint, false, token, ApiVersion, invocation);
        if (NumericId(repository.GetProperty("id")) != repositoryIdentity ||
            Required(repository.GetProperty("full_name")) != path)
            return null;

        var (issue, _) = await GetAsync(endpoint + "/issues/" + trigger.Number.ToString(CultureInfo.InvariantCulture),
            false, token, ApiVersion, invocation);
        if (issue.TryGetProperty("pull_request", out _) || trigger.Issue.TryGetProperty("pull_request", out _) ||
            Required(issue.GetProperty("repository_url")) != endpoint ||
            Required(trigger.Issue.GetProperty("repository_url")) != endpoint ||
            NumericId(issue.GetProperty("id")) != trigger.IssueId.ToString(CultureInfo.InvariantCulture) ||
            NumericId(issue.GetProperty("number")) != trigger.Number.ToString(CultureInfo.InvariantCulture) ||
            Required(issue.GetProperty("state")) != "open" ||
            !issue.GetProperty("labels").EnumerateArray().Any(label =>
                NumericId(label.GetProperty("id")) == trigger.LabelId.ToString(CultureInfo.InvariantCulture) &&
                Required(label.GetProperty("name")) == trigger.Label))
            return null;
        var observed = ReadIssue(issue);
        if (observed.Revision != ReadIssue(trigger.Issue).Revision) return null;

        var (permission, _) = await GetAsync(endpoint + "/collaborators/" + Segment(trigger.Actor) + "/permission",
            false, token, ApiVersion, invocation);
        var account = permission.GetProperty("user");
        return Required(permission.GetProperty("permission")) is "write" or "maintain" or "admin" &&
            NumericId(account.GetProperty("id")) == trigger.ActorId.ToString(CultureInfo.InvariantCulture) &&
            string.Equals(Required(account.GetProperty("login")), trigger.Actor, StringComparison.OrdinalIgnoreCase)
            ? observed : null;
    }

    private SourceIssue ReadIssue(JsonElement issue)
    {
        var number = NumericId(issue.GetProperty("number"));
        var observed = Version(new(NumericId(issue.GetProperty("id")), number, $"https://github.com/{path}/issues/{number}",
            issue.GetProperty("created_at").GetDateTimeOffset(), issue.GetProperty("updated_at").GetDateTimeOffset(),
            "", Required(issue.GetProperty("title")), issue.GetProperty("body").GetString(),
            Required(issue.GetProperty("state")), issue.GetProperty("assignees").EnumerateArray()
                .Select(account => NumericId(account.GetProperty("id"))).Distinct().Order(StringComparer.Ordinal).ToImmutableArray()));
        if (!issue.TryGetProperty("labels", out var labels)) return observed;
        var contentLabels = labels.EnumerateArray().Select(label => new GitHubContentLabel(
                NumericId(label.GetProperty("id")), Required(label.GetProperty("name"))))
            .Distinct().OrderBy(label => label.Id, StringComparer.Ordinal)
            .ThenBy(label => label.Name, StringComparer.Ordinal).ToImmutableArray();
        var content = new GitHubIssueContent(1, repositoryIdentity, number, observed.Title, observed.Description,
            observed.Status, contentLabels, observed.Assignees, observed.UpdatedAt.ToUniversalTime());
        return observed with { ContentRevision = Convert.ToHexStringLower(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(content, IssueSourceJsonContext.Default.GitHubIssueContent))) };
    }

}
