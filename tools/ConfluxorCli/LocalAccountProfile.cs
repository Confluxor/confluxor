using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Persistence.PostgreSql;

namespace Confluxor.Cli;

internal sealed class LocalAccountProfile(Uri origin, string anchor, string proof)
{
    internal Uri Origin { get; } = origin;
    internal string Anchor { get; } = anchor;
    internal string Proof { get; } = proof;

    internal static LocalAccountProfile Read(string? name)
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64 || EffectiveUser() == 0)
            throw new InvalidOperationException("Use the local client as the ordinary Apple Silicon macOS account.");
        if (name is not null && (name.Length is < 1 or > 32 || name == "default" || !char.IsAsciiLetterLower(name[0]) ||
            !char.IsAsciiLetterOrDigit(name[^1]) || name.Contains("--", StringComparison.Ordinal) ||
            name.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))))
            throw new InvalidOperationException("Invalid named local profile.");
        var account = Account(EffectiveUser());
        var home = account == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Marshal.PtrToStructure<DarwinPasswordRecord>(account).Directory);
        if (!PostgreSqlMountedCredential.ValidDirectory(home))
            throw new InvalidOperationException("The current macOS account has no verified home directory.");
        var profile = name is null ? Path.Combine(home!, ".confluxor-local", "profile") :
            Path.Combine(home!, ".confluxor-local-profiles", name, "profile");
        using var settings = JsonDocument.Parse(ReadPrivate("local-settings", 4096));
        var parts = settings.RootElement;
        if (parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() is not (3 or 4) ||
            !ushort.TryParse(parts[2].GetString(), out var port) || port < 1024)
            throw new InvalidOperationException("The selected local profile is not prepared.");
        var proof = ReadPrivate(".confluxor-account-proof", 64);
        if (proof.Length != 64 || !proof.All(char.IsAsciiHexDigitLower))
            throw new InvalidOperationException("The protected account credential is unavailable.");
        return new(new Uri(FormattableString.Invariant($"https://127.0.0.1:{port}/")),
            ReadPrivate("management-ca.pem", 32768), proof);

        string ReadPrivate(string leaf, int limit)
        {
            var bytes = new byte[limit + 1];
            try
            {
                var count = PostgreSqlMountedCredential.ReadListenerKey(Path.Combine(profile, leaf), bytes);
                return new UTF8Encoding(false, true).GetString(bytes, 0, count);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DarwinPasswordRecord
    {
        internal IntPtr Name;
        internal IntPtr Password;
        internal uint User;
        internal uint Group;
        internal long Changed;
        internal IntPtr Class;
        internal IntPtr Gecos;
        internal IntPtr Directory;
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint EffectiveUser();

    [DllImport("libc", EntryPoint = "getpwuid")]
    private static extern IntPtr Account(uint user);
}
