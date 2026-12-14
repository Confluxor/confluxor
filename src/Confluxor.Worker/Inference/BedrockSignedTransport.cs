using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;

namespace Confluxor.Worker.Inference;

internal sealed class BedrockSignedTransport(NativeInferenceRoute route, TimeProvider clock,
    Func<string, string?> readEnvironment, Func<Uri, HttpMessageHandler> transport,
    ExecutionRequest? dispatch = null, QualifiedGateway? gateway = null, DateTimeOffset? mandateDeadline = null) : HttpMessageHandler
{
    internal sealed record Credential(string AccessKeyId, string SecretAccessKey, string? SessionToken,
        DateTimeOffset? Expiration)
    {
        public override string ToString() => "AWS signing credential";
    }
    private sealed record Mounted(string Provider, string Endpoint, Credential Identity);
    private static readonly Uri Metadata = new("http://169.254.169.254");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
    {
        if (message.Method != HttpMethod.Post || message.RequestUri != route.Endpoint || message.Content == null)
            throw new HttpRequestException("Invalid Bedrock destination.");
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
        if (identity == null || !Safe(identity.AccessKeyId, 128) || !Safe(identity.SecretAccessKey, 256) ||
            identity.SessionToken is { } session && !Safe(session, 8192) ||
            route.Authentication == "ec2-imdsv2" && identity.SessionToken == null ||
            (identity.SessionToken != null && identity.Expiration == null) ||
            (mandateDeadline is { } exactDeadline
                ? identity.SessionToken is null || identity.Expiration is not { } expires ||
                    now >= exactDeadline || expires < exactDeadline
                : identity.Expiration <= now.AddSeconds(route.TimeoutSeconds)))
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        var content = await message.Content.ReadAsByteArrayAsync(token);
        using var signed = new HttpRequestMessage(HttpMethod.Post, route.Endpoint) { Content = new ByteArrayContent(content) };
        signed.Content.Headers.ContentType = new("application/json");
        Sign(signed, content, route.Region!, identity, now);
        using var client = new HttpClient(transport(route.Endpoint)) { MaxResponseContentBufferSize = 262144, Timeout = Timeout.InfiniteTimeSpan };
        return await StartAsync(ct => client.SendAsync(signed, ct), token);
    }

    private Task<T> StartAsync<T>(Func<CancellationToken, Task<T>> begin, CancellationToken token) =>
        dispatch is null ? begin(token) : gateway is null ? dispatch.StartProviderOperationAsync(begin, token) :
            gateway.StartQualifiedOperationAsync(dispatch, begin, token);

    private Credential? MountedIdentity()
    {
        var raw = readEnvironment(route.CredentialVariable);
        if (raw is not { Length: > 0 and <= 16384 }) return null;
        var bound = JsonSerializer.Deserialize<Mounted>(raw, QualifiedGateway.Json);
        return bound?.Provider == route.Id && bound.Endpoint == route.Endpoint.AbsoluteUri ? bound.Identity : null;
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
