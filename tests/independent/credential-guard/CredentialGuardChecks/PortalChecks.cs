using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.CredentialGuard;
using static SignInChecks;

/// <summary>Offline checks of the owner's requests. A made-up key plays Touch ID, and a plain socket plays the browser.</summary>
internal static class PortalChecks
{
    private const string Email = "owner+test@example.com";
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1), Minute = TimeSpan.FromMinutes(1), Day = TimeSpan.FromDays(1);
    private static readonly Guid Installation = Guid.Parse("0f8b5c1e-6f0a-4c53-9d2e-3b7a1c9e4d20");

    internal static async Task<int> Run(string folder)
    {
        Fixture = Path.GetFullPath(folder);
        using var openAi = new Provider();
        async Task With(Func<World, Task> body)
        {
            openAi.Reset();
            using var world = new World(openAi);
            await body(world);
        }

        // The owner's approval
        // The signed example of the owner's helper: made-up values and a key that no longer exists.
        foreach (var (approval, account, email, nonce, signature) in new (string, string?, string?, string, string)[]
        {
            ("sign-in", null, null, "juiXETMMHM85ouZa0Su9ffSkou6Ff1O0gj8A_st70lI",
                "HYaPzTrAnHrEtrlQJXFJkLaQse4MhawpEChLvOM+gd3tAaJcVx7FFmjuwAozePqgJ3i3NPf/BOpgfcrDCUFTSA=="),
            ("confirm", "E067EB50D568817A97CCAB1FA25E6CF54CA0213EC4EAFBB6020B73AF53732C37", Email, "VTKV5LhIvueBwwoMhqW3MTMIBuqsohTeGV5IdhuKYe4",
                "+hgg4Wi3WKTJJMeemHaLjsEhsQoYxahj7S8tfFUUjsQ/QwklK3mtXy0BGYFf4Tojn6PgIYovtLB4Et0b4LVRhA==")
        })
            await SignInChecks.Check($"the helper's signed example for {approval} is written byte for byte and accepted", () =>
            {
                var clock = new MovedClock();
                clock.Move(DateTimeOffset.FromUnixTimeMilliseconds(1798761600000) - clock.GetUtcNow() + Second);
                var owner = new GuardOwnerApproval("BGP8h_ko7YVp3KmuZYWZErKwJtLOK801BLDcg9ksNwjA4HHntLfEt6TG97XfBgEqRSJx_1bMz5ZGAe2dgUmnm0U", Installation, clock);
                var payload = owner.Wait(new(1, "confluxor-chatgpt-owner-approval-v1", approval, Installation, account, email, 1, nonce, 1798761600000, 1798761720000));
                var quoted = (string? text) => text is null ? "null" : $"\"{text}\"";
                SignInChecks.Require(Text(payload) == $$"""{"version":1,"purpose":"confluxor-chatgpt-owner-approval-v1","approval":"{{approval}}","installation":"{{Installation}}","account":{{quoted(account)}},"email":{{quoted(email)}},"text":1,"nonce":"{{nonce}}","issuedUnixMs":1798761600000,"expiresUnixMs":1798761720000}""", Text(payload));
                var answer = JsonSerializer.SerializeToElement(new { version = 1, algorithm = "ES256", payload, signature });
                SignInChecks.Require(owner.Take(answer)?.ToUnixTimeMilliseconds() == 1798761600000 && owner.Take(answer) is null, "refused or used twice");
            });
        foreach (var bad in new[] { "", "x", Base64Url.EncodeToString(new byte[65]), Base64Url.EncodeToString(new byte[64]) })
            await SignInChecks.Check($"a wrong public key of {bad.Length} characters is refused", () =>
                Throws<InvalidDataException>(() => _ = new GuardOwnerApproval(bad, Installation, TimeProvider.System)));
        foreach (var (reason, change) in new (string, Func<World, byte[], JsonObject>)[]
        {
            ("another key", (_, payload) => { using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256); return World.Signed(payload, other); }),
            ("a changed challenge", (world, payload) => World.Signed(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(payload).Replace("\"text\":1", "\"text\":2")), world.Owner)),
            ("a changed challenge under the old signature", (world, payload) => { var signed = World.Signed(payload, world.Owner); signed["payload"] = Convert.ToBase64String([.. payload, 32]); return signed; }),
            ("another algorithm", (world, payload) => { var signed = World.Signed(payload, world.Owner); signed["algorithm"] = "none"; return signed; }),
            ("another version", (world, payload) => { var signed = World.Signed(payload, world.Owner); signed["version"] = 2; return signed; }),
            ("an extra field", (world, payload) => { var signed = World.Signed(payload, world.Owner); signed["x"] = 1; return signed; }),
            ("a short signature", (world, payload) => { var signed = World.Signed(payload, world.Owner); signed["signature"] = "AAAA"; return signed; }),
            ("no signature", (world, payload) => { var signed = World.Signed(payload, world.Owner); signed.Remove("signature"); return signed; })
        })
            await SignInChecks.Check($"an approval with {reason} is refused, and the real one still works", () => With(async world =>
            {
                var operation = await world.Start("sign-in");
                var payload = await world.Challenge("sign-in", operation);
                var refused = await world.Ask(GuardOperation.Approve, change(world, payload));
                SignInChecks.Require(refused.Refusal is GuardRefusal.NotPermitted or GuardRefusal.InvalidRequest, "accepted");
                SignInChecks.Require((await world.Approve(payload)).Refusal is null, "the real one was lost");
            }));
        await SignInChecks.Check("an approval counts once", () => With(async world =>
        {
            await world.SignIn();
            var payload = await world.Challenge("confirm", await world.Start("confirm"));
            var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => world.Approve(payload))));
            SignInChecks.Require(answers.Count(answer => answer.Refusal is null) == 1, "counted more than once");
        }));
        foreach (var (reason, pass) in new (string, Action<MovedClock>)[]
        {
            ("two minutes by the clock", clock => clock.Move(2 * Minute)),
            ("two minutes by the elapsed time", clock => clock.Elapse(2 * Minute)),
            ("a clock before the challenge", clock => clock.Move(-5 * Second))
        })
            await SignInChecks.Check($"an approval is refused after {reason}", () => With(async world =>
            {
                await world.SignIn();
                var payload = await world.Challenge("confirm", await world.Start("confirm"));
                pass(world.Clock);
                SignInChecks.Require((await world.Approve(payload)).Refusal == GuardRefusal.NotPermitted && await world.State() == "confirmation-needed", "accepted");
            }));
        await SignInChecks.Check("a newer challenge replaces the earlier one", () => With(async world =>
        {
            var operation = await world.Start("sign-in");
            var first = await world.Challenge("sign-in", operation);
            var second = await world.Challenge("sign-in", operation);
            SignInChecks.Require((await world.Approve(first)).Refusal == GuardRefusal.NotPermitted && (await world.Approve(second)).Refusal is null, "order");
        }));
        await SignInChecks.Check("a question of a cancelled request does not approve the next one", () => With(async world =>
        {
            var old = await world.Challenge("sign-in", await world.Start("sign-in"));
            await world.Cancel();
            await world.Start("sign-in");
            SignInChecks.Require((await world.Approve(old)).Refusal == GuardRefusal.NotPermitted, "accepted");
        }));
        await SignInChecks.Check("a challenge needs the open request of the same kind, and none after the approval", () => With(async world =>
        {
            var ask = (string approval, Guid operation) => world.Ask(GuardOperation.Challenge, new JsonObject { ["approval"] = approval, ["operation"] = operation });
            SignInChecks.Require((await ask("sign-in", Guid.NewGuid())).Refusal == GuardRefusal.NotPermitted, "without a request");
            var open = await world.Start("sign-in");
            SignInChecks.Require((await ask("sign-in", Guid.NewGuid())).Refusal == GuardRefusal.NotPermitted, "another request");
            SignInChecks.Require((await ask("confirm", open)).Refusal == GuardRefusal.NotPermitted, "another kind");
            await world.Approve(await world.Challenge("sign-in", open));
            SignInChecks.Require((await ask("sign-in", open)).Refusal == GuardRefusal.NotPermitted, "after the approval");
        }));
        await SignInChecks.Check("a challenge names the known account, and the email only for a confirmation", () => With(async world =>
        {
            var first = await world.Challenge("sign-in", await world.Start("sign-in"));
            SignInChecks.Require(Text(first).Contains("\"account\":null,\"email\":null"), "first");
            await world.Cancel();
            await world.SignIn();
            var account = GuardAccount.Hash(world.Flow.Asked["ext_agent_host_id"], "client-1", "account-1");
            var question = await world.Challenge("confirm", await world.Start("confirm"));
            var confirm = Text(question);
            SignInChecks.Require(confirm.Contains($"\"installation\":\"{Installation}\",\"account\":\"{account}\",\"email\":\"{Email}\""), confirm);
            SignInChecks.Require((await world.Ask(GuardOperation.Decline, new() { ["nonce"] = (string)JsonNode.Parse(question)!["nonce"]! })).Refusal is null, "decline");
            SignInChecks.Require(Text(await world.Challenge("sign-in", await world.Start("sign-in"))).Contains($"\"account\":\"{account}\",\"email\":null"), "again");
        }));

        // The status
        await SignInChecks.Check("the status has exactly the agreed fields", () => With(async world =>
        {
            var status = await world.Status();
            SignInChecks.Require(status.Select(field => field.Key).SequenceEqual(["revision", "state", "confirmBy", "attempt", "lastAttempt", "remoteSignOut"]), status.ToJsonString());
            SignInChecks.Require((string?)status["state"] == "signed-out" && status["confirmBy"] is null && status["attempt"] is null && status["lastAttempt"] is null, "values");
            var operation = await world.Start("sign-in");
            var attempt = (await world.Status())["attempt"]!.AsObject();
            SignInChecks.Require(attempt.Select(field => field.Key).SequenceEqual(["kind", "operation", "deadline"]) &&
                (string?)attempt["kind"] == "sign-in" &&
                (string?)attempt["operation"] == operation.ToString() &&
                Math.Abs((long)attempt["deadline"]! - world.Clock.GetUtcNow().Add(3 * Minute).ToUnixTimeMilliseconds()) < 10_000, "attempt");
        }));
        await SignInChecks.Check("a sign-in needs the owner's confirmation before it can be used", () => With(async world =>
        {
            var operation = await world.SignIn();
            var status = await world.Status();
            SignInChecks.Require((string?)status["state"] == "confirmation-needed" && status["attempt"] is null && status["confirmBy"] is null, status.ToJsonString());
            SignInChecks.Require(status["lastAttempt"]!.ToJsonString() == $$"""{"kind":"sign-in","operation":"{{operation}}","result":"completed"}""", "last");
            SignInChecks.Require(await world.ConfirmedNow() is null, "usable");
            var before = world.Clock.GetUtcNow().ToUnixTimeMilliseconds();
            await world.Confirm();
            status = await world.Status();
            var confirmed = (await world.ConfirmedNow())!.Value;
            SignInChecks.Require((string?)status["state"] == "signed-in" && (long)status["confirmBy"]! == confirmed.AddDays(30).ToUnixTimeMilliseconds(), "state");
            SignInChecks.Require(confirmed.ToUnixTimeMilliseconds() >= before && confirmed <= world.Clock.GetUtcNow(), "time");
        }));
        await SignInChecks.Check("the confirmation survives a restart and a renewed token, and a new sign-in needs a new one", () => With(async world =>
        {
            await world.SignIn();
            await world.Confirm();
            var confirmed = await world.ConfirmedNow();
            world.Clock.Move(110 * Minute); // The token lasts two hours.
            openAi.Route = null;
            SignInChecks.Require(await Token(world.Kept) == "access-1" && await world.ConfirmedNow() == confirmed, "renewal");
            await world.Confirm(); // Again, with nothing being renewed any more.
            SignInChecks.Require(await world.ConfirmedNow() > confirmed, "not newer");
            confirmed = await world.ConfirmedNow();
            var number = world.Kept.View().Change;
            SignInChecks.Require(world.Kept.Confirmed(number - 1) is null && !world.Kept.Confirm(number - 1, world.Clock.GetUtcNow()), "for another sign-in");
            world.Restart();
            SignInChecks.Require(await world.State() == "signed-in" && await world.ConfirmedNow() == confirmed, "restart");
            await world.SignIn();
            SignInChecks.Require(await world.State() == "confirmation-needed" && await world.ConfirmedNow() is null, "new sign-in");
        }));
        await SignInChecks.Check("a confirmation during a renewal is kept, and a crash then does not reuse the old token", () => With(async world =>
        {
            await world.SignIn();
            world.Clock.Move(110 * Minute);
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var asking = Token(world.Kept);
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            await world.Confirm();
            SignInChecks.Require(File.ReadAllText(FileOf(world.Home)).Contains("\"renewing\":true"), "the note was lost");
            openAi.Hold.SetResult();
            SignInChecks.Require(await asking == "access-1" && await world.State() == "signed-in", "the confirmation was lost");
            world.Restart();
            SignInChecks.Require(await world.State() == "signed-in" && await Token(world.Kept) == "access-1", "after a restart");
        }));
        foreach (var (reason, move) in new (string, TimeSpan)[] { ("30 days", 30 * Day), ("a clock from before it", -Minute) })
            await SignInChecks.Check($"after {reason} the owner must confirm again", () => With(async world =>
            {
                await world.SignIn();
                await world.Confirm();
                if (move > Day) world.Clock.Move(move - Minute);
                SignInChecks.Require(await world.State() == "signed-in", "first");
                if (move > Day) world.Clock.Move(Minute - move);
                world.Clock.Move(move);
                SignInChecks.Require(await world.State() == "confirmation-needed", "still confirmed");
                await world.Confirm();
                SignInChecks.Require(await world.State() == "signed-in", "again");
            }));
        await SignInChecks.Check("a revision is 64 lowercase hex characters, as the Worker expects, and is made at random", () => With(async world =>
        {
            var seen = new HashSet<string>();
            for (var i = 0; i < 20; i++, world.Restart())
            {
                var revision = await world.Revision();
                SignInChecks.Require(revision.Length == 64 && revision.All(char.IsAsciiHexDigitLower), revision);
                SignInChecks.Require(seen.Add(revision), "repeated for the same facts");
            }
        }));
        await SignInChecks.Check("the revision changes with each change and only then", () => With(async world =>
        {
            var seen = new HashSet<string> { await world.Revision() };
            SignInChecks.Require(!seen.Add(await world.Revision()), "without a change");
            var operation = await world.Start("sign-in");
            SignInChecks.Require(seen.Add(await world.Revision()), "open");
            var link = Link(await world.Approve(await world.Challenge("sign-in", operation)));
            SignInChecks.Require(seen.Add(await world.Revision()), "approved");
            world.Flow.Follow(link);
            await world.Browse();
            SignInChecks.Require(seen.Add(await world.Revision()), "completed");
            await world.Confirm();
            SignInChecks.Require(seen.Add(await world.Revision()), "confirmed");
            world.Clock.Move(110 * Minute);
            openAi.Route = null;
            SignInChecks.Require(await Token(world.Kept) == "access-1" && !seen.Add(await world.Revision()), "a renewed token");
            await world.SignOut();
            SignInChecks.Require(seen.Add(await world.Revision()), "signed out");
            world.Restart();
            SignInChecks.Require(seen.Add(await world.Revision()), "restart");
        }));
        await SignInChecks.Check("no answer for the portal holds a token, a link, an email or an account", () => With(async world =>
        {
            var texts = new List<string>();
            world.Seen = texts.Add;
            await world.SignIn();
            await world.Confirm();
            await world.SignOut();
            SignInChecks.Require(texts.Count > 5, "nothing seen");
            foreach (var secret in new[] { "access-", "refresh-", "http", "@", "account-1", "client-1", "urn:", GuardAccount.Hash(world.Flow.Asked["ext_agent_host_id"], "client-1", "account-1") })
                SignInChecks.Require(!texts.Any(text => text.Contains(secret)), secret);
        }));

        // Requests
        foreach (var operation in new[] { GuardOperation.SignIn, GuardOperation.Confirm, GuardOperation.SignOut })
            await SignInChecks.Check($"{operation} needs a request number and the present revision", () => With(async world =>
            {
                await world.SignIn();
                var revision = await world.Revision();
                foreach (var details in new[] { null, new JsonObject(), new JsonObject { ["operation"] = Guid.NewGuid() }, new JsonObject { ["revision"] = revision },
                    new JsonObject { ["operation"] = Guid.Empty, ["revision"] = revision }, new JsonObject { ["operation"] = Guid.NewGuid(), ["revision"] = revision, ["x"] = 1 } }
                    .Concat(new JsonNode?[] { null, 1, "", Guid.NewGuid(), new string('A', 64), new string('g', 64), revision[1..], revision + "0", " " + revision[1..] }
                        .Select(wrong => new JsonObject { ["operation"] = Guid.NewGuid(), ["revision"] = wrong })))
                    SignInChecks.Require((await world.Ask(operation, details)).Refusal == GuardRefusal.InvalidRequest, details?.ToJsonString() ?? "none");
                SignInChecks.Require((await world.Ask(operation, new() { ["operation"] = Guid.NewGuid(), ["revision"] = new string('0', 64) })).Refusal == GuardRefusal.Outdated, "an old revision");
                SignInChecks.Require(await world.Revision() == revision, "something changed");
            }));
        await SignInChecks.Check("the same request number starts nothing again, and never another request", () => With(async world =>
        {
            var revision = await world.Revision();
            var same = new JsonObject { ["operation"] = Guid.NewGuid(), ["revision"] = revision };
            SignInChecks.Require((await world.Ask(GuardOperation.SignIn, same)).Refusal is null, "first");
            var open = await world.Revision();
            SignInChecks.Require((await world.Ask(GuardOperation.SignIn, same)).Refusal is null && await world.Revision() == open, "while open");
            SignInChecks.Require((await world.Ask(GuardOperation.SignOut, new() { ["operation"] = same["operation"]!.DeepClone(), ["revision"] = open })).Refusal == GuardRefusal.Conflict, "another request");
            await world.Cancel();
            var ended = await world.Revision();
            SignInChecks.Require((await world.Ask(GuardOperation.SignIn, same)).Refusal is null && await world.Revision() == ended, "after the end");
        }));
        await SignInChecks.Check("many requests do not pile up, and the latest number still counts", () => With(async world =>
        {
            var first = await world.Start("sign-in");
            for (var i = 0; i < GuardPortal.RememberedRequests; i++)
            {
                await world.Cancel();
                await world.Start("sign-in");
            }
            SignInChecks.Require((await world.Ask(GuardOperation.Cancel, new() { ["operation"] = first })).Refusal == GuardRefusal.Conflict, "piled up");
            SignInChecks.Require((await world.Cancel()).Refusal is null && (await world.Status())["attempt"] is null, "forgotten");
        }));
        await SignInChecks.Check("only one request can be open", () => With(async world =>
        {
            await world.SignIn();
            await world.Start("confirm");
            foreach (var operation in new[] { GuardOperation.SignIn, GuardOperation.Confirm })
                SignInChecks.Require((await world.Request(operation)).Refusal == GuardRefusal.Conflict, operation.ToString());
        }));
        await SignInChecks.Check("a confirmation cannot be cancelled, open or finished, and a sign-out ends it", () => With(async world =>
        {
            await world.SignIn();
            var operation = await world.Start("confirm");
            var status = await world.Status();
            SignInChecks.Require((await world.Cancel()).Refusal == GuardRefusal.Conflict && JsonNode.DeepEquals(await world.Status(), status) &&
                (string?)status["attempt"]!["kind"] == "confirm", "cancelled");
            var answer = await world.Approve(await world.Challenge("confirm", operation));
            SignInChecks.Require(answer.Refusal is null && (await world.Status())["lastAttempt"]!.ToJsonString() == $$"""{"kind":"confirm","operation":"{{operation}}","result":"completed"}""", "not confirmed");
            SignInChecks.Require((await world.Cancel()).Refusal == GuardRefusal.Conflict, "cancelled after the end");
            operation = await world.Start("confirm");
            await world.SignOut();
            SignInChecks.Require((await world.Status())["lastAttempt"]!.ToJsonString() == $$"""{"kind":"confirm","operation":"{{operation}}","result":"cancelled"}""", "still open");
        }));
        await SignInChecks.Check("an open confirmation ends when its sign-in is lost, and a new sign-in can start at once", () => With(async world =>
        {
            await world.SignIn();
            world.Clock.Move(110 * Minute);
            openAi.Reset();
            openAi.Status = 500;
            var operation = await world.Start("confirm");
            SignInChecks.Require(await Token(world.Kept) is null, "fixture");
            var status = await world.Status();
            SignInChecks.Require((string?)status["state"] == "sign-in-needed" && status["attempt"] is null &&
                status["lastAttempt"]!.ToJsonString() == $$"""{"kind":"confirm","operation":"{{operation}}","result":"failed"}""", status.ToJsonString());
            await world.Start("sign-in");
        }));
        await SignInChecks.Check("a confirmation needs a sign-in", () => With(async world =>
            SignInChecks.Require((await world.Request(GuardOperation.Confirm)).Refusal == GuardRefusal.Conflict, "accepted")));
        await SignInChecks.Check("status refuses details", () => With(async world =>
            SignInChecks.Require((await world.Ask(GuardOperation.Status, new())).Refusal == GuardRefusal.InvalidRequest, "accepted")));

        // Attempts that do not complete
        await SignInChecks.Check("a cancelled sign-in leaves the earlier one, at every step", () => With(async world =>
        {
            await world.SignIn();
            for (var step = 0; step < 4; step++)
            {
                var before = world.Kept.View().Change;
                var operation = await world.Start("sign-in");
                Task? browsing = null;
                if (step > 0)
                {
                    var payload = await world.Challenge("sign-in", operation);
                    if (step > 1) world.Flow.Follow(Link(await world.Approve(payload)));
                }
                if (step == 3)
                {
                    openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    var sent = openAi.Requests.Count;
                    browsing = world.Browse();
                    await Until(() => openAi.Requests.Count > sent, "no exchange");
                }
                SignInChecks.Require((await world.Cancel()).Refusal is null, "cancel");
                openAi.Hold?.SetResult();
                if (browsing is not null) await browsing;
                openAi.Hold = null;
                var status = await world.Status();
                SignInChecks.Require((string?)status["state"] == "confirmation-needed" && status["attempt"] is null && (string?)status["lastAttempt"]!["result"] == "cancelled" &&
                    (string?)status["lastAttempt"]!["operation"] == operation.ToString() && await Token(world.Kept) == "access-new" && world.Kept.View().Change == before, $"step {step}: {status.ToJsonString()}");
                if (step == 2) SignInChecks.Require(await world.Closed(), "the return address is still open");
            }
        }));
        await SignInChecks.Check("a cancel after the end undoes nothing, and an unknown one is refused", () => With(async world =>
        {
            var operation = await world.SignIn();
            var answer = await world.Ask(GuardOperation.Cancel, new() { ["operation"] = operation });
            SignInChecks.Require(answer.Refusal is null && (string?)(await world.Status())["lastAttempt"]!["result"] == "completed", "undone");
            SignInChecks.Require((await world.Ask(GuardOperation.Cancel, new() { ["operation"] = Guid.NewGuid() })).Refusal == GuardRefusal.Conflict, "unknown");
            await world.SignOut();
            SignInChecks.Require((await world.Cancel()).Refusal == GuardRefusal.Conflict, "a sign-out cannot be cancelled");
            SignInChecks.Require((await world.Ask(GuardOperation.Cancel, null)).Refusal == GuardRefusal.InvalidRequest, "no number");
            SignInChecks.Require((await world.Ask(GuardOperation.Cancel, new() { ["operation"] = Guid.Empty })).Refusal == GuardRefusal.InvalidRequest, "the empty number");
        }));
        foreach (var (clockName, pass) in new (string, Action<MovedClock, TimeSpan>)[]
            { ("the clock", (clock, by) => clock.Move(by)), ("the elapsed time", (clock, by) => { clock.Move(-Minute); clock.Elapse(by); }) })
            await SignInChecks.Check($"a request ends by itself, by {clockName}", () => With(async world =>
            {
                await world.Start("sign-in");
                pass(world.Clock, 3 * Minute);
                SignInChecks.Require((string?)(await world.Status())["lastAttempt"]?["result"] == "timed-out", "waiting for the owner");
                var payload = await world.Challenge("sign-in", await world.Start("sign-in"));
                pass(world.Clock, 100 * Second);
                var approved = await world.Approve(payload);
                if (clockName != "the clock") return; // The clock is before the challenge, so this approval is refused.
                world.Flow.Follow(Link(approved));
                pass(world.Clock, 4 * Minute);
                SignInChecks.Require((await world.Status())["attempt"] is not null, "too early");
                pass(world.Clock, Minute);
                SignInChecks.Require((string?)(await world.Status())["lastAttempt"]?["result"] == "timed-out" && await world.Closed(), "waiting for the browser");
            }));
        await SignInChecks.Check("the owner's refusal ends the request, and a wrong nonce does not", () => With(async world =>
        {
            var payload = await world.Challenge("sign-in", await world.Start("sign-in"));
            SignInChecks.Require((await world.Ask(GuardOperation.Decline, new() { ["nonce"] = new string('A', 43) })).Refusal == GuardRefusal.NotPermitted, "wrong nonce");
            var answer = await world.Ask(GuardOperation.Decline, new() { ["nonce"] = (string)JsonNode.Parse(payload)!["nonce"]! });
            SignInChecks.Require(answer is { Refusal: null, Details: null } && (string?)(await world.Status())["lastAttempt"]!["result"] == "declined", "not ended");
            SignInChecks.Require((await world.Approve(payload)).Refusal == GuardRefusal.NotPermitted, "approved afterwards");
        }));
        await SignInChecks.Check("another account and a failure are told apart, and both keep the earlier sign-in", () => With(async world =>
        {
            await world.SignIn();
            world.Flow.Subject = "account-2";
            await world.SignIn("different-account");
            world.Flow.Subject = "account-1";
            world.Flow.Claims = claims => claims["nonce"] = "x";
            await world.SignIn("failed");
            SignInChecks.Require(await Token(world.Kept) == "access-new", "lost");
        }));

        // The browser's return
        await SignInChecks.Check("the link returns to this computer, and only this computer can reach the address", () => With(async world =>
        {
            var link = Link(await world.Approve(await world.Challenge("sign-in", await world.Start("sign-in"))));
            world.Flow.Follow(link);
            var address = new Uri(world.Flow.Asked["redirect_uri"]);
            SignInChecks.Require(address.Host == "127.0.0.1" && address.AbsolutePath == "/auth/callback", address.AbsoluteUri);
            using var other = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
            Throws<SocketException>(() => other.Connect(IPAddress.IPv6Loopback, address.Port));
        }));
        await SignInChecks.Check("wrong calls to the return address end nothing, and the page says nothing private", () => With(async world =>
        {
            world.Flow.Follow(Link(await world.Approve(await world.Challenge("sign-in", await world.Start("sign-in")))));
            var good = world.Return();
            using var idle = await world.Dial(); // A program that connects and says nothing.
            var began = DateTimeOffset.UtcNow;
            SignInChecks.Require((await world.Send("GET / HTTP/1.1\r\n\r\n")).StartsWith("HTTP/1.1 400") && DateTimeOffset.UtcNow - began < 3 * Second, "held up");
            foreach (var request in new[] { $"GET {good.PathAndQuery.Replace("state=", "state=x")} HTTP/1.1\r\n\r\n", "GET / HTTP/1.1\r\n\r\n", $"POST {good.PathAndQuery} HTTP/1.1\r\n\r\n",
                "\r\n\r\n", "x\r\n\r\n", "GET http://example.com/ HTTP/1.1\r\n\r\n", "GET " + new string('x', 20000) + " HTTP/1.1\r\n\r\n" })
                SignInChecks.Require(!(await world.Send(request)).StartsWith("HTTP/1.1 200"), "accepted " + request[..Math.Min(20, request.Length)].Trim());
            SignInChecks.Require(openAi.Requests.Count == 0 && (await world.Status())["attempt"] is not null, "ended");
            var page = await world.Browse();
            SignInChecks.Require(page.StartsWith("HTTP/1.1 200") && page.Contains("Cache-Control: no-store") && page.Contains("Content-Security-Policy: default-src 'none'"), page);
            SignInChecks.Require(!page.Contains("code-1") && !page.Contains("account-1") && !page.Contains(Email) && !page.Contains("access-"), "private");
            SignInChecks.Require(await world.State() == "confirmation-needed" && await world.Closed(), "not completed");
        }));

        // Signing out
        await SignInChecks.Check("a sign-out is reported as done only when the calls are closed and the file is gone", () => With(async world =>
        {
            await world.SignIn();
            var closed = new TaskCompletionSource();
            world.CallsEnded = closed.Task;
            var answer = await world.Request(GuardOperation.SignOut);
            SignInChecks.Require(answer.Refusal is null && await world.State() == "signing-out" && await Token(world.Kept) is null, "state");
            SignInChecks.Require(!world.Kept.Keep(Session() with { Host = world.Flow.Asked["ext_agent_host_id"] }), "a sign-in was kept and would be removed");
            foreach (var operation in new[] { GuardOperation.SignIn, GuardOperation.SignOut, GuardOperation.Confirm })
                SignInChecks.Require((await world.Request(operation)).Refusal == GuardRefusal.Conflict, operation.ToString());
            closed.SetResult();
            await Until(() => world.State().Result == "signed-out", "never ended");
            SignInChecks.Require(!File.Exists(FileOf(world.Home)), "the file stayed");
            await world.SignIn();
        }));
        await SignInChecks.Check("a sign-out ends an open sign-in and discards its late result", () => With(async world =>
        {
            await world.SignIn();
            world.Flow.Follow(Link(await world.Approve(await world.Challenge("sign-in", await world.Start("sign-in")))));
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var sent = openAi.Requests.Count;
            var browsing = world.Browse();
            await Until(() => openAi.Requests.Count > sent, "no exchange");
            await world.SignOut();
            openAi.Hold.SetResult();
            await browsing;
            var status = await world.Status();
            SignInChecks.Require((string?)status["state"] == "signed-out" && (string?)status["lastAttempt"]!["result"] == "cancelled" && !File.Exists(FileOf(world.Home)), status.ToJsonString());
        }));
        await SignInChecks.Check("a guard that stops during a sign-out finishes it after the restart, before anything else", () => With(async world =>
        {
            await world.SignIn();
            var closed = new TaskCompletionSource();
            world.CallsEnded = closed.Task;
            await world.Request(GuardOperation.SignOut);
            world.Restart(); // The file is still there, because the calls were not closed.
            SignInChecks.Require(File.Exists(FileOf(world.Home)) && await world.State() == "signing-out" && await Token(world.Kept) is null, "after the restart");
            SignInChecks.Require((await world.Request(GuardOperation.SignIn)).Refusal == GuardRefusal.Conflict, "another change came first");
            closed.SetResult();
            await Until(() => world.State().Result == "signed-out", "not finished");
            SignInChecks.Require(!File.Exists(FileOf(world.Home)) && Directory.GetFiles(world.Home).Length == 1, "left behind");
            world.Restart();
            SignInChecks.Require(await world.State() == "signed-out", "again after a restart");
        }));
        await SignInChecks.Check("while the file cannot be removed the guard keeps saying signing-out, and tries again", () => With(async world =>
        {
            await world.SignIn();
            var closed = new TaskCompletionSource();
            world.CallsEnded = closed.Task;
            await world.Request(GuardOperation.SignOut);
            File.SetUnixFileMode(world.Home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                closed.SetResult();
                await Task.Delay(1500);
                SignInChecks.Require(await world.State() == "signing-out", "claimed success");
            }
            finally { File.SetUnixFileMode(world.Home, (UnixFileMode)0b111_000_000); }
            await Until(() => world.State().Result == "signed-out", "never tried again");
        }));

        // Ending the session at OpenAI
        async Task<string?> Ended(World world) => (string?)(await world.Status())["remoteSignOut"];
        await SignInChecks.Check("a sign-out ends the calls, then the session at OpenAI, and then removes the file", () => With(async world =>
        {
            await world.SignIn();
            var closed = new TaskCompletionSource();
            world.CallsEnded = closed.Task;
            openAi.EndHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await world.Request(GuardOperation.SignOut);
            await Task.Delay(300);
            SignInChecks.Require(openAi.Endings.Count == 0, "asked before the calls were closed");
            closed.SetResult();
            await Until(() => openAi.Endings.Count == 2, "not asked");
            SignInChecks.Require(File.Exists(FileOf(world.Home)) && await world.State() == "signing-out" && await Ended(world) is null, "removed before the answer");
            openAi.EndHold.SetResult();
            await Until(() => world.State().Result == "signed-out", "never ended");
            SignInChecks.Require(await Ended(world) == "confirmed" && !File.Exists(FileOf(world.Home)), "status");
            var (first, second) = (openAi.Endings[0], openAi.Endings[1]);
            SignInChecks.Require(first.Line.StartsWith("GET ") && first.Body == "" && second.Line.StartsWith("POST /end ") && openAi.Endings.All(sent => sent is { Host: "auth.openai.com", Authorization: "" }), "requests");
            SignInChecks.Require(second.Body == "token=refresh-new&token_type_hint=refresh_token&client_id=client-1", second.Body);
        }));
        await SignInChecks.Check("a passing failure at OpenAI is tried again", () => With(async world =>
        {
            await world.SignIn();
            openAi.EndStatus = 503;
            await world.Request(GuardOperation.SignOut);
            await Until(() => openAi.Endings.Count == 2, "not asked");
            await Task.Delay(100);
            openAi.EndStatus = 200;
            await Until(() => world.State().Result == "signed-out", "never ended");
            SignInChecks.Require(await Ended(world) == "confirmed" && openAi.Endings.Count == 4, "not again");
        }));
        foreach (var (reason, seconds, sent, prepare) in new (string, int, int, Action<Provider>)[]
        {
            ("OpenAI refuses", 3, 2, server => server.EndStatus = 400),
            ("OpenAI redirects", 3, 2, server => server.EndStatus = 307),
            ("another program answers", 14, 0, server => server.WrongCertificate = true),
            ("OpenAI cannot be reached", 14, 0, server => server.Refuse = true),
            ("OpenAI never answers", 14, 2, server => server.EndHold = new()),
            ("the address is on another host", 3, 1, server => server.Metadata = text => text.Replace("auth.openai.com/end", "example.com/end")),
            ("the address is on another port", 3, 1, server => server.Metadata = text => text.Replace("openai.com/end", "openai.com:444/end")),
            ("the address is not encrypted", 3, 1, server => server.Metadata = text => text.Replace("https://auth.openai.com/end", "http://auth.openai.com/end")),
            ("the address has a user name", 3, 1, server => server.Metadata = text => text.Replace("https://auth.openai.com/end", "https://a@auth.openai.com/end")),
            ("the description is of another issuer", 3, 1, server => server.Metadata = text => text.Replace("https://auth.openai.com\"", "https://example.com\"")),
            ("the description has no address", 3, 1, server => server.Metadata = text => text.Replace("revocation_endpoint", "x")),
            ("the description repeats a field", 3, 1, server => server.Metadata = text => text.Replace("{", "{\"issuer\":\"x\",")),
            ("the description is not JSON", 3, 1, server => server.Metadata = _ => "ok"),
            ("the description is very large", 3, 1, server => server.Metadata = text => text + new string(' ', 128 * 1024))
        })
            await SignInChecks.Check($"when {reason}, the sign-in is removed anyway, and the status says so until the next sign-in", () => With(async world =>
            {
                await world.SignIn();
                prepare(openAi);
                await world.Request(GuardOperation.SignOut);
                for (var left = seconds * 20; left > 0 && await world.State() != "signed-out"; left--) await Task.Delay(50);
                SignInChecks.Require(await world.State() == "signed-out" && await Ended(world) == "unconfirmed" && !File.Exists(FileOf(world.Home)), "status");
                SignInChecks.Require(openAi.Endings.Count == sent, "sent " + openAi.Endings.Count);
                world.Restart();
                SignInChecks.Require(await Ended(world) == "unconfirmed", "forgotten by a restart");
                openAi.Reset();
                await world.SignIn();
                SignInChecks.Require(await Ended(world) is null, "still there after a sign-in");
                await world.SignOut();
                SignInChecks.Require(await Ended(world) == "confirmed", "the next one");
            }));
        await SignInChecks.Check("a sign-out during a renewal is not confirmed, and sends nothing", () => With(async world =>
        {
            await world.SignIn();
            world.Clock.Move(110 * Minute);
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var asking = Token(world.Kept);
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            await world.SignOut();
            SignInChecks.Require(await Ended(world) == "unconfirmed" && openAi.Endings.Count == 0, "sent the used token");
            openAi.Hold.SetResult();
            SignInChecks.Require(await asking is null, "came back");
        }));
        await SignInChecks.Check("such a sign-out sends nothing after a restart either", () => With(async world =>
        {
            await world.SignIn();
            world.Clock.Move(110 * Minute);
            openAi.Reset();
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var asking = Token(world.Kept);
            await Until(() => openAi.Requests.Count == 1, "no renewal");
            world.CallsEnded = new TaskCompletionSource().Task;
            await world.Request(GuardOperation.SignOut);
            openAi.Hold.SetResult();
            await asking;
            world.CallsEnded = Task.CompletedTask;
            world.Restart();
            await Until(() => world.State().Result == "signed-out", "not finished");
            SignInChecks.Require(await Ended(world) == "unconfirmed" && openAi.Endings.Count == 0, "sent the used token");
        }));
        await SignInChecks.Check("a sign-out after a lost renewal is not confirmed, and sends nothing", () => With(async world =>
        {
            await world.SignIn();
            world.Clock.Move(110 * Minute);
            openAi.Reset();
            openAi.Status = 500;
            SignInChecks.Require(await Token(world.Kept) is null && await world.State() == "sign-in-needed", "fixture");
            await world.SignOut();
            SignInChecks.Require(await Ended(world) == "unconfirmed" && openAi.Endings.Count == 0, "sent the used token");
        }));
        await SignInChecks.Check("a guard that stops before OpenAI answers asks again after the restart", () => With(async world =>
        {
            await world.SignIn();
            openAi.EndHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await world.Request(GuardOperation.SignOut);
            await Until(() => openAi.Endings.Count == 2, "not asked");
            var began = DateTimeOffset.UtcNow;
            var held = openAi.EndHold;
            openAi.EndHold = null;
            world.Restart();
            SignInChecks.Require(DateTimeOffset.UtcNow - began < 3 * Second, "waited for OpenAI");
            await Until(() => world.State().Result == "signed-out", "not finished");
            held.SetResult();
            SignInChecks.Require(await Ended(world) == "confirmed" && openAi.Endings.Count == 4 && openAi.Endings[3].Body.StartsWith("token=refresh-new&"), "not asked again");
        }));
        await SignInChecks.Check("when the file cannot be removed yet, OpenAI is not asked twice", () => With(async world =>
        {
            await world.SignIn();
            openAi.EndHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await world.Request(GuardOperation.SignOut);
            await Until(() => openAi.Endings.Count == 2, "not asked");
            File.SetUnixFileMode(world.Home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                openAi.EndHold.SetResult();
                await Task.Delay(1500);
                SignInChecks.Require(await world.State() == "signing-out", "claimed success");
            }
            finally { File.SetUnixFileMode(world.Home, (UnixFileMode)0b111_000_000); }
            await Until(() => world.State().Result == "signed-out", "never ended");
            SignInChecks.Require(await Ended(world) == "confirmed" && openAi.Endings.Count == 2, "asked twice");
        }));
        foreach (var (moment, removed) in new[] { ("before the file was removed", false), ("after the file was removed", true) })
            await SignInChecks.Check($"a guard that stops {moment} remembers that OpenAI confirmed, and does not ask again", () => With(async world =>
            {
                await world.SignIn();
                var file = File.ReadAllBytes(FileOf(world.Home));
                await world.SignOut();
                SignInChecks.Require(await Ended(world) == "confirmed" && openAi.Endings.Count == 2, "fixture");
                // The files as they are when the guard stops at that moment.
                foreach (var (path, bytes) in new[] { (FileOf(world.Home), file), (Path.Combine(world.Home, GuardSignIn.EndingFileName), "{}"u8.ToArray()) }.Skip(removed ? 1 : 0))
                {
                    File.WriteAllBytes(path, bytes);
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                world.Restart();
                await Until(() => world.State().Result == "signed-out", "not finished");
                SignInChecks.Require(await Ended(world) == "confirmed" && openAi.Endings.Count == 2 && !File.Exists(FileOf(world.Home)), "asked again or forgotten");
            }));
        // A confirmed sign-out, and then a new sign-in that the guard cannot save.
        async Task Unsaved(World world)
        {
            await world.SignIn();
            await world.SignOut();
            SignInChecks.Require(await Ended(world) == "confirmed", "fixture");
            world.Flow.Follow(Link(await world.Approve(await world.Challenge("sign-in", await world.Start("sign-in")))));
            File.SetUnixFileMode(world.Home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try { await world.Browse(); }
            finally { File.SetUnixFileMode(world.Home, (UnixFileMode)0b111_000_000); }
        }
        await SignInChecks.Check("a sign-in that cannot be saved ends the answer of the earlier sign-out, and the next sign-out does not reuse it", () => With(async world =>
        {
            await Unsaved(world);
            var status = await world.Status();
            SignInChecks.Require((string?)status["state"] == "sign-in-needed" && (string?)status["lastAttempt"]!["result"] == "failed" && status["remoteSignOut"] is null, status.ToJsonString());
            await world.SignOut();
            SignInChecks.Require(await Ended(world) == "unconfirmed" && openAi.Endings.Count == 2, "the next sign-out: " + await Ended(world));
        }));
        await SignInChecks.Check("a guard that stops during that next sign-out does not reuse the earlier answer either", () => With(async world =>
        {
            await Unsaved(world);
            world.CallsEnded = new TaskCompletionSource().Task;
            await world.Request(GuardOperation.SignOut);
            SignInChecks.Require(File.Exists(Path.Combine(world.Home, GuardSignIn.EndingFileName)), "fixture");
            world.CallsEnded = Task.CompletedTask;
            world.Restart();
            await Until(() => world.State().Result == "signed-out", "not finished");
            SignInChecks.Require(await Ended(world) == "unconfirmed" && openAi.Endings.Count == 2, "after the restart: " + await Ended(world));
        }));
        await SignInChecks.Check("a next sign-out that cannot be saved at first does not reuse the earlier answer", () => With(async world =>
        {
            await Unsaved(world);
            File.SetUnixFileMode(world.Home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                await world.Request(GuardOperation.SignOut);
                await Task.Delay(1500);
                var status = await world.Status();
                SignInChecks.Require((string?)status["state"] == "signing-out" && status["remoteSignOut"] is null, status.ToJsonString());
            }
            finally { File.SetUnixFileMode(world.Home, (UnixFileMode)0b111_000_000); }
            await Until(() => world.State().Result == "signed-out", "never tried again");
            SignInChecks.Require(await Ended(world) == "unconfirmed" && openAi.Endings.Count == 2, "the next sign-out: " + await Ended(world));
        }));
        await SignInChecks.Check("a second sign-out keeps the answer of the first, through the portal and directly", () => With(async world =>
        {
            await world.SignIn();
            await world.SignOut();
            await world.SignOut();
            SignInChecks.Require(await Ended(world) == "confirmed", "through the portal: " + await Ended(world));
            await world.Kept.SignOut();
            SignInChecks.Require(await Ended(world) == "confirmed" && openAi.Endings.Count == 2, "directly: " + await Ended(world));
            world.Restart();
            SignInChecks.Require(await Ended(world) == "confirmed", "after a restart: " + await Ended(world));
        }));
        await SignInChecks.Check("while a sign-out goes on the status has no answer, also after a restart", () => With(async world =>
        {
            await world.SignIn();
            await world.SignOut();
            // The files as they are when the guard stops just before the end.
            var note = Path.Combine(world.Home, GuardSignIn.EndingFileName);
            File.WriteAllBytes(note, "{}"u8);
            File.SetUnixFileMode(note, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var closed = new TaskCompletionSource();
            world.CallsEnded = closed.Task;
            world.Restart();
            var status = await world.Status();
            SignInChecks.Require((string?)status["state"] == "signing-out" && status["remoteSignOut"] is null, status.ToJsonString());
            closed.SetResult();
            await Until(() => world.State().Result == "signed-out", "not finished");
            SignInChecks.Require(await Ended(world) == "confirmed" && openAi.Endings.Count == 2, "at the end: " + await Ended(world));
        }));
        await SignInChecks.Check("a sign-out without a sign-in changes nothing", () => With(async world =>
        {
            SignInChecks.Require((await world.Request(GuardOperation.SignOut)).Refusal is null && await world.State() == "signed-out" &&
                Directory.GetFileSystemEntries(world.Home).Length == 0, "changed");
        }));

        var (passed, failed) = Result;
        Console.WriteLine($"Credential guard portal: {passed} passed, {failed} failed, 0 skipped.");
        return failed == 0 && passed > 0 ? 0 : 1;
    }

    private static string Text(byte[] payload) => Encoding.UTF8.GetString(payload);

    private static Uri Link(GuardReply reply)
    {
        SignInChecks.Require(reply.Refusal is null && reply.Details?.EnumerateObject().Select(field => field.Name).SequenceEqual(["link"]) == true, "no link: " + reply.Refusal);
        return new(reply.Details!.Value.GetProperty("link").GetString()!);
    }

    /// <summary>One guard as the Worker, the helper and the browser see it.</summary>
    private sealed class World : IDisposable
    {
        private readonly Provider openAi;
        private GuardPortal portal;
        private Guid latest;
        internal ECDsa Owner { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        internal MovedClock Clock { get; } = new();
        internal string Home { get; } = SignInChecks.Folder();
        internal GuardSignIn Kept { get; private set; }
        internal NewSignInChecks.Flow Flow { get; private set; }
        internal Task CallsEnded { get; set; } = Task.CompletedTask;
        internal Action<string>? Seen { get; set; }

        internal World(Provider openAi)
        {
            this.openAi = openAi;
            (Kept, portal, Flow) = Make();
        }

        private (GuardSignIn, GuardPortal, NewSignInChecks.Flow) Make()
        {
            var kept = new GuardSignIn(Home, Clock, openAi.Transport, callsClosed: () => CallsEnded);
            var fresh = new GuardNewSignIn(kept, Clock, openAi.Transport);
            var q = Owner.ExportParameters(false).Q;
            var approval = new GuardOwnerApproval(Base64Url.EncodeToString([4, .. q.X!, .. q.Y!]), Installation, Clock);
            return (kept, new(kept, fresh, approval, Clock), new() { OpenAi = openAi, Kept = kept, Clock = Clock, Home = Home, New = fresh });
        }

        internal void Restart()
        {
            portal.Dispose();
            Kept.Dispose();
            (Kept, portal, Flow) = Make();
        }

        internal async Task<GuardReply> Ask(GuardOperation operation, JsonObject? details)
        {
            var message = GuardMessages.Write(new GuardRequest("chatgpt", operation, details is null ? null : JsonSerializer.SerializeToElement(details)));
            var reply = GuardMessages.Write(await portal.HandleAsync(GuardMessages.ReadRequest(message)!, default).WaitAsync(20 * Second));
            if (operation is not (GuardOperation.Challenge or GuardOperation.Approve)) Seen?.Invoke(Encoding.UTF8.GetString(reply));
            return GuardMessages.ReadReply(reply)!;
        }

        internal async Task<JsonObject> Status()
        {
            var reply = await Ask(GuardOperation.Status, null);
            SignInChecks.Require(reply.Refusal is null, "status " + reply.Refusal);
            return JsonNode.Parse(reply.Details!.Value.GetRawText())!.AsObject();
        }

        internal async Task<string?> State() => (string?)(await Status())["state"];
        internal async Task<string> Revision() => (string)(await Status())["revision"]!;
        internal Task<DateTimeOffset?> ConfirmedNow() => Task.FromResult(Kept.Confirmed(Kept.View().Change));

        internal async Task<GuardReply> Request(GuardOperation operation) =>
            await Ask(operation, new() { ["operation"] = latest = Guid.NewGuid(), ["revision"] = await Revision() });

        internal async Task<Guid> Start(string request)
        {
            var reply = await Request(request == "confirm" ? GuardOperation.Confirm : GuardOperation.SignIn);
            SignInChecks.Require(reply.Refusal is null && (string?)JsonNode.Parse(reply.Details!.Value.GetRawText())!["attempt"]?["operation"] == latest.ToString(), "not started: " + reply.Refusal);
            return latest;
        }

        internal Task<GuardReply> Cancel() => Ask(GuardOperation.Cancel, new() { ["operation"] = latest });

        internal async Task<byte[]> Challenge(string approval, Guid operation)
        {
            var reply = await Ask(GuardOperation.Challenge, new() { ["approval"] = approval, ["operation"] = operation });
            SignInChecks.Require(reply.Refusal is null, "challenge " + reply.Refusal);
            return reply.Details!.Value.GetProperty("payload").GetBytesFromBase64();
        }

        internal static JsonObject Signed(byte[] payload, ECDsa key) => new()
        {
            ["version"] = 1, ["algorithm"] = "ES256", ["payload"] = Convert.ToBase64String(payload),
            ["signature"] = Convert.ToBase64String(key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        };

        internal Task<GuardReply> Approve(byte[] payload) => Ask(GuardOperation.Approve, Signed(payload, Owner));

        internal async Task<Guid> SignIn(string result = "completed")
        {
            var operation = await Start("sign-in");
            Flow.Follow(Link(await Approve(await Challenge("sign-in", operation))));
            await Browse();
            SignInChecks.Require((string?)(await Status())["lastAttempt"]?["result"] == result, "sign-in: " + (await Status()).ToJsonString());
            return operation;
        }

        internal async Task Confirm()
        {
            var reply = await Approve(await Challenge("confirm", await Start("confirm")));
            SignInChecks.Require(reply is { Refusal: null, Details: null }, "confirm " + reply.Refusal);
        }

        internal async Task SignOut()
        {
            SignInChecks.Require((await Request(GuardOperation.SignOut)).Refusal is null, "sign-out");
            await Until(() => State().Result == "signed-out", "not signed out");
        }

        internal Uri Return() => new($"{Flow.Asked["redirect_uri"]}?code=code-1&client_id={Flow.Client}&state={Flow.Asked["state"]}");
        internal Task<string> Browse() => Send($"GET {Return().PathAndQuery} HTTP/1.1\r\nHost: {Return().Authority}\r\n\r\n");

        internal async Task<Socket> Dial()
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try { await socket.ConnectAsync(IPAddress.Loopback, new Uri(Flow.Asked["redirect_uri"]).Port); }
            catch { socket.Dispose(); throw; }
            return socket;
        }

        internal async Task<string> Send(string request)
        {
            using var socket = await Dial();
            await using var stream = new NetworkStream(socket);
            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
                using var reader = new StreamReader(stream);
                return await reader.ReadToEndAsync().WaitAsync(25 * Second);
            }
            catch (IOException) { return ""; }
        }

        internal async Task<bool> Closed()
        {
            for (var i = 0; i < 40; i++, await Task.Delay(50))
                try { (await Dial()).Dispose(); }
                catch (SocketException) { return true; }
            return false;
        }

        public void Dispose()
        {
            portal.Dispose();
            Kept.Dispose();
            Owner.Dispose();
        }
    }
}
