using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;

[assembly: System.Runtime.Versioning.UnsupportedOSPlatform("windows")]

// Offline checks of the administrator's emergency stop. The files, the guard's sign-in and its folder lock are real. macOS's
// service control is a stand-in, and one account plays the administrator, the sender and the guard. NOT shown here: the
// change between real accounts, the real launchd and a real reboot.
// Usage: FIXTURE, or for test_stop_path.py: command withdraw|reactivate GUARD_SETTINGS SENDER_SETTINGS MINUTES_LATER
if (OperatingSystem.IsWindows() || PosixPrivateStorage.User == 0) throw new InvalidOperationException("Run as a non-root macOS or Linux user.");
if (args is ["lock", var how, var lockFile])
{
    using var held = InstalledServices.TryLock(lockFile);
    Console.WriteLine(held is null ? "busy" : "free");
    if (how == "hold") Thread.Sleep(Timeout.Infinite);
    return 0;
}
if (args is ["command", var verb, var guardFile, var senderFile, var minutes])
{
    // The program that started this one plays launchctl: it gets each command as a line and answers with the exit code.
    var later = new SetClock { Now = DateTimeOffset.UtcNow.AddMinutes(int.Parse(minutes)) };
    var stop = new GuardEmergencyStop(guardFile, senderFile, command =>
    {
        Console.WriteLine(JsonSerializer.Serialize(new { launchctl = command }));
        return int.Parse(Console.ReadLine()!);
    }, later, PosixPrivateStorage.User, (_, work) => work(), lockPath: Path.Combine(Path.GetDirectoryName(guardFile)!, "chatgpt.lock"));
    var result = verb == "withdraw" ? stop.Withdraw() : stop.Reactivate();
    Console.WriteLine(JsonSerializer.Serialize(new { done = result.Done, problems = result.Problems }));
    return 0;
}

var (passed, failed, folders) = (0, 0, 0);
var fixture = Path.GetFullPath(args[0]);
SignInChecks.Fixture = fixture;
using var openAi = new SignInChecks.Provider();
const string Guard = InstalledServices.Guard, Sender = InstalledServices.Sender;

await Check("withdraw refuses new calls first, then disables and stops both services, and then ends the sign-in", () =>
{
    var f = New();
    var markerFirst = false;
    f.Before = command => { if (f.Commands.Count == 1) markerFirst = f.Marked; };
    f.Withdraws();
    Require(markerFirst, "the first command ran before new calls were refused");
    var acts = f.Commands.Where(command => !command.StartsWith("print ")).ToArray();
    Require(acts.Take(4).SequenceEqual([$"disable system/{Guard}", $"disable system/{Sender}", $"bootout system/{Guard}", $"bootout system/{Sender}"]), string.Join('|', acts));
    Require(f.Disabled.Count == 2 && f.Loaded.Count == 0 && f.Noted, "state");
    return Task.CompletedTask;
});
await Check("the file belongs to the sender's account and the note to the guard's, both private", () =>
{
    var f = New();
    f.CheckOwners = true;
    f.Withdraws();
    foreach (var file in new[] { f.Marker, f.Note })
        Require(File.GetUnixFileMode(file) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), file);
    Require(f.Accounts.SequenceEqual(new[] { f.SenderUser, f.GuardUser }.Order()), "accounts: " + string.Join(' ', f.Accounts));
    using var folder = PosixPrivateStorage.OpenDirectory(f.SenderFolder);
    using var marker = PosixPrivateStorage.OpenReceipt(folder, "withdrawn"); // Exactly how the sender reads it.
    Require(marker is not null, "the sender does not see it");
    return Task.CompletedTask;
});
await Check("after a withdrawal every restart leaves both services off, and a guard started by hand has no sign-in", async () =>
{
    var f = New();
    f.Withdraws();
    f.Reboot();
    f.Reboot();
    Require(f.Loaded.Count == 0 && f.Marked, "a restart brought it back");
    openAi.Reset();
    using var signIn = f.OpenSignIn();
    Require((await signIn.TokenAsync(new("chatgpt", GuardOperation.Token), default)).Refusal == GuardRefusal.Unavailable, "a token");
    await signIn.SignOut();
    Require(signIn.View().State == "signed-out" && !File.Exists(f.Saved) && signIn.View().EndedAtProvider == true, "the sign-in was not ended: " + signIn.View());
    Require(openAi.Endings.Count == 2 && openAi.Endings[1].Body.Contains("refresh-0"), "OpenAI was not told"); // Its description, then the end.
});
await Check("a guard that does not stop keeps its folder, and the withdrawal is reported as incomplete", () =>
{
    var f = New();
    using (f.OpenSignIn())
    {
        var result = f.Stop().Withdraw();
        Require(!result.Done && result.Problems.Count == 1 && f.Marked && !f.Noted && f.Loaded.Count == 0, string.Join('|', result.Problems));
    }
    f.Withdraws();
    return Task.CompletedTask;
});
foreach (var broken in new[] { "disable system/" + Guard, "disable system/" + Sender, "bootout system/" + Guard, "bootout system/" + Sender })
    await Check($"when \"{broken}\" fails, the other steps still run, it is reported, and a second run completes it", () =>
    {
        var f = New();
        f.Broken = broken;
        var result = f.Stop().Withdraw();
        Require(!result.Done && result.Problems.Count == 1 && f.Marked && f.Noted, string.Join('|', result.Problems));
        Require(f.Disabled.Count == (broken.StartsWith("disable") ? 1 : 2) && f.Loaded.Count == (broken.StartsWith("bootout") ? 1 : 0), "the other steps");
        f.Broken = null;
        f.Withdraws();
        return Task.CompletedTask;
    });
