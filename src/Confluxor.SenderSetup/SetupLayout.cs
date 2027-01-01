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
        TlsHelperName = "Confluxor.SubscriptionIngress", OwnerHelperName = "local-identity-signer",
        ListsFolderName = "certificate-lists", ListsProgramName = "confluxor-certificate-lists";
    internal const int FirstId = 450, LastId = 499; // macOS keeps these for service accounts.

    /// <summary>Services that this setup owns.</summary>
    internal static readonly string[] Services = [InstalledServices.Sender, InstalledServices.Guard, InstalledServices.Lists];

    internal string Base => Path.Combine(Library, "Confluxor");
    /// <summary>What the Mac package put there. The setup copies it, so that updating the app changes nothing here.</summary>
    internal string Package => Path.Combine(Base, "package");
    /// <summary>The native HTTPS library and OpenAI's root certificate.</summary>
    internal string PackagedTransport => Path.Combine(Package, "transport");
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
    internal string OwnerHelper => Path.Combine(SenderPrograms, OwnerHelperName);

    internal string Settings => Path.Combine(Root, "settings");
    internal string GuardSettings => Path.Combine(Settings, "guard.json");
    internal string SenderSettings => Path.Combine(Settings, "service.json");
    internal string NetworkLimit => Path.Combine(Settings, "sender.sb");
    /// <summary>The sender's public description. The Worker reads it too, because it cannot read the sender's own folder.</summary>
    internal string Route => Path.Combine(Settings, "route.json");
    /// <summary>The certificate lists. Only root can change them, and everyone may read them.</summary>
    internal string Lists => Path.Combine(Root, "lists");
    internal string ListsPrograms => Path.Combine(Programs, ListsFolderName);
    internal string ListsProgram => Path.Combine(ListsPrograms, ListsProgramName);
    /// <summary>macOS's rules for the program that refreshes the lists.</summary>
    internal string ListsLimit => Path.Combine(Settings, "lists.sb");
    internal string ListsLog => Path.Combine(Logs, "lists.log");

    internal string GuardHome => Path.Combine(Root, "guard");
    internal string GuardSignIn => Path.Combine(GuardHome, "sign-in");
    internal string GuardKey => Path.Combine(GuardHome, "proof-key");
    internal string GuardTemporary => Path.Combine(GuardHome, "tmp");
    /// <summary>macOS opens this file for the guard, perhaps as root. The guard may write it, but not put a link in its place.</summary>
    internal string GuardLog => Path.Combine(Logs, "guard.log");
    internal string SenderLog => Path.Combine(Logs, "sender.log");
    internal string Logs => Path.Combine(Root, "logs");
    internal string GuardSocketFolder => Path.Combine(Root, "guard-exit");
    internal string GuardSocket => Path.Combine(GuardSocketFolder, "guard.sock");

    /// <summary>Only root can change the entries. The owner can read both private files.</summary>
    internal string Handover => Path.Combine(Root, "handover");
    internal string HandoffToken => Path.Combine(Handover, "handoff-token");
    internal string DatabaseVerifier => Path.Combine(Handover, "database-verifier");

    internal string SenderHome => Path.Combine(Root, "sender");
    /// <summary>Only root can enter it. The sender's files are made and given away here, because the sender can put a link in the
    /// place of any entry of its own folder. It exists only during <c>finish</c>.</summary>
    internal string StagedSender => Path.Combine(Root, "sender.new");
    /// <summary>Not in the sender's own folder, because the sender refuses that. Root owns the folder above.</summary>
    internal string SenderLedger => Path.Combine(Root, "sender-ledger");
    /// <summary>The emergency stop leaves this mark. The setup never removes it, except with everything else.</summary>
    internal string Withdrawn => Path.Combine(SenderHome, "withdrawn");
    internal string SenderSocketFolder => Path.Combine(SenderHome, "socket");
    internal string SenderSocket => Path.Combine(SenderSocketFolder, "receiver.sock");
    internal string SenderTemporary => Path.Combine(SenderHome, "tmp");
}
