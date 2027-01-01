using System.Globalization;
using System.Security.Cryptography;

namespace Confluxor.SenderSetup;

/// <summary>A problem that the administrator can read. Nothing in it is secret.</summary>
internal sealed class SetupException(string message) : Exception(message);

/// <summary>What the administrator asks for. Every value is checked before anything on this Mac changes.</summary>
internal sealed record SetupRequest(uint OwnerUserId, Guid Deployment, string Profile, string Provider, string Model,
    string OwnerApprovalKey, int SenderPort, int DatabasePort)
{
    internal const string Usage = "sudo sender-setup install --deployment GUID --profile NAME --provider ID --model NAME " +
        "--approval-key KEY --sender-port PORT --database-port PORT";
    private const uint FirstPersonalAccount = 501;

    internal static SetupRequest Parse(ReadOnlySpan<string> arguments, uint owner)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < arguments.Length; index += 2)
            if (index + 1 == arguments.Length || !values.TryAdd(arguments[index], arguments[index + 1])) throw Wrong();
        string Take(string name) => values.Remove(name, out var value) ? value : throw Wrong();
        int Port(string name) => int.TryParse(Take(name), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : throw Wrong();

        if (!Guid.TryParseExact(Take("--deployment"), "D", out var deployment)) throw Wrong();
        var request = new SetupRequest(owner, deployment, Take("--profile"), Take("--provider"), Take("--model"),
            Take("--approval-key"), Port("--sender-port"), Port("--database-port"));
        if (values.Count != 0) throw Wrong();
        request.Check();
        // Apply the Worker's rule only to new installs so older records can still be removed.
        if (!WorkerName(request.Provider) || !WorkerName(request.Model)) throw new SetupException("The provider or the model is not valid.");
        return request;
    }

    internal void Check()
    {
        if (OwnerUserId is < FirstPersonalAccount or > int.MaxValue)
            throw new SetupException("Run this with sudo from the personal account that uses Confluxor.");
        if (Deployment == Guid.Empty) throw new SetupException("The installation ID is missing.");
        if (!ValidProfile(Profile)) throw new SetupException("The profile's name is not valid.");
        if (!Name(Provider) || !Name(Model)) throw new SetupException("The provider or the model is not valid.");
        if (!ValidKey(OwnerApprovalKey)) throw new SetupException("The owner's approval key is not valid.");
        if (!ValidPort(SenderPort) || !ValidPort(DatabasePort) || SenderPort == DatabasePort)
            throw new SetupException("The two ports must be different and between 1024 and 65535.");
    }

    private static bool WorkerName(string name) => char.IsAsciiLetterOrDigit(name[0]) && !name.Contains('/');

    private static SetupException Wrong() => new("Usage: " + Usage);
    private static bool ValidPort(int port) => port is >= 1024 and <= 65535;

    // The same rule as the Host's for a named profile.
    private static bool ValidProfile(string name) => name is { Length: >= 1 and <= 32 } && char.IsAsciiLetterLower(name[0]) &&
        name[^1] != '-' && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') &&
        !name.Contains("--", StringComparison.Ordinal) && name != "default";

    // The signed proof's rule for a model. With any other name the guard would refuse to start.
    private static bool Name(string text) => text.Length is >= 1 and <= 128 && text.All(c => char.IsAsciiLetterOrDigit(c) || "-._:/".Contains(c));

    // The uncompressed P-256 point as base64url, as the owner's helper prints it.
    private static bool ValidKey(string text)
    {
        if (text.Length != 87 || !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return false;
        try
        {
            var point = Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + "=");
            if (point.Length != 65 || point[0] != 4) return false;
            using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = point[1..33], Y = point[33..] } });
            return true;
        }
        catch (Exception error) when (error is FormatException or CryptographicException) { return false; }
    }
}
