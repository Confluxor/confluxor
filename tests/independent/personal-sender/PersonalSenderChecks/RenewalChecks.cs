using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using static Checks;

/// <summary>
/// Tests 15 to 19 of the #55 list, and the renewal before a call that they depend on. The Worker keeps a call's
/// authority alive with new proofs from the guard, and stops the call when it cannot. The guard is a stand-in on a real
/// private socket: it signs with the route's own proof key and numbers its proofs, so no ChatGPT account, Touch ID,
/// second account or root-owned folder is needed.
/// </summary>
internal static class RenewalChecks
{
    internal static async Task Run(Checks checks)
    {
        using var guardKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var clock = new SendingChecks.MovableClock();
        var origin = clock.Now;
        var route = WorkerChecks.Example(guardKey, origin);
        long Now() => clock.Now.ToUnixTimeMilliseconds();
        void Reset()
        {
            clock.Now = origin;
            clock.Elapsed = TimeSpan.Zero;
            clock.Tick = TimeSpan.Zero;
        }

        // ---- the guard's settings must describe the same installation, owner and sender as the route

        PersonalSenderService Service(Guid? installation = null, string? profile = null, uint? owner = null, uint? sender = null) =>
            new(1, PersonalSenderService.ExpectedPurpose, installation ?? route.Installation.Deployment,
                profile ?? route.Installation.Profile, owner ?? route.Sender.WorkerUid, sender ?? route.Sender.SenderUid,
                route.Sender.WorkerUid + route.Sender.SenderUid, checks.Folder(0b111_000_000), checks.Folder(0b111_000_000));

        await checks.Check("the guard's settings must name the same installation, profile, owner and sender as the route", () =>
        {
            Reset();
            var service = Service();
            Require(PersonalProofRenewal.Mismatch(service, route, route.Sender.WorkerUid) is null, "the same settings were refused");
            var wrong = new (string Name, PersonalSenderService Settings, uint User)[]
            {
                ("installation", service with { Deployment = Guid.NewGuid() }, route.Sender.WorkerUid),
                ("profile", service with { Profile = "other" }, route.Sender.WorkerUid),
                ("owner account", service with { OwnerUserId = service.OwnerUserId + 10 }, route.Sender.WorkerUid),
                ("sender account", service with { SenderUserId = service.SenderUserId + 10 }, route.Sender.WorkerUid),
                ("owner account", service, route.Sender.WorkerUid + 10) // the Worker itself must be the owner
            };
            foreach (var (name, settings, user) in wrong)
            {
                Require(PersonalProofRenewal.Mismatch(settings, route, user) == name, name + " was accepted");
                try
                {
                    PersonalProofRenewal.From(route, settings, clock, user, SettingsPath);
                    throw new InvalidOperationException(name + " was accepted");
                }
                catch (InvalidDataException error)
                {
                    Require(error.Message.Contains(name, StringComparison.Ordinal) && error.Message.Contains(SettingsPath, StringComparison.Ordinal),
                        error.Message);
                }
            }
            Require(PersonalProofRenewal.From(route, service, clock, route.Sender.WorkerUid, SettingsPath) is { }, "the same settings were refused");
        });

        // ---- before a call: a general proof that lasts long enough to start it

        async Task<StandIn> Guard(StandIn? made = null) =>
            made ?? new StandIn(checks, guardKey, route, () => clock.Now);

        async Task<(StandIn Guard, PersonalProofSource Proofs, PersonalProofRenewal Renewal, Recorder Waits)> World()
        {
            Reset();
            var guard = await Guard();
            var proofs = new PersonalProofSource(route, clock);
            var waits = new Recorder();
            var renewal = new PersonalProofRenewal(route, guard.Client(), guard.SignIn(), clock, waits.Wait);
            return (guard, proofs, renewal, waits);
        }

        await checks.Check("before a call, a proof with more than 40 seconds left is used without asking the guard", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            Require(proofs.Accept(guard.General()).Equals(SenderProof.Refusal.None), "the first proof");
            clock.Now += TimeSpan.FromSeconds(15); // 45 seconds left
            Require(await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "refused");
            Require(guard.Asks == 0, guard.Asks + " asks");
        });
        await checks.Check("before a call, a proof with less than 40 seconds left is renewed once", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            proofs.Accept(guard.General());
            clock.Now += TimeSpan.FromSeconds(25); // 35 seconds left
            Require(await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "refused");
            Require(guard.Asks == 1 && proofs.LastsFor(PersonalProofRenewal.LaunchFloor), guard.Asks + " asks");
        });
        await checks.Check("a call shorter than one proof must fit inside the proof that starts it", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            proofs.Accept(guard.General());
            clock.Now += TimeSpan.FromSeconds(15); // 45 seconds left
            Require(await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(45), default) && guard.Asks == 0, "asked for a 45 second lease");
            clock.Now += TimeSpan.FromSeconds(10); // 35 seconds left
            Require(await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(45), default) && guard.Asks == 1, "did not renew for a 45 second lease");
        });
        await checks.Check("a refused renewal sends nothing, and the Worker waits 15 seconds before asking again", async () =>
        {
            var (guard, proofs, renewal, waits) = await World();
            await using var _g = guard;
            guard.Refuse("unavailable");
            Require(!await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "accepted");
            Require(guard.Asks == PersonalProofRenewal.LaunchAsks, guard.Asks + " asks");
            Require(waits.Delays is [var waited] && waited == PersonalProofRenewal.AfterRefusal, string.Join(',', waits.Delays));
        });
        await checks.Check("a guard that refuses for a reason of its own is not asked again", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            guard.Refuse("conflict");
            Require(!await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default) && guard.Asks == 1, "asked again");
        });

        var badProofs = new (string Name, Func<StandIn, byte[]> Proof)[]
        {
            ("that has expired", g => g.Sign(new(1, SenderProof.Purpose, route.Trust.Binding, Now() - 120_000, g.Next(), Now() - 60_000, Now(), null))),
            ("with altered bytes", g => Alter(g.General())),
            ("signed with another key", g => { using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256); return SenderProof.Sign(g.Payload(), other); }),
            ("for another installation", g => g.Sign(g.Payload() with { Binding = route.Trust.Binding with { Deployment = Guid.NewGuid() } })),
            ("that is not a proof at all", _ => "{}"u8.ToArray()),
            ("that only continues a call", g => g.Sign(g.Payload() with { Call = new(Guid.NewGuid(), Hex('1'), Now() + 900_000) }))
        };
        foreach (var (name, proof) in badProofs)
            await checks.Check("a proof " + name + " starts nothing", async () =>
            {
                var (guard, proofs, renewal, _) = await World();
                await using var _g = guard;
                guard.Answer(proof(guard));
                Require(!await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "started on it");
                Require(!proofs.LastsFor(TimeSpan.Zero) && proofs.LastExpiresUtc is null, "kept it");
            });

        // ---- the owner's confirmation: a call may only start if all of it fits before the confirmation ends

        await checks.Check("a call that would run past the owner's confirmation pauses, even with a valid proof", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            guard.ConfirmedUnixMs = clock.Now.AddSeconds(-(30 * 24 * 60 * 60) + 60).ToUnixTimeMilliseconds(); // 60 seconds left
            Require(proofs.Accept(guard.General()) == SenderProof.Refusal.None, "the proof is not usable");
            Require(proofs.LastsFor(PersonalProofRenewal.LaunchFloor), "the proof does not last 40 seconds");
            Require(!await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "started a call past the confirmation");
            Require(renewal.Pending is { Reason: RenewalPending.Confirmation }, renewal.Pending?.Reason ?? "no reason");
            Require(guard.StatusAsks == 1, guard.StatusAsks + " status asks");
        });
        await checks.Check("after the owner confirms, the same ask gets a proof with the new date", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            guard.ConfirmedUnixMs = clock.Now.AddSeconds(-(30 * 24 * 60 * 60) + 60).ToUnixTimeMilliseconds();
            Require(!await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "started too early");
            // The owner confirms again, and the guard can sign a proof that carries the new date.
            guard.ConfirmedUnixMs = clock.Now.ToUnixTimeMilliseconds();
            Require(await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "still refused");
            Require(proofs.LastConfirmedUtc == clock.Now, "the proof still carries the old confirmation");
            Require(renewal.Pending is null, "a reason is still pending");
        });
        await checks.Check("the pause reason comes from the guard's status, not from its refusal", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            guard.Refuse("unavailable");
            guard.State = PersonalGuardProofs.Status.SignInNeeded;
            Require(!await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "started");
            Require(renewal.Pending is { Reason: RenewalPending.SignIn }, renewal.Pending?.Reason ?? "no reason");
            guard.State = PersonalGuardProofs.Status.SignedIn;
            guard.ConfirmedUnixMs = clock.Now.ToUnixTimeMilliseconds();
            guard.Refuse(null!);
            Require(await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "refused after the sign-in");
            Require(renewal.Pending is null, "a reason is still pending");
        });
        await checks.Check("the guard's status is not read when the proof is fine", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            Require(await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "refused");
            Require(guard.StatusAsks == 0, guard.StatusAsks + " status asks");
        });
        await checks.Check("the owner is told as soon as a pause begins, once for that pause", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            // One shape of the pause: the confirmation is nearly over and the call no longer fits.
            guard.ConfirmedUnixMs = clock.Now.AddSeconds(-(30 * 24 * 60 * 60) + 60).ToUnixTimeMilliseconds();
            Require(!await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "started");
            Require(renewal.Pending is { Reason: RenewalPending.Confirmation }, renewal.Pending?.Reason ?? "no reason");
            Require(renewal.TakeNotice(), "the owner was not told");
            Require(!renewal.TakeNotice(), "the owner was told twice");
            // The other shape of the same pause: the guard says the confirmation has ended.
            guard.State = PersonalGuardProofs.Status.ConfirmationNeeded;
            Require(!await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "started");
            Require(renewal.Pending is { Reason: RenewalPending.Confirmation } && !renewal.TakeNotice(), "told again for one pause");
            // The pause ends only when the guard says signed-in and the whole call fits.
            guard.State = PersonalGuardProofs.Status.SignedIn;
            guard.ConfirmedUnixMs = clock.Now.ToUnixTimeMilliseconds();
            Require(await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default) && renewal.Pending is null, "still paused");
            // A new pause, for another reason, tells the owner again: the proof is nearly over and the guard reports a
            // sign-out, so the reason is no longer the confirmation.
            clock.Now += TimeSpan.FromSeconds(25); // 35 seconds of proof left
            guard.Refuse("unavailable");
            guard.State = PersonalGuardProofs.Status.SignInNeeded;
            Require(!await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "started");
            Require(renewal.Pending is { Reason: RenewalPending.SignIn }, renewal.Pending?.Reason ?? "no reason");
            Require(renewal.TakeNotice(), "the owner was not told about the new pause");
        });

        await checks.Check("a short proof near the end of the confirmation keeps the call going and is not asked for at once", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            // The confirmation ends 100 seconds from now, and the call is allowed to start because it fits.
            guard.ConfirmedUnixMs = clock.Now.AddSeconds(-(30 * 24 * 60 * 60) + 100).ToUnixTimeMilliseconds();
            Require(await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(90), default), "refused");
            using var call = await renewal.OpenCallAsync(proofs, Permit(deadline: origin.AddSeconds(900)), () => true, default);
            while (clock.Now < origin.AddSeconds(70)) await Tick();
            var asked = guard.Asks;
            while (clock.Now < origin.AddSeconds(99))
                Require(await Tick(), "the call stopped before its last proof ended");
            Require(guard.Asks - asked <= 3, (guard.Asks - asked) + " asks in 29 seconds");
            Require(!await Tick() && call.Stopped == "lapsed", "the call outlived the confirmation");

            async Task<bool> Tick()
            {
                clock.Now += TimeSpan.FromSeconds(1);
                clock.Elapsed += TimeSpan.FromSeconds(1);
                return await call.LookAsync(default);
            }
        });

        // ---- test 15: a call outlives its first proof, but only while renewal works

        await checks.Check("test 15: a call outlives its first proof up to 900 seconds while the guard renews it", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            Require(await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default), "no proof to start with");
            var permit = Permit(deadline: origin.AddSeconds(900));
            using var call = await renewal.OpenCallAsync(proofs, permit, () => true, default);
            Require(guard.Announcements == 1 && guard.Announced == permit, "the call was not announced");
            Require(call.Until == origin.AddSeconds(60), "the start is covered by another proof: " + call.Until.ToString("O"));
            for (var second = 1; second <= 600; second++)
            {
                clock.Now += TimeSpan.FromSeconds(1);
                clock.Elapsed += TimeSpan.FromSeconds(1);
                Require(await call.LookAsync(default), $"the call stopped after {second} seconds: {call.Stopped}");
                Require(call.Until > clock.Now, "no proof covers the call any more");
            }
            Require(call.Keeping && call.Until <= origin.AddSeconds(900), "the call outlived its permit");
            // A new proof about every 30 seconds, plus a general one for the route about every 40.
            Require(guard.CallProofs is >= 18 and <= 22, guard.CallProofs + " call proofs");
            Require(guard.GeneralProofs is >= 28 and <= 32, guard.GeneralProofs + " general proofs");
        });
        await checks.Check("test 15: a call stops when renewal stops, at the end of the last proof that covers it", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default);
            var permit = Permit(deadline: origin.AddSeconds(900));
            using var call = await renewal.OpenCallAsync(proofs, permit, () => true, default);
            for (var second = 1; second <= 100; second++) await Tick(call);
            var last = call.Until;
            Require(call.Keeping && last > clock.Now, "stopped early");
            guard.Refuse("unavailable");
            var refusedAt = clock.Now;
            for (var second = 1; second <= 120 && call.Keeping; second++) await Tick(call);
            Require(!call.Keeping && call.Stopped == "lapsed", "still keeping: " + call.Stopped);
            Require(call.Until == last, "another proof arrived after the refusal");
            Require(clock.Now >= last, "stopped before its last proof ended");
            // One refusal does not end the call by itself, and a refused ask is not repeated at once.
            var after = guard.AskedAt.Where(at => at >= refusedAt).Distinct().Order().ToArray();
            Require(after.Length <= 3 && after.Zip(after.Skip(1)).All(pair => pair.Second - pair.First >= TimeSpan.FromSeconds(15)),
                string.Join(',', after.Select(at => (at - refusedAt).TotalSeconds)));

            async Task Tick(PersonalCallAuthority call)
            {
                clock.Now += TimeSpan.FromSeconds(1);
                clock.Elapsed += TimeSpan.FromSeconds(1);
                await call.LookAsync(default);
            }
        });

        // ---- tests 16 to 18: the call stops when its authority does

        await checks.Check("test 16: a long call stops when the Build is cancelled, and it is not a lost call", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default);
            var ticks = new Ticker();
            var moving = new PersonalProofRenewal(route, guard.Client(), guard.SignIn(), clock, ticks.Wait);
            using var call = await moving.OpenCallAsync(proofs, Permit(deadline: origin.AddSeconds(900)), () => true, default);
            var lost = false;
            call.Start(() => lost = true);
            ticks.Tick();
            await Task.Delay(100);
            Require(call.Keeping, "stopped before the cancellation");
            call.Dispose(); // The Build went away.
            Require(!lost, "a cancelled Build was recorded as a lost call");
            var asked = guard.Asks;
            await Task.Delay(100);
            Require(guard.Asks == asked, "the renewal went on after the Build was cancelled");
        });
        await checks.Check("test 17: a long call stops when the grant is revoked", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default);
            var allowed = true;
            using var call = await renewal.OpenCallAsync(proofs, Permit(deadline: origin.AddSeconds(900)), () => allowed, default);
            clock.Now += TimeSpan.FromSeconds(40);
            Require(await call.LookAsync(default), "stopped while the grant was current");
            allowed = false;
            Require(!await call.LookAsync(default) && call.Stopped == "authority", "kept renewing: " + call.Stopped);
            var asked = guard.Asks;
            clock.Now += TimeSpan.FromSeconds(5);
            await call.LookAsync(default);
            Require(guard.Asks == asked, "asked the guard after the grant was revoked");
        });
        await checks.Check("test 18: a call ends by itself when the Worker stops renewing it", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default);
            var permit = Permit(deadline: origin.AddSeconds(900));
            using var call = await renewal.OpenCallAsync(proofs, permit, () => true, default);
            for (var second = 1; second <= 45; second++) await Tick();
            var last = call.Until;
            // The Worker hangs: nothing looks at the proofs any more. Only the guard can end the call now, by closing
            // the connection when the last proof runs out.
            clock.Now = last;
            clock.Elapsed += last - origin;
            Require(!await call.LookAsync(default) && call.Stopped == "lapsed", "still keeping: " + call.Stopped);
            Require(guard.Announcements == 1, "the call was announced again");
            Require(guard.AskedAt.All(at => at <= last), "a proof arrived after the call ended");

            async Task Tick()
            {
                clock.Now += TimeSpan.FromSeconds(1);
                clock.Elapsed += TimeSpan.FromSeconds(1);
                await call.LookAsync(default);
            }
        });
        await checks.Check("test 18: a sign-out ends the call, and the same work is never announced again", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default);
            using var call = await renewal.OpenCallAsync(proofs, Permit(deadline: origin.AddSeconds(900)), () => true, default);
            for (var second = 1; second <= 40; second++) await Tick();
            guard.Refuse("not-permitted"); // The owner signed out: the guard keeps no call.
            var last = call.Until;
            while (clock.Now < last) await Tick();
            Require(!call.Keeping && call.Stopped == "lapsed", "kept the call: " + call.Stopped);
            Require(guard.Announcements == 1, "announced the same call again");

            async Task Tick()
            {
                clock.Now += TimeSpan.FromSeconds(1);
                clock.Elapsed += TimeSpan.FromSeconds(1);
                await call.LookAsync(default);
            }
        });

        // ---- test 19: the general proof is kept fresh, and it is what the one-second look reads

        await checks.Check("test 19: the Worker keeps a general proof fresh and the one-second look reads that one", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default);
            var first = proofs.LastExpiresUtc;
            using var call = await renewal.OpenCallAsync(proofs, Permit(deadline: origin.AddSeconds(900)), () => true, default);
            clock.Now += TimeSpan.FromSeconds(21); // 39 seconds left: the general proof is due
            Require(await call.LookAsync(default), "stopped");
            Require(guard.GeneralProofs == 2 && proofs.LastExpiresUtc > first, "the general proof was not renewed");
            Require(proofs.LastsFor(PersonalProofRenewal.LaunchFloor), "the new general proof is too short");
            // A call proof can never pass for the general one, so the route cannot be kept current by a call's proof.
            Require(proofs.Accept(guard.Call(guard.Announced!)) == SenderProof.Refusal.Call, "a call proof was accepted");
        });
        await checks.Check("test 19: an expired general proof is renewed, not read as withdrawn authority", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            await renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), default);
            using var call = await renewal.OpenCallAsync(proofs, Permit(deadline: origin.AddSeconds(900)), () => true, default);
            // The call gets one new proof, and then the guard can sign nothing at all. The general proof runs out first,
            // and that alone must not end the call: only the end of the call's own proof does.
            for (var second = 1; second <= 30; second++) await Tick();
            guard.Refuse("unavailable");
            for (var second = 31; second <= 89; second++)
                Require(await Tick(), $"the expired general proof ended the call after {second} seconds");
            Require(proofs.LastExpiresUtc is null, "the general proof is still current");
            Require(!await Tick() && call.Stopped == "lapsed" && call.Until == origin.AddSeconds(90), "the call outlived its last proof");

            async Task<bool> Tick()
            {
                clock.Now += TimeSpan.FromSeconds(1);
                clock.Elapsed += TimeSpan.FromSeconds(1);
                return await call.LookAsync(default);
            }
        });

        // ---- the announcement, and the call that the Worker itself ends

        await checks.Check("the Worker announces the call before it is sent, with its dispatch, permit hash and deadline", async () =>
        {
            var (guard, proofs, _, _) = await World();
            await using var _g = guard;
            proofs.Accept(guard.General());
            var renewal = Await(guard);
            var (seen, dispatch) = (0, Guid.NewGuid());
            var (result, _) = await Send(proofs, renewal, (request, _) =>
            {
                seen++;
                Require(request.Headers.Contains(PersonalGuardedRoute.ProofHeader), "no proof beside the permit");
                return Task.CompletedTask;
            }, dispatch);
            Require(result.Status == ExecutionStatus.PolicyUnavailable && seen == 1, result.Status.ToString());
            var announced = guard.Announced;
            Require(guard.Announcements == 1 && announced is not null && announced.Dispatch == dispatch &&
                announced.PermitDeadlineUnixMs == clock.Now.AddSeconds(50).ToUnixTimeMilliseconds() &&
                announced.PermitSha256.Length == 64 && announced.PermitSha256.All(char.IsAsciiHexDigitUpper),
                $"announcements={guard.Announcements} dispatch={announced?.Dispatch} wanted={dispatch}");
        });
        await checks.Check("a refused announcement sends nothing and leaves the permit unused", async () =>
        {
            var (guard, proofs, _, _) = await World();
            await using var _g = guard;
            proofs.Accept(guard.General());
            var renewal = Await(guard);
            guard.Refuse("not-permitted");
            var sent = false;
            var (result, _) = await Send(proofs, renewal, (_, _) => { sent = true; return Task.CompletedTask; }, Guid.NewGuid());
            Require(!sent && result.Status == ExecutionStatus.PolicyUnavailable && guard.Announcements == 1, "sent: " + result.Status);
        });
        await checks.Check("a call whose authority ends is stopped by the Worker and recorded as uncertain", async () =>
        {
            var (guard, proofs, renewal, _) = await World();
            await using var _g = guard;
            proofs.Accept(guard.General());
            var started = new TaskCompletionSource();
            var keeping = new PersonalProofRenewal(route, guard.Client(), guard.SignIn(), clock, (_, token) => started.Task.WaitAsync(token));
            var lost = false;
            var (result, _) = await Send(proofs, keeping, async (_, token) =>
            {
                lost = true;
                started.SetResult();
                await Task.Delay(TimeSpan.FromSeconds(30), token);
            }, Guid.NewGuid(), current: () => false);
            Require(lost && result.Status == ExecutionStatus.UnknownProviderOutcome, "reported: " + result.Status);
        });

        // ---- the cancellation that belongs to the renewal

        await checks.Check("a cancelled Build stops a renewal instead of reporting a guard timeout", async () =>
        {
            Reset();
            await using var guard = new StandIn(checks, guardKey, route, () => clock.Now) { Silent = true };
            var proofs = new PersonalProofSource(route, clock);
            var renewal = new PersonalProofRenewal(route, guard.Client(TimeSpan.FromSeconds(5)), guard.SignIn(), clock, new Recorder().Wait);
            using var build = new CancellationTokenSource();
            var asking = renewal.EnsureLaunchWindowAsync(proofs, TimeSpan.FromSeconds(120), build.Token);
            build.CancelAfter(TimeSpan.FromMilliseconds(50));
            try
            {
                Require(!await asking, "started on a cancelled renewal");
                throw new InvalidOperationException("a cancelled renewal was treated as an answer");
            }
            catch (OperationCanceledException) { }
        });

        PersonalProofRenewal Await(StandIn guard) => new(route, guard.Client(), guard.SignIn(), clock,
            (_, token) => Task.Delay(Timeout.Infinite, token));

        async Task<(ExecutionResult Result, Guid Dispatch)> Send(PersonalProofSource proofs, PersonalProofRenewal renewal,
            Func<HttpRequestMessage, CancellationToken, Task> see, Guid dispatch, Func<bool>? current = null)
        {
            var scope = new ScheduledProviderScope(dispatch, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "revision");
            var gateway = proofs.Open(route.StableRoute, null, (_, _) => Task.FromResult(true), false,
                (call, alive, token) => renewal.OpenCallAsync(proofs, call, current ?? alive, token));
            var binding = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch, 1, route.Sender.Route.Id,
                route.Sender.Route.Model, ExecutionFunding.Subscription, gateway.EvidenceDigest, null, scope.Revision, Hex('5'))
                { PersonalProviderManagedSubscription = true };
            var permit = new DedicatedProviderSender.Permit(1, "exclusive-provider-send-v1", scope, Hex('1'),
                route.Sender.Route.Endpoint.AbsoluteUri, route.Sender.Route.Model, "Made-up request.", Hex('2'), 4096, 1024, "included", 0,
                clock.Now, clock.Now.AddSeconds(50), binding);
            var result = await DedicatedSubscriptionHandoff.SendAsync(gateway,
                ExecutionRequest.ForPureInference("Made-up request.", route.Sender.Route.Model), permit, "made-up-handoff-token",
                () => new Seen(see), new(route.Sender.Route.Id, SubscriptionInputLimits.Default, 1, 1), default);
            return (result, dispatch);
        }

        SenderProof.Call Permit(DateTimeOffset deadline) =>
            new(Guid.NewGuid(), Hex('1'), deadline.ToUnixTimeMilliseconds());

        byte[] Alter(byte[] proof)
        {
            var copy = proof.ToArray();
            copy[^1] ^= 1;
            return copy;
        }
    }

    private sealed class Seen(Func<HttpRequestMessage, CancellationToken, Task> see) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            await see(request, token);
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }
    }

    /// <summary>Records how long the Worker waited, so the 15 seconds after a refusal can be checked without waiting.</summary>
    private sealed class Recorder
    {
        private readonly List<TimeSpan> delays = [];
        internal IReadOnlyList<TimeSpan> Delays { get { lock (delays) return [.. delays]; } }
        internal Task Wait(TimeSpan delay, CancellationToken token)
        {
            lock (delays) delays.Add(delay);
            return Task.CompletedTask;
        }
    }

    /// <summary>Hands one look to the Worker each time the test releases it, so the background loop is deterministic.</summary>
    private sealed class Ticker
    {
        private readonly SemaphoreSlim ticks = new(0);
        internal void Tick() => ticks.Release();
        internal Task Wait(TimeSpan delay, CancellationToken token) => ticks.WaitAsync(token);
    }

    /// <summary>
    /// The guard, on a real private socket. It signs with the route's proof key, numbers its proofs in the order it
    /// signed them, and remembers the call it was told about. It can refuse, stay silent, or hand back a proof that is
    /// wrong on purpose.
    /// </summary>
    private sealed class StandIn : IAsyncDisposable
    {
        private readonly ECDsa key;
        private readonly PersonalSenderRoute route;
        private readonly Func<DateTimeOffset> now;
        private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly CancellationTokenSource stop = new();
        private readonly Task serving;
        private readonly Lock gate = new();
        private readonly List<DateTimeOffset> askedAt = [];
        private long sequence;
        private int asks, generalProofs, callProofs, announcements;
        private SenderProof.Call? announced;
        private string? refuse, statusRefuse;
        // The two requests the guard remembers, so its status names a real open one and a real finished one.
        private static readonly Guid OpenConfirmation = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Guid LastSignIn = Guid.Parse("22222222-2222-2222-2222-222222222222");
        private byte[]? answer;
        private int statusAsks;

        internal StandIn(Checks checks, ECDsa key, PersonalSenderRoute route, Func<DateTimeOffset> now)
        {
            (this.key, this.route, this.now) = (key, route, now);
            SocketPath = Path.Combine(checks.Folder(0b111_000_000), "guard.sock");
            listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
            listener.Listen(4);
            serving = Task.Run(ServeAsync);
        }

        internal string SocketPath { get; }
        /// <summary>Accepts the request and never answers, so a cancellation can be seen on its own.</summary>
        internal bool Silent { get; init; }
        internal int Asks { get { lock (gate) return asks; } }
        internal int GeneralProofs { get { lock (gate) return generalProofs; } }
        internal int CallProofs { get { lock (gate) return callProofs; } }
        internal int Announcements { get { lock (gate) return announcements; } }
        internal SenderProof.Call? Announced { get { lock (gate) return announced; } }
        internal string? LastPermitSha256 => Announced?.PermitSha256;
        /// <summary>What the guard's status says the owner's confirmation is.</summary>
        internal string State { get; set; } = PersonalGuardProofs.Status.SignedIn;
        /// <summary>When the owner confirmed, in Unix milliseconds. Null means a moment ago.</summary>
        internal long? ConfirmedUnixMs { get; set; }
        internal int StatusAsks { get { lock (gate) return statusAsks; } }
        internal void RefuseStatus(string? reason) { lock (gate) statusRefuse = reason; }
        internal IReadOnlyList<DateTimeOffset> AskedAt { get { lock (gate) return [.. askedAt]; } }

        internal PersonalGuardProofs Client(TimeSpan? askLimit = null) => new(SocketPath, PosixPrivateStorage.User, askLimit);

        /// <summary>The portal's reader of the same socket, which is the one the Worker uses to name a pause.</summary>
        internal PersonalGuardSignIn SignIn() => new(new PersonalGuardClient(SocketPath, PosixPrivateStorage.User), activationPending: false);

        /// <summary>Refuses every request from now on, with one of the guard's own words.</summary>
        internal void Refuse(string reason) { lock (gate) refuse = reason; }

        /// <summary>Hands back this proof instead of signing one.</summary>
        internal void Answer(byte[] proof) { lock (gate) answer = proof; }

        internal long Next() { lock (gate) return ++sequence; }

        internal SenderProof.Payload Payload() => new(1, SenderProof.Purpose, route.Trust.Binding,
            ConfirmedUnixMs ?? now().AddMilliseconds(-1000).ToUnixTimeMilliseconds(), Next(), now().ToUnixTimeMilliseconds(),
            now().AddSeconds(60).ToUnixTimeMilliseconds(), null);

        internal byte[] Sign(SenderProof.Payload payload) => SenderProof.Sign(payload, key);

        internal byte[] General()
        {
            lock (gate) generalProofs++;
            return Sign(Payload());
        }

        internal byte[] Call(SenderProof.Call call)
        {
            // The guard never signs past the permit's deadline or the owner's confirmation, so a proof near the end is short.
            var confirmed = ConfirmedUnixMs ?? now().AddMilliseconds(-1000).ToUnixTimeMilliseconds();
            var payload = Payload() with { Call = call, ExpiresUnixMs = Math.Min(now().AddSeconds(60).ToUnixTimeMilliseconds(),
                Math.Min(call.PermitDeadlineUnixMs, confirmed + SenderProof.MaximumConfirmationAgeMs)) };
            lock (gate) callProofs++;
            return Sign(payload);
        }

        private async Task ServeAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var connection = await listener.AcceptAsync(stop.Token);
                    _ = AnswerAsync(connection);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task AnswerAsync(Socket connection)
        {
            using var _ = connection;
            try
            {
                using var stream = new NetworkStream(connection);
                var length = new byte[4];
                await stream.ReadExactlyAsync(length, stop.Token);
                var message = new byte[BinaryPrimitives.ReadUInt32BigEndian(length)];
                await stream.ReadExactlyAsync(message, stop.Token);
                if (Silent) { await Task.Delay(Timeout.Infinite, stop.Token); return; }
                var request = JsonDocument.Parse(message).RootElement;
                var operation = request.GetProperty("operation").GetString();
                var details = request.TryGetProperty("details", out var given) ? given : default;
                var reply = operation switch
                {
                    "announce" => Announce(details),
                    "renew" => Renew(details),
                    "status" => Status(),
                    _ => """{"version":1,"refused":"invalid-request"}"""
                };
                var bytes = Encoding.UTF8.GetBytes(reply);
                BinaryPrimitives.WriteUInt32BigEndian(length, (uint)bytes.Length);
                await stream.WriteAsync((byte[])[.. length, .. bytes], stop.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or SocketException or JsonException) { }
        }

        private string Announce(JsonElement details)
        {
            var call = new SenderProof.Call(details.GetProperty("dispatch").GetGuid(), details.GetProperty("permitSha256").GetString()!,
                details.GetProperty("permitDeadlineUnixMs").GetInt64());
            lock (gate)
            {
                announcements++;
                if (refuse is { } reason) return Refused(reason);
                announced = call;
            }
            return """{"version":1}""";
        }

        private string Renew(JsonElement details)
        {
            byte[]? chosen;
            SenderProof.Call? call;
            lock (gate)
            {
                asks++;
                askedAt.Add(now());
                if (refuse is { } reason) return Refused(reason);
                (chosen, call) = (answer, announced);
            }
            if (chosen is not null) return Signed(chosen);
            if (details.ValueKind == JsonValueKind.Object)
            {
                // A call proof names the call that the Worker announced, or nothing is signed for it.
                if (call is null || call.Dispatch != details.GetProperty("dispatch").GetGuid()) return Refused("not-permitted");
                return Signed(Call(call));
            }
            return Signed(General());
        }

        private static string Signed(byte[] proof) => JsonSerializer.Serialize(new { version = 1, details = new { proof } });

        private static string Refused(string reason) => JsonSerializer.Serialize(new { version = 1, refused = reason });

        // The guard's status, with every field the real guard sends: the portal's reader parses all of them, and the
        // Worker names a pause from that same reader.
        private string Status()
        {
            lock (gate)
            {
                statusAsks++;
                if (statusRefuse is { } reason) return Refused(reason);
            }
            var confirmed = ConfirmedUnixMs ?? now().AddMilliseconds(-1000).ToUnixTimeMilliseconds();
            return JsonSerializer.Serialize(new { version = 1, details = new
            {
                revision = new string('a', 64),
                state = State,
                confirmBy = State == PersonalGuardProofs.Status.SignedIn
                    ? confirmed + SenderProof.MaximumConfirmationAgeMs : (long?)null,
                attempt = new { kind = "confirm", operation = OpenConfirmation,
                    deadline = now().AddMinutes(3).ToUnixTimeMilliseconds() },
                lastAttempt = new { kind = "sign-in", operation = LastSignIn, result = "completed" },
                remoteSignOut = (string?)null
            } });
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            listener.Dispose();
            try { await serving; } catch (Exception error) when (error is OperationCanceledException or SocketException) { }
            stop.Dispose();
        }
    }

    // The path the installer will set in Mac Host, so the error a user sees names the file that was read.
    private const string SettingsPath = "/Library/Confluxor/ChatGPT/settings/service.json";

    private static string Hex(char value) => new(value, 64);
}
