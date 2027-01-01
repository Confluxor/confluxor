using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

namespace Confluxor.SenderSetup;

// The second half of the setup, after the owner has signed in and confirmed. Until the last step nothing can call ChatGPT.
internal sealed partial class SenderSetup
{
    private const int MaximumAuthorityBytes = 16 * 1024, MaximumProofKeyBytes = 4096, MaximumTransportBytes = 64 * 1024 * 1024;
    private const string NoProof = "The guard gave no proof. Run sender-setup sign-in and then sender-setup confirm, without sudo, and finish again.";
    private readonly string? self = self;

    /// <summary>Checks the guard's proof, gives the sender its files, and starts it last. When a step fails, everything is as
    /// it was before, with the running guard and the sign-in.</summary>
    /// <param name="databaseAuthority">The file with the certificate that signs the database's own one.</param>
    internal void Finish(string databaseAuthority)
    {
        RequireAdministrator();
        var database = ReadDatabaseAuthority(databaseAuthority);
        using var alone = Alone();
        var record = Load() ?? throw new SetupException("ChatGPT is not set up on this Mac.");
        if (record.State == SetupRecord.Ready) throw new SetupException("The setup is already finished.");
        if (record.State is not (SetupRecord.GuardReady or SetupRecord.Finishing)) throw new SetupException("The setup did not finish. Run uninstall, then install again.");
        if (record.Version != SetupRecord.Current) throw new SetupException("This setup was made by an earlier version, whose certificate list is not renewed. Uninstall, and set ChatGPT up again.");
        RequireNotStopped();
        CheckPackage();
        var (library, root) = ReadTransport();
        CheckNetworkLimit(record);
        RequireFreshLists();
        RequireNotStopped(); // The refresh can take minutes, and the emergency stop does not wait for this command.
        if (record.State == SetupRecord.Finishing) record = PutBack(record); // An earlier try can have stopped anywhere.
        if (!Free(record.Request.SenderPort)) throw new SetupException($"Port {record.Request.SenderPort} is in use.");
        TryNetworkLimit(record);

        var measured = Measure();
        var key = ReadProofKey();
        var account = CheckProof(record, key, measured, SetupFiles.NoRoute, account: null);
        var files = SenderFiles.Make(new(at, record.Request, record.SenderUserId, account, Ledger(), key, measured.Guard, measured.Sender,
            measured.TlsHelper, measured.NetworkLimit, database, library, root, DateTimeOffset.UtcNow));

        record = record with { State = SetupRecord.Finishing };
        try
        {
            Save(record);
            LayOutSender(record, files);
            // From here on the guard signs only for this route.
            RestartGuard(record, files.RouteSha256);
            CheckProof(record, key, measured, files.RouteSha256, account);
            string[] arguments = [at.SenderSettings, at.Route, files.SettingsSha256, "--transport-sha256", files.TransportSha256];
            if (AsSender(record, ["-f", at.NetworkLimit, at.SenderProgram, "provider-check-guarded-subscription", .. arguments]) != 0)
                throw new SetupException("The sender refused its own files.");
            StartSender(record, arguments);
            Save(record with { State = SetupRecord.Ready });
        }
        catch (Exception error) when (Expected(error))
        {
            try { PutBack(record); }
            catch (Exception second) when (Expected(second))
            {
                throw new SetupException($"{Reason(error)} Putting the setup back also stopped. {Reason(second)} Run finish again, or uninstall.");
            }
            throw new SetupException($"{Reason(error)} The sender was not set up. The guard and the sign-in are as before.");
        }
    }

    /// <summary>The accounts that the owner's commands need: the owner's and the guard's.</summary>
    internal (uint Owner, uint Guard) Accounts() => Load() is not { } record ? throw new SetupException("ChatGPT is not set up on this Mac.") :
        record.State is SetupRecord.Installing or SetupRecord.Removing ? throw new SetupException("The setup is not complete. Run sender-setup status.") :
        (record.Request.OwnerUserId, record.GuardUserId);

    /// <summary>Back to the running guard without a sender. The sign-in, the ledger and a mark of the emergency stop stay.</summary>
    private SetupRecord PutBack(SetupRecord record)
    {
        Stop(InstalledServices.Sender);
        InstalledFolder.Delete(at.ServiceFile(InstalledServices.Sender));
        InstalledFolder.DeleteFolder(at.StagedSender);
        // With the sender's own rights, because a link in its folder could lead root to other files.
        if (run("/usr/bin/sudo", ["-n", "-u", FormattableString.Invariant($"#{record.SenderUserId}"), "/bin/rm", "-rf",
            .. SenderFiles.Names.Append(SenderFiles.TransportFolder).Select(name => Path.Combine(at.SenderHome, name)), at.SenderSocket]).Code != 0)
            throw new SetupException("The sender's old files could not be removed.");
        InstalledFolder.Delete(at.SenderLog);
        InstalledFolder.DeleteFolder(at.Handover);
        InstalledFolder.Delete(at.Route);
        // Always, because nobody knows which settings the running guard has read.
        RestartGuard(record, SetupFiles.NoRoute);
        record = record with { State = SetupRecord.GuardReady };
        Save(record);
        return record;
    }

