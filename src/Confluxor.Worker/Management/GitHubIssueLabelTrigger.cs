using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Workflows;
using Confluxor.Worker.WorkSources;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Confluxor.Worker.Management;

[UnsupportedOSPlatform("windows")]
internal sealed partial class GitHubIssueLabelTrigger
{
    private const int MaxBody = 256 * 1024;
    private const int MaxSyncPages = 16;

    private sealed record TriggerPolicy(int Version, Guid Trigger, Guid Workspace, Guid Connection, long RepositoryId,
        string Repository, Guid Principal, Guid SyncPrincipal, long ActorId, string Actor, long LabelId, string Label,
        Guid Project, Guid Profile, long ProfileRevision, string WebhookSecret);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(TriggerPolicy))]
    private sealed partial class TriggerWire : JsonSerializerContext;

    private readonly string path;
    private readonly string pin;
    private readonly TriggerPolicy policy;

    internal GitHubIssueLabelTrigger(string path, string pin)
    {
        if (!Canonical(path) || !EngineeringGenerationInventory.Digest(pin))
            throw new InvalidDataException("A pinned GitHub trigger policy is required.");
        this.path = path;
        this.pin = pin;
        policy = JsonSerializer.Deserialize(ReadPolicy(), TriggerWire.Default.TriggerPolicy)
            ?? throw new InvalidDataException("Missing GitHub trigger policy.");
        if (policy.Version != 1 || policy.Trigger == Guid.Empty || policy.Workspace == Guid.Empty ||
            policy.Connection == Guid.Empty || policy.Principal == Guid.Empty || policy.SyncPrincipal == Guid.Empty ||
            policy.Project == Guid.Empty || policy.Profile == Guid.Empty || policy.ProfileRevision < 1 ||
            policy.RepositoryId <= 0 || policy.ActorId <= 0 || policy.LabelId <= 0 || policy.Repository is null ||
            !GitCreateDraftBranch.ValidRepository(policy.Repository) || !GitHubLogin(policy.Actor) ||
            policy.Label is not { Length: > 0 and <= 100 } || policy.Label.Any(char.IsControl) ||
            !Canonical(policy.WebhookSecret) || path == policy.WebhookSecret)
            throw new InvalidDataException("Invalid GitHub trigger policy.");
        var secret = ReadSecret();
        CryptographicOperations.ZeroMemory(secret);
    }

    internal void Map(WebApplication app, WorkSourceBacklog backlog, IEngineeringRunSourceStore store,
        EngineeringProfilePolicies policies, EngineeringWorkflowService workflow, LocalDirectorySourceCapture capture,
        Func<HttpContext, CryptoEvidence> transport, Func<bool>? credentialEpoch, bool allowLoopbackFixture)
    {
        var source = new WorkSourceKey(policy.Workspace, policy.Connection, policy.RepositoryId.ToString(CultureInfo.InvariantCulture));
        app.MapPost("/api/v1/github/issues/{trigger:guid}", async (HttpContext context, Guid trigger) =>
        {
            if (trigger != policy.Trigger) return Results.NotFound();
            var request = context.Request;
            var eventKind = request.Headers["X-GitHub-Event"];
            if (request.Query.Count != 0 || eventKind.Count != 1 ||
                request.Headers["X-GitHub-Delivery"] is not { Count: 1 } delivery ||
                !Guid.TryParseExact(delivery[0], "D", out var deliveryId) || deliveryId == Guid.Empty ||
                !request.HasJsonContentType() || request.ContentLength is not (> 0 and <= MaxBody) ||
                request.Headers.ContainsKey("Transfer-Encoding") || request.Headers.ContainsKey("Content-Encoding") ||
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } bodyLimit)
                return Results.BadRequest();
            if (!workflow.Controls.AdmissionEnabled || transport(context) == CryptoEvidence.Unverified)
                return Results.StatusCode(503);

            bodyLimit.MaxRequestBodySize = MaxBody;
            byte[]? secretPin;
            var body = new byte[(int)request.ContentLength];
            try
            {
                await request.Body.ReadExactlyAsync(body, context.RequestAborted);
                var signature = request.Headers["X-Hub-Signature-256"];
                secretPin = signature.Count == 1 ? Authorize(body, signature[0]) : null;
            }
            catch (EndOfStreamException) { return Results.BadRequest(); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return Results.StatusCode(503);
            }
            if (secretPin is null) return Results.Unauthorized();
            if (eventKind[0] != "issues") return Results.NoContent();

            try
            {
                using var envelope = JsonDocument.Parse(body, new JsonDocumentOptions
                {
                    AllowDuplicateProperties = false, MaxDepth = 24
                });
                GitHubLabelIssue? label;
                try { label = ReadEvent(envelope.RootElement); }
                catch (InvalidOperationException) { return Results.BadRequest(); }
                if (label is null) return Results.NoContent();
                using var operation = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
                operation.CancelAfter(TimeSpan.FromMinutes(2));
                var ct = operation.Token;
                var observed = await backlog.ObserveGitHubLabelAsync(source, policy.SyncPrincipal, label, Current, ct);
                if (observed is null || !Current()) return Results.Conflict();
                for (var pages = 0; ; pages++)
                {
                    var synced = await backlog.SyncAsync(source, policy.SyncPrincipal, Current, ct);
                    if (synced.Status != SchedulingStatus.Applied || synced.Unavailable) return Result(synced.Status, unavailable: true);
                    if (!synced.More) break;
                    if (pages + 1 == MaxSyncPages) return Results.StatusCode(503);
                }

                var account = policy.ActorId.ToString(CultureInfo.InvariantCulture);
                if (await backlog.ResolveGitHubLabelAsync(source, policy.Principal, account, observed, ct) is not { } item)
                    return Results.Conflict();
                var operationId = Operation(item, observed);
                var command = new EngineeringRunIntentRequest(operationId, policy.Project, policy.Profile, policy.ProfileRevision,
                    WorkflowMode.Build, item.Id, item.Revision, null);
                var created = await store.CreateEngineeringRunIntentAsync(policy.Workspace, policy.Principal, command,
                    binding => Resolve(policy.Project, binding), Current, ct);
                if (created.Intent is not { } intent) return Result(created.Status);
                var acquisition = await Read(ct);
                if (acquisition?.Intent != intent) return Results.Conflict();
                var baseline = acquisition.Baseline;
                if (baseline is null)
                {
                    if (acquisition.CaptureTimeRemaining is { } captureBudget)
                    {
                        if (captureBudget <= TimeSpan.Zero) return Results.Conflict();
                        operation.CancelAfter(captureBudget);
                    }
                    var captured = await capture.CaptureRemoteAsync(intent, allowLoopbackFixture,
                        async check => Current() && (await Read(check))?.Intent == intent, ct, acquisition.Instruction);
                    if (captured is null) return Results.Conflict();
                    baseline = await store.SealEngineeringSourceAsync(intent, captured, Resolve, Current, ct);
                    if (baseline is null) return Results.Conflict();
                }
                if (await capture.ReadAsync(baseline, ct) is not { Remote: { } remote } snapshot ||
                    remote.RepositoryId != policy.RepositoryId || remote.RepositoryName != policy.Repository ||
                    !await capture.RemoteSourceCurrentAsync(intent, snapshot, allowLoopbackFixture, ct) ||
                    await backlog.ObserveGitHubLabelAsync(source, policy.SyncPrincipal, label, Current, ct) is not { } final ||
                    final.Revision != observed.Revision ||
                    (await backlog.ResolveGitHubLabelAsync(source, policy.Principal, account, final, ct))?.Revision != item.Revision)
                    return Results.Conflict();

                var admitted = await workflow.SubmitIntentAsync(intent, baseline, binding => Resolve(intent.Project, binding),
                    Current, ct);
                return Result(admitted.Status);

                Task<EngineeringSourceAcquisition?> Read(CancellationToken check) =>
                    store.ReadEngineeringSourceAcquisitionAsync(policy.Workspace, policy.Principal, operationId, Resolve, Current, check);
            }
            catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException or ArgumentException)
            {
                return Results.BadRequest();
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
                UnauthorizedAccessException or PostgreSqlPersistenceException or WorkSourceInvocationDenied or
                WorkSourceInvocationUnconfirmed or HttpRequestException or OperationCanceledException)
            {
                return Results.StatusCode(503);
            }

            bool Current() => workflow.Controls.AdmissionEnabled && credentialEpoch?.Invoke() != false &&
                transport(context) != CryptoEvidence.Unverified && StillConfigured(secretPin);

            EngineeringProfilePolicy? Resolve(Guid project, EngineeringProfileBinding binding) =>
                project == policy.Project &&
                policies.ResolvePolicy(policy.Workspace, project, policy.Principal, binding.Policy) is
                    { SourceKind: "remote-git" } profile &&
                profile.Binding == binding && profile.WorkSource == source &&
                capture.RemoteTriggerRepositoryMatches(profile, policy.Principal, policy.RepositoryId, policy.Repository,
                    allowLoopbackFixture) ? profile : null;
        });
    }

    private GitHubLabelIssue? ReadEvent(JsonElement root)
    {
        if (root.GetProperty("action").GetString() != "labeled") return null;
        var repository = root.GetProperty("repository");
        var actor = root.GetProperty("sender");
        var label = root.GetProperty("label");
        var issue = root.GetProperty("issue");
        if (repository.GetProperty("id").GetInt64() != policy.RepositoryId ||
            repository.GetProperty("full_name").GetString() != policy.Repository ||
            actor.GetProperty("id").GetInt64() != policy.ActorId ||
            !string.Equals(actor.GetProperty("login").GetString(), policy.Actor, StringComparison.OrdinalIgnoreCase) ||
            label.GetProperty("id").GetInt64() != policy.LabelId || label.GetProperty("name").GetString() != policy.Label ||
            issue.GetProperty("state").GetString() != "open" || issue.TryGetProperty("pull_request", out _))
            return null;
        var number = issue.GetProperty("number").GetInt64();
        var id = issue.GetProperty("id").GetInt64();
        return number > 0 && id > 0
            ? new(policy.Repository, policy.RepositoryId, number, id, policy.Actor, policy.ActorId, policy.LabelId, policy.Label, issue)
            : null;
    }

    private byte[]? Authorize(byte[] body, string? signature)
    {
        if (signature is not { Length: 71 } || !signature.StartsWith("sha256=", StringComparison.Ordinal)) return null;
        foreach (var character in signature.AsSpan(7))
            if (!char.IsAsciiHexDigitLower(character)) return null;
        _ = ReadPolicy();
        var secret = ReadSecret();
        try
        {
            var supplied = Convert.FromHexString(signature.AsSpan(7));
            var actual = HMACSHA256.HashData(secret, body);
            return CryptographicOperations.FixedTimeEquals(actual, supplied) ? SHA256.HashData(secret) : null;
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    private bool StillConfigured(byte[] secretPin)
    {
        try
        {
            _ = ReadPolicy();
            var secret = ReadSecret();
            try { return CryptographicOperations.FixedTimeEquals(SHA256.HashData(secret), secretPin); }
            finally { CryptographicOperations.ZeroMemory(secret); }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    private byte[] ReadPolicy()
    {
        using var input = PosixPrivateStorage.OpenDeploymentFile(path);
        var length = input.Length;
        if (length is < 1 or > 32768) throw new InvalidDataException("Invalid trigger policy size.");
        var bytes = new byte[(int)length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
            throw new InvalidDataException("GitHub trigger policy changed.");
        return bytes;
    }

    private byte[] ReadSecret()
    {
        using var parent = PosixPrivateStorage.OpenDirectory(Path.GetDirectoryName(policy.WebhookSecret)!);
        using var secret = PosixPrivateStorage.OpenReceipt(parent, Path.GetFileName(policy.WebhookSecret)) ??
            throw new IOException("Trigger secret unavailable.");
        using var input = new FileStream(secret, FileAccess.Read);
        var length = input.Length;
        if (length is < 32 or > 4096) throw new InvalidDataException("Invalid trigger secret size.");
        var bytes = new byte[(int)length];
        try
        {
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1) throw new InvalidDataException("Trigger secret changed during reading.");
            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    private static Guid Operation(BacklogItem item, SourceIssue exact) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"github-issue-label-trigger/v1/{item.Source.Workspace:N}/{item.Source.Connection:N}/{item.Source.Container}/{item.Id:N}/{exact.Id}/{exact.Revision}")))
            .AsSpan(0, 16));

    private static IResult Result(SchedulingStatus status, bool unavailable = false) => status switch
    {
        SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied when !unavailable => Results.Accepted(),
        SchedulingStatus.Conflict => Results.Conflict(),
        SchedulingStatus.Denied => Results.NotFound(),
        _ => Results.StatusCode(503)
    };

    private static bool Canonical(string? path) => path is not null && Path.IsPathFullyQualified(path) &&
        !path.Any(char.IsControl) && Path.GetFullPath(path) == path;

    private static bool GitHubLogin(string? value) => value is { Length: > 0 and <= 39 } &&
        char.IsAsciiLetterOrDigit(value[0]) && char.IsAsciiLetterOrDigit(value[^1]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
