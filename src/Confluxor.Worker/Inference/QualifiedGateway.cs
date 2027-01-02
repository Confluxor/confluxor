using System.Collections.Immutable;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Transport;

namespace Confluxor.Worker.Inference;

/// <summary>Independent deployment evidence for one gateway route. V1 uses ES256 over the exact UTF-8 payload.</summary>
public sealed class QualifiedGateway
{
    internal const string PersonalSubscriptionPolicy = "provider-managed-personal";
    internal sealed record Envelope(int Version, string Algorithm, byte[] Payload, byte[] Signature);
    internal sealed record Observation(string Fixture, string ReviewVersion, DateTimeOffset ReviewedAt, int LatencyMs,
        int TotalTokens, bool Passed);
    internal sealed record Document(int Version, string Contract, string Provider, string Model, string Funding,
        string Endpoint, string CertificateSha256, string Recipient, string Location, string Enforcement, bool Healthy, bool ModelReady,
        string AssessmentSha256, int? LocalMemoryMiB, int MaximumConcurrent,
        string PriceVersion, string Currency, decimal MaximumUsd, decimal? PrepaidBalanceUsd, int InputBytes, int InputTokens, int OutputTokens,
        int OutputBytes, DateTimeOffset VerifiedAt, DateTimeOffset StatusExpiresAt, DateTimeOffset ExpiresAt, Observation[] Observations, SubscriptionWindow? Entitlement = null, byte[]? TlsRootDer = null, NativeInferenceRoute? Native = null, byte[]? InstrumentPublicKey = null, string? ModelRevision = null, string? TransportPolicy = null)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ProviderPreventiveLimits.SubscriptionBound? EffectiveInput { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SubscriptionInputLimits? SubscriptionInputLimits { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ProviderPreventiveLimits.BedrockTariff? BedrockPricing { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DedicatedSubscriptionQualification? DedicatedSubscription { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DedicatedMeteredQualification? DedicatedMetered { get; init; }
    }
    internal sealed record DedicatedSubscriptionQualification(string ConfigurationSha256, string AuthorityKeySha256);
    internal sealed record DedicatedMeteredQualification(string ConfigurationSha256, string AuthorityKeySha256, byte[] AuthorityPublicKey);
    internal sealed record SubscriptionWindow(string Id, int UsedPercent, int DurationMinutes, DateTimeOffset ResetsAt,
        bool OrdinaryUsageAllowed, bool SpendControlReached);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8, AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    internal readonly Document Evidence;
    internal readonly TimeProvider Clock;
    internal bool RequiresHybrid => Evidence.TransportPolicy == "hybrid-required";
    /// <summary>The strict transport's request bound. Only a personal Build route raises it, to hold its largest permit.</summary>
    internal int MaximumHybridRequestBytes => PersonalBuildBudget is not null && LocalSubscriptionLimits is { } limits
        ? Math.Max(HybridCurlTransport.DefaultMaximumRequest, PersonalBuildTechnicalBounds.PermitBytes(limits.MaximumSerializedBytes))
        : HybridCurlTransport.DefaultMaximumRequest;
    internal SslProtocols TlsProtocols => Evidence.TransportPolicy switch
    {
        null or "compatible" => SslProtocols.Tls12 | SslProtocols.Tls13,
        "tls13" => SslProtocols.Tls13,
        _ => throw Invalid()
    };
    public RouteIdentity Route { get; }
    public string EvidenceDigest { get; }
    internal string? StableBuildRoute { get; private init; }
    // Status and quota refreshes can retain independent deployment qualification for a pinned model.
    internal string? ReviewedRuntimeVersion => Evidence.ModelRevision is null ? null : Convert.ToHexString(
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { Evidence.TransportPolicy is null ? "qualified-runtime-version-v1" :
            "qualified-runtime-version-v2/" + Evidence.TransportPolicy, Evidence.Contract,
            Evidence.Provider, Evidence.Model, Evidence.ModelRevision, Evidence.Recipient, Evidence.Endpoint,
            Evidence.CertificateSha256, Evidence.AssessmentSha256, JsonSerializer.Serialize(Evidence.Native, Json) }
            .Concat(Evidence.EffectiveInput is null && Evidence.BedrockPricing is null ? [] :
                new[] { JsonSerializer.Serialize(Evidence.EffectiveInput, Json), JsonSerializer.Serialize(Evidence.BedrockPricing, Json) })
            .Concat(Evidence.SubscriptionInputLimits is null ? [] : new[] { JsonSerializer.Serialize(Evidence.SubscriptionInputLimits, Json) })
            .Concat(Evidence.DedicatedSubscription is null ? [] : new[] { JsonSerializer.Serialize(Evidence.DedicatedSubscription, Json) })
            .Concat(Evidence.DedicatedMetered is null ? [] : new[] { JsonSerializer.Serialize(Evidence.DedicatedMetered, Json) })
            .Concat(UsesPersonalSubscription ? [PersonalSubscriptionPolicy] : []))));
    internal bool UsesPersonalSubscription => Evidence.Enforcement == PersonalSubscriptionPolicy;
    internal Func<string, string, bool>? MatchesPersonalCredentialPredecessor { get; private init; }
    public ExecutionFunding Funding { get; }
    public InferenceLocation Location { get; }
    public string Recipient => Evidence.Recipient;
    // The certificate that the receiver credential was issued for. A certificate renewed with the enrolled key keeps that
    // credential; TLS always pins the current certificate in Evidence.
    internal string CredentialCertificateSha256 => enrolledCertificateSha256 ?? Evidence.CertificateSha256;
    private string? enrolledCertificateSha256;
    public string CredentialVariable => CredentialBinding(Route.ProviderId, Endpoint.AbsoluteUri, CredentialCertificateSha256);
    internal static string CredentialBinding(string provider,string endpoint,string certificate) =>
        "CONFLUXOR_GATEWAY_TOKEN_" + Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(provider + "\n" + endpoint + "\n" + certificate)));
    public decimal MaximumUsd => Evidence.MaximumUsd;
    public MonetaryApiCreditBalance? PrepaidBalance => Evidence.PrepaidBalanceUsd is { } usd && Current
        && Clock.GetUtcNow() < StatusExpiresAt ? new(usd, "USD") : null;
    internal SubscriptionQuotaEvidence? Quota => Evidence.Entitlement is { } e && Current && Clock.GetUtcNow() < StatusExpiresAt
        ? new(new QuotaSnapshot(e.OrdinaryUsageAllowed,
            new(e.Id, Primary: new(e.UsedPercent, e.DurationMinutes, e.ResetsAt), SpendControlReached: e.SpendControlReached),
            ImmutableDictionary<string, RateLimitBucket>.Empty, null) { ObservedAt = VerifiedAt }, VerifiedAt) : null;
    public int InputBytes => Evidence.Native?.OutputSchema is { } schema
        ? Math.Min(Evidence.InputBytes, Evidence.InputTokens - 256) - schema.BudgetBytes : Evidence.InputBytes;
    public int InputTokens => Evidence.InputTokens;
    public int OutputTokens => Evidence.OutputTokens;
    public int OutputBytes => Evidence.OutputBytes;
    public string PriceVersion => Evidence.PriceVersion;
    public DateTimeOffset VerifiedAt => CurrentCatalogue()?.ObservedUtc ?? Evidence.VerifiedAt;
    internal DateTimeOffset QuoteValidFrom => Evidence.VerifiedAt;
    public DateTimeOffset ExpiresAt => AuthorityEnds is { } ends ? ends() ?? Evidence.ExpiresAt : Evidence.ExpiresAt;
    // Set only for a personal route whose guard signs its proofs. The sender needs the current one beside each permit.
    internal Func<byte[]?>? SenderProof { get; private init; }
    // Set only for the same route: it announces one call to the guard and keeps that call's authority alive.
    internal Func<SenderProof.Call, Func<bool>, CancellationToken, Task<PersonalCallAuthority>>? CallAuthority { get; private init; }
    // The end of the owner's confirmation in the current proof, for the same route.
    private Func<DateTimeOffset?>? AuthorityEnds { get; init; }
    public DateTimeOffset StatusExpiresAt => CurrentCatalogue()?.ExpiresUtc ?? Evidence.StatusExpiresAt;
    public RouteComparison Comparison { get; }
    internal bool RequiresSubscriptionInputBound => Funding == ExecutionFunding.Subscription &&
        (Route.Model == NativeInferenceRoute.DefaultLocalSubscriptionModel || Evidence.EffectiveInput is not null || Evidence.SubscriptionInputLimits is not null);

    internal Guid PersonalCatalogueDeployment { get; private init; }
    private NativeInferenceRoute? PersonalCatalogueRoute { get; init; }
    internal NativeInferenceRoute DedicatedSubscriptionRoute => PersonalCatalogueRoute ??
        new NativeInferenceRoute(Route.ProviderId, NativeInferenceRoute.ChatGpt,
            Route.Model, "registered-oauth", InputBytes, OutputTokens, 30)
        { SubscriptionInputLimits = Evidence.SubscriptionInputLimits };
    internal PersonalBuildTransportBudget? PersonalBuildBudget => PersonalCatalogueRoute?.PersonalBuildBudget;

    internal SubscriptionInputLimits EffectiveDeploymentInput(SubscriptionInputLimits? configured)
    {
        var baseline = LocalSubscriptionLimits ?? throw new InvalidOperationException("Subscription input is not configured.");
        return PersonalBuildBudget is null ? (configured ?? baseline).ForLegacyRoute() : baseline.Tighten(configured ?? baseline);
    }
    internal TimeSpan ProviderDuration => TimeSpan.FromSeconds(PersonalCatalogueRoute?.TimeoutSeconds ?? PersonalBuildLimits.Compatibility.ExecutionSeconds);
    internal int SubscriptionOutputTokenCeiling => PersonalCatalogueRoute?.MaximumDedicatedOutputTokens ?? PersonalBuildLimits.Compatibility.OutputTokens;
    internal SubscriptionInputLimits? LocalSubscriptionLimits => RequiresSubscriptionInputBound
        ? Evidence.SubscriptionInputLimits ?? SubscriptionInputLimits.Default : null;
    internal ProviderPreventiveLimits.SubscriptionBound? LegacySubscriptionBound =>
        Evidence.SubscriptionInputLimits is null ? Evidence.EffectiveInput : null;
    internal bool RequiresBedrockExposureBound => Evidence.Native is { HasMeteredInputAccounting: true } native &&
        (native.LocalInputAccounting is not null || native.Model == "amazon.nova-lite-v1:0" || Evidence.BedrockPricing is not null);
    private bool LocalInputQualificationCurrent(DateTimeOffset deadline) => Evidence.Native?.LocalInputAccounting is not { } local ||
        LocalTokenAccounting.Qualified(local, Route.Model, Evidence.ModelRevision, Evidence.Native.Endpoint, InputTokens, deadline) &&
        LocalTokenAccounting.ArtifactReady(local);
    internal bool HasPreventiveLimits(DateTimeOffset deadline) =>
        (!RequiresSubscriptionInputBound || OutputTokens <= SubscriptionOutputTokenCeiling &&
            (Evidence.SubscriptionInputLimits is not null || ProviderPreventiveLimits.SubscriptionInput(LegacySubscriptionBound,
                Evidence.ModelRevision, "a", InputTokens, deadline).HasValue)) &&
        LocalInputQualificationCurrent(deadline) &&
        (!RequiresBedrockExposureBound || ProviderPreventiveLimits.BedrockExposure(Evidence.BedrockPricing,
            Evidence.Native!, PriceVersion, InputTokens, OutputTokens, MaximumUsd, deadline).HasValue);

    internal bool NativeChat => Evidence.Version == 3;
    internal Uri Endpoint { get; }
    private Func<(DateTimeOffset ObservedUtc, DateTimeOffset ExpiresUtc)?>? CatalogueRefresh { get; init; }
    private Func<TimeSpan, CancellationToken, Task<bool>>? RenewCatalogue { get; init; }
    internal Task<bool> EnsureCatalogueLaunchWindowAsync(CancellationToken token) =>
        EnsureCatalogueLaunchWindowAsync(ProviderDuration, token);
    // A caller that needs a shorter window than the provider's asks for that one: a lease inside the same proof, for
    // example. A route without a renewal source has nothing to renew and reports that its window is already there.
    internal Task<bool> EnsureCatalogueLaunchWindowAsync(TimeSpan duration, CancellationToken token) =>
        RenewCatalogue?.Invoke(duration, token) ?? Task.FromResult(true);
    private (DateTimeOffset ObservedUtc, DateTimeOffset ExpiresUtc)? CurrentCatalogue() => CatalogueRefresh?.Invoke();
    private Func<bool>? CredentialEpoch { get; init; }
    internal bool InstallationCatalogueQualification { get; private init; }
    private Func<bool>? modelQualification;

    internal void RequireModelQualification(Func<bool> qualification)
    {
        if (Interlocked.CompareExchange(ref modelQualification, qualification, null) is not null)
            throw new InvalidOperationException("The provider model qualification is already bound.");
    }

    internal bool DormantMetadataOnly { get; private init; }
    // Registered by a Worker started without admission or dispatch. The route remains
    // unavailable and refuses inference; it serves authenticated outcome reconciliation only.
    internal bool LocalRecoveryOnly { get; private init; }
    internal bool SupportsCatalogueRenewal => RenewCatalogue is not null;
    private bool BaseCurrent => !DormantMetadataOnly && CredentialEpoch?.Invoke() != false &&
        (CatalogueRefresh is null || CurrentCatalogue() is not null) &&
        VerifiedAt <= Clock.GetUtcNow() && Clock.GetUtcNow() < ExpiresAt;
    internal bool ReconciliationCurrent => BaseCurrent;
    internal bool Current => BaseCurrent && modelQualification?.Invoke() != false;
    internal bool ModelQualificationCurrent => Current && Clock.GetUtcNow() < StatusExpiresAt;
    // The route's qualification had begun by `now`. A personal catalogue receipt is renewed in place by a later
    // observation of the same epoch, so the latest observation can postdate a `now` the caller sampled before the
    // renewal landed: it is a renewal, not evidence from the future. Such a route is bounded by its activation
    // instant instead, which every admissible receipt follows. Each receipt read still refuses an observation
    // later than its own clock, and Current still requires the latest observation to have happened.
    internal bool QualifiedBy(DateTimeOffset now) => CatalogueRefresh is not null && InstallationCatalogueQualification
        ? QuoteValidFrom <= now : VerifiedAt <= now;
    // The latest observation and its expiry from one read, so a renewal cannot pair one receipt's instant with
    // another's expiry.
    internal (DateTimeOffset ObservedAt, DateTimeOffset ExpiresAt) Status =>
        CurrentCatalogue() is { } catalogue ? (catalogue.ObservedUtc, catalogue.ExpiresUtc) : (Evidence.VerifiedAt, Evidence.StatusExpiresAt);
    // The selected provider credential epoch is still the activated one (not fenced or withdrawn).
    // It says nothing about whether the provider grant or the catalogue observation is current.
    internal bool CredentialEpochCurrent => !DormantMetadataOnly && CredentialEpoch?.Invoke() != false;
    // Startup provisioning may keep the owner's pinned personal output policy of this exact epoch
    // while the qualification is current, or in a closed local-recovery process whose epoch is
    // current. The latter route stays unavailable and refuses inference (availability above).
    internal bool RetainsPersonalOutputProvisioning => ModelQualificationCurrent || LocalRecoveryOnly && CredentialEpochCurrent;
    private Func<AcceptedAuthorRecovery, bool>? ConsumedAuthorPermit { get; init; }

    internal bool ConfirmsConsumedAuthorPermit(AcceptedAuthorRecovery recovery) =>
        ConsumedAuthorPermit?.Invoke(recovery) == true;

    internal bool RequiresIndependentReview => modelQualification is not null;

    internal Task<T> StartQualifiedOperationAsync<T>(ExecutionRequest request, Func<CancellationToken, Task<T>> begin,
        CancellationToken token, SubscriptionInputDispatchCheck? subscription = null)
    {
        Task<T> Start(CancellationToken ct)
        {
            if (!ModelQualificationCurrent) throw new ModelQualificationUnavailableException();
            return begin(ct);
        }
        return subscription is null ? request.StartProviderOperationAsync(Start, token) :
            request.StartSubscriptionProviderOperationAsync(subscription, Start, token);
    }

    private QualifiedGateway(Document evidence, string digest, ExecutionFunding funding, InferenceLocation location,
        Uri endpoint, TimeProvider clock)
    {
        Evidence = evidence;
        EvidenceDigest = digest;
        Route = new(evidence.Provider, evidence.Model);
        Funding = funding;
        Location = location;
        Endpoint = endpoint;
        Clock = clock;
        Comparison = new(digest, "engineering", ExecutionMode.PureInference,
            [.. evidence.Observations.Select(o => o.Fixture)],
            [.. evidence.Observations.Select(o => new ReviewedRouteObservation(Route, o.Fixture, o.ReviewVersion,
                o.ReviewedAt, o.Passed, TimeSpan.FromMilliseconds(o.LatencyMs), o.TotalTokens))]);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static QualifiedGateway FromPersonalCatalogue(PersonalSubscriptionQualification.Verified local,
        TimeProvider clock, Func<bool> current, Func<(DateTimeOffset ObservedUtc, DateTimeOffset ExpiresUtc)?>? refresh = null,
        Func<TimeSpan, CancellationToken, Task<bool>>? renew = null, bool localRecoveryOnly = false, string? enrolledCertificate = null,
        Func<byte[]?>? senderProof = null, Func<DateTimeOffset?>? authorityEnds = null,
        Func<SenderProof.Call, Func<bool>, CancellationToken, Task<PersonalCallAuthority>>? callAuthority = null)
    {
        var proof = local.Evidence;
        var sender = local.Sender;
        var document = new Document(0, PersonalSubscriptionQualification.EvidenceKind,
            proof.Provider, proof.Model, "subscription", proof.Recipient, proof.ListenerCertificateSha256,
            proof.Provider, "outside", PersonalSubscriptionPolicy, true, true, "", null, 1,
            sender.PriceVersion, "USD", 0, null, sender.Route.InputBytes, sender.InputTokens,
            sender.Route.OutputTokens, sender.Route.PersonalBuildBudget?.FinalUtf8Bytes ?? GeneratedBuildPolicy.DefaultResponseBytes, local.QualificationStartsAt, proof.ExpiresUtc, local.GrantExpiresAt, [],
            TlsRootDer: local.ListenerTrustDer, TransportPolicy: "tls13")
        {
            SubscriptionInputLimits = sender.Route.SubscriptionInputLimits,
            DedicatedSubscription = new(proof.SenderConfigurationSha256, proof.PermitAuthoritySha256)
        };
        return new(document, local.EpochSha256, ExecutionFunding.Subscription, InferenceLocation.OutsideDeployment,
            new Uri(proof.Recipient), clock)
        {
            enrolledCertificateSha256 = enrolledCertificate,
            CredentialEpoch = current, InstallationCatalogueQualification = true, CatalogueRefresh = refresh, RenewCatalogue = renew,
            PersonalCatalogueRoute = sender.Route, PersonalCatalogueDeployment = proof.Installation.Deployment,
            StableBuildRoute = sender.Route.PersonalBuildBudget is null ? null : local.StableBuildRoute(),
            MatchesPersonalCredentialPredecessor = local.MatchesCredentialPredecessor,
            ConsumedAuthorPermit = recovery => ExclusiveProviderDispatch.ConfirmsConsumedWorkPermit(sender, recovery),
            LocalRecoveryOnly = localRecoveryOnly && sender.Route.PersonalBuildBudget is not null,
            SenderProof = senderProof, AuthorityEnds = authorityEnds, CallAuthority = callAuthority
        };
    }

    public static QualifiedGateway Load(string evidencePath, string publicKeyPath, TimeProvider? clock = null) =>
        Load(evidencePath, publicKeyPath, clock, null);

    internal static QualifiedGateway Load(string evidencePath, string publicKeyPath, TimeProvider? clock, Func<bool>? credentialEpoch,
        string? publicKeyDigest = null, bool personalInstallation = false, bool retainExpiredMetadata = false)
    {
        try
        {
            return Load(ReadTrustedFile(evidencePath, 32768), ReadTrustedFile(publicKeyPath, 4096), clock, credentialEpoch,
                publicKeyDigest, personalInstallation, retainExpiredMetadata);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw Invalid();
        }
    }

    internal static QualifiedGateway Load(byte[] evidence, byte[] spki, TimeProvider? clock, Func<bool>? credentialEpoch,
        string? publicKeyDigest = null, bool personalReceiver = false, bool retainExpiredMetadata = false)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(evidence, Json);
            if (publicKeyDigest is not null && Convert.ToHexStringLower(SHA256.HashData(spki)) != publicKeyDigest)
                throw Invalid();
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out int used);
            if (envelope is not { Version: 1, Algorithm: "ES256", Signature.Length: 64, Payload.Length: > 0 and <= 16384 }
                || used != spki.Length || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7"
                || !key.VerifyData(envelope.Payload, envelope.Signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw Invalid();
            var e = JsonSerializer.Deserialize<Document>(envelope.Payload, Json) ?? throw Invalid();
            var time = clock ?? TimeProvider.System;
            // The signed envelope controls both transports of a funded native invocation.
            if (e.TransportPolicy is not (null or "compatible" or "tls13" or "hybrid-required")) throw Invalid();
            var funding = e.Funding switch
            {
                "local" => ExecutionFunding.Local, "metered" => ExecutionFunding.MeteredMonetary,
                "prepaid" => ExecutionFunding.PrepaidMonetaryCredit, "subscription" => ExecutionFunding.Subscription, _ => throw Invalid()
            };
            var location = e.Location switch
            {
                "inside" => InferenceLocation.InsideDeployment, "outside" => InferenceLocation.OutsideDeployment,
                _ => throw Invalid()
            };
            var subscription = funding == ExecutionFunding.Subscription;
            var personalSubscription = e.Enforcement == PersonalSubscriptionPolicy;
            if (personalSubscription && (!personalReceiver || !subscription || e.Version != 5 ||
                    e.Entitlement is not null || e.ModelRevision is null))
                throw Invalid();
            if (e.SubscriptionInputLimits is { } subscriptionLimits && (!subscription || !subscriptionLimits.Valid))
                throw Invalid();
            bool nativeChat = e.Version == 3;
            var protocol = (e.Version, e.Contract, funding) switch
            {
                (1, "orchestrix-inference-v1", not ExecutionFunding.Subscription) => e.Entitlement == null,
                (2, "orchestrix-entitlement-v2", ExecutionFunding.Subscription) => e.Entitlement != null,
                (3, "isolated-chat-completions-v1", ExecutionFunding.Local) => e.Entitlement == null,
                (4, "bounded-native-inference-v1", ExecutionFunding.MeteredMonetary or ExecutionFunding.PrepaidMonetaryCredit) =>
                    e.Native != null && e.InstrumentPublicKey is { Length: > 0 and <= 4096 } && e.Entitlement == null,
                (5, "dedicated-subscription-v1", ExecutionFunding.Subscription) =>
                    (e.Entitlement != null || personalSubscription) && e.DedicatedSubscription is { } sender &&
                    ValidDigest(sender.ConfigurationSha256) && ValidDigest(sender.AuthorityKeySha256) &&
                    e.TransportPolicy is "tls13" or "hybrid-required" && e.SubscriptionInputLimits is { Valid: true } &&
                    e.EffectiveInput is null && e.InputBytes <= 65536 && e.InputTokens <= 4096 &&
                    e.OutputTokens <= 1024 && location == InferenceLocation.OutsideDeployment,
                (6, "dedicated-metered-v1", ExecutionFunding.MeteredMonetary) =>
                    e.Native is { Protocol: NativeInferenceRoute.Converse, HasMeteredInputAccounting: true, OutputSchema: null } &&
                    e.InstrumentPublicKey is { Length: > 0 and <= 4096 } && e.Entitlement is null &&
                    e.DedicatedMetered is { } metered && ValidDigest(metered.ConfigurationSha256) &&
                    ValidDigest(metered.AuthorityKeySha256) &&
                    CanonicalEs256(metered.AuthorityPublicKey, metered.AuthorityKeySha256) &&
                    !SameEs256(metered.AuthorityPublicKey, e.InstrumentPublicKey) &&
                    !SameEs256(metered.AuthorityPublicKey, spki) &&
                    e.EffectiveInput is null && e.TransportPolicy == "tls13" &&
                    ProviderPreventiveLimits.BedrockExposure(e.BedrockPricing, e.Native, e.PriceVersion,
                        e.InputTokens, e.OutputTokens, e.MaximumUsd, e.StatusExpiresAt) is not null,
                _ => false
            };
            if (!protocol || (e.Version != 5 && e.DedicatedSubscription != null) || (e.Version != 6 && e.DedicatedMetered != null) ||
                (e.Version is not (4 or 6) && (e.Native != null || e.InstrumentPublicKey != null)) || !Identifier(e.Provider)
                || !e.Healthy || !e.ModelReady || !Identifier(e.Model) || !Identifier(e.PriceVersion) || !Identifier(e.Recipient)
                || e.ModelRevision is not null && !Identifier(e.ModelRevision)
                || e.AssessmentSha256 is not { Length: 64 } || !e.AssessmentSha256.All(char.IsAsciiHexDigit)
                || e.MaximumConcurrent is < 1 or > 1024 || e.CertificateSha256 is not { Length: 64 } || !e.CertificateSha256.All(char.IsAsciiHexDigit)
                || !Uri.TryCreate(e.Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != "https"
                || endpoint.AbsoluteUri != e.Endpoint || endpoint.AbsolutePath != (nativeChat ? "/v1/chat/completions" :
                    e.Version == 5 ? "/v1/dedicated-subscription" :
                    e.Version == 6 ? "/v1/dedicated-metered" : "/v1/dispatch")
                || e.Version == 6 && endpoint.IdnHost != "localhost"
                || personalSubscription && (endpoint.IdnHost != "localhost" || e.TransportPolicy != "tls13")
                || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.Query.Length != 0
                || e.InputBytes is < 1 or > 98304 || e.InputTokens is < 1 or > 65536
                || e.OutputTokens is < 1 or > 8192 || e.OutputBytes is < 1 or > 32768 || e.Currency != "USD"
                || e.VerifiedAt > time.GetUtcNow() || e.StatusExpiresAt <= e.VerifiedAt ||
                    !retainExpiredMetadata && e.StatusExpiresAt <= time.GetUtcNow() || e.StatusExpiresAt > e.ExpiresAt
                || e.ExpiresAt - e.VerifiedAt > TimeSpan.FromDays(30)
                || e.Observations is not { Length: >= 2 and <= 32 }
                || e.Observations.Any(o => o is null || !Identifier(o.Fixture) || !Identifier(o.ReviewVersion)
                    || !o.Passed || o.LatencyMs is <= 0 or > 30000 || o.TotalTokens is < 1 or > 73728
                    || o.ReviewedAt > e.VerifiedAt || e.VerifiedAt - o.ReviewedAt > TimeSpan.FromDays(30))
                || e.Observations.Select(o => o.Fixture).Distinct(StringComparer.Ordinal).Count() != e.Observations.Length)
                throw Invalid();
            if (funding == ExecutionFunding.PrepaidMonetaryCredit
                ? e.PrepaidBalanceUsd is null || e.PrepaidBalanceUsd < e.MaximumUsd
                : e.PrepaidBalanceUsd is not null)
                throw Invalid();
            if (subscription)
            {
                if (e.MaximumUsd != 0 || e.LocalMemoryMiB != null ||
                    e.StatusExpiresAt - e.VerifiedAt > TimeSpan.FromSeconds(60) ||
                    !personalSubscription && (e.Enforcement != "entitlement-only-v2" ||
                    e.Entitlement is not { } q || !Identifier(q.Id) || q.UsedPercent is < 0 or > 100 ||
                    q.DurationMinutes is < 1 or > 525600 || q.ResetsAt <= e.VerifiedAt ||
                    q.ResetsAt - e.VerifiedAt > TimeSpan.FromMinutes(q.DurationMinutes) ||
                    e.StatusExpiresAt > q.ResetsAt))
                    throw Invalid();
            }
            else if (funding == ExecutionFunding.Local
                ? e.Enforcement != "contained-offline-v1" || location != InferenceLocation.InsideDeployment || e.MaximumUsd != 0
                    || e.LocalMemoryMiB is not (>= 1 and <= 1048576)
                : e.Enforcement != "bounded-charge-v1" || e.MaximumUsd <= 0 || e.MaximumUsd > decimal.MaxValue / 4 || decimal.Round(e.MaximumUsd, 6) != e.MaximumUsd)
                throw Invalid();
            if (e.Native is { } native)
            {
                native.Validate();
                if (native.Id != e.Provider || native.Model != e.Model || native.FundingBasis != funding ||
                    native.Authentication is not ("api-key" or "scoped-aws") || native.InputBytes != e.InputBytes ||
                    native.OutputTokens != e.OutputTokens || native.TimeoutSeconds != 30 ||
                    native.OutputSchema is { } schema && e.InputTokens <= schema.BudgetBytes + 256 ||
                    native.HasMeteredInputAccounting &&
                        (e.InputTokens > native.MaximumMeteredInputTokens || e.MaximumUsd > native.MaximumMeteredUsd) ||
                    native.LocalInputAccounting is { } local && (e.Version != 6 || !LocalTokenAccounting.Qualified(local,
                        e.Model, e.ModelRevision, native.Endpoint, e.InputTokens, e.StatusExpiresAt)) ||
                    location != InferenceLocation.OutsideDeployment || e.Endpoint == native.Endpoint.AbsoluteUri)
                    throw Invalid();
                using var authority = ECDsa.Create();
                authority.ImportSubjectPublicKeyInfo(e.InstrumentPublicKey!, out int length);
                if (length != e.InstrumentPublicKey!.Length || spki.AsSpan().SequenceEqual(e.InstrumentPublicKey) || authority.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
                    throw Invalid();
            }
            if (e.TlsRootDer is { } der)
            {
                if (der.Length is < 1 or > 4096) throw Invalid();
                using var root = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(der);
                if (!der.AsSpan().SequenceEqual(root.RawData)) throw Invalid();
            }
            if (e.TransportPolicy == "hybrid-required")
                _ = HybridCurlTransport.RequireConfigured();
            return new(e, Convert.ToHexString(SHA256.HashData(envelope.Payload)), funding, location, endpoint, time)
            { CredentialEpoch = credentialEpoch, DormantMetadataOnly = retainExpiredMetadata && e.StatusExpiresAt <= time.GetUtcNow() };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or ArgumentException or InvalidOperationException or DllNotFoundException or
            EntryPointNotFoundException or BadImageFormatException)
        {
            throw Invalid();
        }
    }

    public void Register(ProviderRegistry registry) => Register(registry, null);

    internal void Register(ProviderRegistry registry, ProviderEpochCredentials? custody,
        Workflows.FileEngineeringCandidateStore? artifacts = null, ISubscriptionInputLimitConfiguration? inputLimits = null,
        Guid deployment = default, bool personalInstallation = false, bool allowCatalogueRenewalAtStartup = false)
    {
        var renewable = allowCatalogueRenewalAtStartup && InstallationCatalogueQualification && SupportsCatalogueRenewal;
        var canRetainCatalogue = renewable && CredentialEpoch?.Invoke() != false && Clock.GetUtcNow() < ExpiresAt;
        if (!BaseCurrent && !DormantMetadataOnly && !canRetainCatalogue && !LocalRecoveryOnly ||
            UsesPersonalSubscription && !personalInstallation)
            throw Invalid();
        var yes = CapabilitySupport.Supported;
        var no = CapabilitySupport.Unsupported;
        var monetary = MonetaryExecutionPolicy.IsMonetary(Funding);
        var capabilities = new ProviderCapabilities(Route.ProviderId,
            ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, yes),
            no, Funding == ExecutionFunding.Subscription && !UsesPersonalSubscription ? yes : no, yes, monetary ? yes : no, no, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
            ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
                .Add(ToolIsolationGuarantee.BlocksAllToolExecution, yes)
                .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, yes)
                .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, yes))
        {
            StructuredOutput = Evidence.Native?.OutputSchema == null ? CapabilitySupport.Unknown : yes,
            GeneratedOutputTokenLimit = Evidence.Native?.Descriptor.GeneratedOutputTokenLimit ?? CapabilitySupport.Unknown,
            AcceptedOutputTokenLimit = yes,
            Funding = Funding, InferenceLocation = Location, PolicyBoundExecution = yes,
            PreventsAdditionalUsageCredits = Funding == ExecutionFunding.Subscription && !UsesPersonalSubscription ? yes : CapabilitySupport.Unknown,
            PerInvocationMonetaryLimit = monetary ? yes : no
        };
        var outcomes = !DormantMetadataOnly && Evidence.Native is not null && Evidence.DedicatedMetered is null && artifacts is not null
            ? new NativeOutcomeJournal(this, artifacts) : null;
        var meteredOutcomes = !DormantMetadataOnly && Evidence.DedicatedMetered is { } metered && artifacts is not null
            ? artifacts.CreateDedicatedMeteredOutcomeJournal(new(EvidenceDigest, EvidenceDigest, Route.ProviderId, Route.Model,
                PriceVersion, "USD", InputTokens, OutputTokens, MaximumUsd,
                Convert.ToHexString(SHA256.HashData(Evidence.InstrumentPublicKey!)), metered.AuthorityKeySha256)
                {
                    MaximumOutputBytes = OutputBytes,
                    RequiresLocalInputUpperBound = Evidence.Native?.LocalInputAccounting is not null,
                    RetainPendingComputation = Evidence.Native?.PrivateSettlementPolicy == PendingMeteredComputation.Policy
                },
                Evidence.InstrumentPublicKey!, metered.AuthorityPublicKey)
            : null;
        var exclusive = DormantMetadataOnly ? null : artifacts?.ProviderDispatch(Clock);
        var subscriptionOutcomes = InstallationCatalogueQualification && UsesPersonalSubscription &&
            PersonalBuildBudget is not null && artifacts is not null && custody is not null
            ? new DedicatedSubscriptionOutcomeJournal(this, artifacts,
                () => custody.Read(Route.ProviderId, Route.Model, CredentialVariable),
                () => GatewayInferenceProvider.CreatePinnedTransport(this, () => custody.Current)) : null;

        bool Ready() => !DormantMetadataOnly && (Evidence.DedicatedMetered is not null
            ? meteredOutcomes is not null && deployment != Guid.Empty
            : Evidence.DedicatedSubscription is not null || !RequiresSubscriptionInputBound && !RequiresBedrockExposureBound || exclusive is not null)
            && HasPreventiveLimits(Clock.GetUtcNow());
        registry.Register(capabilities, Ready(), ct =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Current || !Ready() || UsesPersonalSubscription && (custody is null || deployment == Guid.Empty || !(RequiresIndependentReview || InstallationCatalogueQualification)))
                throw Invalid();
            return Task.FromResult<IProviderCapabilitySource>(new GatewayInferenceProvider(this, capabilities)
                { EpochCredentials = custody, OutcomeJournal = outcomes, MeteredOutcomeJournal = meteredOutcomes,
                    ExclusiveDispatch = exclusive, InputLimits = inputLimits, Deployment = deployment });
        }, monetary ? new(Route, Funding, PriceVersion, "USD", EvidenceDigest, VerifiedAt, ExpiresAt) : null,
            usageCreditEvidence: null, outcomeAuthority: (IProviderOutcomeAuthority?)meteredOutcomes ??
                (IProviderOutcomeAuthority?)subscriptionOutcomes ?? outcomes,
            committedDispatchQualification: Evidence.DedicatedSubscription is null && Evidence.DedicatedMetered is null ? null : EvidenceDigest,
            personalProviderManagedSubscription: UsesPersonalSubscription,
            credentialGeneration: !DormantMetadataOnly && (Evidence.DedicatedSubscription is not null || Evidence.DedicatedMetered is not null)
                ? custody?.SelectedGeneration(Route) : null, stableBuildRoute: StableBuildRoute,
            // A recovery-only route is available only while its qualification is actually current.
            availability: renewable || LocalRecoveryOnly ? () => ModelQualificationCurrent : null);
    }

    private static bool CanonicalEs256(byte[] encoded, string digest)
    {
        if (encoded is not { Length: > 0 and <= 4096 } || Convert.ToHexString(SHA256.HashData(encoded)) != digest)
            return false;
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(encoded, out var consumed);
        return consumed == encoded.Length && key.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7" &&
            key.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(encoded);
    }

    private static bool SameEs256(byte[] canonical, byte[] other)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(other, out var consumed);
        return consumed != other.Length || key.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(canonical);
    }

    internal static bool ValidDigest(string? value) => value is { Length: 64 } &&
        value.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F');

    internal static bool Identifier(string? value) => value is { Length: > 0 and <= 128 } && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':' or '/');

    private static byte[] ReadTrustedFile(string path, int maximum)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path) throw Invalid();
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw Invalid();
        for (var d = file.Directory; d != null; d = d.Parent)
            if (d.LinkTarget != null || (d.Attributes & FileAttributes.ReparsePoint) != 0) throw Invalid();
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 || stream.Length > maximum) throw Invalid();
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw Invalid();
        return bytes;
    }

    private static InvalidDataException Invalid() => new("Gateway qualification is absent, expired, malformed or untrusted.");
}

internal sealed class ModelQualificationUnavailableException : Exception;
