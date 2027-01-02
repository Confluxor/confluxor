using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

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
        ;; OPEN 5: an address that .NET needs for TLS to the database. It opens a UDP connection to 127.0.0.1:42 and sends nothing over it.
        (allow network-outbound (remote udp "localhost:42"))

        ;; Only the sender and its TLS helper may be started.
        (allow process-exec (literal "{at.SenderProgram}") (literal "{at.TlsHelper}"))

        ;; System services that .NET and the TLS helper need for certificates and keys.
        ;; Known gap: trustd may fetch certificate data from the internet for a caller.
        (allow mach-lookup (global-name "com.apple.trustd") (global-name "com.apple.trustd.agent") (global-name "com.apple.SecurityServer"))

        """));

    /// <summary>A macOS service that runs a program under one hidden account, without .NET diagnostics.</summary>
    internal static byte[] Service(string service, string account, string home, string temporary, string log, params string[] program)
    {
        static XElement Text(string value) => new("string", value);
        static XElement[] Entry(string key, XElement value) => [new("key", key), value];
        var plist = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict",
                Entry("Label", Text(service)), Entry("UserName", Text(account)), Entry("GroupName", Text(account)), Entry("InitGroups", new("true")),
                Entry("RunAtLoad", new("true")), Entry("KeepAlive", new("dict", Entry("SuccessfulExit", new("false")))),
                Entry("Umask", new("integer", 63.ToString(CultureInfo.InvariantCulture))), // 077
                Entry("WorkingDirectory", Text(home)),
                Entry("EnvironmentVariables", new("dict", Entry("DOTNET_EnableDiagnostics", Text("0")), Entry("HOME", Text("/var/empty")),
                    Entry("TMPDIR", Text(temporary + "/")))),
                Entry("StandardErrorPath", Text(log)),
                Entry("ProgramArguments", new("array", program.Select(Text))))));
        using var bytes = new MemoryStream();
        using (var writer = new StreamWriter(bytes, new UTF8Encoding(false), leaveOpen: true)) plist.Save(writer);
        return bytes.ToArray();
    }
}
