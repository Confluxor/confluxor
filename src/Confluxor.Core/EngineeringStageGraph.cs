using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public sealed record EngineeringStageGrant(string Role, string Provider, string Model, ExecutionFunding Funding, decimal MaximumUsd, int MaximumOutputTokens)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Qualification { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Recipient { get; init; }
}

public sealed record AdmittedBuildInputs(int MaximumExcerptBytes, int MaximumResponseBytes,
    SubscriptionInputLimits? EffectiveSubscriptionInputLimits, ImmutableArray<string> Egress)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => MaximumExcerptBytes is > 0 and <= GeneratedBuildPolicy.MaximumSupportedExcerptBytes &&
        MaximumResponseBytes is > 0 and <= GeneratedBuildPolicy.MaximumSupportedResponseBytes &&
        EffectiveSubscriptionInputLimits is null or { ValidPersonalWire: true } && !Egress.IsDefault &&
        Egress.SequenceEqual(Egress.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
}

/// <summary>A versioned, server-selected graph. Its closed topology bounds both cycles and the number of chargeable effects.</summary>
public sealed record EngineeringStageGraph(int Version, bool ParallelAuthors, ImmutableArray<EngineeringStageGrant> Grants)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? QualifiedIntentGrant { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? QualifiedGrantExpiresAt { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ProviderManagedSubscriptionCompute { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool LocalVerificationWithoutInference { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AdmittedBuildInputs? AdmittedInputs { get; init; }

    public static string QualifiedStageRevision(string grant, Guid child, string role) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            FormattableString.Invariant($"qualified-imported-stage-v1|{grant}|{child:D}|{role}"))));

    /// <summary>The granted roles: every later revision round runs under the grants of the first.</summary>
    public static string[] Roles(bool parallel) => parallel
        ? ["author", "coauthor", "review", "author-revision", "review-revision"]
        : ["author", "review", "author-revision", "review-revision"];

    /// <summary>All stage roles in execution order for a run with up to <paramref name="rounds"/> revision rounds.</summary>
    public static string[] Roles(bool parallel, int rounds) =>
    [
        .. Roles(parallel),
        .. Enumerable.Range(2, Math.Max(0, rounds - 1)).SelectMany(round =>
            new[] { BuildStageRole.AuthorRevision(round), BuildStageRole.ReviewRevision(round) })
    ];

