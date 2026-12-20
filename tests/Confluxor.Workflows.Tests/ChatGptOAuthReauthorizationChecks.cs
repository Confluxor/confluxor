using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Worker.Inference;
using Confluxor.Core.Workflows;
using Microsoft.AspNetCore.WebUtilities;

internal static class ChatGptOAuthReauthorizationChecks
{
    private const string Client = "oaiapp_synthetic";
    private const string Host = "urn:uuid:00000000-0000-4000-8000-000000000001";
    private const string Subject = "synthetic-user";
    private const string Scopes = "chatgpt.tokens.use.direct email offline_access openid profile resource.invoke";

    internal static async Task RunAsync()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var signer = RSA.Create(2048);
        using var foreignSigner = RSA.Create(2048);
        (string Name, string? Stage)[] cases =
        [
            ("array", null), ("string", null),
            ("issuer", "IdentityTokenIssuer"), ("audience", "IdentityTokenAudience"),
            ("algorithm", "IdentityTokenHeader"), ("kid", "IdentityTokenKey"),
            ("signature", "IdentityTokenSignature"), ("nonce", "IdentityTokenNonce"),
            ("expired", "IdentityTokenLifetime"), ("future-iat", "IdentityTokenLifetime"),
            ("claim-type", "IdentityTokenLifetime"), ("subject-type", "IdentityTokenSubject"),
            ("grant", "GrantedPermissions"), ("refresh-token", "GrantedPermissions"),
            ("missing-id-token", "IdentityToken"), ("jwks", "SigningKeys"),
            ("different-client", "CallbackWait"), ("missing-registration", "CredentialStore")
        ];