    private byte[] ReadDatabaseAuthority(string path)
    {
        try
        {
            if (SenderFiles.DatabaseAuthority(UntrustedFile.Read(path, MaximumAuthorityBytes), DateTimeOffset.UtcNow) is { } certificate) return certificate;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        throw new SetupException("The file with the database's certificate is missing, is not valid now, or holds no certificate that can sign another one.");
    }

    // An administrator or the emergency stop did this on purpose, so the setup never lifts it.
    private void RequireNotStopped()
    {
        if (InstalledFolder.Exists(at.Withdrawn))
            throw new SetupException("An emergency stop has withdrawn the sender. Uninstall, and set ChatGPT up again when the reason is gone.");
        var downloadsOff = SwitchedOff(InstalledServices.Lists);
        if (downloadsOff == true) throw new SetupException(DownloadsOff);
        foreach (var service in SetupLayout.Services)
            if ((service == InstalledServices.Lists ? downloadsOff : SwitchedOff(service)) != false) throw new SetupException($"The service {service} is switched off on this Mac, or macOS did not answer. " +
                $"If the stop is over, run: sudo launchctl enable {InstalledServices.Target(service)}");
    }

    private (byte[] Library, byte[] Root) ReadTransport()
    {
        try
        {
            byte[] Read(string name) => PosixPrivateStorage.ReadInstallerFile(Path.Combine(at.PackagedTransport, name), MaximumTransportBytes, installer);
            return (Read(SenderFiles.LibraryName), Read(SenderFiles.RootName));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new SetupException("The installed Confluxor package has no HTTPS library or no root certificate, so the sender cannot be set up yet."); }
    }

    private void CheckNetworkLimit(SetupRecord record)
    {
        try
        {
            if (PosixPrivateStorage.ReadInstallerFile(at.NetworkLimit, MaximumAuthorityBytes, installer).AsSpan()
                .SequenceEqual(SetupFiles.NetworkLimit(at, record.Request))) return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        throw new SetupException("The sender's network limit is missing or was changed. Uninstall, and set ChatGPT up again.");
    }

    // The same rules, and in addition only the right to start this program, which then tries what they must stop.
    private void TryNetworkLimit(SetupRecord record)
    {
        var program = self ?? throw new InvalidOperationException();
        if (program.AsSpan().ContainsAny('"', '\\')) throw new SetupException("The setup program is in a folder with an unusual name.");
        var rules = File.ReadAllText(at.NetworkLimit) + $"(allow process-exec (literal \"{program}\"))\n";
        if (AsSender(record, "-p", rules, program, "try-limit", at.GuardSocket, record.Request.SenderPort.ToString(CultureInfo.InvariantCulture),
            record.Request.DatabasePort.ToString(CultureInfo.InvariantCulture)) != 0)
            throw new SetupException("The sender's network limit does not hold on this Mac, so the sender was not set up.");
    }

    // Like its service later: the sender's account, a closed environment and macOS's network limit.
    private int AsSender(SetupRecord record, params string[] limited) => run("/usr/bin/sudo", ["-n", "-u", FormattableString.Invariant($"#{record.SenderUserId}"),
        "/usr/bin/env", "-i", "HOME=/var/empty", $"TMPDIR={at.SenderTemporary}/", "DOTNET_EnableDiagnostics=0", "/usr/bin/sandbox-exec", .. limited]).Code;

    private sealed record Measured(string Guard, string Sender, string TlsHelper, string NetworkLimit);

    // Measured here and by the guard, so neither has to believe the other.
    private Measured Measure() => new(GuardInstalledFiles.Folder(at.GuardPrograms), GuardInstalledFiles.Folder(at.SenderPrograms),
        GuardInstalledFiles.File(at.TlsHelper), GuardInstalledFiles.File(at.NetworkLimit));

    private byte[] ReadProofKey()
    {
        try { return UntrustedFile.Read(at.GuardHome, Path.GetFileName(at.GuardKey), "proof-key.pub", MaximumProofKeyBytes); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new SetupException("The guard's public key is missing or is not a normal file. Uninstall, and set ChatGPT up again."); }
    }

    // The folder belongs to the sender, so only its number is asked for.
    private string Ledger() => run("/usr/bin/stat", "-f", "%i", at.SenderLedger) is (0, var output) && ulong.TryParse(output.Trim(), NumberStyles.None,
        CultureInfo.InvariantCulture, out var number) ? number.ToString(CultureInfo.InvariantCulture) : throw new SetupException("macOS did not answer about a folder.");

    /// <summary>Gets a fresh proof as the owner, because the guard answers nobody else, and checks all of it. Returns the
    /// ChatGPT account that it names.</summary>
    private string CheckProof(SetupRecord record, byte[] key, Measured measured, string route, string? account)
    {
        if (run("/usr/bin/sudo", "-n", "-u", FormattableString.Invariant($"#{record.Request.OwnerUserId}"), self ?? throw new InvalidOperationException(), "proof")
            is not (0, var output)) throw new SetupException(NoProof);
        var refusal = SenderProof.Refusal.Malformed;
        try
        {
            var envelope = Convert.FromBase64String(output.Trim());
            // The first proof tells which account signed in. It counts only when everything else is right.
            account ??= AccountOf(envelope);
            var trust = new SenderProofTrust(key, SenderFiles.Hash(key), new(record.Request.Deployment, record.Request.Profile, route, account, record.Request.Model,
                SetupFiles.Destination, measured.Guard, measured.Sender, measured.TlsHelper, measured.NetworkLimit));
            refusal = new SenderProofVerifier(trust, TimeProvider.System).Verify(envelope);
        }
        catch (Exception error) when (error is FormatException or JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException) { }
        return refusal == SenderProof.Refusal.None ? account! :
            throw new SetupException($"The guard's proof does not fit this installation ({refusal}).");
    }

    private static string AccountOf(byte[] envelope)
    {
        using var signed = JsonDocument.Parse(envelope);
        using var payload = JsonDocument.Parse(signed.RootElement.GetProperty("payload").GetBytesFromBase64());
        return payload.RootElement.GetProperty("binding").GetProperty("accountSha256").GetString() ?? throw new FormatException();
    }

    private void LayOutSender(SetupRecord record, SenderFiles files)
    {
        InstalledFolder.Create(at.StagedSender, InstalledFolder.Private);
        var transport = Path.Combine(at.StagedSender, SenderFiles.TransportFolder);
        InstalledFolder.Create(transport, InstalledFolder.Private);
        foreach (var (name, contents) in files.Private)
        {
            var file = Path.Combine(at.StagedSender, name);
            InstalledFolder.Write(file, contents, InstalledFolder.PrivateFile);
            GiveTo(record.SenderUserId, file);
        }
        GiveTo(record.SenderUserId, transport);
        // Moving an entry never follows a link in its new place.
        foreach (var entry in new DirectoryInfo(at.StagedSender).GetFileSystemInfos()) InstalledFolder.Move(entry.FullName, Path.Combine(at.SenderHome, entry.Name));
        InstalledFolder.DeleteFolder(at.StagedSender);
        InstalledFolder.Write(at.SenderLog, default, InstalledFolder.PrivateFile);
        GiveTo(record.SenderUserId, at.SenderLog);
        InstalledFolder.Create(at.Handover, InstalledFolder.Open);
        InstalledFolder.Write(at.HandoffToken, files.HandoffToken, InstalledFolder.PrivateFile);
        GiveTo(record.Request.OwnerUserId, at.HandoffToken);
        InstalledFolder.Write(at.DatabaseVerifier, files.DatabaseVerifier, InstalledFolder.PrivateFile);
        GiveTo(record.Request.OwnerUserId, at.DatabaseVerifier);
        InstalledFolder.Write(at.Route, files.Route);
    }

    private void RestartGuard(SetupRecord record, string route)
    {
        Stop(InstalledServices.Guard);
        Replace(at.GuardSettings, SetupFiles.GuardSettings(at, record.Request, record.SenderUserId, record.GuardUserId, route));
        InstalledFolder.Delete(at.GuardSocket); // An old one would look like a guard that has started.
        RunGuard();
    }

    private void Stop(string service)
    {
        if (!InstalledServices.IsGone(Service, service)) Service(["bootout", InstalledServices.Target(service)]);
        if (!Wait(() => InstalledServices.IsGone(Service, service))) throw new SetupException($"The service {service} does not stop.");
    }

    private void StartSender(SetupRecord record, string[] arguments)
    {
        var file = at.ServiceFile(InstalledServices.Sender);
        InstalledFolder.Write(file, SetupFiles.Service(InstalledServices.Sender, SetupLayout.SenderAccount, at.SenderHome, at.SenderTemporary, at.SenderLog,
            ["/usr/bin/sandbox-exec", "-f", at.NetworkLimit, at.SenderProgram, "provider-serve-guarded-subscription", .. arguments]));
        if (Service(["bootstrap", "system", file]) != 0) throw new SetupException("macOS did not start the sender.");
        // The TLS helper opens the port when the sender is ready.
        if (!Wait(() => Answers(record.Request.SenderPort)) || !InstalledServices.IsLoaded(Service, InstalledServices.Sender))
            throw new SetupException("The sender did not start.");
    }

    private static bool Answers(int port)
    {
        try
        {
            using var connection = new TcpClient();
            connection.Connect(IPAddress.Loopback, port);
            return true;
        }
        catch (SocketException) { return false; }
    }
}
