using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;

using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var now = DateTimeOffset.UtcNow;
var hash = new string('A', 64);
var document = new QualifiedGateway.Document(5, "dedicated-subscription-v1", "fixture-app", "fixture-model",
    "subscription", "https://localhost:41234/v1/dedicated-subscription", hash, "fixture-app", "outside",
    QualifiedGateway.PersonalSubscriptionPolicy, true, true, hash, null, 1, "fixture-price", "USD",
    0, null, 4096, 4096, 1024, 4096, now, now.AddSeconds(59), now.AddMinutes(2),
    [new("first", "v1", now, 1, 100, true), new("second", "v1", now, 1, 100, true)],
    ModelRevision: "fixture-revision", TransportPolicy: "tls13")
{
    DedicatedSubscription = new(hash, hash), SubscriptionInputLimits = new(2000, 16384)
};
var payload = JsonSerializer.SerializeToUtf8Bytes(document, QualifiedGateway.Json);
var signature = signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
var gateway = QualifiedGateway.Load(JsonSerializer.SerializeToUtf8Bytes(new QualifiedGateway.Envelope(1, "ES256",
    payload, signature), QualifiedGateway.Json), signer.ExportSubjectPublicKeyInfo(), null, null, personalReceiver: true);
await using var registry = new ProviderRegistry();
gateway.Register(registry, null, personalInstallation: true);
var registration = registry.ListRegistered().Single();
var estimate = new EstimatedExecutionResources { InputTokens = 100, OutputTokens = 20, Duration = TimeSpan.FromSeconds(3) };
var budget = new BudgetPolicy { MaximumInputTokens = 100, MaximumOutputTokens = 20, MaximumDuration = TimeSpan.FromSeconds(30) };
var spending = new SpendingAuthorisation { SubscriptionInference = true, PersonalSubscriptionQualification = gateway.EvidenceDigest };
var evaluation = new BudgetEvaluationRequest(registration, budget, spending, estimate, now);
Check(BudgetPolicyEngine.Evaluate(evaluation) is { Outcome: BudgetOutcome.Allowed, CreditProtection: SubscriptionCreditProtection.ProviderManaged },
    "exact private route admitted without financial metadata");
Check(!registration.Capabilities.SupportsSubscriptionQuota &&
    registration.Capabilities.PreventsAdditionalUsageCredits != CapabilitySupport.Supported,
    "registration claims neither quota discovery nor credit prevention");
foreach (var invalid in new[] { evaluation with { Authorisation = spending with { PersonalSubscriptionQualification = hash } },
    evaluation with { IsFallback = true }, evaluation with { Estimate = estimate with { AdditionalUsageCredits = 0 } },
    evaluation with { Policy = budget with { MaximumAdditionalUsageCredits = 0 } },
    evaluation with { Estimate = estimate with { OutputTokens = 21 } } })
    Check(BudgetPolicyEngine.Evaluate(invalid).Outcome == BudgetOutcome.Denied,
        "private admission denies changed authority, fallback, numeric credit constraints and token overrun");
var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "revision");
var binding = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch, 1,
    gateway.Route.ProviderId, gateway.Route.Model, ExecutionFunding.Subscription, gateway.EvidenceDigest, null, scope.Revision, hash)
    { PersonalProviderManagedSubscription = true };
Check(DedicatedSubscriptionHandoff.MatchesBinding(binding, scope, gateway) &&
    !DedicatedSubscriptionHandoff.MatchesBinding(binding with { PersonalProviderManagedSubscription = false }, scope, gateway),
    "strict dispatch cannot be presented to the private receiver");
var permit = new DedicatedProviderSender.Permit(1, "exclusive-provider-send-v1", scope, hash, gateway.Endpoint.AbsoluteUri,
    gateway.Route.Model, "fixture", hash, 4096, 1024, gateway.PriceVersion, 0, now, now.AddSeconds(30), binding);
var request = ExecutionRequest.ForPureInference("fixture", gateway.Route.Model, TimeSpan.FromSeconds(30));
var check = new SubscriptionInputDispatchCheck(gateway.Route.ProviderId, new(2000, 16384), 1, 100, Guid.NewGuid());
foreach (var status in new[] { ExecutionStatus.Succeeded, ExecutionStatus.RateLimited })
{
    var result = await DedicatedSubscriptionHandoff.SendAsync(gateway, request, permit, "fixture",
        () => new ReceiptTransport(scope.Dispatch, status), check, CancellationToken.None);
    Check(result.Status == status && result.AdditionalUsageCreditsConsumed is null &&
        (status == ExecutionStatus.Succeeded ? result.Usage?.OutputTokens == 20 && result.FinalResponse == "fixture result"
            : result.Usage is null && result.FinalResponse is null),
        $"controlled {status} receipt preserves execution and unknown billing");
}
return 0;

static void Check(bool passed, string label)
{
    if (!passed) throw new InvalidOperationException(label);
    Console.WriteLine($"PASS {label}");
}

sealed class ReceiptTransport(Guid dispatch, ExecutionStatus status) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var bytes = await request.Content!.ReadAsByteArrayAsync(token);
        bool succeeded = status == ExecutionStatus.Succeeded;
        var receipt = new DedicatedSubscriptionHandoff.Receipt(dispatch, DedicatedProviderSender.Digest(bytes), status,
            succeeded ? "fixture result" : null, succeeded ? new TokenUsage(100, 0, null, 20, null) : null);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(receipt, QualifiedGateway.Json), System.Text.Encoding.UTF8, "application/json")
        };
    }
}
