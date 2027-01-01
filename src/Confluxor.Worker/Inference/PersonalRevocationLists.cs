using System.Formats.Asn1;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>A fresh bundle for one call. A refresh replaces each DER file by rename.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class PersonalRevocationLists(string folder, byte[] rootName, TimeProvider clock, uint installer)
{
    private const int MaximumBytes = 8 * 1024 * 1024;

    internal byte[] Read()
    {
        ReadOnlySpan<byte> label = "X509 CRL"u8;
        var now = clock.GetUtcNow();
        var count = 0;
        var hasRoot = false;
        using var pem = new MemoryStream();
        try
        {
            foreach (var file in Directory.EnumerateFileSystemEntries(folder))
            {
                var name = Path.GetFileName(file);
                if (name.Length != 68 || !name.EndsWith(".crl", StringComparison.Ordinal) ||
                    name.AsSpan(0, 64).ContainsAnyExcept("0123456789abcdef")) continue;

                var der = PosixPrivateStorage.ReadInstallerFile(file, MaximumBytes, installer);
                var (issuer, start, end) = Inspect(der);
                if (now < start || now >= end) continue;
                hasRoot |= issuer.Span.SequenceEqual(rootName);
                if (++count > 64 || pem.Length + PemEncoding.GetEncodedSize(label.Length, der.Length) + 1 > MaximumBytes)
                    throw new PersonalGuardRefusal("lists-too-large");
                pem.Write(PemEncoding.WriteUtf8(label, der));
                pem.WriteByte((byte)'\n');
            }
        }
        catch (Exception error) when (error is not PersonalGuardRefusal &&
            error is IOException or UnauthorizedAccessException or AsnContentException or CryptographicException or ArgumentException)
        {
            throw new PersonalGuardRefusal("lists-unreadable");
        }
        return hasRoot ? pem.ToArray() : throw new PersonalGuardRefusal("lists-not-current");
    }

    private static (ReadOnlyMemory<byte> Issuer, DateTimeOffset Start, DateTimeOffset End) Inspect(byte[] der)
    {
        // Check the complete list structure here. The native HTTPS library verifies signatures and scope.
        CertificateRevocationListBuilder.Load(der, out _);
        var tbs = new AsnReader(der, AsnEncodingRules.DER).ReadSequence().ReadSequence();
        if (tbs.PeekTag().HasSameClassAndValue(Asn1Tag.Integer)) tbs.ReadInteger();
        tbs.ReadSequence(); // Signature algorithm
        var issuer = tbs.ReadEncodedValue();
        var start = Time(tbs);
        var end = Time(tbs); // Require nextUpdate even though it is optional in ASN.1.
        if (end <= start) throw new AsnContentException();
        return (issuer, start, end);
    }

    private static DateTimeOffset Time(AsnReader reader) =>
        reader.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) ? reader.ReadUtcTime() : reader.ReadGeneralizedTime();
}
