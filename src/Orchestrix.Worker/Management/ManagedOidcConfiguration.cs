using System.Security.Cryptography;
using System.Text.Json;

namespace Orchestrix.Worker.Management;

internal sealed record ManagedOidcConfiguration(string Versions, string RevocationFile, string RevocationVersions)
{
    internal static ManagedOidcConfiguration Read(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 3)
            throw new InvalidDataException("Invalid managed OIDC configuration.");
        return new(CanonicalPath(value.GetProperty("versions").GetString()),
            CanonicalPath(value.GetProperty("revocationFile").GetString()),
            CanonicalPath(value.GetProperty("revocationVersions").GetString()));
    }

    internal string Profile(string pin) => Path.Combine(Versions, Digest(pin), "identity.json");
    internal string Floor(string pin) => Path.Combine(RevocationVersions, Digest(pin) + ".json");

    internal static string CanonicalPath(string? path)
    {
        if (path == null || !Path.IsPathFullyQualified(path) ||
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) != path)
            throw new InvalidDataException("An approved canonical OIDC custody path is required.");
        return path;
    }

    internal static string Digest(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower) ? value :
            throw new InvalidDataException("An approved SHA-256 digest is required.");

    internal static string Seal(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static byte[] ReadBytes(Stream input, int maximum)
    {
        if (input.Length < 1 || input.Length > maximum)
            throw new InvalidDataException("OIDC evidence exceeds its custody bounds.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("OIDC evidence changed during read.");
        return bytes;
    }

    internal static byte[] Verify(byte[] bytes, string pin) => Seal(bytes) == Digest(pin) ? bytes :
        throw new InvalidDataException("OIDC evidence differs from its independent approval.");
}
