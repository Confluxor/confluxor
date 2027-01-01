using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Worker.Management;

namespace Confluxor.Host;

[UnsupportedOSPlatform("windows")]
internal sealed record MacLocalPersonalRoute(string File, Guid Deployment, string Profile, uint OwnerUserId, uint SenderUserId,
    string Provider, string Model, Guid AuthorityEpoch, int Port, string RouteSha256, string EnrolledSettingsSha256, string HandoffTokenSha256, string EnrolledCertificateSha256)
{
    internal const string InstalledFile = "/Library/Confluxor/ChatGPT/settings/route.json";

    private static readonly HashSet<string> Fields =
    [
        "version", "purpose", "installation", "authorityEpoch", "port", "qualifiedSince", "listenerCertificate", "sender",
        "proofKey", "proofKeySha256", "guardSha256", "senderSha256", "tlsHelperSha256", "networkLimitSha256",
        "enrolledReceiverSettingsSha256", "enrolledCertificateSha256", "handoffTokenSha256"
    ];

    // The Worker checks the full route again at startup, including the listener certificate.
    internal static MacLocalPersonalRoute Read(string path, Guid deployment, string profile, uint owner, uint installer = 0)
    {
        try
        {
            var bytes = PosixPrivateStorage.ReadInstallerFile(path, 64 * 1024, installer);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 8 });
            var root = document.RootElement;
            if (!Fields.SetEquals(root.EnumerateObject().Select(field => field.Name)) ||
                root.GetProperty("version").GetInt32() != 1 || root.GetProperty("purpose").GetString() != "confluxor-personal-sender-route-v1")
                throw Refused();

            var sender = root.GetProperty("sender");
            var senderUid = sender.GetProperty("senderUid").GetUInt32();
            var epoch = root.GetProperty("authorityEpoch").GetGuid();
            var port = root.GetProperty("port").GetInt32();
            if (!Matches(root.GetProperty("installation")) || !Matches(sender.GetProperty("personalInstallation")) ||
                sender.GetProperty("workerUid").GetUInt32() != owner || senderUid == 0 || senderUid == owner ||
                epoch == Guid.Empty || port is < 1024 or > 65535)
                throw Refused();

            var route = sender.GetProperty("route");
            var provider = Identifier(route, "id");
            var model = Identifier(route, "model");
            // Keep the compact JSON and field order in sync with SenderFiles.Make.
            var lasting = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, installation = new { deployment, profile }, authorityEpoch = epoch, provider, model,
                recipient = FormattableString.Invariant($"https://localhost:{port}/v1/dedicated-subscription"),
                permitAuthoritySha256 = Digest(sender, "authorizationKeySha256"),
                grantBindingSha256 = Digest(sender, "subscriptionGrantBindingSha256"),
                permitLedgerIdentity = Text(sender, "permitLedgerIdentity"),
                upstream = "https://api.openai.com/v1/responses"
            });
            return new(path, deployment, profile, owner, senderUid, provider, model, epoch, port, Convert.ToHexString(SHA256.HashData(lasting)),
                Digest(root, "enrolledReceiverSettingsSha256"), Digest(root, "handoffTokenSha256"), Digest(root, "enrolledCertificateSha256"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException
            or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw Refused();
        }

        bool Matches(JsonElement installation) => installation.GetProperty("deployment").GetGuid() == deployment &&
            Text(installation, "profile") == profile;
    }

    internal IReadOnlyDictionary<string, string> WorkerSettings => new Dictionary<string, string>
    {
        ["LOCAL_PERSONAL_SENDER_ROUTE_FILE"] = File,
        // The setup writes the sender's settings beside the route. They name the guard's socket folder and account.
        ["LOCAL_PERSONAL_SENDER_SERVICE_FILE"] = Path.Combine(Path.GetDirectoryName(File)!, "service.json"),
        ["LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256"] = EnrolledSettingsSha256
    };

    private static string Text(JsonElement parent, string name) =>
        parent.GetProperty(name).GetString() is { Length: > 0 } text ? text : throw Refused();

    private static string Identifier(JsonElement parent, string name)
    {
        var text = Text(parent, name);
        return text.Length <= 128 && char.IsAsciiLetterOrDigit(text[0]) &&
            text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or ':') ? text : throw Refused();
    }

    private static string Digest(JsonElement parent, string name)
    {
        var text = Text(parent, name);
        return text.Length == 64 && text.All(char.IsAsciiHexDigitUpper) ? text : throw Refused();
    }

    private static LocalSetupException Refused() => new("The installed sender route is unavailable or invalid.");
}
