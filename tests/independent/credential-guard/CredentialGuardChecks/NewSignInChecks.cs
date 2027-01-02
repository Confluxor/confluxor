using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;
using static SignInChecks;

/// <summary>Offline checks of a new sign-in. The identity, keys and tokens are made up. "OpenAI" is a TLS server on this computer.</summary>
internal static class NewSignInChecks
{
    private const string AccountFile = "chatgpt-account.json";
    // The real approval belongs to root. These checks never use root, so the current account plays that part.
    private static readonly uint Me = PosixPrivateStorage.User;
    private static readonly RSA Key = RSA.Create(2048), OtherKey = RSA.Create(2048), SmallKey = RSA.Create(1024);

    /// <summary>One sign-in in progress: what the browser was asked for, and what the simulated OpenAI answers.</summary>
    internal sealed class Flow
    {
        internal required Provider OpenAi { get; init; }
        internal required GuardSignIn Kept { get; init; }
        internal required GuardNewSignIn New { get; init; }
        internal required MovedClock Clock { get; init; }
        internal required string Home { get; init; }
        internal string Approval { get; init; } = "";
        internal Dictionary<string, string> Asked { get; private set; } = [];
        internal string Subject { get; set; } = "account-1";
        internal string Client { get; set; } = "client-1";
        internal Action<JsonObject> Claims { get; set; } = _ => { };
        internal Action<JsonObject> Header { get; set; } = _ => { };
        internal Action<JsonObject> Jwk { get; set; } = _ => { };
        internal Action<JsonObject> Tokens { get; set; } = _ => { };
        internal Func<string, string> Compact { get; set; } = text => text;
        internal Func<string, string> KeyList { get; set; } = text => text;
        internal RSA Signer { get; set; } = Key; // The key that OpenAI publishes.
        internal RSA Signing { get; set; } = Key; // The key that really signs.

        internal string Begin()
        {
            return Follow(New.Begin(43210));
        }

        /// <summary>Opens the address, like the owner's browser.</summary>
        internal string Follow(Uri address)
        {
            SignInChecks.Require(address.GetLeftPart(UriPartial.Path) == "https://auth.openai.com/api/accounts/authorize", "address");
            Asked = address.Query[1..].Split('&').Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
            OpenAi.Route = Answer;
            return address.AbsoluteUri;
        }

        internal Uri Callback(string? extra = null, string? state = null) =>
            new($"http://127.0.0.1:43210/auth/callback?code=code-1&client_id={Client}&state={state ?? Asked["state"]}{extra}");

        internal Task<NewSignInResult> Complete(Uri? returned = null) => New.CompleteAsync(returned ?? Callback()).WaitAsync(TimeSpan.FromSeconds(25));

        private string? Answer(Seen request)
        {
            if (request.Line.StartsWith("GET /.well-known/jwks.json "))
            {
                var parameters = Signer.ExportParameters(false);
                var jwk = new JsonObject { ["kid"] = "key-1", ["kty"] = "RSA", ["use"] = "sig", ["alg"] = "RS256",
                    ["n"] = Base64Url.EncodeToString(parameters.Modulus), ["e"] = Base64Url.EncodeToString(parameters.Exponent) };
                Jwk(jwk);
                return KeyList(new JsonObject { ["keys"] = new JsonArray(jwk) }.ToJsonString());
            }
            if (!request.Body.StartsWith("grant_type=authorization_code")) return null;
            var now = Clock.GetUtcNow().ToUnixTimeSeconds();
            var header = new JsonObject { ["alg"] = "RS256", ["kid"] = "key-1" };
            var claims = new JsonObject { ["iss"] = "https://auth.openai.com", ["aud"] = Client, ["sub"] = Subject,
                ["nonce"] = Asked["nonce"], ["iat"] = now - 1, ["exp"] = now + 600, ["email"] = "owner+test@example.com", ["email_verified"] = true };
            Header(header);
            Claims(claims);
            var signed = Encode(header) + "." + Encode(claims);
            var compact = signed + "." + Base64Url.EncodeToString(Signing.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            var tokens = new JsonObject { ["access_token"] = "access-new", ["refresh_token"] = "refresh-new", ["token_type"] = "Bearer",
                ["expires_in"] = 7200, ["scope"] = Scope, ["id_token"] = Compact(compact) };
            Tokens(tokens);
            return tokens.ToJsonString();
        }

        private static string Encode(JsonObject value) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(value.ToJsonString()));
    }

