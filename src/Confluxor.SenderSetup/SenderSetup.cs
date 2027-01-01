using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text.Json;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;

namespace Confluxor.SenderSetup;

/// <summary>What was set up, or is being set up or removed. It holds nothing secret.</summary>
internal sealed record SetupRecord(int Version, string Purpose, Guid Id, SetupRequest Request,
    uint SenderUserId, uint GuardUserId, string State)
{
    internal const string ExpectedPurpose = "confluxor-chatgpt-setup-v1";
    internal const string Installing = "installing", GuardReady = "guard-ready", Finishing = "finishing", Ready = "ready", Removing = "removing";

    /// <summary>Version 1 had one fixed certificate list. It can only be removed.</summary>
    internal const int Current = 2;

    internal bool Valid => Version is 1 or Current && Purpose == ExpectedPurpose && Id != Guid.Empty &&
        SenderUserId is >= SetupLayout.FirstId and <= SetupLayout.LastId && GuardUserId is >= SetupLayout.FirstId and <= SetupLayout.LastId &&
        SenderUserId != GuardUserId && State is Installing or GuardReady or Finishing or Ready or Removing;
}

/// <summary>
/// Sets up the guard and prepares the sender on a personal Mac, and removes both again. A record is written before the first
/// change and removed after the last one. So whatever stops the setup, removing it again leaves nothing behind.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed partial class SenderSetup(SetupLayout at, MacTool run, uint installer = 0, TimeSpan? patience = null, string? self = null, MacTool? patient = null)
{
    // The sender's network limit was tested on these versions of macOS.
    private static readonly int[] TestedVersions = [27];
    private const int MaximumRecordBytes = 4096;
    private const string Launchctl = "/bin/launchctl", UserFolders = "/private/var/folders";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private readonly MacAccounts accounts = new(run);
    private readonly TimeSpan patience = patience ?? TimeSpan.FromSeconds(30);
    private readonly MacTool patient = patient ?? run;

    /// <summary>Notes for the administrator that are not errors.</summary>
    internal List<string> Notes { get; } = [];

    /// <summary>Does everything up to a running guard, or puts the Mac back as it was and throws.</summary>
    internal void Install(SetupRequest request)
    {
        request.Check();
        RequireAdministrator();
        CheckPackage();
        using var alone = Alone();
        var (sender, guard) = CheckMac(request);
        var record = new SetupRecord(SetupRecord.Current, SetupRecord.ExpectedPurpose, Guid.NewGuid(), request, sender, guard, SetupRecord.Installing);
        try
        {
            Save(record, first: true);
            accounts.Create(SetupLayout.SenderAccount, sender, record.Id);
            accounts.Create(SetupLayout.GuardAccount, guard, record.Id);
            LayOut(request, sender, guard);
            FetchFirstLists();
            StartGuard();
            StartLists();
            Save(record with { State = SetupRecord.GuardReady });
        }
        catch (Exception error) when (Expected(error))
        {
            var reason = error is SetupException ? error.Message : "A file or folder could not be used.";
            try { Remove(record, undo: true); }
            catch (Exception second) when (Expected(second))
            {
                throw new SetupException($"{reason} Undoing the setup also stopped. {Reason(second)} Run uninstall to finish it.");
            }
            throw new SetupException($"{reason} The setup was undone.");
        }
    }

    /// <summary>Removes everything that the setup made. It can be run again when it stops.</summary>
    /// <param name="leaveSession">The owner ends the ChatGPT session in ChatGPT's own settings, because the guard cannot.</param>
    internal void Uninstall(bool leaveSession = false)
    {
        RequireAdministrator();
        using var alone = Alone();
        if (Load() is not { } record)
        {
            InstalledFolder.Delete(at.StagedRecord); // A sudden stop can leave it before the setup really began.
            throw new SetupException("ChatGPT is not set up on this Mac.");
        }
        // Once the removal has begun, the guard is gone and cannot end a session any more.
        var mayBeSignedIn = !leaveSession && record.State != SetupRecord.Removing;
        if (mayBeSignedIn) RequireSignedOut();
        Remove(record, mayBeSignedIn: mayBeSignedIn);
    }

    private void RequireSignedOut()
    {
        bool Has(string file) => InstalledFolder.Exists(Path.Combine(at.GuardSignIn, file));
        if (Has("chatgpt.json"))
            throw new SetupException("ChatGPT is still signed in. " + (SwitchedOff(InstalledServices.Guard) == true ? GuardIsOff : SignOutFirst));
        if (!Has("chatgpt-signing-out.json")) return;
        // A started sign-out leaves this note until OpenAI has answered. The emergency stop leaves it too, even when nobody ever
        // signed in. The guard writes the account's file before it gives out the first sign-in link.
        throw new SetupException(Has(AccountFile) ? "Signing out of ChatGPT has not finished, so the session may still be open. " +
            (SwitchedOff(InstalledServices.Guard) == true ? GuardIsOff : SignOutFirst)
            : "A stop has left a note about signing out. Nobody has signed in here, so no session can be open. Run: " + LeaveSession);
    }

    private const string AccountFile = "chatgpt-account.json", LeaveSession = "sudo sender-setup uninstall --session-stays-open",
        EndItYourself = "disconnect Confluxor in ChatGPT's settings and run: " + LeaveSession,
        SignOutFirst = "Sign out first, without sudo: sender-setup sign-out. Restart the Mac before that if the guard does not run. " +
            "If signing out is not possible, " + EndItYourself,
        GuardIsOff = "The guard is switched off, so it cannot sign out. To end the session, " + EndItYourself;

    /// <summary>One line for each fact. It changes nothing and needs no administrator.</summary>
    internal IReadOnlyList<string> Status()
    {
        if (Load() is not { } record) return ["ChatGPT is not set up on this Mac."];
        var lines = new List<string>
        {
            record.State switch
            {
                SetupRecord.GuardReady => $"The guard is set up for profile {record.Request.Profile}. The sender is not set up yet, so no ChatGPT call can start.",
                SetupRecord.Finishing => "Finishing the setup stopped in the middle. Run finish again, or uninstall.",
                SetupRecord.Ready => $"The guard and the sender are set up for profile {record.Request.Profile}. The Worker is not connected yet, so no ChatGPT call can start.",
                SetupRecord.Removing => "Removing the setup did not finish. Run uninstall again.",
                _ => "The setup did not finish. Run uninstall, then install again."
            }
        };
        foreach (var service in SetupLayout.Services)
            lines.Add($"{service}: " + (InstalledServices.IsLoaded(Service, service) ? "loaded" : InstalledServices.IsGone(Service, service) ? "not loaded" : "unknown") +
                (SwitchedOff(service) == true ? ", switched off by an administrator" : ""));
        if (record.State is not (SetupRecord.Installing or SetupRecord.Removing)) lines.Add(ListsStatus(record));
        return lines;
    }

    private void RequireAdministrator()
    {
        if (PosixPrivateStorage.User != installer) throw new SetupException("Only an administrator can do this. Run it with sudo.");
    }

    /// <summary>Lets only one command change the installation: a setup, a removal, or the emergency stop's commands.</summary>
    private FileStream Alone()
    {
        try { InstalledFolder.Check(at.Base, installer); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new SetupException($"The Confluxor package is not installed, or others can change {at.Base}."); }
        try { return InstalledServices.TryLock(at.Lock) ?? throw new SetupException("Another command is changing the ChatGPT setup. Try again when it has ended."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new SetupException($"{at.Lock} cannot be used."); }
    }

    private (uint Sender, uint Guard) CheckMac(SetupRequest request)
    {
        if (run("/usr/bin/uname", "-m") is not (0, var machine) || machine.Trim() != "arm64") throw new SetupException("This needs a Mac with Apple Silicon.");
        if (run("/usr/bin/sw_vers", "-productVersion") is not (0, var version) ||
            !int.TryParse(version.Trim().Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) || !TestedVersions.Contains(major))
            throw new SetupException("ChatGPT Builds are not available on this version of macOS.");

        if (InstalledFolder.Exists(at.Record)) throw new SetupException("ChatGPT is already set up on this Mac, or an earlier setup did not finish. Run status.");
        if (InstalledFolder.Exists(at.Root)) throw new SetupException($"{at.Root} already exists.");
        foreach (var service in SetupLayout.Services)
        {
            if (InstalledFolder.Exists(at.ServiceFile(service))) throw new SetupException($"The service file of {service} already exists.");
            if (!InstalledServices.IsGone(Service, service)) throw new SetupException($"The service {service} already exists, or macOS did not answer.");
            // Somebody stopped it on purpose, so only an administrator may lift that.
            if (SwitchedOff(service) != false) throw new SetupException($"The service {service} is switched off on this Mac, or macOS did not answer. " +
                $"If the stop is over, run: sudo launchctl enable {InstalledServices.Target(service)}");
        }

        foreach (var name in new[] { SetupLayout.SenderAccount, SetupLayout.GuardAccount })
            if (accounts.Has("/Users", name) || accounts.Has("/Groups", name)) throw new SetupException($"The account {name} already exists.");
        if (accounts.Home(request.OwnerUserId) is not { } home) throw new SetupException("The owner's account was not found.");
        if (InstalledFolder.Exists(Path.Combine(home, ".confluxor-local-profiles", request.Profile, "profile/engineering/senders/subscription")))
            throw new SetupException("This profile already has the earlier ChatGPT sender. Use a new profile.");
        if (!Free(request.SenderPort)) throw new SetupException($"Port {request.SenderPort} is in use.");

        var used = accounts.Users().Values.Concat(accounts.Groups().Values).ToHashSet();
        var free = Enumerable.Range(0, SetupLayout.LastId - SetupLayout.FirstId + 1).Select(step => SetupLayout.LastId - step)
            .Where(id => !used.Contains(id)).Take(2).ToArray();
        return free.Length == 2 ? ((uint)free[0], (uint)free[1]) : throw new SetupException("This Mac has no two free numbers for service accounts.");
    }

    private void CheckPackage()
    {
        try
        {
            InstalledFolder.Copy(at.Package, to: null, installer);
            foreach (var program in new[] { Path.Combine("guard", SetupLayout.GuardProgramName), Path.Combine("sender", SetupLayout.SenderProgramName),
                Path.Combine("sender", SetupLayout.TlsHelperName), Path.Combine("sender", SetupLayout.OwnerHelperName),
                Path.Combine(SetupLayout.ListsFolderName, SetupLayout.ListsProgramName) })
                if (!InstalledFolder.Runs(Path.Combine(at.Package, program))) throw new IOException();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new SetupException("The installed Confluxor package is not complete, or others can change it. Install it again."); }
    }

    private void LayOut(SetupRequest request, uint sender, uint guard)
    {
        foreach (var folder in new[] { at.Root, at.Programs, at.Settings, at.Lists, at.Logs }) InstalledFolder.Create(folder, InstalledFolder.Open);
        InstalledFolder.Copy(Path.Combine(at.Package, "guard"), at.GuardPrograms, installer);
        InstalledFolder.Copy(Path.Combine(at.Package, "sender"), at.SenderPrograms, installer);
        InstalledFolder.Copy(Path.Combine(at.Package, SetupLayout.ListsFolderName), at.ListsPrograms, installer);
        InstalledFolder.Write(at.GuardSettings, SetupFiles.GuardSettings(at, request, sender, guard, SetupFiles.NoRoute));
        InstalledFolder.Write(at.SenderSettings, SetupFiles.SenderSettings(at, request, sender, guard));
        InstalledFolder.Write(at.NetworkLimit, SetupFiles.NetworkLimit(at, request));
        InstalledFolder.Write(at.ListsLimit, SetupFiles.ListsLimit(at));

        foreach (var (owner, folders) in new[] { (sender, new[] { at.SenderHome, at.SenderSocketFolder, at.SenderTemporary, at.SenderLedger }),
            (guard, new[] { at.GuardHome, at.GuardSignIn, at.GuardKey, at.GuardTemporary }) })
        {
            foreach (var folder in folders) InstalledFolder.Create(folder, InstalledFolder.Private);
            foreach (var folder in folders.Reverse()) GiveTo(owner, folder); // The outer one last, while only root can enter.
        }
        InstalledFolder.Create(at.GuardSocketFolder, InstalledFolder.Open); // Every account may connect. The kernel names the caller.
        GiveTo(guard, at.GuardSocketFolder);
        InstalledFolder.Write(at.GuardLog, default, InstalledFolder.PrivateFile);
        GiveTo(guard, at.GuardLog);
        InstalledFolder.Write(at.ListsLog, default, InstalledFolder.PrivateFile);
        // An old copy of the proof counter or the permit ledger must never come back.
        if (run("/usr/bin/tmutil", "addexclusion", at.Root).Code != 0)
            Notes.Add($"Time Machine was not told to leave out {at.Root}. Never restore that folder from a backup.");
    }

    // Only root may change entries in the parent folder. -h is a second protection: a link itself is given away, not what it names.
    private void GiveTo(uint account, string folder)
    {
        if (run("/usr/sbin/chown", "-h", FormattableString.Invariant($"{account}:{account}"), folder).Code != 0)
            throw new SetupException("A folder could not be given to its account.");
    }

    private void StartGuard()
    {
        var file = at.ServiceFile(InstalledServices.Guard);
        InstalledFolder.Write(file, SetupFiles.Service(InstalledServices.Guard, SetupLayout.GuardAccount, at.GuardHome, at.GuardTemporary, at.GuardLog,
            at.GuardProgram, "serve", at.GuardSettings));
        RunGuard();
    }

    private void RunGuard()
    {
        var file = at.ServiceFile(InstalledServices.Guard);
        if (Service(["bootstrap", "system", file]) != 0) throw new SetupException("macOS did not start the guard.");
        // The guard makes its key at the first start, and opens its socket last.
        if (!Wait(() => InstalledFolder.Exists(at.GuardSocket) && InstalledFolder.Exists(Path.Combine(at.GuardKey, "proof-key.pub"))) ||
            !InstalledServices.IsLoaded(Service, InstalledServices.Guard))
            throw new SetupException("The guard did not start.");
    }

    /// <summary>Every step may already be done, because an earlier try can have stopped anywhere.</summary>
    /// <param name="undo">Ends a setup that did not finish, instead of one that the administrator removes.</param>
    /// <param name="mayBeSignedIn">Look again for a sign-in when the guard has ended.</param>
    private void Remove(SetupRecord record, bool undo = false, bool mayBeSignedIn = false)
    {
        (string Name, uint Id)[] both = [(SetupLayout.SenderAccount, record.SenderUserId), (SetupLayout.GuardAccount, record.GuardUserId)];
        var numbers = both.Where(account => accounts.Owns(account.Name, account.Id, record.Id)).ToArray();

        var stopped = new Stack<string>();
        foreach (var service in SetupLayout.Services)
        {
            if (!InstalledServices.IsGone(Service, service))
            {
                Service(["bootout", InstalledServices.Target(service)]);
                stopped.Push(service);
            }
            if (!Wait(() => InstalledServices.IsGone(Service, service))) throw new SetupException($"The service {service} does not stop.");
        }
        if (mayBeSignedIn)
        {
            try { RequireSignedOut(); }
            catch (SetupException)
            {
                // A sign-in has finished in the last moment. Only a running guard can end it, so everything starts again.
                foreach (var service in stopped)
                    if (Service(["bootstrap", "system", at.ServiceFile(service)]) != 0)
                        throw new SetupException($"A sign-in to ChatGPT has just finished, and {service} did not start again. {SignOutFirst}");
                throw;
            }
        }
        using var noRefresh = NoRefresh();
        Save(record with { State = SetupRecord.Removing });
        CloseLists();
        foreach (var service in SetupLayout.Services) InstalledFolder.Delete(at.ServiceFile(service));

        foreach (var (name, id) in numbers)
        {
            // macOS keeps helpers of its own for an account, and starts them again until the account's session is closed.
            Service(["bootout", FormattableString.Invariant($"user/{id}")]);
            if (!Wait(() => Stopped(id))) throw new SetupException($"A program of {name} does not stop. Restart the Mac and run uninstall again.");
            RemoveUserFolders(name, id);
        }
        if (InstalledFolder.Exists(Path.Combine(at.GuardSignIn, AccountFile)))
            Notes.Add("ChatGPT was signed in here. If ChatGPT's settings still list Confluxor, disconnect it there.");
        // An account can lock its own files, and then not even root can remove them. Nobody runs as these accounts now.
        if (Directory.Exists(at.Root)) run("/usr/bin/chflags", "-R", "-P", "nouchg,nouappnd", at.Root);
        KeepLedger(record.Id);
        InstalledFolder.DeleteFolder(at.Root);
        // The accounts go last. Before that, nobody else can get their numbers, and with them their files.
        foreach (var (name, _) in both) accounts.Remove(name, record.Id);
        foreach (var service in SetupLayout.Services)
        {
            if (SwitchedOff(service) is not { } off) throw new SetupException("macOS did not answer about its services.");
            if (!off) continue;
            // An undone setup must not lift a stop that somebody made in the meantime.
            if (undo) Notes.Add($"The service {service} was switched off during the setup, and stays switched off.");
            else if (Service(["enable", InstalledServices.Target(service)]) != 0) throw new SetupException("macOS did not forget a removed service.");
            else Notes.Add($"The service {service} was switched off. This stop has ended with the removal.");
        }
        InstalledFolder.Delete(at.StagedRecord);
        InstalledFolder.Delete(at.Record);
    }

    private bool Stopped(uint id)
    {
        // A program can run as another account than the one that started it, so both numbers count. "Z" has already ended.
        var (code, output) = run("/bin/ps", "-axo", "pid=,uid=,ruid=,stat=");
        if (code != 0) return false;
        var number = id.ToString(CultureInfo.InvariantCulture);
        var left = output.Split('\n').Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(words => words.Length == 4 && (words[1] == number || words[2] == number) && !words[3].StartsWith('Z')).Select(words => words[0]).ToArray();
        if (left.Length != 0) run("/bin/kill", ["-9", .. left]);
        return left.Length == 0;
    }

    // macOS makes these for every account that runs a program. Some of them nobody may delete, not even root.
    private void RemoveUserFolders(string name, uint id)
    {
        (bool Sure, string[] Paths) Left()
        {
            var (code, output) = run("/usr/bin/find", UserFolders, "-mindepth", "2", "-maxdepth", "2", "-type", "d", "-user", id.ToString(CultureInfo.InvariantCulture));
            return (code == 0, output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Where(path => path.StartsWith(UserFolders + "/", StringComparison.Ordinal) && Path.GetFullPath(path) == path).ToArray());
        }
        foreach (var path in Left().Paths) run("/bin/rm", "-rf", path);
        if (Left() is not (true, { Length: 0 })) Notes.Add($"macOS may keep folders of the removed account {name} ({id}) in {UserFolders}. They can stay.");
    }

    // Only the ledger shows which permits were used. Whether a call is still open is not known here, so a used ledger is always
    // kept. Its files stay as they are, in a folder that only root can enter.
    private void KeepLedger(Guid setup)
    {
        var kept = at.KeptLedger(setup);
        if (Directory.Exists(at.SenderLedger) && Directory.EnumerateFileSystemEntries(at.SenderLedger).Any())
        {
            if (!Directory.Exists(kept)) InstalledFolder.Create(kept, InstalledFolder.Private);
            InstalledFolder.Move(at.SenderLedger, Path.Combine(kept, "ledger"));
        }
        if (Directory.Exists(kept)) Notes.Add($"The record of used permits is kept in {kept}.");
    }

    private SetupRecord? Load()
    {
        if (!InstalledFolder.Exists(at.Record)) return null;
        try
        {
            var record = JsonSerializer.Deserialize<SetupRecord>(PosixPrivateStorage.ReadInstallerFile(at.Record, MaximumRecordBytes, installer), Json);
            if (record is not { Valid: true }) throw new IOException();
            record.Request.Check();
            return record;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or SetupException)
        { throw new SetupException($"{at.Record} cannot be used, so nothing was changed."); }
    }

    private void Save(SetupRecord record, bool first = false)
    {
        Replace(at.Record, JsonSerializer.SerializeToUtf8Bytes(record, Json), first);
    }

    // Whoever reads the file sees the old contents or the new ones, also after a sudden stop.
    private static void Replace(string file, byte[] contents, bool first = false)
    {
        var staged = file + ".new";
        InstalledFolder.Delete(staged); // Only root can write in these folders, and only one command runs.
        InstalledFolder.Write(staged, contents);
        InstalledFolder.Changing?.Invoke();
        File.Move(staged, file, overwrite: !first);
        InstalledFolder.Changing?.Invoke();
        InstalledFolder.Sync(file);
    }

    private int Service(string[] command) => run(Launchctl, command).Code;

    private bool? SwitchedOff(string service)
    {
        var (code, output) = run(Launchctl, "print-disabled", "system");
        return code != 0 ? null : output.Contains($"\"{service}\" => disabled", StringComparison.Ordinal);
    }

    private bool Wait(Func<bool> done)
    {
        for (var began = Stopwatch.GetTimestamp(); !done(); Thread.Sleep(50))
            if (Stopwatch.GetElapsedTime(began) >= patience) return false;
        return true;
    }

    private static bool Free(int port)
    {
        try
        {
            using var probe = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            probe.Start();
            return true;
        }
        catch (SocketException) { return false; }
    }

    private static bool Expected(Exception error) => error is SetupException or IOException or UnauthorizedAccessException or InvalidOperationException;
    private static string Reason(Exception error) => error is SetupException ? error.Message : "A file or folder could not be used.";
}