await Check("when the sender's folder cannot be written, the services still stop and the sign-in still ends", () =>
{
    var f = New();
    File.SetUnixFileMode(f.SenderFolder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    var result = f.Stop().Withdraw();
    File.SetUnixFileMode(f.SenderFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    Require(!result.Done && !f.Marked && f.Noted && f.Loaded.Count == 0 && f.Disabled.Count == 2, string.Join('|', result.Problems));
    f.Withdraws();
    return Task.CompletedTask;
});
await Check("unreadable or different settings never keep the services running, and are never enough to reactivate", () =>
{
    foreach (var damage in new Action<Installation>[]
    {
        f => File.Delete(f.GuardFile), f => File.Delete(f.SenderFile), f => File.WriteAllText(f.SenderFile, "{"),
        f => File.WriteAllText(f.SenderFile, File.ReadAllText(f.SenderFile).Replace(f.Deployment.ToString(), Guid.NewGuid().ToString())),
        f => File.WriteAllText(f.SenderFile, File.ReadAllText(f.SenderFile).Replace("\"version\":1", "\"version\":1,\"extra\":1")),
        f => File.WriteAllText(f.SenderFile, File.ReadAllText(f.SenderFile).Replace($"\"senderUserId\":{f.SenderUser}", $"\"senderUserId\":{f.SenderUser + 7}")),
        f => File.SetUnixFileMode(f.SenderFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherWrite)
    })
    {
        var f = New();
        damage(f);
        Require(!f.Stop().Withdraw().Done && f.Loaded.Count == 0 && f.Disabled.Count == 2, "the services were kept");
        f.Clock.Now += TimeSpan.FromHours(1);
        Require(!f.Stop().Reactivate().Done && f.Loaded.Count == 0 && f.Disabled.Count == 2, "reactivated");
    }
    return Task.CompletedTask;
});
await Check("a file made by hand, with a wrong mode or as a link, is replaced by a proper one", () =>
{
    var f = New();
    File.WriteAllText(f.Marker, "");
    File.SetUnixFileMode(f.Marker, UnixFileMode.UserRead | UnixFileMode.OtherRead);
    f.Withdraws();
    File.Delete(f.Marker);
    File.CreateSymbolicLink(f.Marker, f.SenderFile);
    var before = File.ReadAllText(f.SenderFile);
    f.Withdraws();
    Require(new FileInfo(f.Marker).LinkTarget is null && File.ReadAllText(f.SenderFile) == before, "the link was followed");
    return Task.CompletedTask;
});
await Check("withdrawing twice is safe and counts from the second time", () =>
{
    var f = New();
    f.Withdraws();
    f.Clock.Now += TimeSpan.FromMinutes(10);
    f.Withdraws();
    f.Clock.Now += TimeSpan.FromMinutes(10);
    Require(!f.Stop().Reactivate().Done, "counted from the first");
    f.Clock.Now += TimeSpan.FromMinutes(5);
    f.Reactivates();
    return Task.CompletedTask;
});
await Check("reactivate waits until every permit from before the stop has ended, and then starts the guard last", () =>
{
    Require(GuardEmergencyStop.Pause == GuardPermit.MaximumCall && GuardEmergencyStop.Pause == TimeSpan.FromMinutes(15), "the pause");
    var f = New();
    f.Withdraws();
    f.Commands.Clear();
    foreach (var early in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(899), TimeSpan.FromMinutes(-1) }) // The last one: the clock was set back.
    {
        var now = f.Clock.Now;
        f.Clock.Now += early;
        Require(!f.Stop().Reactivate().Done && f.Commands.Count == 0 && f.Marked && f.Noted, "too early: " + early);
        f.Clock.Now = now;
    }
    f.Clock.Now += TimeSpan.FromMinutes(15);
    var markedAtGuard = true;
    f.Before = command =>
    {
        if (command == "enable system/" + Sender) Require(f.Marked, "the sender's refusal ended before it started");
        if (command == "enable system/" + Guard) markedAtGuard = f.Marked;
    };
    f.Reactivates();
    var acts = f.Commands.Where(command => !command.StartsWith("print ")).ToArray();
    Require(acts.SequenceEqual([$"enable system/{Sender}", $"bootstrap system /Library/LaunchDaemons/{Sender}.plist",
        $"enable system/{Guard}", $"bootstrap system /Library/LaunchDaemons/{Guard}.plist"]) && !markedAtGuard, string.Join('|', acts));
    return Task.CompletedTask;
});
await Check("after reactivation the old sign-in is gone, and only a new one with a new confirmation counts", async () =>
{
    var f = New();
    using (var old = f.OpenSignIn()) Require(old.Confirm(old.View().Change, f.Clock.Now) && old.View().State == "signed-in", "fixture");
    f.Withdraws();
    f.Clock.Now += TimeSpan.FromMinutes(15);
    f.Reactivates();
    using var signIn = f.OpenSignIn();
    await signIn.SignOut();
    Require(signIn.View().State == "signed-out" && !f.Noted && !File.Exists(f.Saved), "still there");
    signIn.Keep(SignInChecks.Session());
    Require(signIn.View() is { State: "signed-in", Confirmed: null }, "the earlier confirmation came back");
});
foreach (var broken in new[] { "enable system/" + Sender, "bootstrap system /Library/LaunchDaemons/" + Sender + ".plist",
    "enable system/" + Guard, "bootstrap system /Library/LaunchDaemons/" + Guard + ".plist" })
    await Check($"when \"{broken}\" fails, the guard stays off, the sign-in stays ended, and a second run completes it", () =>
    {
        var f = New();
        f.Withdraws();
        f.Clock.Now += TimeSpan.FromMinutes(15);
        f.Broken = broken;
        var result = f.Stop().Reactivate();
        Require(!result.Done && f.Off, "went on: " + string.Join('|', result.Problems));
        f.Reboot();
        Require(f.Off, "a restart started it");
        f.Broken = null;
        if (broken.Contains(Guard)) // It may have run and removed its note, so the pause starts again.
        {
            Require(!f.Stop().Reactivate().Done && f.Off, "at once");
            f.Clock.Now += TimeSpan.FromMinutes(15);
        }
        f.Reactivates();
        return Task.CompletedTask;
    });
await Check("reactivate refuses without a complete withdrawal", () =>
{
    var f = New();
    Require(!f.Stop().Reactivate().Done && f.Commands.Count == 0, "without a withdrawal");
    f.Withdraws();
    f.Clock.Now += TimeSpan.FromMinutes(20);
    f.Commands.Clear();
    var note = File.ReadAllBytes(f.Note);
    foreach (var wrong in new Action[]
    {
        () => File.Delete(f.Note), () => Write("{}"), () => Write("{"), () => Write(Time("-1")), () => Write(Time("0")),
        () => Write(Time("9223372036854775807")), () => Write(new string(' ', 5000)),
        () => Write(System.Text.RegularExpressions.Regex.Replace(Encoding.UTF8.GetString(note), "[0-9a-f]{8}-", "00000000-")), // Another withdrawal's note.
        () => { Write("x"); File.SetUnixFileMode(f.Note, UnixFileMode.UserRead | UnixFileMode.OtherRead); }
    })
    {
        wrong();
        Require(!f.Stop().Reactivate().Done && f.Commands.Count == 0 && f.Marked, "with a wrong note");
        File.Delete(f.Note);
        using var folder = PosixPrivateStorage.OpenDirectory(f.SignInFolder);
        PosixPrivateStorage.PublishReceipt(folder, GuardSignIn.EndingFileName, note);
    }
    using (var running = f.OpenSignIn()) Require(!f.Stop().Reactivate().Done && f.Commands.Count == 0 && f.Marked, "beside a running guard");
    return Task.CompletedTask;

    string Time(string value) => System.Text.RegularExpressions.Regex.Replace(Encoding.UTF8.GetString(note), "(?<=UnixMs\":)[0-9]+", value);
    void Write(string text) { File.WriteAllText(f.Note, text); File.SetUnixFileMode(f.Note, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
});
await Check("reactivating a running system says that nothing is withdrawn and changes nothing", async () =>
{
    var f = New();
    f.Withdraws();
    f.Clock.Now += TimeSpan.FromMinutes(15);
    f.Reactivates();
    using var signIn = f.OpenSignIn(); // The running guard.
    await signIn.SignOut();
    signIn.Keep(SignInChecks.Session());
    f.Commands.Clear();
    var result = f.Stop().Reactivate();
    Require(!result.Done && result.Problems.SequenceEqual(["Nothing is withdrawn."]), string.Join('|', result.Problems));
    Require(f.Commands.Count == 0 && signIn.View().State == "signed-in" && f.Loaded.Count == 2, "changed something");
});
// "Any step" is before and after every launchctl command and every piece of file work of the first command.
await Check("a reactivation at any step of a withdrawal does not win, also when the withdrawal is killed then", () =>
{
    foreach (var killed in new[] { false, true })
        for (var at = 1; ; at++)
        {
            var f = Withdrawn();
            GuardStopResult? inner = null, result = null;
            f.At(at, () => { inner = f.Stop(0).Reactivate(); if (killed) throw new Killed(); });
            try { result = f.Stop().Withdraw(); } catch (Killed) { }
            f.Step = null;
            if (inner is null) { Require(at > 20, "too few steps"); break; }
            var where = $"at step {at}, killed={killed}: ";
            // Before its first step the withdrawal has not begun.
            Require(inner.Done == (at == 1), where + "the reactivation answered " + inner.Done + string.Join('|', inner.Problems));
            if (killed) Require(at == 1 || f.Loaded.Count == 0, where + "running");
            else Require(result!.Done && f.Off, where + string.Join('|', result.Problems));
        }
    return Task.CompletedTask;
});
await Check("a withdrawal that is killed at any step after its first one keeps every reactivation out until it is run again", () =>
{
    for (var at = 1; ; at++)
    {
        var f = Withdrawn();
        var before = File.ReadAllText(f.Note);
        f.At(at, () => throw new Killed());
        var ended = false;
        try { f.Stop().Withdraw(); } catch (Killed) { ended = true; }
        f.Step = null;
        if (!ended) { Require(at > 20, "too few steps"); return Task.CompletedTask; }
        var written = File.ReadAllText(f.Note) != before;
        f.Clock.Now += TimeSpan.FromHours(1);
        var result = f.Stop().Reactivate();
        // The note is the last step. Only when it is written, the withdrawal is complete.
        Require(result.Done == (at == 1 || written), $"at step {at}: {result.Done}");
    }
});
foreach (var unwritable in new[] { false, true })
    await Check("a withdrawal at any step of a reactivation that hangs wins" + (unwritable ? ", also when it cannot write its file" : ""), () =>
    {
        var traceless = 0;
        for (var at = 1; ; at++)
        {
            var f = Withdrawn();
            GuardStopResult? inner = null;
            var looked = false; // Whether the reactivation was already past its last look before the guard's start.
            var steps = f.At(at, () =>
            {
                if (unwritable) File.SetUnixFileMode(f.SenderFolder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                looked = f.Commands.Count(command => command == "print system/" + Sender) > 1;
                f.Commands.Clear();
                inner = f.Stop(0).Withdraw();
                File.SetUnixFileMode(f.SenderFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            });
            var result = f.Stop().Reactivate();
            f.Step = null;
            if (inner is null) { Require(at > 20 && result.Done && traceless == (unwritable ? 1 : 0), "too few steps, or without a trace: " + traceless); return Task.CompletedTask; }
            var where = $"at step {at}: done={result.Done} loaded={f.Loaded.Count} disabled={f.Disabled.Count} marked={f.Marked} noted={f.Noted} ";
            // Step 1 is before the reactivation takes the command lock, so a writable withdrawal completes there.
            Require(at == 1 && !unwritable ? inner.Done : !inner.Done && inner.Problems.Count != 0, where + "the withdrawal answered " + inner.Done);
            if (unwritable && inner.Problems.Any(problem => problem.StartsWith("The ChatGPT sign-in was not ended")))
            {
                // Known gap ("no trace"): this withdrawal could write neither file (here because the reactivation held the guard's lock; the same holds if both folders are unwritable before the sender starts).
                traceless++;
                continue;
            }
            Require(f.Loaded.Count == 0 && f.Disabled.Count == 2 && (unwritable || f.Off), where + "not off");
            Require(looked || !f.Commands.Contains("enable system/" + Guard), where + "the guard was started");
            // After its last look the reactivation cannot notice it any more. Only its answer is wrong then, not the state.
            Require(!result.Done || steps() == at, where + "the reactivation said that it succeeded");
            if (!unwritable) Require(!f.Stop().Reactivate().Done && f.Off, where + "reactivated at once");
        }
    });
await Check("a withdrawal at any step of a reactivation that goes on at the same time wins", () =>
{
    for (var at = 1; ; at++)
    {
        var f = Withdrawn();
        Task<GuardStopResult>? other = null;
        var (me, began) = (Environment.CurrentManagedThreadId, new TaskCompletionSource());
        f.At(at, () => { other = Task.Run(() => f.Stop(5000).Withdraw()); began.Task.Wait(); }, () =>
        {
            if (Environment.CurrentManagedThreadId == me) return true;
            began.TrySetResult();
            return false;
        });
        f.Stop().Reactivate();
        if (other is null) { Require(at > 20, "too few steps"); return Task.CompletedTask; }
        var done = other.Result;
        f.Step = null;
        Require(done.Done && f.Off, $"at step {at}: {string.Join('|', done.Problems)} loaded={f.Loaded.Count} marked={f.Marked} noted={f.Noted}");
        Require(!f.Stop().Reactivate().Done && f.Off, $"at step {at}: reactivated at once");
    }
});
await Check("a reactivation that hangs, goes on after a withdrawal and is then killed never leaves both services ready for a call", () =>
{
    for (var at = 1; ; at++)
        for (var end = at + 1; ; end++)
        {
            var f = Withdrawn();
            GuardStopResult? inner = null;
            var steps = f.At(at, () => inner = f.Stop(0).Withdraw());
            var first = f.Step!;
            f.Step = () => { first(); if (steps() == end) throw new Killed(); };
            var killed = false;
            try { f.Stop(0).Reactivate(); } catch (Killed) { killed = true; }
            f.Step = null;
            if (inner is null) return Task.CompletedTask;
            foreach (var restarted in new[] { false, true })
            {
                if (restarted) f.Reboot();
                Require(f.Loaded.Count < 2 || f.Marked, $"at step {at}, killed at {end}, restarted={restarted}: both run");
            }
            var result = f.Stop().Reactivate();
            Require(!result.Done, $"at step {at}, killed at {end}: reactivated at once");
            if (!killed) break;
        }
});
await Check("a withdrawal that is killed right after it wrote its file still keeps the sender from sending", () =>
{
    for (var at = 1; ; at++)
    {
        var f = Withdrawn();
        var begun = false;
        var steps = f.At(at, () =>
        {
            var outer = f.Step;
            var count = 0;
            f.Step = () => { if (++count == 2) throw new Killed(); }; // After the first file work.
            try { f.Stop(0).Withdraw(); } catch (Killed) { begun = true; }
            f.Step = outer;
        });
        var result = f.Stop().Reactivate();
        f.Step = null;
        if (!begun) { Require(at > 20, "too few steps"); return Task.CompletedTask; }
        // Past its last look at the file, the reactivation succeeds, but the sender finds the file and refuses.
        Require(f.Marked && (!result.Done || steps() - at < 3), $"at step {at} of {steps()}: done={result.Done} marked={f.Marked}");
        if (!result.Done) Require(f.Off, $"at step {at}: not off");
        else Require(!f.Stop().Reactivate().Done && f.Marked, $"at step {at}: the file was removed later");
    }
});
await Check("a withdrawal during a failing reactivation's rollback still wins and resets the pause", () =>
{
    foreach (var killed in new[] { false, true })
        for (var at = 1; ; at++)
        {
            var f = Withdrawn();
            f.Broken = "bootstrap system /Library/LaunchDaemons/" + Sender + ".plist";
            var begun = false;
            GuardStopResult? inner = null;
            f.At(at, () =>
            {
                begun = true;
                if (!killed) { inner = f.Stop(0).Withdraw(); return; }
                var outer = f.Step;
                var count = 0;
                f.Step = () => { if (++count == 2) throw new Killed(); }; // Killed right after writing withdrawn.
                try { f.Stop(0).Withdraw(); } catch (Killed) { }
                f.Step = outer;
            });
            var result = f.Stop().Reactivate();
            f.Step = null;
            if (!begun) { Require(at > 20, "too few steps"); break; }
            var where = $"at step {at}, killed={killed}: ";
            Require(!result.Done, where + "reactivated");
            if (!killed) Require(f.Off, where + "not off: " + string.Join('|', inner!.Problems));
            f.Broken = null;
            var retry = f.Stop().Reactivate();
            Require(!retry.Done && f.Loaded.Count == 0, where + "kept the earlier time and reactivated at once");
        }
    return Task.CompletedTask;
});
await Check("a failing reactivation that cannot switch a service off again reports it and is never enough for a second run", () =>
{
    foreach (var (first, then, report) in new[]
    {
        ($"bootstrap system /Library/LaunchDaemons/{Sender}.plist", "disable system/" + Sender, $"macOS may start {Sender} again after a restart."),
        ("print system/" + Sender, "bootout system/" + Sender, $"{Sender} may still be running.") // It runs, although macOS did not say so at first.
    })
    {
        var f = Withdrawn();
        f.Broken = first;
        f.Before = command => { if (command == then) f.Broken = then; };
        var result = f.Stop().Reactivate();
        Require(!result.Done && result.Problems.Contains(report) && result.Problems[^1] == "Run withdraw again." && f.Marked, $"{then}: {string.Join('|', result.Problems)}");
        (f.Broken, f.Before) = (null, null);
        f.Clock.Now += TimeSpan.FromHours(1);
        f.Commands.Clear();
        Require(!f.Stop().Reactivate().Done && f.Commands.Count == 0, then + ": reactivated");
        f.Withdraws();
    }
    return Task.CompletedTask;
});
await Check("a second withdrawal that cannot write its note does not leave the first one's time", () =>
{
    var f = Withdrawn();
    File.SetUnixFileMode(f.SignInFolder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    Require(!f.Stop(0).Withdraw().Done, "said that it was complete");
    File.SetUnixFileMode(f.SignInFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    f.Commands.Clear();
    Require(!f.Stop().Reactivate().Done && f.Commands.Count == 0, "reactivated");
    return Task.CompletedTask;
});
await Check("two withdrawals at once both succeed", async () =>
{
    for (var round = 0; round < 40; round++)
    {
        var f = New();
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => f.Stop(5000).Withdraw())));
        Require(results.All(result => result.Done) && f.Off, string.Join('|', results.SelectMany(result => result.Problems)));
    }
});
await Check("a withdrawal that failed can never be reactivated, however long ago", () =>
{
    foreach (var (name, fail) in new (string, Action<Installation>)[]
    {
        ("disable", f => f.Broken = "disable system/" + Guard), ("bootout", f => f.Broken = "bootout system/" + Sender),
        ("the file is a folder", f => Directory.CreateDirectory(f.Marker)),
        ("no folder", f => File.SetUnixFileMode(f.SenderFolder, UnixFileMode.UserRead | UnixFileMode.UserExecute))
    })
    {
        var f = New();
        fail(f);
        Require(!f.Stop().Withdraw().Done && f.Noted, name + ": not reported");
        File.SetUnixFileMode(f.SenderFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        f.Broken = null;
        f.Clock.Now += TimeSpan.FromHours(1);
        f.Commands.Clear();
        Require(!f.Stop().Reactivate().Done && f.Commands.Count == 0, name + ": reactivated");
        if (Directory.Exists(f.Marker)) Directory.Delete(f.Marker);
        f.Withdraws();
        f.Clock.Now += TimeSpan.FromMinutes(15);
        f.Reactivates();
    }
    return Task.CompletedTask;
});
await Check("when the file cannot be read or removed, nothing starts for good", () =>
{
    foreach (var damage in new Action<Installation>[]
    {
        f => File.Delete(f.Marker),
        f => { File.Delete(f.Marker); File.CreateSymbolicLink(f.Marker, f.SenderFile); },
        f => { File.Delete(f.Marker); Directory.CreateDirectory(f.Marker); },
        f => File.SetUnixFileMode(f.Marker, UnixFileMode.UserRead | UnixFileMode.OtherRead)
    })
    {
        var f = New();
        f.Withdraws();
        f.Clock.Now += TimeSpan.FromMinutes(15);
        f.Commands.Clear();
        damage(f);
        Require(!f.Stop().Reactivate().Done && f.Commands.Count == 0, "a damaged file");
    }
    var g = New();
    g.Withdraws();
    g.Clock.Now += TimeSpan.FromMinutes(15);
    g.Before = command => { if (command.StartsWith("bootstrap ") && command.Contains(Sender)) File.SetUnixFileMode(g.SenderFolder, UnixFileMode.UserRead | UnixFileMode.UserExecute); };
    var result = g.Stop().Reactivate();
    File.SetUnixFileMode(g.SenderFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    Require(!result.Done && g.Off, "not removed, but started");
    return Task.CompletedTask;
});
await Check("only macOS's own answer means that a service is gone or loaded", () =>
{
    foreach (var code in new[] { -1, 0, 1, 3, 5, 112, 113, 114 })
        Require(InstalledServices.IsGone(_ => code, Guard) == (code == 113) && InstalledServices.IsLoaded(_ => code, Guard) == (code == 0), "code " + code);
    return Task.CompletedTask;
});
await Check("the commands' lock is private, excludes other programs and ends with its program", async () =>
{
    var path = Path.Combine(New().Home, "chatgpt.lock");
    using (var held = InstalledServices.TryLock(path))
    {
        Require(held is not null && File.GetUnixFileMode(path) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "mode");
        Require(InstalledServices.TryLock(path) is null, "taken twice");
        Require(await Other() == "busy", "another program took it too");
        using var child = Process.Start("/bin/sleep", ["5"]); // As launchctl would be: it must not keep the lock.
        held!.Dispose();
        Require(await Other() == "free", "a child still holds it");
        child.Kill();
    }
    using (var holder = Start("hold"))
    {
        Require(await holder.StandardOutput.ReadLineAsync() == "free" && InstalledServices.TryLock(path) is null, "not held by the other program");
        holder.Kill();
        await holder.WaitForExitAsync();
    }
    using (var again = InstalledServices.TryLock(path)) Require(again is not null, "kept after its program was killed");
    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
    foreach (var wrong in new[] { path, Path.Combine(New().Home, "missing/chatgpt.lock") })
    {
        try { InstalledServices.TryLock(wrong)?.Dispose(); }
        catch (IOException) { continue; }
        throw new InvalidOperationException("accepted: " + wrong);
    }

    Process Start(string how) => Process.Start(new ProcessStartInfo("dotnet", [Environment.GetCommandLineArgs()[0], "lock", how, path]) { RedirectStandardOutput = true })!;
    async Task<string?> Other() { using var other = Start("try"); return await other.StandardOutput.ReadLineAsync(); }
});
await Check("the lock is never taken through a link, or where another account could replace it, and the stop still stops", () =>
{
    foreach (var (name, prepare) in new (string, Func<Installation, string>)[]
    {
        ("a link to a file", f => { var other = Path.Combine(f.Home, "other"); InstalledServices.TryLock(other)!.Dispose(); File.CreateSymbolicLink(f.LockFile, other); return f.LockFile; }),
        ("a link to nothing", f => { File.CreateSymbolicLink(f.LockFile, Path.Combine(f.Home, "nothing")); return f.LockFile; }),
        ("a second name", f => { var other = Path.Combine(f.Home, "other"); InstalledServices.TryLock(other)!.Dispose(); Process.Start("/bin/ln", [other, f.LockFile]).WaitForExit(); return f.LockFile; }),
        ("a folder that is a link", f => { var folder = Path.Combine(f.Home, "folder"); Directory.CreateSymbolicLink(folder, f.SenderFolder); return Path.Combine(folder, "chatgpt.lock"); }),
        ("a folder that others may change", f => { var folder = Path.Combine(f.Home, "shared"); Directory.CreateDirectory(folder); File.SetUnixFileMode(folder, (UnixFileMode)0x1FF); return Path.Combine(folder, "chatgpt.lock"); }),
        ("another account's folder", f => Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp", $"es-{Guid.NewGuid():N}.lock"))
    })
    {
        var f = New();
        var path = prepare(f);
        var link = Path.Combine(f.Home, "nothing");
        try
        {
            using var taken = InstalledServices.TryLock(path);
            throw new InvalidOperationException("accepted: " + name);
        }
        catch (IOException) { }
        finally { if (path.Contains("/es-") && path.EndsWith(".lock") && Path.GetDirectoryName(path)!.EndsWith("tmp")) File.Delete(path); }
        Require(!File.Exists(link), "created the link's target");
        if (path != f.LockFile) continue;
        Require(!f.Stop().Withdraw().Done && f.Off, name + ": the stop was blocked");
    }
    return Task.CompletedTask;
});
await Check("the lock is private also with an unusual umask, and is refused when an access list opens it to others", () =>
{
    var f = New();
    var before = Umask(0x1FF);
    try { InstalledServices.TryLock(f.LockFile)!.Dispose(); }
    finally { Umask(before); }
    using (var again = InstalledServices.TryLock(f.LockFile))
        Require(again is not null && File.GetUnixFileMode(f.LockFile) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "mode");
    if (!OperatingSystem.IsMacOS()) return Task.CompletedTask;
    foreach (var (path, right) in new[] { (f.LockFile, "read"), (f.Home, "add_file") })
    {
        Chmod("+a", "everyone allow " + right, path);
        try { InstalledServices.TryLock(f.LockFile)?.Dispose(); }
        catch (IOException) { Chmod("-N", path); continue; }
        throw new InvalidOperationException("accepted: " + path);
    }
    InstalledServices.TryLock(f.LockFile)!.Dispose();
    return Task.CompletedTask;

    static void Chmod(params string[] arguments) { using var program = Process.Start("/bin/chmod", arguments); program.WaitForExit(); Require(program.ExitCode == 0, "chmod"); }
    [DllImport("libc", EntryPoint = "umask")] static extern uint Umask(uint mask);
});
await Check("while another command holds the lock, reactivate refuses, and withdraw stops everything but does not call it complete", () =>
{
    var f = New();
    using (InstalledServices.TryLock(f.LockFile))
    {
        var result = f.Stop().Withdraw();
        Require(!result.Done && f.Off && result.Problems.Count == 1, string.Join('|', result.Problems));
        f.Clock.Now += TimeSpan.FromHours(1);
        f.Commands.Clear();
        Require(!f.Stop().Reactivate().Done && f.Commands.Count == 0, "reactivated");
    }
    Require(!f.Stop().Reactivate().Done && f.Commands.Count == 0, "reactivated after an incomplete withdrawal");
    f.Withdraws();
    f.Clock.Now += TimeSpan.FromHours(1);
    f.Commands.Clear();
    using (InstalledServices.TryLock(f.LockFile)) // Now only the lock is in the way.
        Require(f.Stop().Reactivate().Problems.Single().StartsWith("Another command") && f.Commands.Count == 0, "reactivated without the lock");
    return Task.CompletedTask;
});
await Check("the last minute is one minute", () =>
{
    var f = New();
    f.Withdraws();
    f.Clock.Now += TimeSpan.FromSeconds(14 * 60 + 30);
    Require(f.Stop().Reactivate().Problems.Single().StartsWith("Wait 1 more minute, "), string.Join('|', f.Stop().Reactivate().Problems));
    return Task.CompletedTask;
});
await Check("the real program refuses both commands from an ordinary user and changes nothing", () =>
{
    var f = New();
    var before = Files(f.Home);
    foreach (var verb in new[] { "withdraw", "reactivate" })
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "Confluxor.CredentialGuard.dll"), verb, f.GuardFile, f.SenderFile])
            { RedirectStandardError = true, RedirectStandardOutput = true };
        using var program = Process.Start(start)!;
        var error = program.StandardError.ReadToEnd();
        program.WaitForExit();
        Require(program.ExitCode == 1 && error.Contains(OperatingSystem.IsMacOS() ? "administrator" : "macOS only") && Files(f.Home) == before, $"{verb}: {program.ExitCode} {error}");
    }
    return Task.CompletedTask;

    static string Files(string home) => string.Join('\n', Directory.GetFiles(home, "*", SearchOption.AllDirectories).Order());
});

Console.WriteLine($"Emergency stop: {passed} passed, {failed} failed, 0 skipped.");
return failed == 0 ? 0 : 1;

// Stopped 20 minutes ago, with a guard that finishes the sign-out as soon as it starts.
Installation Withdrawn()
{
    var f = New();
    f.Withdraws();
    f.Clock.Now += TimeSpan.FromMinutes(20);
    f.GuardFinishes = true;
    f.Commands.Clear();
    return f;
}

Installation New() => new(Path.Combine(fixture, "stop-" + ++folders), openAi);

async Task Check(string name, Func<Task> body)
{
    try { await body(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception error) { failed++; Console.WriteLine($"FAIL {name}: {error.GetType().Name}: {error.Message}"); }
}

static void Require(bool condition, string detail)
{
    if (!condition) throw new InvalidOperationException(detail);
}

/// <summary>A command that was killed at this step.</summary>
internal sealed class Killed : Exception;

internal sealed class SetClock : TimeProvider
{
    internal DateTimeOffset Now { get; set; }
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>One installation with a kept sign-in and a stand-in for launchctl.</summary>
internal sealed class Installation
{
    private readonly SignInChecks.Provider openAi;

    internal Installation(string home, SignInChecks.Provider openAi)
    {
        (Home, this.openAi) = (home, openAi);
        foreach (var folder in new[] { home, SenderFolder, SignInFolder })
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var me = PosixPrivateStorage.User;
        (SenderUser, GuardUser) = (me + 1, me + 2);
        var proof = new GuardProofSettings(Deployment, "chatgpt-direct", "model-1", new('0', 64), "https://api.openai.com/v1/responses", "/program", "/tls", "/limit", "second");
        File.WriteAllText(GuardFile, JsonSerializer.Serialize(new GuardConfiguration(1, me, SenderUser, GuardUser, "/sockets", SignInFolder, "key", "/proof", proof), GuardMessages.Json));
        File.WriteAllText(SenderFile, JsonSerializer.Serialize(new { version = 1, purpose = "confluxor-personal-sender-service-v1", deployment = Deployment, profile = "second",
            ownerUserId = me, senderUserId = SenderUser, guardUserId = GuardUser, senderDirectory = SenderFolder, guardSocketDirectory = "/sockets" }));
        using var signIn = OpenSignIn();
        signIn.Keep(SignInChecks.Session());
    }

    internal string Home { get; }
    internal string SenderFolder => Path.Combine(Home, "sender");
    internal string SignInFolder => Path.Combine(Home, "sign-in");
    internal string GuardFile => Path.Combine(Home, "guard.json");
    internal string SenderFile => Path.Combine(Home, "sender.json");
    internal string Marker => Path.Combine(SenderFolder, "withdrawn");
    internal string Note => Path.Combine(SignInFolder, GuardSignIn.EndingFileName);
    internal string Saved => Path.Combine(SignInFolder, GuardSignIn.FileName);
    internal Guid Deployment { get; } = Guid.NewGuid();
    internal uint SenderUser { get; }
    internal uint GuardUser { get; }
    internal bool Marked => File.Exists(Marker);
    internal bool Noted => File.Exists(Note);
    internal SetClock Clock { get; } = new() { Now = DateTimeOffset.UtcNow };

    // launchd
    internal HashSet<string> Loaded { get; } = [InstalledServices.Guard, InstalledServices.Sender];
    internal HashSet<string> Disabled { get; } = [];
    internal List<string> Commands { get; } = [];
    internal SortedSet<uint> Accounts { get; } = [];
    internal string? Broken { get; set; }
    internal Action<string>? Before { get; set; }
    /// <summary>Called before and after every command and every piece of file work.</summary>
    internal Action? Step { get; set; }
    /// <summary>The guard finishes the sign-out as soon as it starts, so its note is gone.</summary>
    internal bool GuardFinishes { get; set; }

    /// <summary>Runs the work once, at this step. Steps inside the work do not count. Returns the number of steps so far.</summary>
    internal Func<int> At(int step, Action work, Func<bool>? counts = null)
    {
        var (count, busy) = (0, false);
        Step = () =>
        {
            if (counts?.Invoke() == false || busy || ++count != step) return;
            busy = true;
            work();
            busy = false;
        };
        return () => count;
    }

    internal GuardSignIn OpenSignIn() => new(SignInFolder, TimeProvider.System, openAi.Transport);

    /// <summary>Everything that a complete withdrawal leaves.</summary>
    internal bool Off => Loaded.Count == 0 && Disabled.Count == 2 && Marked && Noted;
    internal bool CheckOwners { get; set; }

    internal GuardEmergencyStop Stop(int patience = 200) => new(GuardFile, SenderFile, Launchctl, Clock, PosixPrivateStorage.User, ActAs, TimeSpan.FromMilliseconds(patience), LockFile, TryLock);
    internal string LockFile => Path.Combine(Home, "chatgpt.lock");

    private FileStream? TryLock(string path)
    {
        Step?.Invoke();
        var held = InstalledServices.TryLock(path);
        Step?.Invoke();
        return held;
    }

    private void ActAs(uint account, Action work)
    {
        lock (Accounts) Accounts.Add(account);
        var before = CheckOwners ? (Stamp(SenderFolder), Stamp(SignInFolder)) : default;
        Step?.Invoke();
        work();
        Step?.Invoke();
        if (CheckOwners && (Stamp(SenderFolder) != before.Item1 && account != SenderUser || Stamp(SignInFolder) != before.Item2 && account != GuardUser))
            throw new InvalidOperationException("written as the wrong account: " + account);

        static string Stamp(string folder) => string.Join('|', new DirectoryInfo(folder).GetFiles().OrderBy(file => file.Name).Select(file => $"{file.Name} {file.LastWriteTimeUtc.Ticks}"));
    }

    internal void Withdraws()
    {
        var result = Stop().Withdraw();
        if (!result.Done || result.Problems.Count != 0 || !Marked || !Noted || Loaded.Count != 0 || Disabled.Count != 2)
            throw new InvalidOperationException("withdraw: " + string.Join('|', result.Problems));
    }

    internal void Reactivates()
    {
        var result = Stop().Reactivate();
        if (!result.Done || result.Problems.Count != 0 || Marked || !Noted || Loaded.Count != 2 || Disabled.Count != 0)
            throw new InvalidOperationException("reactivate: " + string.Join('|', result.Problems));
    }

    /// <summary>launchd starts every service that is not disabled.</summary>
    internal void Reboot()
    {
        Loaded.Clear();
        foreach (var service in new[] { InstalledServices.Guard, InstalledServices.Sender })
            if (!Disabled.Contains(service)) Loaded.Add(service);
    }

    private int Launchctl(string[] command)
    {
        var line = string.Join(' ', command);
        lock (Commands) Commands.Add(line);
        Before?.Invoke(line);
        Step?.Invoke();
        if (line == Broken) return 5;
        int answer;
        lock (Commands) answer = Answer(command);
        Step?.Invoke();
        return answer;
    }

    private int Answer(string[] command)
    {
        var service = Path.GetFileName(command[^1]).Replace(".plist", "");
        switch (command[0])
        {
            case "disable": Disabled.Add(service); return 0;
            case "enable": Disabled.Remove(service); return 0;
            case "bootout": return Loaded.Remove(service) ? 0 : 3;
            case "bootstrap":
                if (Disabled.Contains(service) || !Loaded.Add(service)) return 5;
                if (GuardFinishes && service == InstalledServices.Guard) File.Delete(Note);
                return 0;
            case "print": return Loaded.Contains(service) ? 0 : 113;
            default: throw new InvalidOperationException(command[0]);
        }
    }
}
