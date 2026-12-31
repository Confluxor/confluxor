using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;

namespace Confluxor.Worker.Inference;

internal sealed class BedrockSignedTransport(NativeInferenceRoute route, TimeProvider clock,
    Func<string, string?> readEnvironment, Func<Uri, HttpMessageHandler> transport,
    ExecutionRequest? dispatch = null, QualifiedGateway? gateway = null, DateTimeOffset? mandateDeadline = null,
    string? countCredential = null, ExclusiveProviderDispatch? exclusive = null, decimal? reservedUsd = null) : HttpMessageHandler
{
    internal sealed record Credential(string AccessKeyId, string SecretAccessKey, string? SessionToken,
        DateTimeOffset? Expiration)
    {
        public override string ToString() => "AWS signing credential";
    }
    private sealed record Mounted(string Provider, string Endpoint, Credential Identity);
    private static readonly Uri Metadata = new("http://169.254.169.254");
    private int countedDispatchStarted;
    internal int? CountedInputTokens { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
    {
        if (message.Method != HttpMethod.Post || message.RequestUri != route.Endpoint || message.Content == null)
            throw new HttpRequestException("Invalid Bedrock destination.");
        // Local accounting is qualified only inside the committed dedicated sender.
        if (route.LocalInputAccounting is not null)
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        if (route.RequireInputTokenCount && (dispatch is null || gateway is null || mandateDeadline is null ||
            Interlocked.Exchange(ref countedDispatchStarted, 1) != 0))
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        Credential? identity;
        try
        {
            identity = route.Authentication == "ec2-imdsv2" ? await InstanceIdentity(token) :
                await StartAsync(_ => Task.FromResult(MountedIdentity()), token);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or KeyNotFoundException
            or InvalidOperationException or FormatException)
        { identity = null; }

        var now = clock.GetUtcNow();
        if (!Valid(identity, now))
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        var content = await message.Content.ReadAsByteArrayAsync(token);
        if (route.RequireInputTokenCount)
        {
            Credential? counter;
            byte[] input;
            try
            {
                counter = ParseMounted(countCredential, route.CountTokensEndpoint);
                input = CountedInput(content, route.OutputTokens, dispatch!.Prompt);
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            if (!Valid(counter, now) || counter!.AccessKeyId == identity!.AccessKeyId ||
                counter.SessionToken == identity.SessionToken)
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            using var countReply = await SendSigned(route.CountTokensEndpoint, input, counter, now, 8192, token);
            CountedInputTokens = await ReadBoundedCount(countReply, gateway!.InputTokens, token);
            if (CountedInputTokens is not { } exactCount)
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            if (gateway.RequiresBedrockExposureBound && (reservedUsd is not { } maximum ||
                ProviderPreventiveLimits.BedrockExposure(gateway.Evidence.BedrockPricing, route,
                    gateway.PriceVersion, exactCount, route.OutputTokens, maximum, mandateDeadline!.Value) is null))
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            now = clock.GetUtcNow();
            if (!Valid(identity, now))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }
        return await SendSigned(route.Endpoint, content, identity!, now, 262144, token);
    }

    private bool Valid(Credential? identity, DateTimeOffset now) =>
        identity != null && Safe(identity.AccessKeyId, 128) && Safe(identity.SecretAccessKey, 256) &&
        (identity.SessionToken is not { } session || Safe(session, 8192)) &&
        (route.Authentication != "ec2-imdsv2" || identity.SessionToken != null) &&
        (identity.SessionToken == null || identity.Expiration != null) &&
        (mandateDeadline is { } exactDeadline
            ? identity.SessionToken != null && identity.Expiration >= exactDeadline && now < exactDeadline
            : !(identity.Expiration <= now.AddSeconds(route.TimeoutSeconds)));

    internal static byte[] CountedInput(byte[] inference, int maximumOutput, string prompt)
    {
        using var json = JsonDocument.Parse(inference, new() { AllowDuplicateProperties = false, MaxDepth = 8 });
        var root = json.RootElement;
        var messages = root.GetProperty("messages");
        var config = root.GetProperty("inferenceConfig");
        if (root.EnumerateObject().Count() != 2 || messages.GetArrayLength() != 1 ||
            config.EnumerateObject().Count() != 1 || config.GetProperty("maxTokens").GetInt32() != maximumOutput)
            throw new InvalidDataException("Only the bounded text-only Converse request can be counted.");
        var message = messages[0];
        var parts = message.GetProperty("content");
        if (message.EnumerateObject().Count() != 2 || message.GetProperty("role").GetString() != "user" ||
            parts.GetArrayLength() != 1 || parts[0].EnumerateObject().Count() != 1 ||
            parts[0].GetProperty("text").GetString() != prompt)
            throw new InvalidDataException("The inference text differs from the exact authorized CountTokens input.");
        // Take CountTokens input from the immutable inference bytes. Never
        // reconstruct the messages from a second copy of the caller prompt.
        return JsonSerializer.SerializeToUtf8Bytes(new { input = new { converse = new { messages } } });
    }

    internal static async Task<int?> ReadBoundedCount(HttpResponseMessage response, int maximum, CancellationToken token)
    {
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json" ||
            response.Content.Headers.ContentEncoding.Count != 0)
            return null;
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token),
                new() { AllowDuplicateProperties = false, MaxDepth = 3 });
            return json.RootElement is { ValueKind: JsonValueKind.Object } root &&
                root.EnumerateObject().Count() == 1 && root.TryGetProperty("inputTokens", out var count) &&
                count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var tokens) &&
                tokens > 0 && tokens <= maximum ? tokens : null;
        }
        catch (JsonException) { return null; }
    }

    private async Task<HttpResponseMessage> SendSigned(Uri endpoint, byte[] content, Credential identity,
        DateTimeOffset now, int responseLimit, CancellationToken token)
    {
        using var signed = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(content) };
        signed.Content.Headers.ContentType = new("application/json");
        Sign(signed, content, route.Region!, identity, now);
        using var client = new HttpClient(transport(endpoint)) { MaxResponseContentBufferSize = responseLimit, Timeout = Timeout.InfiniteTimeSpan };
        Task<HttpResponseMessage> Send(CancellationToken ct) => client.SendAsync(signed, ct);
        return await StartAsync(ct =>
        {
            if (exclusive is null || gateway is null || !gateway.RequiresBedrockExposureBound) return Send(ct);
            var dispatchId = dispatch!.ScheduledScope!.Dispatch;
            var deadline = mandateDeadline!.Value;
            bool Current() => gateway.ModelQualificationCurrent && Valid(identity, clock.GetUtcNow());
            return endpoint == route.CountTokensEndpoint
                ? exclusive.SendCountAsync(dispatchId, deadline, content, Current, Send, ct)
                : exclusive.SendAsync(dispatchId, deadline, content, Current, Send, ct);
        }, token);
    }

    private Task<T> StartAsync<T>(Func<CancellationToken, Task<T>> begin, CancellationToken token) =>
        dispatch is null ? begin(token) : gateway is null ? dispatch.StartProviderOperationAsync(begin, token) :
            gateway.StartQualifiedOperationAsync(dispatch, begin, token);

    private Credential? MountedIdentity() => ParseMounted(readEnvironment(route.CredentialVariable), route.Endpoint);

    private Credential? ParseMounted(string? raw, Uri endpoint)
    {
        if (raw is not { Length: > 0 and <= 16384 }) return null;
        var bound = JsonSerializer.Deserialize<Mounted>(raw, QualifiedGateway.Json);
        return bound?.Provider == route.Id && bound.Endpoint == endpoint.AbsoluteUri ? bound.Identity : null;
    }

    private async Task<Credential?> InstanceIdentity(CancellationToken token)
    {
        var tokenUri = new Uri(Metadata, "/latest/api/token");
        using var put = new HttpRequestMessage(HttpMethod.Put, tokenUri);
        put.Headers.Add("X-aws-ec2-metadata-token-ttl-seconds", "60");
        using var first = new HttpClient(transport(tokenUri)) { MaxResponseContentBufferSize = 8192, Timeout = TimeSpan.FromSeconds(2) };
        using var challenge = await StartAsync(ct => first.SendAsync(put, ct), token);
        if (challenge.StatusCode != HttpStatusCode.OK) return null;
        var nonce = await challenge.Content.ReadAsStringAsync(token);
        if (!Safe(nonce, 8192)) return null;
        var uri = new Uri(Metadata, "/latest/meta-data/iam/security-credentials/" + Uri.EscapeDataString(route.InstanceRole!));
        using var get = new HttpRequestMessage(HttpMethod.Get, uri);
        get.Headers.Add("X-aws-ec2-metadata-token", nonce);
        using var second = new HttpClient(transport(uri)) { MaxResponseContentBufferSize = 16384, Timeout = TimeSpan.FromSeconds(2) };
        using var response = await StartAsync(ct => second.SendAsync(get, ct), token);
        if (response.StatusCode != HttpStatusCode.OK) return null;
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token),
            new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 4 });
        var root = json.RootElement;
        if (root.GetProperty("Code").GetString() != "Success" || root.GetProperty("Type").GetString() != "AWS-HMAC") return null;
        return new(root.GetProperty("AccessKeyId").GetString()!, root.GetProperty("SecretAccessKey").GetString()!,
            root.GetProperty("Token").GetString(), root.GetProperty("Expiration").GetDateTimeOffset());
    }

    private static bool Safe(string? value, int maximum) => !string.IsNullOrEmpty(value) && value.Length <= maximum &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '=' or '/' or '+' or '-' or '_' or '.');

    internal static void Sign(HttpRequestMessage message, byte[] body, string region, Credential identity, DateTimeOffset now)
    {
        var uri = message.RequestUri!;
        string date = now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string timestamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var headers = new SortedDictionary<string,string>(StringComparer.Ordinal)
        {
            ["host"] = uri.Authority, ["x-amz-date"] = timestamp
        };
        if (identity.SessionToken != null) headers.Add("x-amz-security-token", identity.SessionToken);
        string canonicalPath = string.Join('/', uri.AbsolutePath.Split('/').Select(Uri.EscapeDataString));
        string names = string.Join(';', headers.Keys);
        string canonical = $"POST\n{canonicalPath}\n\n" + string.Concat(headers.Select(h => $"{h.Key}:{h.Value}\n")) +
            $"\n{names}\n{Convert.ToHexStringLower(SHA256.HashData(body))}";
        string scope = $"{date}/{region}/bedrock/aws4_request";
        string data = $"AWS4-HMAC-SHA256\n{timestamp}\n{scope}\n" +
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        byte[] key = Encoding.UTF8.GetBytes("AWS4" + identity.SecretAccessKey);
        try
        {
            foreach (var part in new[] { date, region, "bedrock", "aws4_request" })
            {
                var next = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
                CryptographicOperations.ZeroMemory(key);
                key = next;
            }
            foreach (var h in headers) message.Headers.Add(h.Key, h.Value);
            string signature = Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data)));
            message.Headers.TryAddWithoutValidation("Authorization",
                $"AWS4-HMAC-SHA256 Credential={identity.AccessKeyId}/{scope}, SignedHeaders={names}, Signature={signature}");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}