    public static string[] Prerequisites(string role, bool parallel) => role switch
    {
        "author" or "coauthor" => [],
        "review" => parallel ? ["author", "coauthor"] : ["author"],
        "author-revision" => ["review"],
        "review-revision" => ["author-revision"],
        _ when BuildStageRole.TryParse(role, out var stage, out var round) =>
            [stage == BuildStage.AuthorRevision ? BuildStageRole.ReviewRevision(round - 1) : BuildStageRole.AuthorRevision(round)],
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    /// <summary>All completed effects a role depends on, including earlier rounds.</summary>
    public static IEnumerable<string> RequiredSettlements(string role, bool parallel) => role switch
    {
        "author" or "coauthor" => [],
        _ when BuildStageRole.TryParse(role, out _, out var round) => Roles(parallel, round).TakeWhile(previous => previous != role),
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    public bool Within(decimal maximum) => Version == 1 && !Grants.IsDefault &&
        Grants.Select(g => g.Role).SequenceEqual(Roles(ParallelAuthors)) &&
        Grants.All(g => !string.IsNullOrWhiteSpace(g.Provider) && !string.IsNullOrWhiteSpace(g.Model) &&
            g.MaximumOutputTokens > 0 && Enum.IsDefined(g.Funding) && g.Funding != ExecutionFunding.Unknown && g.MaximumUsd >= 0 && g.MaximumUsd <= maximum) &&
        (QualifiedIntentGrant is null ? QualifiedGrantExpiresAt is null :
            WorkspaceProviderPolicy.ValidRevision(QualifiedIntentGrant) && QualifiedGrantExpiresAt is { Offset.Ticks: 0 }) &&
        (Grants.All(g => g.Qualification is null && g.Recipient is null) || HasQualifiedPair()) &&
        (!ProviderManagedSubscriptionCompute || maximum == 0 && HasProviderManagedSubscriptionCompute()) &&
        (!LocalVerificationWithoutInference || AllowsInferenceFreeVerifier()) &&
        (AdmittedInputs is null || QualifiedIntentGrant is not null && AdmittedInputs.Valid &&
            AdmittedInputs.Egress.All(provider => Grants.Any(grant => grant.Provider == provider))) &&
        FitsTotal(maximum);

    internal bool MatchesInferenceFreeVerifier(ScheduledWork work) =>
        LocalVerificationWithoutInference && AllowsInferenceFreeVerifier() &&
        work.Funding == ExecutionFunding.Local && work.ProviderId == Grants[0].Provider &&
        work.Resources is [{ Resource.Kind: ResourceKind.LocalComputeSlots, Amount: 1 }];

    private bool AllowsInferenceFreeVerifier() => HasProviderManagedSubscriptionCompute() ||
        QualifiedIntentGrant is not null && !ParallelAuthors && Grants is { Length: 4 } &&
        AdmittedInputs is { Valid: true };

    internal bool HasProviderManagedSubscriptionCompute() =>
        ProviderManagedSubscriptionCompute && QualifiedIntentGrant is not null && !ParallelAuthors &&
        Grants is { Length: 4 } && Grants.Select(grant => grant.Role).SequenceEqual(Roles(false)) &&
        Grants[0] is { Funding: ExecutionFunding.Subscription, MaximumUsd: 0, MaximumOutputTokens: > 0,
            Qualification: null, Recipient: null } author &&
        Grants.All(grant => grant == (author with { Role = grant.Role }));

    internal bool HasQualifiedPair() =>
        QualifiedIntentGrant is not null && !ParallelAuthors && Grants is { Length: 4 } &&
        Grants[0].Role == "author" && Grants[1].Role == "review" &&
        Grants[2].Role == "author-revision" && Grants[3].Role == "review-revision" &&
        Grants.All(g => g.Qualification is { Length: 64 } qualification && qualification.All(char.IsAsciiHexDigit) &&
            WorkspaceProviderPolicy.ValidProvider(g.Recipient)) &&
        Grants[0].Funding == ExecutionFunding.MeteredMonetary && Grants[0].MaximumUsd > 0 &&
        Grants[1].Funding == ExecutionFunding.Subscription && Grants[1].MaximumUsd == 0 &&
        Grants[0].Provider != Grants[1].Provider && Grants[0].Recipient != Grants[1].Recipient &&
        Grants[0] == (Grants[2] with { Role = "author" }) &&
        Grants[1] == (Grants[3] with { Role = "review" });

    private bool FitsTotal(decimal remaining)
    {
        foreach (var grant in Grants)
        {
            if (grant.MaximumUsd > remaining) return false;
            remaining -= grant.MaximumUsd;
        }
        return true;
    }

    internal string Bind(string policy)
    {
        using var bytes = new MemoryStream();
        using (var w = new BinaryWriter(bytes, Encoding.UTF8, true))
        {
            w.Write("engineering-stage-graph-v1");
            w.Write(policy);
            w.Write(Version);
            w.Write(ParallelAuthors);
            foreach (var g in Grants)
            {
                w.Write(g.Role);
                w.Write(g.Provider);
                w.Write(g.Model);
                w.Write((int)g.Funding);
                w.Write(g.MaximumOutputTokens);
                w.Write(g.MaximumUsd.ToString("G29", System.Globalization.CultureInfo.InvariantCulture));
            }
            if (HasQualifiedPair())
            {
                w.Write("qualified-pair");
                foreach (var g in Grants)
                {
                    w.Write(g.Qualification!);
                    w.Write(g.Recipient!);
                }
            }
            if (QualifiedIntentGrant is { } grant)
            {
                w.Write("qualified-imported-intent");
                w.Write(grant);
                w.Write(QualifiedGrantExpiresAt!.Value.UtcTicks);
            }
            if (ProviderManagedSubscriptionCompute)
                w.Write("provider-managed-subscription-compute");
            if (LocalVerificationWithoutInference)
                w.Write("local-verification-without-inference");
            if (AdmittedInputs is { } admitted)
            {
                w.Write("admitted-build-inputs-v1");
                w.Write(admitted.MaximumExcerptBytes);
                w.Write(admitted.MaximumResponseBytes);
                w.Write(admitted.EffectiveSubscriptionInputLimits is not null);
                if (admitted.EffectiveSubscriptionInputLimits is { } input)
                {
                    w.Write(input.MaximumWords);
                    w.Write(input.MaximumSerializedBytes);
                }
                w.Write(admitted.Egress.Length);
                foreach (var provider in admitted.Egress) w.Write(provider);
            }
        }
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray()));
    }

    public EngineeringStageGrant? Find(string role)
    {
        var granted = BuildStageRole.Grant(role);
        return Grants.SingleOrDefault(g => g.Role == granted);
    }
}
