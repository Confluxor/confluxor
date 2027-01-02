using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.CredentialGuard;

/// <summary>
/// The guard put together from its settings file, as its program does it, against the simulated OpenAI of the list checks.
/// A part that did not get the configured connection rules would not reach that server at all, so each check also counts
/// the connections there.
/// </summary>
internal static class ServiceChecks
{
    internal static async Task Run(ListChecks.Pki pki)
    {
        await SignInChecks.Check("the configured guard signs in, renews, checks the model and signs out with the lists", async () =>
        {
            await using var world = new World(pki, ListChecks.Lists(pki));
            SignInChecks.Require(await world.SignIn(seconds: 2) == "completed", "sign-in");
            await world.Confirm();
            await Task.Delay(TimeSpan.FromSeconds(2.1)); // The first token is over.
            var token = await world.Ask(GuardOperation.Token);
            SignInChecks.Require(token.Details?.GetProperty("accessToken").GetString() == "access-renewed", "renewal");
            SignInChecks.Require((await world.Ask(GuardOperation.Renew)).Details?.GetProperty("proof").GetString() is { Length: > 0 }, "proof");
            SignInChecks.Require(await world.SignOut() == "confirmed", "sign-out");
            var seen = string.Join(" | ", world.OpenAi.Seen);
            SignInChecks.Require(seen == "POST /api/accounts/oauth/token authorization_code | GET /.well-known/jwks.json | " +
                "POST /api/accounts/oauth/token refresh_token | GET /v1/models | GET /.well-known/openid-configuration | POST /end", seen);
            SignInChecks.Require(world.OpenAi.Connections == 6, "connections " + world.OpenAi.Connections);
        });

        // Without lists
        foreach (var (reason, lists) in new (string, Func<string?>)[] { ("the lists are missing", SignInChecks.Folder), ("the setting is off", () => null) })
            await SignInChecks.Check($"when {reason}, the configured guard sends nothing for a sign-in", async () =>
            {
                await using var world = new World(pki, lists());
                await world.Refused(async () => SignInChecks.Require(await world.SignIn() == "failed", "signed in"));
            });
        await SignInChecks.Check("when the lists are missing, the configured guard sends nothing for a renewal", async () =>
        {
            await using var world = new World(pki, ListChecks.Lists(pki));
            SignInChecks.Require(await world.SignIn(seconds: 2) == "completed", "sign-in");
            world.RemoveLists();
            await Task.Delay(TimeSpan.FromSeconds(2.1));
            await world.Refused(async () => SignInChecks.Require((await world.Ask(GuardOperation.Token)).Refusal == GuardRefusal.Unavailable, "renewed"));
        });
        await SignInChecks.Check("when the lists are missing, the configured guard sends nothing for the model check and signs no proof", async () =>
        {
            await using var world = new World(pki, ListChecks.Lists(pki));
            SignInChecks.Require(await world.SignIn() == "completed", "sign-in");
            await world.Confirm();
            world.RemoveLists();
            await world.Refused(async () => SignInChecks.Require((await world.Ask(GuardOperation.Renew)).Refusal == GuardRefusal.Unavailable, "proof"));
        });
        await SignInChecks.Check("when the lists are missing, the configured guard sends nothing for a sign-out and says so", async () =>
        {
            await using var world = new World(pki, ListChecks.Lists(pki));
            SignInChecks.Require(await world.SignIn() == "completed", "sign-in");
            world.RemoveLists();
            await world.Refused(async () => SignInChecks.Require(await world.SignOut() == "unconfirmed", "confirmed"));
        });
    }

    /// <summary>One configured guard with its owner, the owner's browser and OpenAI.</summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly ECDsa owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly SignInChecks.Provider pages = new(); // Only its answers are used, not its server.
        private readonly GuardService guard;
        private readonly string? lists;
        internal ListChecks.Server OpenAi { get; }

