using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Confluxor.Worker.Inference;

namespace Confluxor.CertificateLists;

internal enum ListOutcome { Saved, Unchanged, OlderRefused, NotUsable, Unavailable, NotSaved }
internal sealed record ListResult(Uri Address, ListOutcome Outcome);

internal static class CertificateListRefresh
{
    internal static IReadOnlyList<ListResult> Run(IReadOnlyList<X509Certificate2> chain, StoredCertificateLists lists,
        Func<Uri, CancellationToken, byte[]> download, DateTimeOffset now, CancellationToken token)
    {
        if (chain.Count < 2) throw new ArgumentException("A certificate and its issuer are required.", nameof(chain));
        List<ListResult> results = [];
        for (var i = 0; i < chain.Count - 1; i++)
        {
            token.ThrowIfCancellationRequested();
            var certificate = chain[i];
            var issuer = chain[i + 1];
            var addresses = IssuerRevocationLists.Addresses(certificate);
            if (addresses.Count == 0) continue;
            using var probe = StandIn(certificate, now);
            foreach (var address in addresses)
            {
                token.ThrowIfCancellationRequested();
                byte[] bytes;
                try
                {
                    bytes = download(address, token);
                }
                catch (Exception error) when (error is HttpRequestException or IOException or TimeoutException
                    or OperationCanceledException or UnauthorizedAccessException)
                {
                    token.ThrowIfCancellationRequested();
                    results.Add(new(address, ListOutcome.Unavailable));
                    continue;
                }
                token.ThrowIfCancellationRequested();
                results.Add(new(address, Update(address, bytes, probe, issuer, lists, now, token)));
            }
        }
        return results;
    }

    private static ListOutcome Update(Uri address, byte[] bytes, X509Certificate2 probe, X509Certificate2 issuer,
        StoredCertificateLists lists, DateTimeOffset now, CancellationToken token)
    {
        DateTimeOffset? Issued(byte[] der, DateTimeOffset? verifyAt)
        {
            if (der.Length is 0 or > IssuerRevocationLists.MaximumBytes) return null;
            try
            {
                var signed = new AsnReader(der, AsnEncodingRules.DER).ReadSequence().ReadSequence();
                signed.ReadInteger(); // version
                signed.ReadEncodedValue(); // signature algorithm
                signed.ReadEncodedValue(); // issuer
                var issuedAt = signed.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime)
                    ? signed.ReadUtcTime() : signed.ReadGeneralizedTime();
                return IssuerRevocationLists.Covers(der, address, probe, issuer, verifyAt ?? issuedAt) ? issuedAt : null;
            }
            catch (Exception error) when (error is AsnContentException or CryptographicException) { return null; }
        }

        if (Issued(bytes, now) is not { } issued) return ListOutcome.NotUsable;
        byte[]? stored;
        try { stored = lists.Read(address, token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { stored = null; }
        if (stored != null)
        {
            if (stored.AsSpan().SequenceEqual(bytes)) return ListOutcome.Unchanged;
            // A genuine list still prevents rollback after expiry or a clock setback.
            if (Issued(stored, verifyAt: null) > issued) return ListOutcome.OlderRefused;
        }
        try
        {
            lists.Save(address, bytes, token);
            return ListOutcome.Saved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            return ListOutcome.NotSaved;
        }
    }

    // A genuine list must reach disk even when it names the actual certificate.
    private static X509Certificate2 StandIn(X509Certificate2 certificate, DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=List scope check", key, HashAlgorithmName.SHA256);
        var authority = certificate.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault()?.CertificateAuthority == true;
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(authority, false, 0, true));
        return request.Create(certificate.IssuerName, X509SignatureGenerator.CreateForECDsa(key),
            now.AddMinutes(-1), now.AddMinutes(1), RandomNumberGenerator.GetBytes(16));
    }
}
