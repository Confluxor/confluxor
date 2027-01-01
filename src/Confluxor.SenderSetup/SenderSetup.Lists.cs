using System.Formats.Asn1;
using System.Globalization;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;

namespace Confluxor.SenderSetup;

// The certificate lists. The guard needs them for the sign-in, and the sender for every call. They end after some days, so macOS
// refreshes them. The refresh never removes a good list.
internal sealed partial class SenderSetup
{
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

    private string ListsStatus(SetupRecord record)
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
        return good == 0 ? $"There are no certificate lists that are good now, so the ChatGPT sign-in and calls do not work.{others} The Mac tries to fetch them every 30 minutes."
            : FormattableString.Invariant($"Certificate lists: {good} good, the first of them until {first.UtcDateTime:yyyy-MM-dd HH:mm} UTC.{others}");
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
