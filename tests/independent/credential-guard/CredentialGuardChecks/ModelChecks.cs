using Confluxor.CredentialGuard;
using static SignInChecks;

/// <summary>Offline checks of the guard's ChatGPT check. The credential is made up and "OpenAI" is a TLS server on this computer.</summary>
internal static class ModelChecks
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    internal static async Task<int> Run(string folder)
    {
        Fixture = Path.GetFullPath(folder);
        using var openAi = new Provider();
        // Each check starts with a fresh simulated OpenAI, a kept sign-in and a clock that can be moved.
        async Task With(Func<GuardModelCheck, GuardSignIn, MovedClock, Task> body, int left = 7200)
        {
            openAi.Reset();
            var clock = new MovedClock();
            using var kept = Kept(Session(left), openAi, out _, clock);
            await body(new(kept, "model-1", clock, openAi.Transport), kept, clock);
        }
        static async Task<DateTimeOffset?> Observe(GuardModelCheck check) => (await check.ObserveAsync(default).WaitAsync(TimeSpan.FromSeconds(25)))?.At;

        await SignInChecks.Check("a listed model is confirmed with exactly the known request, and the time is when the answer came", () => With(async (check, _, clock) =>
        {
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var asking = Observe(check);
            await Until(() => openAi.Requests.Count == 1, "no request");
            clock.Move(3 * Second);
            var before = clock.GetUtcNow();
            openAi.Hold.SetResult();
            var at = await asking;
            SignInChecks.Require(at >= before && at <= clock.GetUtcNow(), "time");
            SignInChecks.Require(openAi.Requests.Single() == new Seen("GET /v1/models HTTP/1.1", "api.openai.com", "", "Bearer access-0"), openAi.Requests[0].ToString());
            SignInChecks.Require(GuardModelCheck.Address.AbsoluteUri == "https://api.openai.com/v1/models", "address");
        }));
        await SignInChecks.Check("without a sign-in nothing is sent", () => With(async (check, kept, _) =>
        {
            await SignOut(kept);
            var before = openAi.Attempts; // The sign-out itself asked OpenAI to end the session.
            SignInChecks.Require(await Observe(check) is null && openAi.Attempts == before && openAi.Requests.Count == 0, "sent");
        }));
        await SignInChecks.Check("a token that is nearly over is renewed first", () => With(async (check, _, _) =>
        {
            SignInChecks.Require(await Observe(check) is not null, "not confirmed");
            SignInChecks.Require(openAi.Requests.Select(request => request.Line[..4]).SequenceEqual(["POST", "GET "]) &&
                openAi.Requests[1].Authorization == "Bearer access-1", "order");
        }, left: 60));

        foreach (var (reason, prepare) in new (string, Action<Provider>)[]
        {
            ("the model is missing", server => server.Models = """{"models":[{"slug":"other","visibility":"list"}]}"""),
            ("the model is hidden", server => server.Models = """{"models":[{"slug":"model-1","visibility":"hide"}]}"""),
            ("the model has no visibility", server => server.Models = """{"models":[{"slug":"model-1"}]}"""),
            ("the model is listed twice", server => server.Models = """{"models":[{"slug":"model-1","visibility":"list"},{"slug":"model-1","visibility":"list"}]}"""),
            ("the model differs in case", server => server.Models = """{"models":[{"slug":"Model-1","visibility":"list"}]}"""),
            ("the list is empty", server => server.Models = """{"models":[]}"""),
            ("there is no list", server => server.Models = "{}"),
            ("the list is another kind of value", server => server.Models = """{"models":"model-1"}"""),
            ("an entry is not an object", server => server.Models = """{"models":["model-1"]}"""),
            ("a field is repeated", server => server.Models = """{"models":[],"models":[{"slug":"model-1","visibility":"list"}]}"""),
            ("the answer is not JSON", server => server.Models = "ok"),
            ("the answer has another type", server => server.Type = "text/html"),
            ("the answer is too large", server => server.Answer = text => text + new string(' ', 1024 * 1024)),
            ("OpenAI refuses the token (401)", server => server.Status = 401),
            ("OpenAI forbids it (403)", server => server.Status = 403),
            ("OpenAI is busy (429)", server => server.Status = 429),
            ("OpenAI fails (500)", server => server.Status = 500),
            ("the answer redirects", server => server.Status = 307),
            ("the connection drops", server => server.Drop = true),
            ("there is no connection", server => server.Refuse = true),
            ("the certificate is wrong", server => server.WrongCertificate = true)
        })
            await SignInChecks.Check($"when {reason}, nothing is confirmed", () => With(async (check, kept, clock) =>
            {
                prepare(openAi);
                SignInChecks.Require(await Observe(check) is null && openAi.Attempts == 1, "confirmed");
                SignInChecks.Require(kept.Covers(clock.GetUtcNow()), "the sign-in was lost");
            }));

        await SignInChecks.Check("requests at the same moment share one check", () => With(async (check, _, _) =>
        {
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var asking = Enumerable.Range(0, 8).Select(_ => Observe(check)).ToArray();
            await Until(() => openAi.Requests.Count == 1, "no request");
            openAi.Hold.SetResult();
            var times = await Task.WhenAll(asking);
            SignInChecks.Require(times[0] is not null && times.All(at => at == times[0]) && openAi.Requests.Count == 1, "not shared");
        }));
        await SignInChecks.Check("within 15 seconds the last answer is used with its own time, and then it is asked again", () => With(async (check, _, clock) =>
        {
            var first = await Observe(check);
            clock.Move(12 * Second);
            SignInChecks.Require(first is not null && await Observe(check) == first && openAi.Requests.Count == 1, "asked too soon");
            clock.Move(4 * Second);
            SignInChecks.Require(await Observe(check) > first && openAi.Requests.Count == 2, "not asked again");
        }));
        await SignInChecks.Check("a withdrawn model is noticed at the next check", () => With(async (check, _, clock) =>
        {
            SignInChecks.Require(await Observe(check) is not null, "first");
            openAi.Models = """{"models":[]}""";
            clock.Move(16 * Second);
            SignInChecks.Require(await Observe(check) is null && await Observe(check) is null, "still confirmed");
        }));
        await SignInChecks.Check("after failures it waits longer each time, and a success ends that", () => With(async (check, _, clock) =>
        {
            openAi.Status = 500;
            var sent = 0;
            foreach (var wait in new[] { 15, 30, 60, 120, 240, 300, 300 })
            {
                SignInChecks.Require(await Observe(check) is null && openAi.Attempts == ++sent, $"no try before the wait of {wait}");
                clock.Move((wait - 2) * Second);
                SignInChecks.Require(await Observe(check) is null && openAi.Attempts == sent, $"tried before {wait} seconds");
                clock.Move(3 * Second);
            }
            openAi.Status = 200;
            SignInChecks.Require(await Observe(check) is not null, "did not recover");
            clock.Move(16 * Second);
            openAi.Status = 500;
            SignInChecks.Require(await Observe(check) is null, "confirmed");
            clock.Move(16 * Second);
            openAi.Status = 200;
            SignInChecks.Require(await Observe(check) is not null, "the wait did not start again");
        }));
        await SignInChecks.Check("a clock that is set back neither keeps an old answer nor stops the checks", () => With(async (check, _, clock) =>
        {
            SignInChecks.Require(await Observe(check) is not null, "first");
            clock.Move(-3600 * Second);
            SignInChecks.Require(await Observe(check) is null, "an answer from the future was used");
            clock.Elapse(16 * Second);
            SignInChecks.Require(await Observe(check) is not null && openAi.Requests.Count == 2, "stopped");
        }));
        await SignInChecks.Check("a sign-out during a check wins", () => With(async (check, kept, _) =>
        {
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var asking = Observe(check);
            await Until(() => openAi.Requests.Count == 1, "no request");
            await SignOut(kept);
            openAi.Hold.SetResult();
            SignInChecks.Require(await asking is null, "confirmed");
        }));
        await SignInChecks.Check("an earlier answer does not count for a new sign-in", () => With(async (check, kept, clock) =>
        {
            SignInChecks.Require(await Observe(check) is not null, "first");
            await SignOut(kept);
            SignInChecks.Require(await Observe(check) is null, "used after the sign-out");
            kept.Keep(Session() with { AccessToken = "access-2" });
            SignInChecks.Require(await Observe(check) is null && openAi.Requests.Count == 1, "used for the new sign-in, or asked too soon");
            clock.Move(16 * Second);
            SignInChecks.Require(await Observe(check) is not null && openAi.Requests[1].Authorization == "Bearer access-2", "not asked");
        }));
        await SignInChecks.Check("a new sign-in does not inherit a long wait", () => With(async (check, kept, clock) =>
        {
            openAi.Status = 401;
            foreach (var wait in new[] { 16, 31, 61 })
            {
                SignInChecks.Require(await Observe(check) is null, "confirmed");
                clock.Move(wait * Second);
            }
            SignInChecks.Require(await Observe(check) is null, "confirmed");
            openAi.Status = 200;
            kept.Keep(Session() with { AccessToken = "access-2" });
            clock.Move(16 * Second);
            SignInChecks.Require(await Observe(check) is not null, "still waiting");
        }));
        await SignInChecks.Check("a caller that leaves is let go at once and does not spoil the check for the others", () => With(async (check, _, clock) =>
        {
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var leave = new CancellationTokenSource();
            var first = check.ObserveAsync(leave.Token);
            await Until(() => openAi.Requests.Count == 1, "no request");
            var (staying, last) = (Observe(check), check.ObserveAsync(leave.Token));
            leave.Cancel();
            foreach (var gone in new[] { first, last })
            {
                try { await gone.WaitAsync(3 * Second); throw new InvalidOperationException("answered"); }
                catch (OperationCanceledException) { }
            }
            openAi.Hold.SetResult();
            var answer = await staying;
            SignInChecks.Require(answer is not null && await Observe(check) == answer && openAi.Requests.Count == 1, "spoiled");
        }));
        await SignInChecks.Check("an answer that never comes ends the check after ten seconds", () => With(async (check, _, _) =>
        {
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            SignInChecks.Require(await check.ObserveAsync(default).WaitAsync(14 * Second) is null, "confirmed");
            openAi.Hold.SetResult();
        }));

        var (passed, failed) = Result;
        Console.WriteLine($"Credential guard model check: {passed} passed, {failed} failed, 0 skipped.");
        return failed == 0 && passed > 0 ? 0 : 1;
    }
}