    internal static async Task<int> Run(string folder)
    {
        Fixture = Path.GetFullPath(folder);
        using var openAi = new Provider();
        async Task With(Func<Flow, Task> body, uint? approver = null)
        {
            openAi.Reset();
            var (clock, home) = (new MovedClock(), SignInChecks.Folder());
            var approval = SignInChecks.Folder();
            using var kept = new GuardSignIn(home, clock, openAi.Transport, approval: new(Path.Combine(approval, "account-change.json"), clock, approver ?? Me));
            await body(new() { Approval = Path.Combine(approval, "account-change.json"), OpenAi = openAi, Kept = kept, Clock = clock, Home = home, New = new(kept, clock, openAi.Transport) });
        }
        async Task SignedIn(Flow flow)
        {
            flow.Begin();
            SignInChecks.Require(await flow.Complete() == NewSignInResult.Done, "the first sign-in failed");
        }

        // The question to the browser
        await SignInChecks.Check("the browser is asked for exactly what the Worker asks today", () => With(flow =>
        {
            flow.Begin();
            var asked = flow.Asked;
            SignInChecks.Require(asked["client_id"] == "dynamic_agent_client" && asked["agent_name_hint"] == "Confluxor" && asked["response_type"] == "code" &&
                asked["code_challenge_method"] == "S256" && asked["redirect_uri"] == "http://127.0.0.1:43210/auth/callback" &&
                asked["resource"] == "https://api.openai.com/v1" && asked["ext_agent_host_id"].StartsWith("urn:uuid:") &&
                asked["scope"] == "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct" && asked.Count == 11, string.Join(' ', asked));
            SignInChecks.Require(new[] { "state", "nonce", "code_challenge" }.All(name => asked[name].Length == 43), "random values");
            return Task.CompletedTask;
        }));
        await SignInChecks.Check("each sign-in uses new random values and the same installation", () => With(flow =>
        {
            flow.Begin();
            var first = flow.Asked;
            flow.Begin();
            SignInChecks.Require(new[] { "state", "nonce", "code_challenge" }.All(name => first[name] != flow.Asked[name]), "repeated");
            SignInChecks.Require(first["ext_agent_host_id"] == flow.Asked["ext_agent_host_id"], "another installation");
            return Task.CompletedTask;
        }));

        // A complete sign-in
        await SignInChecks.Check("a sign-in is completed, checked and kept", () => With(async flow =>
        {
            await SignedIn(flow);
            SignInChecks.Require(await Status(flow.Kept) == "signed-in" && await Token(flow.Kept) == "access-new", "not kept");
            SignInChecks.Require(openAi.Requests.Select(request => request.Line).SequenceEqual(
                ["POST /api/accounts/oauth/token HTTP/1.1", "GET /.well-known/jwks.json HTTP/1.1"]) &&
                openAi.Requests.All(request => request.Host == "auth.openai.com"), "requests");
            var form = openAi.Requests[0].Body.Split('&').Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
            SignInChecks.Require(form["client_id"] == "client-1" && form["code"] == "code-1" && form["redirect_uri"] == flow.Asked["redirect_uri"] &&
                form["resource"] == "https://api.openai.com/v1" && form.Count == 6 &&
                Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))) == flow.Asked["code_challenge"], "form");
        }));
        await SignInChecks.Check("a later sign-in uses the client that OpenAI issued", () => With(async flow =>
        {
            await SignedIn(flow);
            flow.Begin();
            SignInChecks.Require(flow.Asked["client_id"] == "client-1" && !flow.Asked.ContainsKey("agent_name_hint"), "client");
            var without = new Uri(flow.Callback().AbsoluteUri.Replace("&client_id=client-1", ""));
            SignInChecks.Require(await flow.Complete(without) == NewSignInResult.Done, "the client is optional here");
            flow.Begin();
            var sent = openAi.Requests.Count;
            var other = new Uri(flow.Callback().AbsoluteUri.Replace("client-1", "client-2"));
            SignInChecks.Require(await flow.Complete(other) == NewSignInResult.Ignored && openAi.Requests.Count == sent, "another client was used");
        }));

        // What comes back from the browser
        foreach (var (reason, change) in new (string, Func<Flow, Uri>)[]
        {
            ("another state", flow => flow.Callback(state: new string('x', 43))),
            ("no state", flow => new("http://127.0.0.1:43210/auth/callback?code=code-1&client_id=client-1")),
            ("a repeated field", flow => flow.Callback("&code=code-2")),
            ("another port", flow => new(flow.Callback().AbsoluteUri.Replace("43210", "43211"))),
            ("another host", flow => new(flow.Callback().AbsoluteUri.Replace("127.0.0.1", "localhost"))),
            ("another path", flow => new(flow.Callback().AbsoluteUri.Replace("/auth/callback", "/auth/other"))),
            ("a fragment", flow => flow.Callback("#x")),
            ("no code", flow => new(flow.Callback().AbsoluteUri.Replace("code=code-1&", ""))),
            ("a code and an error", flow => flow.Callback("&error=access_denied")),
            ("an empty code", flow => new(flow.Callback().AbsoluteUri.Replace("code=code-1", "code="))),
            ("no client", flow => new(flow.Callback().AbsoluteUri.Replace("&client_id=client-1", ""))),
            ("the placeholder client", flow => new(flow.Callback().AbsoluteUri.Replace("client-1", "dynamic_agent_client"))),
            ("a very long address", flow => flow.Callback("&x=" + new string('x', 8192)))
        })
            await SignInChecks.Check($"a return with {reason} is ignored, and the real one still works", () => With(async flow =>
            {
                flow.Begin();
                SignInChecks.Require(await flow.Complete(change(flow)) == NewSignInResult.Ignored && openAi.Attempts == 0, "accepted");
                SignInChecks.Require(await flow.Complete() == NewSignInResult.Done, "the real one was lost");
            }));
        await SignInChecks.Check("a return works once, only for the latest sign-in and only for five minutes", () => With(async flow =>
        {
            flow.Begin();
            var old = flow.Callback();
            flow.Begin();
            SignInChecks.Require(await flow.Complete(old) == NewSignInResult.Ignored, "an earlier sign-in");
            var real = flow.Callback();
            SignInChecks.Require(await flow.Complete(real) == NewSignInResult.Done && await flow.Complete(real) == NewSignInResult.Ignored, "twice");
            flow.Begin();
            flow.Clock.Move(TimeSpan.FromMinutes(5));
            SignInChecks.Require(await flow.Complete() == NewSignInResult.Ignored && openAi.Requests.Count == 2, "too late");
        }));
        await SignInChecks.Check("setting the clock back does not make the five minutes longer", () => With(async flow =>
        {
            flow.Begin();
            flow.Clock.Move(TimeSpan.FromHours(-1));
            flow.Clock.Elapse(TimeSpan.FromMinutes(5));
            SignInChecks.Require(await flow.Complete() == NewSignInResult.Ignored && openAi.Attempts == 0, "too late");
        }));
        await SignInChecks.Check("an answer that never comes ends the sign-in after ten seconds", () => With(async flow =>
        {
            flow.Begin();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            SignInChecks.Require(await flow.New.CompleteAsync(flow.Callback()).WaitAsync(TimeSpan.FromSeconds(14)) == NewSignInResult.Failed, "accepted");
            openAi.Hold.SetResult();
        }));
        await SignInChecks.Check("a refusal by the owner in the browser ends the sign-in", () => With(async flow =>
        {
            flow.Begin();
            var denied = new Uri($"http://127.0.0.1:43210/auth/callback?error=access_denied&state={flow.Asked["state"]}");
            SignInChecks.Require(await flow.Complete(denied) == NewSignInResult.Declined, "accepted");
            SignInChecks.Require(await flow.Complete() == NewSignInResult.Ignored && openAi.Attempts == 0, "still open");
        }));

        // What comes back from OpenAI
        foreach (var (reason, change) in new (string, Action<Flow>)[]
        {
            ("another signer", flow => flow.Signer = OtherKey),
            ("a weak key", flow => flow.Signer = flow.Signing = SmallKey),
            ("changed claims", flow => flow.Compact = text => { var parts = text.Split('.'); return $"{parts[0]}.{parts[1][..^4]}AAAA.{parts[2]}"; }),
            ("no signature", flow => flow.Compact = text => text[..text.LastIndexOf('.')]),
            ("another algorithm", flow => flow.Header = header => header["alg"] = "none"),
            ("an unknown critical header", flow => flow.Header = header => header["crit"] = new JsonArray("x")),
            ("an unencoded payload", flow => flow.Header = header => header["b64"] = false),
            ("an unknown key", flow => flow.Header = header => header["kid"] = "key-2"),
            ("two keys with one name", flow => flow.KeyList = text => { var list = JsonNode.Parse(text)!; list["keys"]!.AsArray().Add(list["keys"]![0]!.DeepClone()); return list.ToJsonString(); }),
            ("an encryption key", flow => flow.Jwk = jwk => jwk["use"] = "enc"),
            ("another kind of key", flow => flow.Jwk = jwk => jwk["kty"] = "EC"),
            ("a key for another algorithm", flow => flow.Jwk = jwk => jwk["alg"] = "RS512"),
            ("a repeated field", flow => flow.KeyList = text => text.Replace("{\"keys\"", "{\"keys\":[],\"keys\"")),
            ("a very large key list", flow => flow.KeyList = text => text + new string(' ', 128 * 1024)),
            ("another issuer", flow => flow.Claims = claims => claims["iss"] = "https://example.com"),
            ("another audience", flow => flow.Claims = claims => claims["aud"] = "client-2"),
            ("two audiences", flow => flow.Claims = claims => claims["aud"] = new JsonArray("client-1", "client-2")),
            ("another authorised party", flow => flow.Claims = claims => claims["azp"] = "client-2"),
            ("another nonce", flow => flow.Claims = claims => claims["nonce"] = "x"),
            ("an expired identity", flow => flow.Claims = claims => claims["exp"] = 1),
            ("an identity from the future", flow => flow.Claims = claims => claims["iat"] = 99999999999),
            ("an identity that is not valid yet", flow => flow.Claims = claims => claims["nbf"] = 99999999999),
            ("no email", flow => flow.Claims = claims => claims.Remove("email")),
            ("an email that is not verified", flow => flow.Claims = claims => claims["email_verified"] = false),
            ("an email with a line break", flow => flow.Claims = claims => claims["email"] = "a@b\nc"),
            ("an email with a quotation mark", flow => flow.Claims = claims => claims["email"] = "a\"@b"),
            ("an email with other letters", flow => flow.Claims = claims => claims["email"] = "\u0430@b"),
            ("a very long email", flow => flow.Claims = claims => claims["email"] = new string('a', 255)),
            ("no account", flow => flow.Claims = claims => claims.Remove("sub")),
            ("an account name with spaces", flow => flow.Subject = "account 1"),
            ("no identity", flow => flow.Tokens = tokens => tokens.Remove("id_token")),
            ("a missing permission", flow => flow.Tokens = tokens => tokens["scope"] = "openid offline_access"),
            ("no refresh token", flow => flow.Tokens = tokens => tokens["refresh_token"] = ""),
            ("an error status", flow => flow.OpenAi.Status = 400),
            ("another content type", flow => flow.OpenAi.Type = "text/html"),
            ("a dropped connection", flow => flow.OpenAi.Drop = true),
            ("a wrong certificate", flow => flow.OpenAi.WrongCertificate = true)
        })
            await SignInChecks.Check($"an answer with {reason} is refused, and an earlier sign-in stays", () => With(async flow =>
            {
                flow.Kept.Keep(Session() with { Host = Host(flow) });
                flow.Begin();
                change(flow);
                SignInChecks.Require(await flow.Complete() == NewSignInResult.Failed, "accepted");
                openAi.Reset();
                SignInChecks.Require(await Token(flow.Kept) == "access-0", "the earlier sign-in was lost");
            }));
        await SignInChecks.Check("one audience in a list is accepted", () => With(async flow =>
        {
            flow.Claims = claims => { claims["aud"] = new JsonArray("client-1"); claims["azp"] = "client-1"; };
            await SignedIn(flow);
        }));

        // The account
        await SignInChecks.Check("another account is refused, also after a sign-out and a restart", () => With(async flow =>
        {
            await SignedIn(flow);
            flow.Begin();
            flow.Subject = "account-2";
            SignInChecks.Require(await flow.Complete() == NewSignInResult.AnotherAccount && await Token(flow.Kept) == "access-new", "while signed in");
            await SignOut(flow.Kept);
            flow.Begin();
            SignInChecks.Require(await flow.Complete() == NewSignInResult.AnotherAccount && await Status(flow.Kept) == "signed-out", "after a sign-out");
            flow.Kept.Dispose();
            using var again = new GuardSignIn(flow.Home, flow.Clock, openAi.Transport);
            var next = new Flow { OpenAi = openAi, Kept = again, Clock = flow.Clock, Home = flow.Home, New = new(again, flow.Clock, openAi.Transport), Subject = "account-2" };
            next.Begin();
            SignInChecks.Require(next.Asked["client_id"] == "client-1" && await next.Complete() == NewSignInResult.AnotherAccount, "after a restart");
            next.Subject = "account-1";
            next.Begin();
            SignInChecks.Require(await next.Complete() == NewSignInResult.Done && await Token(again) == "access-new", "the same account");
        }));
        await SignInChecks.Check("no other path keeps another account", () => With(async flow =>
        {
            await SignedIn(flow);
            var other = Session() with { Host = Host(flow), Subject = "account-2" };
            foreach (var wrong in new[] { other, other with { Subject = "account-1", Client = "client-2" }, Session() })
                SignInChecks.Require(!flow.Kept.Keep(wrong), "kept " + wrong.Client);
            SignInChecks.Require(await Token(flow.Kept) == "access-new", "lost");
        }));
        await SignInChecks.Check("after a sign-out only a private record without the account's name stays", () => With(async flow =>
        {
            await SignedIn(flow);
            await SignOut(flow.Kept);
            var file = Directory.GetFileSystemEntries(flow.Home).Single();
            var text = File.ReadAllText(file);
            SignInChecks.Require(Path.GetFileName(file) == AccountFile && File.GetUnixFileMode(file) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "file");
            SignInChecks.Require(!text.Contains("account-1") && !text.Contains("-new"), text);
        }));
        await SignInChecks.Check("a damaged, missing or different record stops the present sign-in and every new one", () => With(async flow =>
        {
            await SignedIn(flow);
            flow.Kept.Dispose();
            var file = Path.Combine(flow.Home, AccountFile);
            var good = File.ReadAllText(file);
            foreach (var bad in new[] { "{", "null", good.Replace("\"version\":1", "\"version\":2"), good.Replace("AccountSha256", "x").Replace("accountSha256", "x"),
                good.PadRight(70000), "" })
            {
                File.WriteAllText(file, bad);
                using var again = new GuardSignIn(flow.Home, flow.Clock, openAi.Transport);
                var next = new GuardNewSignIn(again, flow.Clock, openAi.Transport);
                Throws<InvalidDataException>(() => next.Begin(43210));
                SignInChecks.Require(!again.Keep(Session()) && await Token(again) is null, "used with " + bad.Length);
            }
            foreach (var change in new Action[] {
                () => File.WriteAllText(file, good.Replace("\"accountSha256\":\"", "\"accountSha256\":\"" + new string('0', 64) + "\",\"x\":\"").Split(",\"x\"")[0] + "}"),
                () => File.Delete(file) })
            {
                change();
                using var again = new GuardSignIn(flow.Home, flow.Clock, openAi.Transport);
                SignInChecks.Require(await Status(again) == "sign-in-needed" && await Token(again) is null, "used");
            }
        }));
        foreach (var (reason, spoil) in new (string, Action<Flow>)[]
        {
            ("OpenAI refuses the code", flow => flow.OpenAi.Status = 400),
            ("OpenAI cannot be reached", flow => flow.OpenAi.Refuse = true),
            ("the identity is for another client", flow => flow.Claims = claims => claims["aud"] = "client-1"),
            ("the identity is for another sign-in", flow => flow.Claims = claims => claims["nonce"] = "x")
        })
            await SignInChecks.Check($"a client named by any local program is not saved when {reason}, and the first sign-in still works", () => With(async flow =>
            {
                flow.Begin();
                var before = Record(flow);
                flow.Client = "bogus-client"; // Another program has seen the link, so it knows the state.
                spoil(flow);
                SignInChecks.Require(await flow.Complete() == NewSignInResult.Failed && Record(flow) == before, "saved: " + Record(flow));
                await SignOut(flow.Kept);
                flow.Kept.Dispose();
                openAi.Reset();
                using var again = new GuardSignIn(flow.Home, flow.Clock, openAi.Transport);
                var next = new Flow { OpenAi = openAi, Kept = again, Clock = flow.Clock, Home = flow.Home, New = new(again, flow.Clock, openAi.Transport) };
                next.Begin();
                SignInChecks.Require(next.Asked["client_id"] == "dynamic_agent_client", "asked with " + next.Asked["client_id"]);
                SignInChecks.Require(await next.Complete() == NewSignInResult.Done && await Token(again) == "access-new", "the real sign-in failed");
            }));
        await SignInChecks.Check("a first sign-in that is cancelled at the end saves nothing", () => With(async flow =>
        {
            flow.Begin();
            var before = Record(flow);
            SignInChecks.Require(await flow.New.CompleteAsync(flow.Callback(), (_, _) => NewSignInResult.Failed) == NewSignInResult.Failed &&
                Record(flow) == before, "saved: " + Record(flow));
        }));
        await SignInChecks.Check("a sign-out during a first sign-in leaves no client, before and after OpenAI answers", () => With(async flow =>
        {
            flow.Begin();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var completing = flow.Complete();
            await Until(() => openAi.Requests.Count == 1, "no request");
            var during = Record(flow);
            await SignOut(flow.Kept);
            openAi.Hold.SetResult();
            SignInChecks.Require(await completing == NewSignInResult.Failed && !during.Contains("client-1") && !Record(flow).Contains("client-1"), "saved");
        }));
        await SignInChecks.Check("a sign-out during a sign-in wins", () => With(async flow =>
        {
            flow.Begin();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var completing = flow.Complete();
            await Until(() => openAi.Requests.Count == 1, "no request");
            await SignOut(flow.Kept);
            openAi.Hold.SetResult();
            SignInChecks.Require(await completing == NewSignInResult.Failed && await Status(flow.Kept) == "signed-out", "came back");
        }));

        // An administrator's approval of another account
        await SignInChecks.Check("an approval allows one change to another account, with a new registration", () => With(async flow =>
        {
            await SignedIn(flow);
            Approve(flow);
            flow.Begin();
            SignInChecks.Require(flow.Asked["client_id"] == "dynamic_agent_client", "the old registration was used");
            flow.Subject = "account-2";
            flow.Client = "client-2";
            SignInChecks.Require(await flow.Complete() == NewSignInResult.Done && await Token(flow.Kept) == "access-new", "refused");
            flow.Begin();
            SignInChecks.Require(flow.Asked["client_id"] == "client-2", "the approval still counts");
            flow.Subject = "account-1";
            SignInChecks.Require(await flow.Complete() == NewSignInResult.AnotherAccount, "used twice");
            flow.Kept.Dispose();
            using var again = new GuardSignIn(flow.Home, flow.Clock, openAi.Transport, approval: new(flow.Approval, flow.Clock, Me));
            SignInChecks.Require(!again.Keep(Session() with { Host = flow.Asked["ext_agent_host_id"] }) && await Status(again) == "signed-in", "used after a restart");
        }));
        await SignInChecks.Check("a change of account ends open calls, and signing in again with the same account does not", () => With(async flow =>
        {
            await SignedIn(flow);
            flow.Kept.Dispose();
            var ended = 0;
            using var again = new GuardSignIn(flow.Home, flow.Clock, openAi.Transport, () => ended++, new(flow.Approval, flow.Clock, Me));
            var same = Session() with { Host = flow.Asked["ext_agent_host_id"] };
            SignInChecks.Require(again.Keep(same) && ended == 0, "ended for the same account");
            Approve(flow);
            SignInChecks.Require(!again.Keep(Session()), "an approval for this installation allowed another one");
            SignInChecks.Require(again.Keep(same with { Subject = "account-2" }) && ended == 1, "still open");
        }));
        await SignInChecks.Check("when another account cannot be saved, the earlier one still ends and a late renewal cannot bring it back", () => With(async flow =>
        {
            await SignedIn(flow);
            flow.Kept.Dispose();
            var ended = 0;
            using var again = new GuardSignIn(flow.Home, flow.Clock, openAi.Transport, () => ended++, new(flow.Approval, flow.Clock, Me));
            var old = Session(left: 60) with { Host = flow.Asked["ext_agent_host_id"] };
            SignInChecks.Require(again.Keep(old), "fixture");
            Approve(flow);
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var asking = Token(again);
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            File.Delete(FileOf(flow.Home)); // A folder with this name makes only the last step fail.
            Directory.CreateDirectory(FileOf(flow.Home));
            Throws<IOException>(() => again.Keep(old with { Subject = "account-2", AccessToken = "access-2" }));
            var endedThen = ended;
            Directory.Delete(FileOf(flow.Home));
            openAi.Hold.SetResult();
            SignInChecks.Require(await asking is null && await Token(again) is null && await Status(again) == "sign-in-needed", "the earlier account came back");
            SignInChecks.Require(endedThen == 1 && !File.Exists(FileOf(flow.Home)), "its calls went on");
        }));
        await SignInChecks.Check("a failed sign-in does not use up the approval or lose the present account", () => With(async flow =>
        {
            await SignedIn(flow);
            Approve(flow);
            flow.Begin();
            flow.Subject = "account-2";
            flow.Client = "client-2";
            flow.Claims = claims => claims["nonce"] = "x";
            SignInChecks.Require(await flow.Complete() == NewSignInResult.Failed && await Token(flow.Kept) == "access-new", "changed");
            flow.Claims = _ => { };
            flow.Begin();
            SignInChecks.Require(await flow.Complete() == NewSignInResult.Done, "used up");
        }));
        foreach (var (reason, spoil) in new (string, Action<Flow>)[]
        {
            ("no approval", flow => File.Delete(flow.Approval)),
            ("an approval that is 10 minutes old", flow => Approve(flow, text => text, -600)),
            ("an approval from the future", flow => Approve(flow, text => text, 60)),
            ("an approval for another installation", flow => Approve(flow, text => text.Replace("urn:uuid:", "urn:uuid:0"))),
            ("an approval for another purpose", flow => Approve(flow, text => text.Replace("account-change", "other"))),
            ("another approval version", flow => Approve(flow, text => text.Replace("\"version\":1", "\"version\":2"))),
            ("an approval without a number", flow => Approve(flow, text => text.Replace(text.Split("\"id\":\"")[1][..36], Guid.Empty.ToString()))),
            ("an approval with an extra field", flow => Approve(flow, text => text.Replace("{", "{\"x\":1,"))),
            ("an approval that is too large", flow => Approve(flow, text => text.PadRight(5000))),
            ("an approval that is not JSON", flow => Approve(flow, _ => "yes")),
            ("an approval that others can write", flow => File.SetUnixFileMode(flow.Approval, (UnixFileMode)0b110_100_110)),
            ("a linked approval", flow => { File.Move(flow.Approval, flow.Approval + "x"); File.CreateSymbolicLink(flow.Approval, flow.Approval + "x"); })
        })
            await SignInChecks.Check($"another account is refused with {reason}", () => With(async flow =>
            {
                await SignedIn(flow);
                Approve(flow);
                spoil(flow);
                flow.Begin();
                flow.Subject = "account-2";
                SignInChecks.Require(await flow.Complete() == NewSignInResult.AnotherAccount && await Token(flow.Kept) == "access-new", "accepted");
            }));
        await SignInChecks.Check("an approval in a folder of another account, such as the shared /tmp, is refused", () => With(async flow =>
        {
            await SignedIn(flow);
            Approve(flow);
            var host = flow.Asked["ext_agent_host_id"];
            var shared = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp", "confluxor-guard-check-" + Guid.NewGuid());
            File.Copy(flow.Approval, shared);
            try { SignInChecks.Require(new GuardAccountApproval(shared, flow.Clock, Me).Current(host) is null, "accepted"); }
            finally { File.Delete(shared); }
        }));
        await SignInChecks.Check("only a folder of the approver that nobody else can write counts", () =>
        {
            SignInChecks.Require(GuardAccountApproval.Closed(0, 0, 0x41ED), "a normal root folder");
            foreach (var (folderOwner, mode) in new (uint, uint)[] { (501, 0x41ED), (0, 0x41FF), (0, 0x43FF), (0, 0x41FD), (0, 0x41EF) })
                SignInChecks.Require(!GuardAccountApproval.Closed(0, folderOwner, mode), $"{folderOwner} {mode:X}");
        });
        await SignInChecks.Check("an approval that another account wrote is refused, and root is the default", () => With(async flow =>
        {
            await SignedIn(flow);
            Approve(flow);
            var host = flow.Asked["ext_agent_host_id"];
            SignInChecks.Require(new GuardAccountApproval(flow.Approval, flow.Clock, Me).Current(host) is not null, "fixture");
            SignInChecks.Require(new GuardAccountApproval(flow.Approval, flow.Clock).Current(host) is null, "accepted");
        }));

        Key.Dispose();
        OtherKey.Dispose();
        SmallKey.Dispose();
        var (passed, failed) = Result;
        Console.WriteLine($"Credential guard new sign-in: {passed} passed, {failed} failed, 0 skipped.");
        return failed == 0 && passed > 0 ? 0 : 1;
    }

    private static void Approve(Flow flow, Func<string, string>? change = null, int seconds = 0)
    {
        var text = JsonSerializer.Serialize(new { version = 1, purpose = "confluxor-chatgpt-account-change-v1", installation = flow.Asked["ext_agent_host_id"],
            id = Guid.NewGuid(), issuedUnixMs = flow.Clock.GetUtcNow().AddSeconds(seconds).ToUnixTimeMilliseconds() });
        File.WriteAllText(flow.Approval, change?.Invoke(text) ?? text);
        File.SetUnixFileMode(flow.Approval, (UnixFileMode)0b110_100_100);
    }

    private static string Record(Flow flow) => File.ReadAllText(Path.Combine(flow.Home, AccountFile));

    // The installation's own identity, as the guard made it for the browser.
    private static string Host(Flow flow)
    {
        flow.Begin();
        return flow.Asked["ext_agent_host_id"];
    }
}
