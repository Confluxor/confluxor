using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.CredentialGuard;

/// <summary>Whether everything was done, and in plain words what was not.</summary>
internal sealed record GuardStopResult(bool Done, IReadOnlyList<string> Problems);

/// <summary>
/// The administrator's emergency stop for the personal ChatGPT sender. Withdrawing refuses new calls, ends the open ones,
/// keeps both services off after a restart and ends the sign-in. Reactivating starts the services again, but no call can
/// start until the owner has signed in and confirmed again.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GuardEmergencyStop
{
    internal const string MarkerName = "withdrawn"; // The sender checks it before each call and again before it uses the permit.
    /// <summary>The longest permit. After it, none from before the stop is left.</summary>
    internal static readonly TimeSpan Pause = GuardPermit.MaximumCall;
    private const string SenderPurpose = "confluxor-personal-sender-service-v1", Again = "Run withdraw again.";
    private const int MaximumBytes = 4096;
    private static readonly string[] Services = [InstalledServices.Guard, InstalledServices.Sender];

    /// <summary>The installer's settings for the sender, with the same fields as the sender's own PersonalSenderService.</summary>
    private sealed record SenderSettings(int Version, string Purpose, Guid Deployment, string? Profile, uint OwnerUserId,
        uint SenderUserId, uint GuardUserId, string SenderDirectory, string GuardSocketDirectory);
    /// <summary>The withdrawal that the marker names too, and when it was complete, or 0. The guard only looks whether the file exists.</summary>
    private sealed record Note(Guid Withdrawal, long WithdrawnUnixMs);

    private readonly GuardConfiguration? guard;
    private readonly SenderSettings? sender;
    private readonly Func<string[], int> launchctl;
    private readonly TimeProvider clock;
    private readonly Action<uint, Action> actAs;
    private readonly TimeSpan patience;
    private readonly string lockPath;
    private readonly Func<string, FileStream?> tryLock;

    /// <param name="launchctl">Runs launchctl with these arguments and returns its exit code.</param>
    /// <param name="installer">Who must own the sender's settings. Only the offline checks name another account than root.</param>
    /// <param name="actAs">Runs the work as another account. Only the offline checks replace it.</param>
    /// <param name="patience">How long to wait for another command and for each service to end. The guard may finish a renewal for 10 seconds.</param>
    internal GuardEmergencyStop(string guardSettings, string senderSettings, Func<string[], int> launchctl, TimeProvider clock,
        uint installer = 0, Action<uint, Action>? actAs = null, TimeSpan? patience = null, string lockPath = InstalledServices.LockPath,
        Func<string, FileStream?>? tryLock = null)
    {
        (this.launchctl, this.clock, this.actAs, this.patience, this.lockPath, this.tryLock) =
            (launchctl, clock, actAs ?? ActAs, patience ?? TimeSpan.FromSeconds(30), lockPath, tryLock ?? InstalledServices.TryLock);
        // Without usable settings withdraw still stops the services.
        GuardConfiguration? mine = null;
        SenderSettings? theirs = null;
        Try(() => mine = GuardConfiguration.Load(guardSettings) is { SignInDirectory: not null } complete ? complete : null);
        Try(() => theirs = JsonSerializer.Deserialize<SenderSettings>(PosixPrivateStorage.ReadInstallerFile(senderSettings, MaximumBytes, installer), GuardMessages.Json)
            is { Version: 1, Purpose: SenderPurpose } read ? read : null);
        if (mine is not null && theirs is not null && (mine.Callers != new GuardCallers(theirs.OwnerUserId, theirs.SenderUserId, theirs.GuardUserId) ||
            mine.Proof!.Deployment != theirs.Deployment || mine.Proof.Profile != theirs.Profile))
            (mine, theirs) = (null, null);
        (guard, sender) = (mine, theirs);
    }

    /// <summary>Does every step, also when an earlier one fails. It can be run again at any time.</summary>
    internal GuardStopResult Withdraw()
    {
        // No other command may delay this. A reactivation that goes on can undo it, so everything is done again under the lock.
        Try(() => Mark(Guid.NewGuid()));
        SwitchOff();
        FileStream? command = null;
        Wait(() => !Try(() => command = tryLock(lockPath)) || command is not null);
        using (command) return StopAll(command is not null);
    }

    /// <summary>Starts both services after a complete withdrawal. If it fails, both are off again and it can be run again.</summary>
    internal GuardStopResult Reactivate()
    {
        if (guard is null || sender is null) return Refused("The installed settings cannot be used.");
        FileStream? command = null;
        if (!Try(() => command = tryLock(lockPath))) return Refused($"The lock file {lockPath} cannot be used.");
        if (command is null) return Refused("Another command is still working. Wait until it has ended.");
        using var held = command;

        string? marker = null, note = null;
        if (!Try(() => marker = Marker()) || !Try(() => note = InSignIn(folder => Read(folder, GuardSignIn.EndingFileName))))
            return Refused("The withdrawal cannot be read. " + Again);
        if (marker is null && note is null) return Refused("Nothing is withdrawn.");
        // A running guard keeps this lock.
        if (!Try(() => LockSignIn().Dispose())) return Refused("The guard is running or its folder cannot be used. " + Again);
        // Every withdrawal writes a new ID into the marker first and into the note last. So only a complete one has both.
        Note? complete = null;
        Try(() => complete = JsonSerializer.Deserialize<Note>(note ?? "{}", GuardMessages.Json));
        if (complete is not { WithdrawnUnixMs: > 0 } || marker != Text(complete.Withdrawal) ||
            !Try(() => DateTimeOffset.FromUnixTimeMilliseconds(complete.WithdrawnUnixMs))) return Refused("The withdrawal is not complete. " + Again);
        var since = DateTimeOffset.FromUnixTimeMilliseconds(complete.WithdrawnUnixMs);
        var now = clock.GetUtcNow();
        if (now < since) return Refused("The withdrawal lies in the future. Check this Mac's clock, or run withdraw again.");
        if (now - since < Pause)
        {
            var minutes = Math.Ceiling((Pause - (now - since)).TotalMinutes);
            return Refused(FormattableString.Invariant($"Wait {minutes} more {(minutes == 1 ? "minute" : "minutes")}, until every earlier permit has ended."));
        }

        // The sender still refuses while it starts. The guard comes last: without it there is no proof and no way out.
        // A withdrawal does not wait for this command, so it may come at any moment, also while this one hangs. It leaves a new
        // marker, a new note or at least a stopped sender. Each of them counts, before the guard starts and after it. Not noticed: a withdrawal that could write neither file
        // before the sender started, or one after the last look. The first one says that it is not complete, the second one has stopped both.
        bool Newer() { string? current = null; return !Try(() => current = Marker()) || current is not null || !InstalledServices.IsLoaded(launchctl, InstalledServices.Sender); }
        bool SameNote() { string? current = null; return Try(() => current = InSignIn(folder => Read(folder, GuardSignIn.EndingFileName))) && current == note; }
        var (problem, removed) = ("", false);
        if (!Start(InstalledServices.Sender)) problem = $"{InstalledServices.Sender} did not start.";
        else if (!Try(() => removed = Remove(marker))) problem = "The withdrawal could not be removed from the sender's folder.";
        else if (removed && SameNote() && !Newer())
        {
            if (!Start(InstalledServices.Guard)) problem = $"{InstalledServices.Guard} did not start.";
            else if (!Newer()) return new(true, []);
        }
        if (problem.Length == 0) problem = "A new withdrawal has begun, the sender has stopped, or a private folder cannot be read.";
        // Keep the original pause only without touching either file, after verifying both services are off and neither file changed.
        if (KeepIfIntact(marker!, note!)) return new(false, [problem]);
        var stopped = StopAll(true);
        return new(false, [problem, .. stopped.Problems, .. stopped.Done ? Array.Empty<string>() : [Again]]);
    }

    /// <summary>
    /// Switches both services off and keeps the original withdrawal untouched if both files are still the checked ones.
    /// Never writes either file, so a withdrawal that began meanwhile can never be overwritten with the earlier time.
    /// </summary>
    private bool KeepIfIntact(string marker, string note)
    {
        string? left = null;
        if (!Try(() => left = Marker()) || left != marker) return false;
        if (SwitchOff().Count != 0) return false;
        foreach (var service in Services)
            if (!Wait(() => InstalledServices.IsGone(launchctl, service))) return false;
        SafeFileHandle? folder = null;
        if (!Wait(() => Try(() => folder ??= LockSignIn()))) return false;
        using (folder)
        {
            string? currentMarker = null, currentNote = null;
            return Try(() => currentMarker = Marker()) && currentMarker == marker &&
                Try(() => actAs(guard!.GuardUserId, () => currentNote = Read(folder!, GuardSignIn.EndingFileName))) && currentNote == note;
        }
    }

    /// <param name="alone">Whether this command holds the lock. Without it, another one may still start the services.</param>
    private GuardStopResult StopAll(bool alone)
    {
        var (problems, withdrawal) = (new List<string>(), Guid.NewGuid());
        if (!alone) problems.Add($"Another command is still working and may start the services again, or the lock file {lockPath} cannot be used.");
        if (!Try(() => Mark(withdrawal))) problems.Add("The sender does not refuse new calls by itself, because its settings or folder cannot be used.");
        problems.AddRange(SwitchOff());
        foreach (var service in Services)
            if (!Wait(() => InstalledServices.IsGone(launchctl, service))) problems.Add($"{service} may still be running.");
        SafeFileHandle? folder = null;
        if (guard is null || !Wait(() => Try(() => folder ??= LockSignIn())))
            problems.Add("The ChatGPT sign-in was not ended, because the guard still runs or its settings or folder cannot be used.");
        using (folder)
            if (folder is not null && !Try(() => actAs(guard!.GuardUserId, () =>
            {
                // The guard finishes this sign-out whenever it starts, before anything else. Only a complete withdrawal gets a time.
                var note = new Note(withdrawal, problems.Count == 0 ? clock.GetUtcNow().ToUnixTimeMilliseconds() : 0);
                PosixPrivateStorage.PublishReceipt(folder, GuardSignIn.EndingFileName, JsonSerializer.SerializeToUtf8Bytes(note, GuardMessages.Json), uniqueStage: true);
                PosixPrivateStorage.Sync(folder);
            }))) problems.Add("The ChatGPT sign-in was not ended.");
        return new(problems.Count == 0, problems);
    }

    /// <summary>Disables both, and then ends both. Ending the guard closes every open call at once.</summary>
    private List<string> SwitchOff()
    {
        var problems = new List<string>();
        foreach (var service in Services)
            if (launchctl(["disable", InstalledServices.Target(service)]) != 0) problems.Add($"macOS may start {service} again after a restart.");
        foreach (var service in Services) launchctl(["bootout", InstalledServices.Target(service)]);
        return problems;
    }

    private static string Text(Guid withdrawal) => $"withdrawn {withdrawal}\n";

    /// <summary>The sender only looks whether the file exists.</summary>
    private void Mark(Guid withdrawal) => InSender(home =>
    {
        PosixPrivateStorage.PublishReceipt(home, MarkerName, Encoding.UTF8.GetBytes(Text(withdrawal)), uniqueStage: true);
        PosixPrivateStorage.Sync(home);
    });

    /// <summary>
    /// Takes the marker away and only then looks which one it was. So a newer one can come at any moment and is never removed
    /// unnoticed. False when it was another one.
    /// </summary>
    private bool Remove(string marker)
    {
        const string Taken = "." + MarkerName + ".removed";
        string? text = null;
        InSender(_ => File.Move(Path.Combine(sender!.SenderDirectory, MarkerName), Path.Combine(sender.SenderDirectory, Taken), overwrite: true));
        InSender(home => text = Read(home, Taken));
        InSender(home => { PosixPrivateStorage.RemoveReceipt(home, Taken); PosixPrivateStorage.Sync(home); });
        return text == marker;
    }

    private string? Marker()
    {
        string? text = null;
        InSender(home => text = Read(home, MarkerName));
        return text;
    }

    private string? InSignIn(Func<SafeFileHandle, string?> work)
    {
        string? text = null;
        actAs(guard!.GuardUserId, () =>
        {
            using var folder = PosixPrivateStorage.OpenDirectory(guard.SignInDirectory!);
            text = work(folder);
        });
        return text;
    }

    private void InSender(Action<SafeFileHandle> work)
    {
        if (sender is null) throw new IOException("The sender's settings cannot be used.");
        actAs(sender.SenderUserId, () =>
        {
            using var home = PosixPrivateStorage.OpenDirectory(sender.SenderDirectory);
            work(home);
        });
    }

    private bool Start(string service)
    {
        if (launchctl(["enable", InstalledServices.Target(service)]) != 0) return false;
        launchctl(["bootstrap", "system", InstalledServices.PlistPath(service)]); // Fails when an earlier attempt already loaded it.
        return InstalledServices.IsLoaded(launchctl, service);
    }

    private SafeFileHandle LockSignIn()
    {
        SafeFileHandle? folder = null;
        actAs(guard!.GuardUserId, () =>
        {
            folder = PosixPrivateStorage.OpenDirectory(guard.SignInDirectory!);
            try { PosixPrivateStorage.Lock(folder); }
            catch { folder.Dispose(); throw; }
        });
        return folder!;
    }

    /// <summary>The text of a private file, or null when there is none.</summary>
    private static string? Read(SafeFileHandle folder, string name)
    {
        using var handle = PosixPrivateStorage.OpenReceipt(folder, name);
        if (handle is null) return null;
        using var file = new FileStream(handle, FileAccess.Read);
        var bytes = new byte[MaximumBytes + 1];
        var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return length <= MaximumBytes ? Encoding.UTF8.GetString(bytes, 0, length) : throw new InvalidDataException("The file is too long.");
    }

    private bool Wait(Func<bool> done)
    {
        var began = Stopwatch.GetTimestamp();
        while (!done())
        {
            if (Stopwatch.GetElapsedTime(began) >= patience) return false;
            Thread.Sleep(50);
        }
        return true;
    }

    private static bool Try(Action step)
    {
        try { step(); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or
            ArgumentException or NotSupportedException) { return false; }
    }

    private static GuardStopResult Refused(string problem) => new(false, [problem]);

    /// <summary>
    /// Works in a private folder as the account that owns it. So every check stays the usual one, a new file belongs to
    /// that account, and a prepared link cannot make root write anywhere else. The group stays root's: the private folders and
    /// files give the group nothing. The whole process changes its account, so the command must stay on one thread.
    /// </summary>
    private static void ActAs(uint account, Action work)
    {
        if (account is 0 or > int.MaxValue || PosixPrivateStorage.User != 0 || SetEffectiveUser(account) != 0) throw new IOException("The account cannot be used.");
        try { work(); }
        finally { if (SetEffectiveUser(0) != 0) Environment.FailFast("The administrator's account could not be restored."); }
    }

    [DllImport("libc", EntryPoint = "seteuid", SetLastError = true)]
    private static extern int SetEffectiveUser(uint user);
}
