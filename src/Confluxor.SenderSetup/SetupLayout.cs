using Confluxor.CredentialGuard;

namespace Confluxor.SenderSetup;

/// <summary>
/// Every name and place that the setup uses. Nothing else on the Mac is changed. Only root can change /Library, unlike
/// /Applications, where every administrator account may replace a program. The offline checks use another base folder.
/// </summary>
internal sealed record SetupLayout(string Library = "/Library")
{
    internal const string GuardAccount = "_confluxorguard", SenderAccount = "_confluxorsender";
    internal const string GuardProgramName = "Confluxor.CredentialGuard", SenderProgramName = "Confluxor.Worker",
        TlsHelperName = "Confluxor.SubscriptionIngress";
    internal const int FirstId = 450, LastId = 499; // macOS keeps these for service accounts.

    /// <summary>Services that this setup owns. A later one, such as the certificate lists, is added here.</summary>
    internal static readonly string[] Services = [InstalledServices.Sender, InstalledServices.Guard];

    internal string Base => Path.Combine(Library, "Confluxor");
    /// <summary>What the Mac package put there. The setup copies it, so that updating the app changes nothing here.</summary>
    internal string Package => Path.Combine(Base, "package");
    internal string Root => Path.Combine(Base, "ChatGPT");
    /// <summary>Written first and removed last, so that an interrupted setup can always be undone.</summary>
    internal string Record => Path.Combine(Base, "chatgpt-setup.json");
    /// <summary>Shared with the emergency stop. It is never deleted, because a second program could then get a lock of its own.</summary>
    internal string Lock => Path.Combine(Base, "chatgpt.lock");
    internal string StagedRecord => Record + ".new";
    internal string ServiceFile(string service) => Path.Combine(Library, "LaunchDaemons", service + ".plist");
    internal string KeptLedger(Guid setup) => Path.Combine(Base, $"kept-ledger-{setup:D}");

    internal string Programs => Path.Combine(Root, "programs");
    internal string GuardPrograms => Path.Combine(Programs, "guard");
    internal string SenderPrograms => Path.Combine(Programs, "sender");
    internal string GuardProgram => Path.Combine(GuardPrograms, GuardProgramName);
    internal string SenderProgram => Path.Combine(SenderPrograms, SenderProgramName);
    internal string TlsHelper => Path.Combine(SenderPrograms, TlsHelperName);

    internal string Settings => Path.Combine(Root, "settings");
    internal string GuardSettings => Path.Combine(Settings, "guard.json");
    internal string SenderSettings => Path.Combine(Settings, "service.json");
    internal string NetworkLimit => Path.Combine(Settings, "sender.sb");
    /// <summary>Reserved for the certificate lists. Only root can change it.</summary>
    internal string Lists => Path.Combine(Root, "lists");

    internal string GuardHome => Path.Combine(Root, "guard");
    internal string GuardSignIn => Path.Combine(GuardHome, "sign-in");
    internal string GuardKey => Path.Combine(GuardHome, "proof-key");
    internal string GuardTemporary => Path.Combine(GuardHome, "tmp");
    /// <summary>macOS opens this file for the guard, perhaps as root. The guard may write it, but not put a link in its place.</summary>
    internal string GuardLog => Path.Combine(Logs, "guard.log");
    internal string Logs => Path.Combine(Root, "logs");
    internal string GuardSocketFolder => Path.Combine(Root, "guard-exit");
    internal string GuardSocket => Path.Combine(GuardSocketFolder, "guard.sock");

    internal string SenderHome => Path.Combine(Root, "sender");
    /// <summary>Not in the sender's own folder, because the sender refuses that. Root owns the folder above.</summary>
    internal string SenderLedger => Path.Combine(Root, "sender-ledger");
    internal string SenderSocketFolder => Path.Combine(SenderHome, "socket");
    internal string SenderTemporary => Path.Combine(SenderHome, "tmp");
}
