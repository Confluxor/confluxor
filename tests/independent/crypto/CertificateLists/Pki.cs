using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal sealed class Pki : IDisposable
{
    internal const string First = "http://lists.example.test/server.crl";
    internal const string Second = "http://lists.example.test/other.crl";
    internal const string Parent = "http://lists.example.test/authority.crl";
    private readonly Dictionary<X509Certificate2, X509SignatureGenerator> signers = [];
    private readonly List<IDisposable> owned = [];
    private readonly bool rsa;
    private readonly DateTimeOffset now;
    internal X509Certificate2 Root { get; }
    internal X509Certificate2 Ca { get; }
    internal X509Certificate2 Leaf { get; }
    internal X509Certificate2 Impostor { get; }

    internal Pki(DateTimeOffset now, bool rsa = false)
    {
        this.now = now;
        this.rsa = rsa;
        Root = Issue("Root", null, true);
        Ca = Issue("Intermediate", Root, true, Parent);
        Impostor = Issue("Intermediate", null, true);
        Leaf = Server(First);
    }

    internal X509Certificate2 Server(params string[] addresses) => Issue("Server", Ca, false, addresses);

    private X509Certificate2 Issue(string subject, X509Certificate2? issuer, bool authority, params string[] addresses)
    {
        AsymmetricAlgorithm key = rsa ? RSA.Create(2048) : ECDsa.Create(ECCurve.NamedCurves.nistP256);
        owned.Add(key);
        var generator = key is ECDsa ec ? X509SignatureGenerator.CreateForECDsa(ec)
            : X509SignatureGenerator.CreateForRSA((RSA)key, RSASignaturePadding.Pkcs1);
        var request = new CertificateRequest(new X500DistinguishedName("CN=" + subject), generator.PublicKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(authority, false, 0, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(authority
            ? X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign : X509KeyUsageFlags.DigitalSignature, true));
        if (addresses.Length > 0)
            request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(addresses));
        var certificate = request.Create(issuer?.SubjectName ?? request.SubjectName, issuer is null ? generator : signers[issuer],
            now.AddDays(-10), now.AddDays(10), RandomNumberGenerator.GetBytes(16));
        owned.Add(certificate);
        signers.Add(certificate, generator);
        return certificate;
    }

    internal byte[] List(X509Certificate2? issuer = null, X509Certificate2? revoked = null, int start = -2, int end = 24)
    {
        issuer ??= Ca;
        var builder = new CertificateRevocationListBuilder();
        if (revoked != null) builder.AddEntry(revoked, now.AddDays(-1));
        return builder.Build(issuer.SubjectName, signers[issuer], 1, now.AddHours(end), HashAlgorithmName.SHA256,
            X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, true, false), now.AddHours(start));
    }

    internal byte[] Scoped(string address, bool authorities)
    {
        var scope = new AsnWriter(AsnEncodingRules.DER);
        var first = new Asn1Tag(TagClass.ContextSpecific, 0);
        using (scope.PushSequence())
        {
            using (scope.PushSequence(first))
            using (scope.PushSequence(first))
                scope.WriteCharacterString(UniversalTagNumber.IA5String, address, new Asn1Tag(TagClass.ContextSpecific, 6));
            scope.WriteBoolean(true, new Asn1Tag(TagClass.ContextSpecific, authorities ? 2 : 1));
        }
        var signer = signers[Ca];
        var algorithm = signer.GetSignatureAlgorithmIdentifier(HashAlgorithmName.SHA256);
        var list = new AsnWriter(AsnEncodingRules.DER);
        using (list.PushSequence())
        {
            list.WriteInteger(1);
            list.WriteEncodedValue(algorithm);
            list.WriteEncodedValue(Ca.SubjectName.RawData);
            list.WriteUtcTime(now.AddHours(-1));
            list.WriteUtcTime(now.AddHours(1));
            using (list.PushSequence(first))
            using (list.PushSequence())
            using (list.PushSequence())
            {
                list.WriteObjectIdentifier("2.5.29.28");
                list.WriteBoolean(true);
                list.WriteOctetString(scope.Encode());
            }
        }
        var signed = list.Encode();
        var outer = new AsnWriter(AsnEncodingRules.DER);
        using (outer.PushSequence())
        {
            outer.WriteEncodedValue(signed);
            outer.WriteEncodedValue(algorithm);
            outer.WriteBitString(signer.SignData(signed, HashAlgorithmName.SHA256));
        }
        return outer.Encode();
    }

    public void Dispose() { foreach (var item in owned) item.Dispose(); }
}
