using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Orchestrix.Worker.Inference;

internal static class ChatGptRegistrationChecks
{
    internal static async Task RunAsync()
    {
        var now = DateTimeOffset.UnixEpoch.AddYears(50);
        using var signer = RSA.Create(2048);
        using var foreign = RSA.Create(2048);
        var route = new NativeInferenceRoute("synthetic", NativeInferenceRoute.ChatGpt, "test-model", "registered-oauth", 4096, 100, 5);
        var callback = new Uri("http://127.0.0.1:15342/auth/callback");
        string host = "urn:uuid:" + Guid.NewGuid().ToString("D");
        ChatGptRegistration.Session? saved = null;
        string? nonce = null, challenge = null;
        string scenario = "";
        int posts = 0;
        foreach (var name in new[] { "new", "return", "wrong-state", "wrong-client", "reused-client", "foreign-key", "wrong-aud", "expired", "no-consent", "different-user" })
        {
            scenario = name;
            var attempt = new ChatGptRegistration(route, callback, host, saved, Fixture, new FixtureClock(now));
            var auth = QueryHelpers.ParseQuery(attempt.Authorization.Query);
            if (auth["ext_agent_host_id"] != host || auth["client_id"] != (saved?.IssuedClientId ?? "dynamic_agent_client") ||
                (saved == null) != auth.ContainsKey("agent_name_hint") || auth["code_challenge_method"] != "S256")
                throw new Exception("Incorrect registration binding.");
            nonce = auth["nonce"].ToString();
            challenge = auth["code_challenge"].ToString();
            var redirect = new Uri(QueryHelpers.AddQueryString(callback.AbsoluteUri, new Dictionary<string,string?>
            {
                ["code"] = "fixture", ["state"] = name == "wrong-state" ? "foreign" : auth["state"].ToString(),
                ["client_id"] = name == "wrong-client" ? "foreign" : name == "reused-client" ? "dynamic_agent_client" : "fixture-client"
            }));
            int before = posts;
            if (name is "new" or "return")
            {
                saved = await attempt.CompleteAsync(redirect, default);
                await Denied(() => attempt.CompleteAsync(redirect, default));
            }
            else await Denied(() => attempt.CompleteAsync(redirect, default));
            if (posts - before != (name is "wrong-state" or "wrong-client" or "reused-client" ? 0 : 1)) throw new Exception("Unexpected token exchange.");
        }
        if (saved == null) throw new Exception("Missing synthetic registration.");
        scenario = "refresh";
        var after = new FixtureClock(now.AddSeconds(3590));
        var refreshAttempt = new ChatGptRegistration(route, callback, host, saved, Fixture, after);
        var refreshed = await refreshAttempt.RefreshAsync(default);
        if (refreshed.RefreshToken != "replacement" || refreshed.IssuedClientId != saved.IssuedClientId ||
            refreshed.Subject != saved.Subject) throw new Exception("Incorrect rotating token replacement.");
        if (!OperatingSystem.IsWindows())
        {
            var dir = Directory.CreateTempSubdirectory("orchestrix-v03-auth-");
            try
            {
                var path = new DirectoryInfo(dir.FullName).FullName;
                if (path.StartsWith("/var/", StringComparison.Ordinal) && OperatingSystem.IsMacOS()) path = "/private" + path;
                var store = new ChatGptCredentialStore(path, route);
                store.Replace(saved);
                store.Replace(refreshed);
                if (store.Credential() == null || store.ReadSession()?.RefreshToken != "replacement") throw new Exception("Lost registration.");
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead);
                try { _ = new ChatGptCredentialStore(path, route); throw new Exception("Overbroad directory accepted."); }
                catch (InvalidDataException) { }
            }
            finally { dir.Delete(true); }
        }
        Console.WriteLine("PASS ChatGPT OAuth registration, PKCE, identity, consent and rotation fixtures");

        HttpMessageHandler Fixture(Uri uri) => new Handler(async (message, token) =>
        {
            object data;
            if (message.Method == HttpMethod.Post)
            {
                posts++;
                var fields = QueryHelpers.ParseQuery(await message.Content!.ReadAsStringAsync(token));
                if (uri.AbsoluteUri != "https://auth.openai.com/api/accounts/oauth/token" || fields["resource"] != "https://api.openai.com/v1" ||
                    fields["client_id"] != "fixture-client" || fields.ContainsKey("client_secret")) throw new Exception("Incorrect exchange destination.");
                if (scenario == "refresh")
                {
                    if (fields["grant_type"] != "refresh_token" || fields["refresh_token"] != "renew" || fields.ContainsKey("scope"))
                        throw new Exception("Incorrect refresh request.");
                }
                else if (fields["redirect_uri"] != callback.AbsoluteUri || fields["grant_type"] != "authorization_code" ||
                    WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(fields["code_verifier"].ToString()))) != challenge)
                    throw new Exception("Incorrect PKCE or callback.");
                string header = Part(new { alg = "RS256", kid = "fixture-key" });
                string body = Part(new { iss = ChatGptRegistration.Issuer, aud = scenario == "wrong-aud" ? "bad" : "fixture-client",
                    sub = scenario == "different-user" ? "different" : "fixture-user", nonce, iat = now.ToUnixTimeSeconds(),
                    exp = (scenario == "expired" ? now : now.AddMinutes(2)).ToUnixTimeSeconds() });
                string unsigned = header + "." + body;
                string id = unsigned + "." + WebEncoders.Base64UrlEncode((scenario == "foreign-key" ? foreign : signer)
                    .SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                data = new { id_token = id, access_token = "access", refresh_token = scenario == "refresh" ? "replacement" : "renew",
                    scope = scenario == "no-consent" ? "openid" : "offline_access resource.invoke chatgpt.tokens.use.direct openid",
                    expires_in = 3600, token_type = "Bearer" };
            }
            else
            {
                if (uri.AbsoluteUri != "https://auth.openai.com/.well-known/jwks.json" || message.Headers.Authorization != null)
                    throw new Exception("Foreign JWKS request.");
                var key = signer.ExportParameters(false);
                data = new { keys = new[] { new { kty = "RSA", alg = "RS256", kid = "fixture-key", use = "sig",
                    n = WebEncoders.Base64UrlEncode(key.Modulus!), e = WebEncoders.Base64UrlEncode(key.Exponent!) } } };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json") };
        });
    }

    private static string Part<T>(T value) => WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(value));
    private static async Task Denied(Func<Task<ChatGptRegistration.Session>> invoke)
    {
        try { await invoke(); } catch (InvalidDataException) { return; }
        throw new Exception("Unverified OAuth registration accepted.");
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }
}
