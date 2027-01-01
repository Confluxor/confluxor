using System.Formats.Asn1;
using System.Globalization;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;

namespace Confluxor.SenderSetup;

// The certificate lists. The guard needs them for the sign-in, and the sender for every call. They end after some days, so macOS
// refreshes them. The refresh never removes a good list.
internal sealed partial class SenderSetup
{
    private const string DownloadsOff = "Certificate list downloads are switched off. To restart them, run sudo sender-setup downloads on";

    internal static void AgreeToDownloads(TextReader input, TextWriter output)
    {
        output.WriteLine("""
            This setup starts regular internet downloads as soon as you install it.
            The certificate lists show whether OpenAI's certificates have been withdrawn.
            This Mac downloads them now, again at the end of setup (finish), at 00:00,
            06:00, 12:00 and 18:00, and when the Mac starts. After a failure it tries again in 30 minutes.

            This Mac makes a short HTTPS connection to auth.openai.com and api.openai.com
            only to read their certificates. It then downloads the signed lists over plain HTTP
            from the addresses in those certificates and checks each signature.
            These downloads send no ChatGPT request, sign-in, prompt or source code.
            Each server sees this Mac's internet address.

            To stop downloads later, run sudo sender-setup downloads off
            ChatGPT will stop working when the lists expire. The rest of Confluxor is unaffected.

            To continue, type yes
            """);
        if (input.ReadLine()?.Trim() != "yes") throw new SetupException("You did not agree, so nothing was changed.");
    }

    internal string Downloads(bool enabled)
    {
        RequireAdministrator();
        using var alone = Alone();
        var record = Load() ?? throw new SetupException("ChatGPT is not set up on this Mac. Run sender-setup install first.");
        if (record.Version != SetupRecord.Current) throw new SetupException("This earlier setup has no regular downloads. Uninstall and set ChatGPT up again.");
        if (record.State is SetupRecord.Installing or SetupRecord.Removing)
            throw new SetupException("The setup is incomplete. Run sender-setup status for the next step.");

        const string service = InstalledServices.Lists;
        var target = InstalledServices.Target(service);
        if (!enabled)
        {
            // Persist the stop first so a restart cannot undo it halfway through.
            if (Service(["disable", target]) != 0)
                throw new SetupException("Downloads may still be on. Repeat sudo sender-setup downloads off");
            if (InstalledServices.IsLoaded(Service, service)) Service(["bootout", target]);
            if (!Wait(() => InstalledServices.IsGone(Service, service)))
                throw new SetupException("The download service may still be running. Repeat sudo sender-setup downloads off");
            if (SwitchedOff(service) != true)
                throw new SetupException("Downloads stopped but may resume after a restart. Repeat sudo sender-setup downloads off");
            return ListsStatus(record, switchedOff: true) +
                "\nOnce a required list expires, ChatGPT sign-in and calls stop working. " +
                "Signing out still deletes the sign-in on this Mac, but OpenAI cannot confirm that the session ended. " +
                "You must then also disconnect Confluxor in ChatGPT's settings. " +
                "If you plan to leave ChatGPT, sign out first with sender-setup sign-out.";
        }

        if (Service(["enable", target]) != 0 || SwitchedOff(service) != false)
            throw new SetupException("macOS did not confirm that downloads are on. Repeat sudo sender-setup downloads on");
        if (InstalledServices.IsLoaded(Service, service)) return "Certificate list downloads are already on.";
        if (!InstalledServices.IsGone(Service, service) || Service(["bootstrap", "system", at.ServiceFile(service)]) != 0 ||
            !InstalledServices.IsLoaded(Service, service))
            throw new SetupException("Downloads are enabled but macOS did not confirm a start. Repeat sudo sender-setup downloads on");
        return "A certificate list download has started.";
    }

    private const int MaximumListBytes = 8 * 1024 * 1024, StillRunning = 3; // What the refresh program answers when another one runs.

    /// <summary>One refresh, with the same limit as macOS's own ones. It can take three minutes.</summary>
    private (int Code, string Output) RefreshLists() =>
        patient("/usr/bin/env", ["-i", "HOME=/var/empty", "DOTNET_EnableDiagnostics=0", .. SetupFiles.ListsCommand(at)]);

