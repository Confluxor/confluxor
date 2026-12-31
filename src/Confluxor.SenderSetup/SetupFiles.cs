using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Confluxor.CredentialGuard;

namespace Confluxor.SenderSetup;

/// <summary>The contents of the settings and service files. None of them holds a secret.</summary>
internal static class SetupFiles
{
    /// <summary>No real route has this hash, so the guard can sign in and sign a proof, but no call can use that proof.</summary>
    internal static readonly string NoRoute = new('0', 64);
    internal const string Destination = "https://api.openai.com/v1/responses";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    internal static byte[] GuardSettings(SetupLayout at, SetupRequest request, uint sender, uint guard, string route) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        Version = 1, request.OwnerUserId, SenderUserId = sender, GuardUserId = guard,
        SocketDirectory = at.GuardSocketFolder, SignInDirectory = at.GuardSignIn, request.OwnerApprovalKey, ProofKeyDirectory = at.GuardKey,
        RevocationListDirectory = at.Lists,
        Proof = new
        {
            request.Deployment, request.Profile, request.Provider, request.Model, RouteSha256 = route, Destination,
            SenderDirectory = at.SenderPrograms, TlsHelperFile = at.TlsHelper, NetworkLimitFile = at.NetworkLimit
        }
    }, Json);

    internal static byte[] SenderSettings(SetupLayout at, SetupRequest request, uint sender, uint guard) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        Version = 1, Purpose = "confluxor-personal-sender-service-v1", request.Deployment, request.Profile, request.OwnerUserId,
        SenderUserId = sender, GuardUserId = guard, SenderDirectory = at.SenderHome, GuardSocketDirectory = at.GuardSocketFolder
    }, Json);

    /// <summary>macOS's rules for the sender's network. The experiment for issue #55 proved this form on macOS 27.</summary>
    internal static byte[] NetworkLimit(SetupLayout at, SetupRequest request) => Encoding.UTF8.GetBytes(FormattableString.Invariant($"""
        (version 1)
        ;; The personal ChatGPT sender. Its whole network is closed, except for the lines marked OPEN.
        (allow default)
        (deny network*)
        (deny process-exec*)
        (deny job-creation)
        (deny mach-lookup)
        (deny appleevent-send)

        ;; OPEN 1: out through the guard's private socket only
        (allow network-outbound (remote unix-socket (path-literal "{at.GuardSocket}")))
        ;; OPEN 2: the database port on this Mac
        (allow network-outbound (remote tcp "localhost:{request.DatabasePort}"))
        ;; OPEN 3: the sender's own socket, which it shares with its TLS helper
        (allow network-bind network-inbound (local unix-socket (path-literal "{at.SenderSocketFolder}/receiver.sock")))
        (allow network-outbound (remote unix-socket (path-literal "{at.SenderSocketFolder}/receiver.sock")))
        ;; OPEN 4: the TLS helper's one listening port
        (allow network-bind network-inbound (local tcp "localhost:{request.SenderPort}"))

        ;; Only the sender and its TLS helper may be started.
        (allow process-exec (literal "{at.SenderProgram}") (literal "{at.TlsHelper}"))

        ;; System services that .NET and the TLS helper need for certificates and keys.
        ;; Known gap: trustd may fetch certificate data from the internet for a caller.
        (allow mach-lookup (global-name "com.apple.trustd") (global-name "com.apple.trustd.agent") (global-name "com.apple.SecurityServer"))

        """));

    /// <summary>macOS's rules for the refresh of the certificate lists. It runs as root, because the sender accepts only root's
    /// lists, and it reads answers from the internet. So everything is closed that it does not need. .NET must be in the
    /// program's own folder.</summary>
    internal static byte[] ListsLimit(SetupLayout at) => Encoding.UTF8.GetBytes($"""
        (version 1)
        ;; The refresh of the certificate lists. Everything is closed, except for the lines below.
        (deny default)

        ;; The lists: only ordinary files, so no link, no folder, and not the folder itself
        (allow file-read-data file-write-create file-write-data file-write-unlink file-write-mode
            (require-all (subpath "{at.Lists}") (vnode-type REGULAR-FILE)))
        ;; The first line does not close these: the Mac's start settings, and other programs' data
        (deny nvram* process-info*)
        (allow process-info* (target self))
        ;; Its own program, with .NET
        (allow file-read-data file-map-executable (subpath "{at.ListsPrograms}"))
        (allow process-exec (literal "{at.ListsProgram}"))
        ;; macOS's own system files, which everyone may read
        (allow file-read-data file-map-executable (subpath "/System/Library") (subpath "/usr/lib"))
        (allow file-read-data (literal "/") (subpath "/usr/share/icu") (literal "/dev/random") (literal "/dev/urandom"))
        ;; Names, sizes and modes of files, and facts about the Mac, but no contents
        (allow file-read-metadata sysctl-read)

        ;; HTTPS for OpenAI's certificates and plain HTTP for the signed lists, but no program on this Mac
        (allow network-outbound (remote tcp "*:443") (remote tcp "*:80"))
        (deny network-outbound (remote ip "localhost:*"))
        ;; macOS's name lookup
        (allow network-outbound (remote unix-socket (path-literal "/private/var/run/mDNSResponder")))
        ;; System services that .NET needs to check certificates
        (allow mach-lookup (global-name "com.apple.trustd") (global-name "com.apple.trustd.agent") (global-name "com.apple.SecurityServer"))

        """);

    /// <summary>The refresh of the lists, as root. macOS runs a missed time by the clock when the Mac wakes, but not a missed
    /// interval. After a failure it tries again, 30 minutes after the last start.</summary>
    internal static byte[] ListsService(SetupLayout at)
    {
        static XElement Number(int value) => new("integer", value.ToString(CultureInfo.InvariantCulture));
        return Plist([.. Entry("Label", Text(InstalledServices.Lists)), .. Entry("RunAtLoad", new("true")),
            .. Entry("StartCalendarInterval", new("array", new[] { 0, 6, 12, 18 }.Select(hour => new XElement("dict", Entry("Hour", Number(hour)), Entry("Minute", Number(0)))))),
            .. Entry("KeepAlive", new("dict", Entry("SuccessfulExit", new("false")))), .. Entry("ThrottleInterval", Number(1800)), .. Entry("Umask", Number(63)), // 077
            .. Entry("EnvironmentVariables", new("dict", Entry("DOTNET_EnableDiagnostics", Text("0")), Entry("HOME", Text("/var/empty")))),
            .. Entry("StandardOutPath", Text(at.ListsLog)), .. Entry("StandardErrorPath", Text(at.ListsLog)),
            .. Entry("ProgramArguments", new("array", ListsCommand(at).Select(Text)))]);
    }

    /// <summary>The refresh inside its limit. The setup's own refresh and macOS's service run the same.</summary>
    internal static string[] ListsCommand(SetupLayout at) => ["/usr/bin/sandbox-exec", "-f", at.ListsLimit, at.ListsProgram, at.Lists];

    /// <summary>A macOS service that runs a program under one hidden account, without .NET diagnostics.</summary>
    internal static byte[] Service(string service, string account, string home, string temporary, string log, params string[] program) => Plist(
        [.. Entry("Label", Text(service)), .. Entry("UserName", Text(account)), .. Entry("GroupName", Text(account)), .. Entry("InitGroups", new("true")),
        .. Entry("RunAtLoad", new("true")), .. Entry("KeepAlive", new("dict", Entry("SuccessfulExit", new("false")))),
        .. Entry("Umask", new("integer", 63.ToString(CultureInfo.InvariantCulture))), // 077
        .. Entry("WorkingDirectory", Text(home)),
        .. Entry("EnvironmentVariables", new("dict", Entry("DOTNET_EnableDiagnostics", Text("0")), Entry("HOME", Text("/var/empty")),
            Entry("TMPDIR", Text(temporary + "/")))),
        .. Entry("StandardErrorPath", Text(log)),
        .. Entry("ProgramArguments", new("array", program.Select(Text)))]);

    private static XElement Text(string value) => new("string", value);
    private static XElement[] Entry(string key, XElement value) => [new("key", key), value];

    private static byte[] Plist(XElement[] entries)
    {
        var plist = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict", entries)));
        using var bytes = new MemoryStream();
        using (var writer = new StreamWriter(bytes, new UTF8Encoding(false), leaveOpen: true)) plist.Save(writer);
        return bytes.ToArray();
    }
}
