using System.Buffers.Text;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;

/// <summary>Offline checks of the kept sign-in. Every credential is made up. "OpenAI" is a TLS server on this computer.</summary>
internal static class SignInChecks
{
    internal const string Scope = "openid offline_access resource.invoke chatgpt.tokens.use.direct";
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    internal static string Fixture { set => fixture = value; }
    internal static (int Passed, int Failed) Result => (passed, failed);
    private static string fixture = "";
    private static int passed, failed, folders;

    internal static async Task<int> Run(string folder)
    {
        fixture = Path.GetFullPath(folder);
        using var openAi = new Provider();

        // Keeping
        await Check("without a sign-in the status says so and there is no token", async () =>
        {
            using var kept = new GuardSignIn(Folder(), TimeProvider.System, openAi.Transport);
            Require(await Status(kept) == "signed-out" && await Token(kept) is null && !kept.Covers(DateTimeOffset.UtcNow), "state");
        });
        await Check("a kept sign-in is a private file and survives a restart", async () =>
        {
            var home = Folder();
            using (var kept = new GuardSignIn(home, TimeProvider.System, openAi.Transport)) kept.Keep(Session());
            Require(File.GetUnixFileMode(FileOf(home)) == Private && Secrets(home) == 1, "file");
            using var again = new GuardSignIn(home, TimeProvider.System, openAi.Transport);
            Require(await Status(again) == "signed-in" && await Token(again) == "access-0", "restart");
        });
        await Check("the token goes out with its end and nothing else", async () =>
        {
            var session = Session();
            using var kept = Kept(session, openAi, out _);
            var reply = await kept.TokenAsync(new("chatgpt", GuardOperation.Token), default);
            Require(reply.Details?.EnumerateObject().Select(field => field.Name).SequenceEqual(["accessToken", "expiresUnixMs"]) == true &&
                reply.Details?.GetProperty("expiresUnixMs").GetInt64() == session.Expires.ToUnixTimeMilliseconds(), "fields");
        });
        await Check("the record's text reveals no secret and no account", () =>
        {
            Require(Session().ToString() == "ChatGPT sign-in", "text");
        });
        await Check("the sender's request for a token refuses details", async () =>
        {
            using var kept = Kept(Session(), openAi, out _);
            var details = JsonSerializer.SerializeToElement(new { a = 1 });
            Require((await kept.TokenAsync(new("chatgpt", GuardOperation.Token, details), default)).Refusal == GuardRefusal.InvalidRequest, "accepted");
        });
        foreach (var (reason, wrong) in new (string, GuardSession)[]
        {
            ("another version", Session() with { Version = 2 }),
            ("no account", Session() with { Subject = "" }),
            ("no client", Session() with { Client = "" }),
            ("an account name that is too long", Session() with { Subject = new string('a', 257) }),
            ("a refresh token with a line break", Session() with { RefreshToken = "a\nb" }),
            ("no host", Session() with { Host = "" }),
            ("a token with a line break", Session() with { AccessToken = "a\nb" }),
            ("a token that is too long", Session() with { AccessToken = new string('a', 16385) }),
            ("no refresh token", Session() with { RefreshToken = "" }),
            ("an end before its start", Session() with { Expires = DateTimeOffset.UtcNow.AddDays(-2) }),
            ("a missing permission", Session() with { Scopes = ["offline_access", "resource.invoke"] })
        })
            await Check("a sign-in is not kept with " + reason, () =>
            {
                var home = Folder();
                using var kept = new GuardSignIn(home, TimeProvider.System, openAi.Transport);
                Throws<InvalidDataException>(() => kept.Keep(wrong));
                Require(Directory.GetFileSystemEntries(home).Length == 0, "saved");
            });
        await Check("a damaged or readable file gives no token and asks for a new sign-in", async () =>
        {
            foreach (var damage in new Action<string>[]
            {
                file => File.WriteAllText(file, JsonNode.Parse(File.ReadAllText(file)) is JsonObject saved && saved.Remove("scopes") ?
                    saved.ToJsonString()[..^1] + ",\"scopes\":null}" : throw new InvalidOperationException("fixture")),
                file => File.WriteAllText(file, "{"), file => File.WriteAllText(file, "null"),
                file => File.WriteAllText(file, File.ReadAllText(file).Replace("\"version\":1", "\"version\":1,\"extra\":1")),
                file => File.WriteAllText(file, File.ReadAllText(file).PadRight(GuardSession.MaximumBytes + 1)),
                file => File.SetUnixFileMode(file, Private | UnixFileMode.GroupRead),
                file => { File.Move(file, file + "x"); File.CreateSymbolicLink(file, file + "x"); }
            })
            {
                using (Kept(Session(), openAi, out var home)) damage(FileOf(home));
                using var again = new GuardSignIn(lastHome, TimeProvider.System, openAi.Transport);
                Require(await Status(again) == "sign-in-needed" && await Token(again) is null, "used");
                await SignOut(again);
                Require(await Status(again) == "signed-out" && !Exists(FileOf(lastHome)), "sign-out");
            }
        });
        await Check("a folder that is not private, is linked or is already in use is refused", () =>
        {
            var open = Folder();
            File.SetUnixFileMode(open, Private | UnixFileMode.UserExecute | UnixFileMode.GroupExecute);
            var link = Path.Combine(fixture, "sign-in-link");
            File.CreateSymbolicLink(link, Folder());
            var used = Folder();
            using var first = new GuardSignIn(used, TimeProvider.System, openAi.Transport);
            foreach (var home in new[] { open, link, used, Path.Combine(fixture, "missing") })
                Throws<IOException>(() => new GuardSignIn(home, TimeProvider.System, openAi.Transport).Dispose());
        });

        if (OperatingSystem.IsMacOS())
            await Check("an extra macOS access rule on the folder or the file is refused", async () =>
            {
                using (Kept(Session(), openAi, out var home)) Allow(FileOf(home));
                using (var again = new GuardSignIn(lastHome, TimeProvider.System, openAi.Transport))
                    Require(await Status(again) == "sign-in-needed" && await Token(again) is null, "the file was used");
                Allow(lastHome);
                Throws<IOException>(() => new GuardSignIn(lastHome, TimeProvider.System, openAi.Transport).Dispose());

                static void Allow(string path)
                {
                    using var chmod = Process.Start("/bin/chmod", ["+a", "everyone allow read", path]);
                    chmod.WaitForExit();
                    Require(chmod.ExitCode == 0, "fixture");
                }
            });

        // Renewing
        await Check("a token with enough time left is not renewed", async () =>
        {
            openAi.Reset();
            using var kept = Kept(Session(), openAi, out _);
            Require(await Token(kept) == "access-0" && openAi.Requests.Count == 0, "renewed");
        });
        await Check("a token that cannot cover the longest call is renewed first, with exactly the known request", async () =>
        {
            openAi.Reset();
            using var kept = Kept(Session(left: 905), openAi, out var home);
            Require(await Token(kept) == "access-1", "token");
            var request = openAi.Requests.Single();
            Require(request.Line == "POST /api/accounts/oauth/token HTTP/1.1" && request.Host == "auth.openai.com", request.Line);
            Require(request.Body == "grant_type=refresh_token&client_id=client-1&refresh_token=refresh-0&resource=https%3A%2F%2Fapi.openai.com%2Fv1", "form");
            Require(await Token(kept) == "access-1" && openAi.Requests.Count == 1, "renewed again");
            kept.Dispose();
            using var again = new GuardSignIn(home, TimeProvider.System, openAi.Transport);
            Require(await Token(again) == "access-1" && await Status(again) == "signed-in", "not saved");
            var saved = JsonNode.Parse(File.ReadAllText(FileOf(home)))!;
            Require(saved["refreshToken"]!.GetValue<string>() == "refresh-1" && saved["subject"]!.GetValue<string>() == "account-1" &&
                saved["host"]!.GetValue<string>() == Session().Host, "saved");
        });
        await Check("an expired token is renewed too", async () =>
        {
            openAi.Reset();
            using var kept = Kept(Session(left: -30), openAi, out _);
            Require(await Token(kept) == "access-1", "token");
        });
        await Check("tokens that never last long are not renewed for every request", async () =>
        {
            openAi.Reset();
            openAi.Seconds = 600;
            using var kept = Kept(Session(left: -30), openAi, out _);
            for (var i = 0; i < 3; i++) Require(await Token(kept) == "access-1", "token");
            Require(openAi.Requests.Count == 1, openAi.Requests.Count + " renewals");
        });
        await Check("requests at the same moment share one renewal", async () =>
        {
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var kept = Kept(Session(left: 60), openAi, out _);
            var asking = Enumerable.Range(0, 8).Select(_ => Token(kept)).ToArray();
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            openAi.Hold.SetResult();
            Require((await Task.WhenAll(asking)).All(token => token == "access-1") && openAi.Requests.Count == 1, "not shared");
        });
        await Check("before a renewal is sent, the file already says so", async () =>
        {
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var kept = Kept(Session(left: 60), openAi, out var home);
            var asking = Token(kept);
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            Require(JsonNode.Parse(File.ReadAllText(FileOf(home)))!["renewing"]!.GetValue<bool>(), "not recorded");
            // The same file after a crash at this point.
            var copy = Folder();
            foreach (var file in Directory.GetFiles(home)) File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
            using var crashed = new GuardSignIn(copy, TimeProvider.System, openAi.Transport);
            Require(await Status(crashed) == "sign-in-needed" && await Token(crashed) is null && openAi.Requests.Count == 1, "sent twice");
            openAi.Hold.SetResult();
            Require(await asking == "access-1", "token");
        });
        await Check("a running renewal is still a sign-in for the status and for open calls", async () =>
        {
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var kept = Kept(Session(left: 60), openAi, out _);
            var asking = Token(kept);
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            var (state, covers) = (await Status(kept), kept.Covers(DateTimeOffset.UtcNow));
            openAi.Hold.SetResult();
            Require(await asking == "access-1" && state == "signed-in" && covers, $"{state}, {covers}");
        });
        foreach (var (reason, prepare) in new (string, Action<Provider>)[]
        {
            ("no connection", server => server.Refuse = true),
            ("a wrong certificate", server => server.WrongCertificate = true),
            ("a busy answer (429)", server => server.Status = 429)
        })
            await Check($"after {reason} the sign-in is kept, and the next try waits", async () =>
            {
                openAi.Reset();
                prepare(openAi);
                var clock = new MovedClock();
                using var kept = Kept(Session(left: 60), openAi, out var home, clock);
                Require(await Token(kept) == "access-0" && await Status(kept) == "signed-in", "a token that still works was refused");
                Require(JsonNode.Parse(File.ReadAllText(FileOf(home)))!["renewing"]?.GetValue<bool>() is not true, "still marked");
                var tries = openAi.Attempts;
                Require(tries == 1 && await Token(kept) == "access-0" && openAi.Attempts == tries, "tried again at once");
                clock.Move(TimeSpan.FromSeconds(16));
                Require(await Token(kept) == "access-0" && openAi.Attempts == tries + 1, "no second try");
                clock.Move(TimeSpan.FromSeconds(16));
                Require(await Token(kept) == "access-0" && openAi.Attempts == tries + 1, "the wait did not grow");
                clock.Move(TimeSpan.FromSeconds(40));
                Require(await Token(kept) is null, "an expired token was given out");
                openAi.Reset();
                clock.Move(TimeSpan.FromMinutes(6));
                Require(await Token(kept) == "access-1", "did not recover");
            });
        foreach (var (reason, prepare) in new (string, Action<Provider>)[]
        {
            ("OpenAI refuses it (400)", server => server.Status = 400),
            ("OpenAI refuses it (401)", server => server.Status = 401),
            ("OpenAI fails (500)", server => server.Status = 500),
            ("the answer redirects", server => server.Status = 307),
            ("the connection drops before the answer", server => server.Drop = true),
            ("the answer is not JSON", server => server.Answer = _ => "ok"),
            ("the answer has another type", server => server.Type = "text/html"),
            ("the answer repeats a field", server => server.Answer = text => text.Replace("{", "{\"scope\":\"x\",")),
            ("the answer is too large", server => server.Answer = text => text + new string(' ', 128 * 1024)),
            ("the refresh token is not replaced", server => server.Answer = text => text.Replace("refresh-1", "refresh-0")),
            ("a permission is missing", server => server.Answer = text => text.Replace("resource.invoke", "other")),
            ("the token type is another", server => server.Answer = text => text.Replace("Bearer", "MAC")),
            ("the token has a line break", server => server.Answer = text => text.Replace("access-1", "a\\nb")),
            ("the life is zero", server => server.Seconds = 0),
            ("the life is longer than a day", server => server.Seconds = 86401)
        })
            await Check($"when {reason}, the old token is not used and nothing is sent again", async () =>
            {
                openAi.Reset();
                prepare(openAi);
                using var kept = Kept(Session(left: 60), openAi, out var home);
                Require(await Token(kept) is null && await Status(kept) == "sign-in-needed" && !kept.Covers(DateTimeOffset.UtcNow), "still used");
                openAi.Reset();
                Require(await Token(kept) is null && openAi.Requests.Count == 0, "sent again");
                kept.Dispose();
                using var again = new GuardSignIn(home, TimeProvider.System, openAi.Transport);
                Require(await Status(again) == "sign-in-needed" && await Token(again) is null && openAi.Requests.Count == 0, "sent after a restart");
                again.Keep(Session());
                Require(await Token(again) == "access-0" && await Status(again) == "signed-in", "a new sign-in did not help");
            });
        await Check("a clock that is set back does not stop the next try", async () =>
        {
            openAi.Reset();
            openAi.Refuse = true;
            var clock = new MovedClock();
            using var kept = Kept(Session(left: 60), openAi, out _, clock);
            Require(await Token(kept) == "access-0" && openAi.Attempts == 1, "first");
            clock.Move(TimeSpan.FromMinutes(-10));
            Require(await Token(kept) == "access-0" && openAi.Attempts == 1, "too soon");
            clock.Elapse(TimeSpan.FromSeconds(16));
            Require(await Token(kept) == "access-0" && openAi.Attempts == 2, "never tried again");
        });
        await Check("an answer that never comes ends the renewal after ten seconds", async () =>
        {
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var kept = Kept(Session(left: 60), openAi, out _);
            Require(await Token(kept).WaitAsync(TimeSpan.FromSeconds(14)) is null && await Status(kept) == "sign-in-needed", "used");
            openAi.Hold.SetResult();
        });
        await Check("closing the sign-in lets a running renewal finish first", async () =>
        {
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var kept = Kept(Session(left: 60), openAi, out var home);
            var asking = Token(kept);
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            var closing = Task.Run(kept.Dispose);
            await Task.Delay(200);
            Require(!closing.IsCompleted, "did not wait");
            openAi.Hold.SetResult();
            await closing.WaitAsync(TimeSpan.FromSeconds(10));
            Require(File.ReadAllText(FileOf(home)).Contains("refresh-1"), "lost");
            await asking;
            openAi.Reset();
            var closed = Kept(Session(left: 60), openAi, out _);
            closed.Dispose();
            // The system gives the closed folder's number to the next one. A late save must not end up there.
            var other = Folder();
            var opened = Enumerable.Range(0, 20).Select(_ => PosixPrivateStorage.OpenDirectory(other)).ToArray();
            await Token(closed);
            foreach (var handle in opened) handle.Dispose();
            Require(openAi.Attempts == 0 && Directory.GetFileSystemEntries(other).Length == 0, "renewed after closing");
        });
        await Check("when the file cannot be written, no renewal is sent", async () =>
        {
            openAi.Reset();
            var clock = new MovedClock();
            using var kept = Kept(Session(left: 60), openAi, out var home, clock);
            File.SetUnixFileMode(home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try { Require(await Token(kept) == "access-0" && openAi.Attempts == 0, "sent"); }
            finally { File.SetUnixFileMode(home, Private | UnixFileMode.UserExecute); }
            clock.Move(TimeSpan.FromSeconds(16));
            Require(await Token(kept) == "access-1", "never tried again");
        });
        await Check("the guard's own connection rules are strict", () =>
        {
            using var handler = GuardRenewal.Transport();
            Require(GuardRenewal.Address.AbsoluteUri == "https://auth.openai.com/api/accounts/oauth/token", "address");
            Require(!handler.AllowAutoRedirect && !handler.UseProxy && !handler.UseCookies && handler.AutomaticDecompression == DecompressionMethods.None &&
                handler.SslOptions.RemoteCertificateValidationCallback is null &&
                handler.SslOptions.CertificateChainPolicy?.ApplicationPolicy is [{ Value: "1.3.6.1.5.5.7.3.1" }] && // Server certificates only.
                handler.SslOptions.CertificateChainPolicy is { DisableCertificateDownloads: true, RevocationMode: X509RevocationMode.Offline,
                    VerificationFlags: X509VerificationFlags.NoFlag, TrustMode: X509ChainTrustMode.System } &&
                (handler.SslOptions.EnabledSslProtocols & ~(SslProtocols.Tls12 | SslProtocols.Tls13)) == 0 &&
                handler.SslOptions.EnabledSslProtocols != SslProtocols.None, "options");
        });

        // Covering a call
        await Check("a sign-in covers a call only until its token ends", () =>
        {
            var session = Session();
            using var kept = Kept(session, openAi, out _);
            Require(kept.Covers(session.Expires) && !kept.Covers(session.Expires.AddMilliseconds(1)), "end");
        });

        // Signing out
        await Check("a sign-out ends the calls, removes the file and survives a restart", async () =>
        {
            GuardSignIn? kept = null;
            var ended = 0;
            var coveredThen = true;
            var home = Folder();
            using (kept = new GuardSignIn(home, TimeProvider.System, openAi.Transport,
                () => { ended++; coveredThen = kept!.Covers(DateTimeOffset.UtcNow); }))
            {
                kept.Keep(Session());
                await SignOut(kept);
                Require(ended == 1 && !coveredThen, "calls");
                Require(await Status(kept) == "signed-out" && await Token(kept) is null && Secrets(home) == 0, "file");
                await SignOut(kept); // A second one changes nothing.
            }
            using var again = new GuardSignIn(home, TimeProvider.System, openAi.Transport);
            Require(await Status(again) == "signed-out", "restart");
        });
        await Check("a sign-out during a renewal wins", async () =>
        {
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var kept = Kept(Session(left: 60), openAi, out var home);
            var asking = Token(kept);
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            await SignOut(kept).WaitAsync(TimeSpan.FromSeconds(3)); // It does not wait for OpenAI.
            openAi.Hold.SetResult();
            Require(await asking is null && await Status(kept) == "signed-out" && !File.Exists(FileOf(home)), "came back");
        });
        await Check("a new sign-in during a renewal wins", async () =>
        {
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var kept = Kept(Session(left: 60), openAi, out var home);
            var asking = Token(kept);
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            kept.Keep(Session() with { AccessToken = "newer" });
            openAi.Hold.SetResult();
            Require(await asking == "newer" && await Token(kept) == "newer" && File.ReadAllText(FileOf(home)).Contains("newer"), "overwritten");
        });
        await Check("a sign-out also removes a half-written file, and goes on until it can", async () =>
        {
            using var kept = Kept(Session(), openAi, out var home);
            var staged = Path.Combine(home, "." + GuardSignIn.FileName + ".stage");
            File.WriteAllText(staged, "secret");
            File.SetUnixFileMode(home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Task ending;
            try
            {
                ending = SignOut(kept);
                await Task.Delay(1500);
                Require(!ending.IsCompleted && await Status(kept) == "signing-out" && await Token(kept) is null, "claimed success or kept the token");
            }
            finally { File.SetUnixFileMode(home, Private | UnixFileMode.UserExecute); }
            await ending;
            Require(await Status(kept) == "signed-out" && Secrets(home) == 0, "left behind");
        });
        await Check("a half-written file from a crash is removed at the start", () =>
        {
            var home = Folder();
            File.WriteAllText(Path.Combine(home, "." + GuardSignIn.FileName + ".stage"), "secret");
            using var kept = new GuardSignIn(home, TimeProvider.System, openAi.Transport);
            Require(Directory.GetFileSystemEntries(home).Length == 0, "left behind");
        });

        // Together with the front door and the program
        await Check("stopping the guard lets a running renewal finish and saves it", async () =>
        {
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var kept = Kept(Session(left: 60), openAi, out var home);
            var me = PosixPrivateStorage.User;
            var door = GuardFrontDoor.Open(Folder(), new(me + 1, me, me + 2),
                new Dictionary<GuardOperation, GuardHandler> { [GuardOperation.Token] = kept.TokenAsync });
            using var connection = await Ask(Path.Combine(lastFolder, GuardFrontDoor.SocketName), GuardOperation.Token);
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            var stopping = door.DisposeAsync().AsTask();
            await Task.Delay(200);
            openAi.Hold.SetResult();
            await stopping.WaitAsync(TimeSpan.FromSeconds(10));
            Require(File.ReadAllText(FileOf(home)).Contains("refresh-1"), "lost");
        });
        await Check("the program keeps the sign-in when its settings name a folder", async () =>
        {
            var me = PosixPrivateStorage.User;
            string home = Folder(), socket = Folder(), sender = Folder(), settings = Path.Combine(fixture, "sign-in-settings.json"), file = Path.Combine(sender, "program");
            File.WriteAllText(file, "sender");
            using (var kept = new GuardSignIn(home, TimeProvider.System, openAi.Transport)) kept.Keep(Session());
            using var owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var q = owner.ExportParameters(false).Q;
            var all = new JsonObject
            {
                ["version"] = 1, ["ownerUserId"] = me + 1, ["senderUserId"] = me + 2, ["guardUserId"] = me, ["socketDirectory"] = socket,
                ["signInDirectory"] = home, ["ownerApprovalKey"] = Base64Url.EncodeToString([4, .. q.X!, .. q.Y!]), ["proofKeyDirectory"] = Folder(),
                ["proof"] = new JsonObject { ["deployment"] = Guid.NewGuid(), ["provider"] = "chatgpt-direct", ["model"] = "model-1",
                    ["routeSha256"] = new string('A', 64), ["destination"] = "https://api.openai.com/v1/responses", ["senderDirectory"] = sender,
                    ["tlsHelperFile"] = file, ["networkLimitFile"] = file }
            };
            foreach (var missing in new[] { "signInDirectory", "ownerApprovalKey", "proofKeyDirectory", "proof" })
            {
                var some = all.DeepClone().AsObject();
                some.Remove(missing);
                File.WriteAllText(settings, some.ToJsonString());
                File.SetUnixFileMode(settings, Private);
                Throws<InvalidDataException>(() => GuardConfiguration.Load(settings));
            }
            File.WriteAllText(settings, all.ToJsonString());
            using var guard = Start(settings);
            try
            {
                await Until(() => guard.HasExited || File.Exists(Path.Combine(socket, GuardFrontDoor.SocketName)), "did not start");
                Require(!guard.HasExited, "stopped");
                Throws<IOException>(() => new GuardSignIn(home, TimeProvider.System, openAi.Transport).Dispose()); // It holds the folder.
            }
            finally { guard.Kill(); await guard.WaitForExitAsync(); }
            File.SetUnixFileMode(home, Private | UnixFileMode.UserExecute | UnixFileMode.OtherExecute);
            using var refused = Start(settings);
            try { await refused.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); }
            catch (TimeoutException) { refused.Kill(); throw; }
            Require(refused.ExitCode == 1, "started with a folder that is not private");
        });

        Console.WriteLine($"Credential guard sign-in: {passed} passed, {failed} failed, 0 skipped.");
        return failed == 0 && passed > 0 ? 0 : 1;
    }

    private static string lastFolder = "", lastHome = "";

    internal static string Folder()
    {
        var folder = Path.Combine(fixture, "s" + folders++);
        Directory.CreateDirectory(folder, Private | UnixFileMode.UserExecute);
        return lastFolder = folder;
    }

    // Everything except the account record, which stays after a sign-out.
    private static int Secrets(string home) => Directory.GetFileSystemEntries(home).Count(file => Path.GetFileName(file) != GuardSignIn.AccountFileName);
    internal static string FileOf(string home) => Path.Combine(home, GuardSignIn.FileName);
    private static bool Exists(string path) => File.Exists(path) || new FileInfo(path).LinkTarget is not null;

    internal static GuardSession Session(int left = 7200) => new(1, "urn:uuid:11111111-2222-4333-8444-555555555555", "client-1", "account-1",
        "access-0", "refresh-0", DateTimeOffset.UtcNow.AddSeconds(left - 14400), DateTimeOffset.UtcNow.AddSeconds(left), Scope.Split(' '));

    internal static GuardSignIn Kept(GuardSession session, Provider openAi, out string home, TimeProvider? clock = null)
    {
        home = lastHome = Folder();
        var kept = new GuardSignIn(home, clock ?? TimeProvider.System, openAi.Transport);
        kept.Keep(session);
        return kept;
    }

    internal static async Task<string?> Token(GuardSignIn kept)
    {
        var reply = await kept.TokenAsync(new("chatgpt", GuardOperation.Token), default).WaitAsync(TimeSpan.FromSeconds(20));
        if (reply.Refusal is null) return reply.Details!.Value.GetProperty("accessToken").GetString();
        Require(reply.Refusal == GuardRefusal.Unavailable, "refusal " + reply.Refusal);
        return null;
    }

    internal static async Task<string?> Status(GuardSignIn kept) =>
        await Task.FromResult(kept.View().State);

    internal static Task SignOut(GuardSignIn kept) => kept.SignOut().WaitAsync(TimeSpan.FromSeconds(20));

    private static async Task<Socket> Ask(string path, GuardOperation operation)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path));
        var message = GuardMessages.Write(new GuardRequest("chatgpt", operation));
        var frame = new byte[message.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)message.Length);
        message.CopyTo(frame, 4);
        await socket.SendAsync(frame);
        return socket;
    }

    private static Process Start(string settings)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "Confluxor.CredentialGuard.dll"), "serve", settings])
            { RedirectStandardError = true, UseShellExecute = false };
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        return Process.Start(start)!;
    }

    internal static async Task Until(Func<bool> condition, string problem)
    {
        for (var attempt = 0; attempt < 400; attempt++, await Task.Delay(25)) if (condition()) return;
        throw new InvalidOperationException(problem);
    }

    internal static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("accepted");
    }

    internal static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    internal static async Task Check(string name, Delegate body)
    {
        try
        {
            if (body is Func<Task> asynchronous) await asynchronous().WaitAsync(TimeSpan.FromSeconds(60));
            else ((Action)body)();
            passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception error)
        {
            failed++;
            Console.WriteLine($"FAIL {name}: {error.GetType().Name}: {error.Message}");
        }
    }

    internal sealed class MovedClock : TimeProvider
    {
        private long moved, elapsed;
        internal void Move(TimeSpan by) => Interlocked.Add(ref moved, by.Ticks);
        internal void Elapse(TimeSpan by) => Interlocked.Add(ref elapsed, (long)(by.TotalSeconds * TimestampFrequency));
        public override long GetTimestamp() => base.GetTimestamp() + Interlocked.Read(ref elapsed);
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddTicks(Interlocked.Read(ref moved));
    }

    internal sealed record Seen(string Line, string Host, string Body, string Authorization);

    /// <summary>A simulated sign-in server. It answers each renewal with the next made-up tokens.</summary>
    internal sealed class Provider : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2 certificate = MakeCertificate();
        private int attempts;
        internal List<Seen> Requests { get; private set; } = [];
        internal int Attempts => Volatile.Read(ref attempts);
        internal TaskCompletionSource? Hold { get; set; }
        internal Func<Seen, string?>? Route { get; set; }
        internal string Models { get; set; } = "";
        internal List<Seen> Endings { get; private set; } = []; // What a sign-out sends. It is not part of Requests.
        internal int EndStatus { get; set; }
        internal TaskCompletionSource? EndHold { get; set; }
        internal Func<string, string> Metadata { get; set; } = text => text;
        internal int Status { get; set; }
        internal int Seconds { get; set; }
        internal string Type { get; set; } = "";
        internal bool Refuse { get; set; }
        internal bool WrongCertificate { get; set; }
        internal bool Drop { get; set; }
        internal Func<string, string> Answer { get; set; } = text => text;

        internal const string ModelList = """{"models":[{"slug":"other","visibility":"list"},{"slug":"model-1","visibility":"list","title":"Model 1"}]}""";

        internal Provider()
        {
            Reset();
            listener.Start();
            _ = Accept();
        }

        internal void Reset()
        {
            Requests = [];
            attempts = 0;
            Hold = EndHold = null;
            Endings = [];
            EndStatus = 200;
            Metadata = text => text;
            Route = null;
            Models = ModelList;
            Status = 200;
            Seconds = 7200;
            Type = "application/json";
            Refuse = WrongCertificate = Drop = false;
            Answer = text => text;
        }

        /// <summary>The guard's real connection rules. Only the address and the trusted certificate are changed.</summary>
        internal HttpMessageHandler Transport()
        {
            var handler = GuardRenewal.Transport(async (_, token) =>
            {
                Interlocked.Increment(ref attempts);
                if (Refuse) throw new SocketException((int)SocketError.ConnectionRefused);
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(listener.LocalEndpoint, token);
                return new NetworkStream(socket, ownsSocket: true);
            });
            var trusted = !WrongCertificate;
            handler.SslOptions.RemoteCertificateValidationCallback = (_, seen, _, errors) => trusted &&
                seen?.GetCertHashString() == certificate.GetCertHashString() && (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0;
            return handler;
        }

        private async Task Accept()
        {
            try { while (true) _ = Serve(await listener.AcceptSocketAsync()); }
            catch (Exception error) when (error is SocketException or ObjectDisposedException) { }
        }

        private async Task Serve(Socket socket)
        {
            try
            {
                await using var tls = new SslStream(new NetworkStream(socket, ownsSocket: true));
                await tls.AuthenticateAsServerAsync(certificate);
                using var reader = new StreamReader(tls, Encoding.ASCII);
                var line = await reader.ReadLineAsync() ?? "";
                if (line == "") return; // The client left without a request, for example because of the certificate.
                string host = "", authorization = "", header;
                var length = 0;
                while ((header = await reader.ReadLineAsync() ?? "") != "")
                {
                    if (header.StartsWith("Host: ", StringComparison.OrdinalIgnoreCase)) host = header[6..];
                    if (header.StartsWith("Authorization: ", StringComparison.OrdinalIgnoreCase)) authorization = header[15..];
                    if (header.StartsWith("Content-Length: ", StringComparison.OrdinalIgnoreCase)) length = int.Parse(header[16..]);
                }
                var body = new char[length];
                if (length > 0) await reader.ReadBlockAsync(body); // With nothing to read it would wait for more.
                if (line is "GET /.well-known/openid-configuration HTTP/1.1" or "POST /end HTTP/1.1")
                {
                    Endings.Add(new(line, host, new string(body), authorization));
                    var post = line.StartsWith("POST ");
                    if (post && EndHold is { } holding) await holding.Task;
                    if (Drop) return;
                    var said = post ? "" : Metadata("""{"issuer":"https://auth.openai.com","revocation_endpoint":"https://auth.openai.com/end","other":1}""");
                    await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(post ? EndStatus : 200)} Answer\r\nContent-Type: application/json\r\nLocation: /elsewhere\r\n" +
                        $"Content-Length: {said.Length}\r\nConnection: close\r\n\r\n{said}"));
                    return;
                }
                Requests.Add(new(line, host, new string(body), authorization));
                if (Hold is { } hold) await hold.Task;
                if (Drop) return;
                var text = Route?.Invoke(Requests[^1]) ?? Answer(line.StartsWith("GET ") ? Models : JsonSerializer.Serialize(new { access_token = "access-1", refresh_token = "refresh-1", token_type = "Bearer",
                    expires_in = Seconds, scope = Scope }));
                await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {Status} Answer\r\nContent-Type: {Type}\r\nLocation: /elsewhere\r\n" +
                    $"Content-Length: {text.Length}\r\nConnection: close\r\n\r\n{text}"));
            }
            catch (Exception error) when (error is IOException or SocketException or AuthenticationException or ObjectDisposedException) { }
        }

        private static X509Certificate2 MakeCertificate()
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=Simulated sign-in", key, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("auth.openai.com");
            names.AddDnsName("api.openai.com");
            request.CertificateExtensions.Add(names.Build());
            using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
            return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
        }

        public void Dispose()
        {
            listener.Stop();
            certificate.Dispose();
        }
    }
}