/// <summary>AWS signing credential material whose string representation never exposes secret values.</summary>
public sealed record AwsSigningCredential(string AccessKeyId, string SecretAccessKey, string? SessionToken,
    DateTimeOffset? Expiration)
{
    public override string ToString() => "AWS signing credential";
}

/// <summary>Generalized AWS SigV4 request signer supporting STS and Bedrock control-plane operations.</summary>
public static class AwsSigV4Signer
{
    private const int MaximumAccessKeyLength = 128;
    private const int MaximumSecretKeyLength = 256;
    private const int MaximumSessionTokenLength = 8192;

    public static void Sign(HttpRequestMessage message, ReadOnlySpan<byte> body, string region, string service,
        AwsSigningCredential identity, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(identity);
        if (message.RequestUri is not { IsAbsoluteUri: true } uri ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("SigV4 signing requires an absolute HTTPS request URI.", nameof(message));
        ValidateRegion(region);
        if (string.IsNullOrEmpty(service) || service.Length > 64 ||
            !service.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
            throw new ArgumentException("Invalid AWS signing service name.", nameof(service));
        if (!IsSafeCredentialValue(identity.AccessKeyId, MaximumAccessKeyLength) ||
            !IsSafeCredentialValue(identity.SecretAccessKey, MaximumSecretKeyLength) ||
            (identity.SessionToken is not null && !IsSafeCredentialValue(identity.SessionToken, MaximumSessionTokenLength)))
            throw new ArgumentException("Invalid AWS signing credential material.", nameof(identity));

        string date = now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string timestamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = uri.Authority,
            ["x-amz-date"] = timestamp
        };
        if (identity.SessionToken is not null)
            headers["x-amz-security-token"] = identity.SessionToken;

        string canonicalPath = string.IsNullOrEmpty(uri.AbsolutePath)
            ? "/"
            : string.Join('/', uri.AbsolutePath.Split('/').Select(Uri.EscapeDataString));
        string canonicalQuery = BuildCanonicalQuery(uri.Query);
        string signedHeaders = string.Join(';', headers.Keys);
        string payloadHash = Convert.ToHexStringLower(SHA256.HashData(body));
        string canonicalRequest = $"{message.Method.Method}\n{canonicalPath}\n{canonicalQuery}\n" +
            string.Concat(headers.Select(h => $"{h.Key}:{h.Value}\n")) +
            $"\n{signedHeaders}\n{payloadHash}";
        string scope = $"{date}/{region}/{service}/aws4_request";
        string stringToSign = $"AWS4-HMAC-SHA256\n{timestamp}\n{scope}\n" +
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));