        foreach (var (name, stage) in cases)
        {
            var directory = Directory.CreateTempSubdirectory("confluxor-oauth-reauth-");
            var path = directory.FullName;
            if (OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal)) path = "/private" + path;
            try
            {
                var hostPath = Path.Combine(path, "host.json");
                File.WriteAllText(hostPath, JsonSerializer.Serialize(Host));
                File.SetUnixFileMode(hostPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                var route = new NativeInferenceRoute("synthetic", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth", 65536, 8192, 30);
                var store = new ChatGptCredentialStore(path, route);
                if (name != "missing-registration") store.RetainIssuedClient(Host, Client);

                string? nonce = null, challenge = null;
                int browserCalls = 0, tokenCalls = 0, keyCalls = 0;
                var previous = Console.Error;
                using var error = new StringWriter();
                Console.SetError(error);
                int result;
                try
                {
                    result = await ChatGptCredentialStore.Run("provider-reauthorize", path, route.Id, route.Model,
                        endpoint => new Handler(async (request, ct) =>
                        {
                            if (endpoint == ChatGptRegistration.KeysEndpoint && request.Method == HttpMethod.Get)
                            {
                                keyCalls++;
                                if (name == "jwks") return Response(HttpStatusCode.ServiceUnavailable, new { error = "synthetic" });
                                var key = signer.ExportParameters(false);
                                return Response(HttpStatusCode.OK, new { keys = new[] { new {
                                    kid = "issuer-key", kty = "RSA", alg = "RS256", use = "sig",
                                    n = WebEncoders.Base64UrlEncode(key.Modulus!), e = WebEncoders.Base64UrlEncode(key.Exponent!)
                                } } });
                            }

                            if (endpoint != ChatGptRegistration.TokenEndpoint || request.Method != HttpMethod.Post)
                                throw new Exception("Unexpected OAuth endpoint.");
                            tokenCalls++;
                            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
                            var actualChallenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString())));
                            if (form["client_id"] != Client || form["code"] != "synthetic-code" || challenge != actualChallenge ||
                                form["resource"] != "https://api.openai.com/v1" || form["grant_type"] != "authorization_code")
                                throw new Exception("Saved client or PKCE binding was lost.");

                            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                            var claims = new Dictionary<string, object>
                            {
                                ["iss"] = name == "issuer" ? "https://foreign.invalid" : ChatGptRegistration.Issuer,
                                ["aud"] = name == "string" ? Client : new[] { name == "audience" ? "foreign-client" : Client },
                                ["sub"] = name == "subject-type" ? 42 : Subject,
                                ["nonce"] = name == "nonce" ? "foreign-nonce" : nonce!,
                                ["iat"] = name == "claim-type" ? "not-an-integer" : name == "future-iat" ? now + 60 : now - 2,
                                ["exp"] = name == "expired" ? now - 1 : now + 300
                            };
                            var header = Part(new { alg = name == "algorithm" ? "none" : "RS256",
                                kid = name == "kid" ? "foreign-key" : "issuer-key" });
                            var signingInput = header + "." + Part(claims);
                            var keyForToken = name == "signature" ? foreignSigner : signer;
                            var jwt = signingInput + "." + WebEncoders.Base64UrlEncode(keyForToken.SignData(
                                Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                            var tokens = new Dictionary<string, object>
                            {
                                ["access_token"] = "synthetic-access", ["token_type"] = "Bearer", ["expires_in"] = 3600,
                                ["scope"] = name == "grant" ? "offline_access resource.invoke" : Scopes,
                                ["earliest_refresh_at"] = now + 3000
                            };
                            if (name != "refresh-token") tokens["refresh_token"] = "synthetic-refresh";
                            if (name != "missing-id-token") tokens["id_token"] = jwt;
                            return Response(HttpStatusCode.OK, tokens);
                        }),
                        async (authorize, ct) =>
                        {
                            browserCalls++;
                            var query = QueryHelpers.ParseQuery(authorize.Query);
                            if (query["client_id"] != Client || query["ext_agent_host_id"] != Host || query.ContainsKey("agent_name_hint"))
                                throw new Exception("Reauthorization attempted a new client or host.");
                            nonce = query["nonce"].ToString();
                            challenge = query["code_challenge"].ToString();
                            var callback = QueryHelpers.AddQueryString(query["redirect_uri"].ToString(), new Dictionary<string, string?>
                            {
                                ["code"] = "synthetic-code", ["state"] = query["state"].ToString(),
                                ["client_id"] = name == "different-client" ? "foreign-client" : null
                            });
                            using var browser = new HttpClient(new SocketsHttpHandler { UseProxy = false });
                            using var response = await browser.GetAsync(callback, ct);
                            if (name == "different-client")
                            {
                                if (response.StatusCode != HttpStatusCode.BadRequest)
                                    throw new Exception("The foreign client callback did not receive an HTTP denial.");
                                // End the synthetic browser interaction without waiting for the enrollment deadline.
                                throw new OperationCanceledException();
                            }
                            response.EnsureSuccessStatusCode();
                        });
                }
                finally { Console.SetError(previous); }

                var session = store.ReadSession();
                if (stage == null)
                {
                    if (result != 0 || browserCalls != 1 || tokenCalls != 1 || keyCalls != 1 ||
                        session?.Subject != Subject || session.IssuedClientId != Client || session.HostId != Host ||
                        !session.GrantedScopes.Contains("chatgpt.tokens.use.direct") ||
                        session.AccessToken != "synthetic-access" || session.RefreshToken != "synthetic-refresh" ||
                        store.ReadPendingIssuedClient(Host) != null)
                        throw new Exception("Validated account and subscription grant were not persisted correctly.");
                    var file = Directory.GetFiles(path, "CONFLUXOR_INFERENCE_*.json").Single();
                    if (File.GetUnixFileMode(file) != (UnixFileMode.UserRead | UnixFileMode.UserWrite))
                        throw new Exception("Credential persistence was not owner-only.");
                }
                else
                {
                    if (result != 1 || session != null || !error.ToString().Contains($"at {stage}:") ||
                        error.ToString().Contains("synthetic-", StringComparison.Ordinal))
                        throw new Exception($"Failure {name} was not fenced at {stage}.");
                    if (name == "missing-registration" && (browserCalls != 0 || tokenCalls != 0) ||
                        name == "different-client" && tokenCalls != 0 ||
                        name != "missing-registration" && store.ReadPendingIssuedClient(Host) != Client)
                        throw new Exception("A refusal did not preserve the exact registration boundary.");
                }

                Console.WriteLine($"PASS OAuth downstream {name}");
            }
            finally { directory.Delete(true); }
        }
        await VerifyDurableRefresh();
        await VerifyBuildRefreshWindow();
        Console.WriteLine("PASS ChatGPT OAuth downstream reauthorization (23 checks)");
    }

    private static async Task VerifyBuildRefreshWindow()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var custody = Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_CUSTODY") ?? AppContext.BaseDirectory;
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var directory = new RefreshFixture(custody, mode | UnixFileMode.UserExecute);
        var route = new NativeInferenceRoute("synthetic", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth", 65536, 8192, 30);
        var clock = new RefreshClock(DateTimeOffset.UtcNow);
        string hostPath = Path.Combine(directory.Path, "host.json");
        using (var output = new FileStream(hostPath, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = mode }))
            JsonSerializer.Serialize(output, Host);
        var prior = new ChatGptRegistration.Session(route.Id, route.Model, Host, Client, Subject,
            "synthetic-access", "synthetic-prior-refresh", clock.Now.AddSeconds(310).AddTicks(1), Scopes.Split(' '));
        var store = new ChatGptCredentialStore(directory.Path, route);
        store.Replace(prior);
        var providerStage = new BuildStageLimits(60, 300, 360, 2, 2);
        var stages = Enumerable.Repeat(providerStage, Enum.GetValues<BuildStage>().Length).ToArray();
        stages[(int)BuildStage.Author - 1] = providerStage with { StartToCloseSeconds = 240 };
        var inventory = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1,
            policies = new[] { new
            {
                id = Guid.NewGuid(), workspace = Guid.NewGuid(), project = Guid.NewGuid(), repository = Guid.NewGuid(),
                sourceKind = "local-git", sourcePolicy = new string('a', 64), executionPolicy = new string('b', 64),
                principals = new[] { Guid.NewGuid() },
                buildPolicy = new BuildExecutionPolicy(1, 3600, null, 4096, 1024, 4096, 4096, 65536, 0m, 0m, 1, [.. stages])
            } }
        }, QualifiedGateway.Json);
        var path = Path.Combine(directory.Path, "build-policies.json");
        using (var output = new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = mode }))
            output.Write(inventory);
        var pin = Convert.ToHexStringLower(SHA256.HashData(inventory));
        int requests = 0;
        HttpMessageHandler Transport(Uri endpoint) => new Handler((request, _) =>
        {
            if (endpoint != ChatGptRegistration.TokenEndpoint || request.Method != HttpMethod.Post)
                throw new Exception("Unexpected proactive refresh endpoint.");
            requests++;
            return Task.FromResult(Response(HttpStatusCode.OK, new { access_token = "synthetic-next-access",
                refresh_token = "synthetic-next-refresh", token_type = "Bearer", expires_in = 3600, scope = Scopes }));
        });

        Task<int> Refresh(string policyPin) => ChatGptCredentialStore.Run("provider-refresh", directory.Path, route.Id,
            route.Model, Transport, buildPolicyInventory: (path, policyPin), clock: clock);
        if (await Refresh(new string('f', 64)) != 1 || await Refresh(pin) != 1 || requests != 0)
            throw new Exception("A bad pin or an early refresh must not contact the issuer.");
        clock.Now = clock.Now.AddTicks(1);
        if (await ChatGptCredentialStore.Run("provider-refresh", directory.Path, route.Id, route.Model, Transport, clock: clock) != 1 ||
            await Refresh(pin) != 0 || requests != 1 || store.ReadSession()?.RefreshToken != "synthetic-next-refresh")
            throw new Exception("The pinned Build horizon must allow refresh at the exact boundary and keep the legacy window.");
        Console.WriteLine("PASS Pinned Build policy opens OAuth refresh at its largest active stage budget plus the settlement margin");
    }

    private sealed class RefreshClock(DateTimeOffset now) : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task VerifyDurableRefresh()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var custody = Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_CUSTODY") ?? AppContext.BaseDirectory;
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var directory = new RefreshFixture(custody, mode | UnixFileMode.UserExecute);
        var route = new NativeInferenceRoute("synthetic", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth", 65536, 8192, 30);
        string hostPath = Path.Combine(directory.Path, "host.json");
        using (var output = new FileStream(hostPath, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = mode }))
            JsonSerializer.Serialize(output, Host);
        var store = new ChatGptCredentialStore(directory.Path, route);
        var prior = new ChatGptRegistration.Session(route.Id, route.Model, Host, Client, Subject,
            "synthetic-expired", "synthetic-prior-refresh", DateTimeOffset.UtcNow.AddMinutes(-1), Scopes.Split(' '));
        store.Replace(prior);
        string pending = Path.Combine(directory.Path, route.CredentialVariable + ".json.refresh-pending");
        int requests = 0;
        HttpMessageHandler Transport(Uri endpoint, bool succeed) => new Handler((request, _) =>
        {
            requests++;
            if (endpoint != ChatGptRegistration.TokenEndpoint || request.Method != HttpMethod.Post ||
                !File.Exists(pending) || File.GetUnixFileMode(pending) != mode ||
                store.ReadSession()?.RefreshToken != prior.RefreshToken)
                throw new Exception("Refresh contacted the provider without the private pending receipt and prior grant.");
            return Task.FromResult(succeed
                ? Response(HttpStatusCode.OK, new { access_token = "synthetic-refreshed", refresh_token = "synthetic-rotated",
                    token_type = "Bearer", expires_in = 3600, scope = Scopes })
                : Response(HttpStatusCode.ServiceUnavailable, new { error = "synthetic" }));
        });

        int failed = await ChatGptCredentialStore.Run("provider-refresh", directory.Path, route.Id, route.Model, uri => Transport(uri, false));
        int repeated = await ChatGptCredentialStore.Run("provider-refresh", directory.Path, route.Id, route.Model, uri => Transport(uri, false));
        if (failed != 1 || repeated != 1 || requests != 1 || !File.Exists(pending) || store.ReadSession()?.RefreshToken != prior.RefreshToken)
            throw new Exception("Uncertain refresh did not retain the private fence or allowed a duplicate request.");
        Console.WriteLine("PASS OAuth refresh retains its private pending receipt and blocks replay after failure");

        // Replace the synthetic grant after modelling independent reconciliation.
        File.Delete(pending);
        prior = prior with { RefreshToken = "synthetic-independent-refresh" };
        store.Replace(prior);
        int completed = await ChatGptCredentialStore.Run("provider-refresh", directory.Path, route.Id, route.Model, uri => Transport(uri, true));
        if (completed != 0 || requests != 2 || File.Exists(pending) || store.ReadSession()?.RefreshToken != "synthetic-rotated")
            throw new Exception("Successful refresh did not replace the grant and clear the pending receipt.");
        Console.WriteLine("PASS OAuth refresh commits the rotated grant before clearing its private pending receipt");

        var sessionFile = pending[..^".refresh-pending".Length];
        var priorDigest = DedicatedProviderSender.Digest(JsonSerializer.SerializeToUtf8Bytes(prior, QualifiedGateway.Json));
        var committedDigest = DedicatedProviderSender.Digest(File.ReadAllBytes(sessionFile));
        void WriteCompletion(string replacementDigest)
        {
            using var marker = new FileStream(pending, new FileStreamOptions
            { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = mode });
            JsonSerializer.Serialize(marker, new { Version = 1, PreviousSessionSha256 = priorDigest, ReplacementSessionSha256 = replacementDigest },
                QualifiedGateway.Json);
        }
        WriteCompletion(committedDigest);
        int recovered = await ChatGptCredentialStore.Run("provider-refresh", directory.Path, route.Id, route.Model, uri => Transport(uri, false));
        if (recovered != 0 || requests != 2 || File.Exists(pending) || store.ReadSession()?.RefreshToken != "synthetic-rotated")
            throw new Exception("An exact committed refresh was not recovered locally without a token request.");

        WriteCompletion(new string('A', 64));
        int incomplete = await ChatGptCredentialStore.Run("provider-refresh", directory.Path, route.Id, route.Model, uri => Transport(uri, false));
        if (incomplete != 1 || requests != 2 || !File.Exists(pending) || store.ReadSession()?.RefreshToken != "synthetic-rotated")
            throw new Exception("A completion marker without its exact credential did not remain fenced.");
        Console.WriteLine("PASS OAuth recovery clears only an exact committed replacement without replaying a token request");
        File.Delete(pending);

        prior = prior with { RefreshToken = "synthetic-third-refresh" };
        store.Replace(prior);
        string detached = directory.Path + "-retained";
        try
        {
            int replaced = await ChatGptCredentialStore.Run("provider-refresh", directory.Path, route.Id, route.Model,
                endpoint => new Handler((request, _) =>
                {
                    if (endpoint != ChatGptRegistration.TokenEndpoint || request.Method != HttpMethod.Post || !File.Exists(pending))
                        throw new Exception("Refresh started without an exact endpoint or retained fence.");
                    Directory.Move(directory.Path, detached);
                    Directory.CreateDirectory(directory.Path, mode | UnixFileMode.UserExecute);
                    return Task.FromResult(Response(HttpStatusCode.OK, new { access_token = "synthetic-detached-access",
                        refresh_token = "synthetic-detached-refresh", token_type = "Bearer", expires_in = 3600, scope = Scopes }));
                }));
            var retained = new ChatGptCredentialStore(detached, route);
            if (replaced != 1 || Directory.EnumerateFileSystemEntries(directory.Path).Any() ||
                retained.ReadSession()?.RefreshToken != "synthetic-detached-refresh" ||
                !File.Exists(Path.Combine(detached, Path.GetFileName(pending))))
                throw new Exception("Refresh crossed the detached registration descriptor or cleared its recovery fence.");
            Console.WriteLine("PASS OAuth refresh retains returned grant and fence on a detached registration directory");
        }
        finally
        {
            if (Directory.Exists(detached)) Directory.Delete(detached, recursive: true);
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private sealed class RefreshFixture(string custody, UnixFileMode mode) : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateDirectory(System.IO.Path.Combine(custody,
            $"oauth-refresh-{Guid.NewGuid():N}"), mode);
        internal string Path => directory.FullName;
        public void Dispose() => directory.Delete(true);
    }

    private static string Part<T>(T value) => WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(value));

    private static HttpResponseMessage Response<T>(HttpStatusCode status, T data) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