        internal World(ListChecks.Pki pki, string? lists)
        {
            this.lists = lists;
            OpenAi = new(pki) { Route = Answer };
            var point = owner.ExportParameters(false).Q;
            var (sender, installed, settings) = (SignInChecks.Folder(), SignInChecks.Folder(), Path.Combine(SignInChecks.Folder(), "settings.json"));
            foreach (var file in new[] { Path.Combine(sender, "sender"), Path.Combine(installed, "tls"), Path.Combine(installed, "limit") }) Write(file, "x");
            Write(settings, new JsonObject
            {
                ["version"] = 1, ["ownerUserId"] = 501, ["senderUserId"] = 498, ["guardUserId"] = 499, ["socketDirectory"] = "/run/guard",
                ["signInDirectory"] = SignInChecks.Folder(), ["proofKeyDirectory"] = SignInChecks.Folder(),
                ["ownerApprovalKey"] = Base64Url.EncodeToString([4, .. point.X!, .. point.Y!]),
                ["proof"] = new JsonObject { ["deployment"] = Guid.NewGuid(), ["provider"] = "chatgpt-direct", ["model"] = "model-1",
                    ["routeSha256"] = new string('A', 64), ["destination"] = "https://api.openai.com/v1/responses", ["senderDirectory"] = sender,
                    ["tlsHelperFile"] = Path.Combine(installed, "tls"), ["networkLimitFile"] = Path.Combine(installed, "limit") },
                ["revocationListDirectory"] = lists
            }.ToJsonString());
            // The real rules. Only the address and the trusted root are changed.
            guard = new(GuardConfiguration.Load(settings), sender, OpenAi.Connect, handler =>
            {
                handler.SslOptions.CertificateChainPolicy!.TrustMode = X509ChainTrustMode.CustomRootTrust;
                handler.SslOptions.CertificateChainPolicy.CustomTrustStore.Add(pki.Root);
            });
        }

        internal void RemoveLists() => Array.ForEach(Directory.GetFiles(lists!), File.Delete);

        internal async Task<GuardReply> Ask(GuardOperation operation, object? details = null) =>
            await guard.Handlers[operation](new("chatgpt", operation, details is null ? null : JsonSerializer.SerializeToElement(details)), default);

        /// <summary>The guard tried to connect, and the server got no request.</summary>
        internal async Task Refused(Func<Task> body)
        {
            var (requests, connections) = (OpenAi.Seen.Count, OpenAi.Connections);
            await body();
            SignInChecks.Require(OpenAi.Connections > connections, "no connection");
            SignInChecks.Require(OpenAi.Seen.Count == requests, "sent");
        }

        /// <summary>The whole sign-in, with the owner's approval and the browser's way back. Returns its result.</summary>
        internal async Task<string?> SignIn(int seconds = 7200)
        {
            var link = new Uri((await Approve(GuardOperation.SignIn, "sign-in")).GetProperty("link").GetString()!);
            var flow = new NewSignInChecks.Flow { OpenAi = pages, Kept = null!, New = null!, Clock = new(), Home = "", Tokens = tokens => tokens["expires_in"] = seconds };
            flow.Follow(link);
            using var browser = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            using var page = await browser.GetAsync($"{flow.Asked["redirect_uri"]}?code=code-1&client_id={flow.Client}&state={flow.Asked["state"]}");
            return (await Status()).GetProperty("lastAttempt").GetProperty("result").GetString();
        }

        internal Task Confirm() => Approve(GuardOperation.Confirm, "confirm");

        internal async Task<string?> SignOut()
        {
            await Begin(GuardOperation.SignOut);
            for (var attempt = 0; attempt < 300; attempt++, await Task.Delay(50))
                if (await Status() is var status && status.GetProperty("state").GetString() == "signed-out") return status.GetProperty("remoteSignOut").GetString();
            throw new TimeoutException("sign-out");
        }

        private async Task<JsonElement> Status() => (await Ask(GuardOperation.Status)).Details!.Value;

        private async Task<Guid> Begin(GuardOperation operation)
        {
            var number = Guid.NewGuid();
            var reply = await Ask(operation, new { operation = number, revision = (await Status()).GetProperty("revision").GetString() });
            SignInChecks.Require(reply.Refusal is null, $"{operation}: {reply.Refusal}");
            return number;
        }

        private async Task<JsonElement> Approve(GuardOperation operation, string approval)
        {
            var asked = await Ask(GuardOperation.Challenge, new { approval, operation = await Begin(operation) });
            var payload = asked.Details!.Value.GetProperty("payload").GetBytesFromBase64();
            var reply = await Ask(GuardOperation.Approve, new { version = 1, algorithm = "ES256", payload, signature = owner.SignData(payload, HashAlgorithmName.SHA256) });
            SignInChecks.Require(reply.Refusal is null, $"approval: {reply.Refusal}");
            return reply.Details ?? default;
        }

        private string Answer(string line, string body) => pages.Route?.Invoke(new(line + " HTTP/1.1", "", body, "")) ?? line switch
        {
            "GET /v1/models" => SignInChecks.Provider.ModelList,
            "GET /.well-known/openid-configuration" => """{"issuer":"https://auth.openai.com","revocation_endpoint":"https://auth.openai.com/end"}""",
            "POST /end" => "{}",
            _ => JsonSerializer.Serialize(new { access_token = "access-renewed", refresh_token = "refresh-renewed", token_type = "Bearer", expires_in = 7200, scope = SignInChecks.Scope })
        };

        private static void Write(string path, string text)
        {
            File.WriteAllText(path, text);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        public async ValueTask DisposeAsync()
        {
            guard.Dispose();
            await OpenAi.DisposeAsync();
            pages.Dispose();
            owner.Dispose();
        }
    }
}