        byte[] key = Encoding.UTF8.GetBytes("AWS4" + identity.SecretAccessKey);
        try
        {
            foreach (var part in new[] { date, region, service, "aws4_request" })
            {
                var next = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
                CryptographicOperations.ZeroMemory(key);
                key = next;
            }

            string signature = Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(stringToSign)));
            message.Headers.Remove("host");
            message.Headers.Remove("x-amz-date");
            message.Headers.Remove("x-amz-security-token");
            message.Headers.Remove("Authorization");
            foreach (var header in headers)
                message.Headers.TryAddWithoutValidation(header.Key, header.Value);
            message.Headers.TryAddWithoutValidation("Authorization",
                $"AWS4-HMAC-SHA256 Credential={identity.AccessKeyId}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static HttpRequestMessage CreateStsGetCallerIdentityRequest(string region,
        AwsSigningCredential identity, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ValidateRegion(region);
        byte[] body = Encoding.UTF8.GetBytes("Action=GetCallerIdentity&Version=2011-06-15");
        var endpoint = new Uri($"https://sts.{region}.amazonaws.com/");
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new("application/x-www-form-urlencoded");
        try
        {
            Sign(request, body, region, "sts", identity, now);
            return request;
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    public static HttpRequestMessage CreateBedrockControlPlaneRequest(HttpMethod method, Uri endpoint,
        ReadOnlySpan<byte> body, string region, AwsSigningCredential identity, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(identity);
        ValidateRegion(region);
        if (method != HttpMethod.Get && method != HttpMethod.Post)
            throw new ArgumentException("Bedrock control-plane requests support GET and POST only.", nameof(method));
        if (!endpoint.IsAbsoluteUri ||
            !string.Equals(endpoint.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(endpoint.Host, $"bedrock.{region}.amazonaws.com", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Endpoint must target the regional HTTPS Bedrock control plane.", nameof(endpoint));

        var request = new HttpRequestMessage(method, endpoint);
        if (method == HttpMethod.Post || !body.IsEmpty)
        {
            request.Content = new ByteArrayContent(body.ToArray());
            request.Content.Headers.ContentType = new("application/json");
        }
        try
        {
            Sign(request, body, region, "bedrock", identity, now);
            return request;
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    internal static bool IsValidRegion(string? region) =>
        region is { Length: >= 8 and <= 20 } &&
        char.IsAsciiDigit(region[^1]) &&
        !region.StartsWith("cn-", StringComparison.OrdinalIgnoreCase) &&
        region.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    internal static bool IsSafeCredentialValue(string? value, int maximum) =>
        !string.IsNullOrEmpty(value) && value.Length <= maximum &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '=' or '/' or '+' or '-' or '_' or '.');

    private static void ValidateRegion(string? region)
    {
        if (!IsValidRegion(region))
            throw new ArgumentException("Invalid or unsupported AWS region.", nameof(region));
    }

    private static string BuildCanonicalQuery(string rawQuery)
    {
        if (string.IsNullOrEmpty(rawQuery))
            return string.Empty;
        return string.Join('&', rawQuery.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part =>
            {
                var idx = part.IndexOf('=');
                var key = idx >= 0
                    ? Uri.EscapeDataString(Uri.UnescapeDataString(part[..idx]))
                    : Uri.EscapeDataString(Uri.UnescapeDataString(part));
                var value = idx >= 0
                    ? Uri.EscapeDataString(Uri.UnescapeDataString(part[(idx + 1)..]))
                    : string.Empty;
                return (key, value);
            })
            .OrderBy(p => p.key, StringComparer.Ordinal)
            .ThenBy(p => p.value, StringComparer.Ordinal)
            .Select(p => $"{p.key}={p.value}"));
    }
}