    // Without the internet nobody can sign in either. So the setup stays, and macOS tries again.
    private void FetchFirstLists()
    {
        if (RefreshLists() is not (not 0, var output)) return;
        Notes.Add("The certificate lists could not be fetched completely, so the ChatGPT sign-in may not work yet. The Mac tries again every 30 minutes. " +
            "sender-setup status shows whether the lists are there." + Answer(output));
    }

    private void RequireFreshLists()
    {
        var last = (Code: StillRunning, Output: "");
        Wait(() => (last = RefreshLists()).Code != StillRunning); // macOS's own refresh may be running.
        if (last.Code == StillRunning) throw new SetupException("A refresh of the certificate lists is still running. Finish again in a few minutes.");
        if (last.Code != 0) throw new SetupException("The certificate lists could not be fetched completely, so nothing was changed. " +
            "Check the internet connection and finish again." + Answer(last.Output));
    }

    private static string Answer(string output) => output.Trim() is { Length: > 0 } lines ? "\n" + lines : "";

    private void StartLists()
    {
        var file = at.ServiceFile(InstalledServices.Lists);
        InstalledFolder.Write(file, SetupFiles.ListsService(at));
        // It starts at once and then ends, so only macOS's answer counts here.
        if (Service(["bootstrap", "system", file]) != 0 || !InstalledServices.IsLoaded(Service, InstalledServices.Lists))
            throw new SetupException("macOS did not take the regular refresh of the certificate lists.");
    }

    /// <summary>Keeps every refresh out, until <see cref="CloseLists"/>. One that a killed setup has started can still run, or
    /// can still be starting and have no lock yet. So the lock is made here when it is missing.</summary>
    private FileStream? NoRefresh()
    {
        FileStream? held = null;
        if (!Wait(() =>
        {
            if (!Directory.Exists(at.Lists)) return true;
            try
            {
                held = new FileStream(Path.Combine(at.Lists, "refresh.lock"), new FileStreamOptions
                {
                    Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None, UnixCreateMode = InstalledFolder.PrivateFile
                });
            }
            catch (IOException) { return false; }
            return true;
        }))
            throw new SetupException("A refresh of the certificate lists is still running. Run uninstall again in a few minutes.");
        return held;
    }

    /// <summary>Deleting the lock would let a late refresh make a new one. Without the folder it ends by itself.</summary>
    private void CloseLists()
    {
        if (Directory.Exists(at.Lists)) InstalledFolder.Move(at.Lists, at.Lists + ".old");
    }

    private string ListsStatus(SetupRecord record, bool? switchedOff = null)
    {
        if (record.Version == 1) return "This setup is from an earlier version. Its fixed certificate list is not renewed. Uninstall, and set ChatGPT up again.";
        int good = 0, ended = 0, damaged = 0;
        var first = DateTimeOffset.MaxValue;
        var now = DateTimeOffset.UtcNow;
        foreach (var file in Directory.Exists(at.Lists) ? Directory.EnumerateFileSystemEntries(at.Lists, "*.crl") : [])
        {
            try
            {
                var end = End(PosixPrivateStorage.ReadInstallerFile(file, MaximumListBytes, installer));
                if (end <= now) { ended++; continue; }
                good++;
                if (end < first) first = end;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or AsnContentException) { damaged++; }
        }
        var others = (ended == 0 ? "" : $" {ended} ended.") + (damaged == 0 ? "" : $" {damaged} cannot be read.");
        var status = good == 0 ? $"There are no certificate lists that are good now, so the ChatGPT sign-in and calls do not work.{others}"
            : FormattableString.Invariant($"Certificate lists: {good} good, the first of them until {first.UtcDateTime:yyyy-MM-dd HH:mm} UTC.{others}");
        if ((switchedOff ?? SwitchedOff(InstalledServices.Lists)) == true) return status + " " + DownloadsOff;
        return good == 0 ? status + " The Mac tries to fetch them every 30 minutes." : status;
    }

    // Only for the status. The guard and the sender check the signature and everything else themselves.
    private static DateTimeOffset End(byte[] list)
    {
        var signed = new AsnReader(list, AsnEncodingRules.DER).ReadSequence().ReadSequence();
        signed.ReadInteger(); // Version
        signed.ReadSequence(); // Signature algorithm
        signed.ReadSequence(); // Issuer
        DateTimeOffset Time() => signed.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) ? signed.ReadUtcTime() : signed.ReadGeneralizedTime();
        Time();
        return Time();
    }
}
