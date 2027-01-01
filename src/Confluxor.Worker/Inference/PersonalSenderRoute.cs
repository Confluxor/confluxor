using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>
/// The installer's public description of the personal ChatGPT route whose sender runs under its own account. The Worker
/// reads this instead of the sender's folder, which it can no longer open. Only an administrator can change the file. It
/// holds nothing secret. It pins the ChatGPT account, never its token, so a renewed token changes nothing here. The three
/// enrolled values tie the Worker's own handoff token to this route: the receiver settings and the certificate of its
/// enrolment, and the hash of that token, which the installer makes from at least 256 random bits.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed record PersonalSenderRoute(int Version, string Purpose, PersonalSenderInstallation Installation, Guid AuthorityEpoch,
    int Port, DateTimeOffset QualifiedSince, byte[] ListenerCertificate, DedicatedProviderSender.Configuration Sender,
    byte[] ProofKey, string ProofKeySha256, string GuardSha256, string SenderSha256, string TlsHelperSha256, string NetworkLimitSha256,
    string EnrolledReceiverSettingsSha256, string EnrolledCertificateSha256, string HandoffTokenSha256)
{
    internal const string ExpectedPurpose = "confluxor-personal-sender-route-v1";
    internal const int MaximumBytes = 64 * 1024;

    /// <summary>Reads the description, or throws when anyone except the installer could have written it.</summary>
    internal static PersonalSenderRoute Load(string path, uint installer = 0)
    {
        try
        {
            return JsonSerializer.Deserialize<PersonalSenderRoute>(PosixPrivateStorage.ReadInstallerFile(path, MaximumBytes, installer),
                QualifiedGateway.Json) is { Valid: true } route ? route : throw Refused();
        }
        catch (JsonException) { throw Refused(); }
    }

    // ValidTrust also checks the installation, the profile and the account.
    internal bool Valid => Version == 1 && Purpose == ExpectedPurpose && AuthorityEpoch != Guid.Empty &&
        Port is >= 1024 and <= 65535 && QualifiedSince != default && ValidSender() && ValidListener() &&
        QualifiedGateway.ValidDigest(EnrolledReceiverSettingsSha256) && QualifiedGateway.ValidDigest(EnrolledCertificateSha256) &&
        QualifiedGateway.ValidDigest(HandoffTokenSha256) && SenderProof.ValidTrust(Trust);

    // The same limits as for today's personal sender, but with separate accounts and without a saved token.
    private bool ValidSender()
    {
        if (Sender is not { Version: 1, TransportPolicy: "tls13", InputTokens: > 0 and <= 4096, RequireCommittedHandoff: true,
                SubscriptionCredentialSha256: null, SenderUid: > 0 and <= int.MaxValue, WorkerUid: > 0 and <= int.MaxValue, PermitLedgerDirectory.Length: > 0, PermitLedgerIdentity.Length: > 0,
                Route: { Protocol: NativeInferenceRoute.ChatGpt, RegistrationDirectory: null, SubscriptionInputLimits: not null, PersonalBuildBudget: not null } } ||
            Sender.SenderUid == Sender.WorkerUid || Sender.PersonalInstallation != Installation ||
            !QualifiedGateway.Identifier(Sender.PriceVersion) ||
            !QualifiedGateway.ValidDigest(Sender.AuthorizationKeySha256))
            return false;
        try
        {
            Sender.Route.Validate();
            return true;
        }
        catch (InvalidDataException) { return false; }
    }

    private bool ValidListener()
    {
        try
        {
            using var listener = X509CertificateLoader.LoadCertificate(ListenerCertificate);
            return listener.SubjectName.RawData.AsSpan().SequenceEqual(listener.IssuerName.RawData) &&
                listener.MatchesHostname("localhost", allowWildcards: false, allowCommonName: false);
        }
        catch (CryptographicException) { return false; }
    }

    internal bool ListenerCurrent(DateTimeOffset now)
    {
        using var listener = X509CertificateLoader.LoadCertificate(ListenerCertificate);
        return listener.NotBefore.ToUniversalTime() <= now.UtcDateTime && now.UtcDateTime < listener.NotAfter.ToUniversalTime();
    }

    /// <summary>What every proof for this route must say, and the key that must have signed it.</summary>
    internal SenderProofTrust Trust => new(ProofKey, ProofKeySha256, new(Installation.Deployment, Installation.Profile,
        LastingRouteSha256, Sender.SubscriptionGrantBindingSha256!, Sender.Route.Model, Sender.Route.Endpoint.AbsoluteUri,
        GuardSha256, SenderSha256, TlsHelperSha256, NetworkLimitSha256));

    /// <summary>The route's lasting identity, which accepted Builds name. It has the same form as today's.</summary>
    internal string StableRoute => PersonalSubscriptionQualification.StableRoute(Evidence, Sender);

    // The same identity in the form that proofs and calls name. A new certificate, program or setting does not change it,
    // so the database needs no change either. A permit still names the exact sender configuration.
    private string LastingRouteSha256 => StableRoute.ToUpperInvariant();

    internal PersonalSubscriptionQualification.Verified Verified => new(Evidence, LastingRouteSha256, Sender, ListenerEnds,
        ListenerCertificate, QualifiedSince);

    // Before the first proof, the route is bounded only by its certificate. It is not current then.
    internal DateTimeOffset ListenerEnds
    {
        get
        {
            using var listener = X509CertificateLoader.LoadCertificate(ListenerCertificate);
            return new(listener.NotAfter.ToUniversalTime());
        }
    }

    // No token has a place in this identity, and the times come from the proofs.
    private PersonalSubscriptionQualification.Observation Evidence => new(PersonalSubscriptionQualification.EvidenceKind, Installation,
        AuthorityEpoch, Sender.Route.Id, Sender.Route.Model, $"https://localhost:{Port}{DedicatedSubscriptionHandoff.Path}", Digest(Sender),
        EnrolledReceiverSettingsSha256, DedicatedProviderSender.Digest(ListenerCertificate), Sender.AuthorizationKeySha256,
        Sender.SubscriptionGrantBindingSha256!, "", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private static string Digest<T>(T value) => DedicatedProviderSender.Digest(JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json));
    private static InvalidDataException Refused() => new("The personal sender's installed route is unavailable or invalid.");
}
