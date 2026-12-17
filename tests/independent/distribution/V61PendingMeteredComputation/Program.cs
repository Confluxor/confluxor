using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]))
    return 2;
var directory = args[0];
using var reconciliation = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var permit = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var reconciliationKey = reconciliation.ExportSubjectPublicKeyInfo();
var permitKey = permit.ExportSubjectPublicKeyInfo();
var policy = new DedicatedMeteredOutcomeJournal.Policy("qualified", "funding", "bedrock",
    LocalTokenAccounting.QwenModel, "fixture-price", "USD", 65536, 8192, 0.50m,
    Digest(reconciliationKey), Digest(permitKey))
{
    MaximumOutputBytes = 256, RequiresLocalInputUpperBound = true, RetainPendingComputation = true
};
var journal = Open(policy);
var binding = new ProviderDispatchBinding(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
    policy.Provider, policy.Model, ExecutionFunding.MeteredMonetary, policy.Qualification, policy.FundingAuthority,
    "exact-revision", new string('a', 64));
var permitDigest = new string('b', 64);
var wireDigest = new string('c', 64);
var request = Guid.NewGuid();
const string output = "Reviewable fixture response.";
var token = CancellationToken.None;

await Observe(journal, binding, ProviderTerminalOutcome.Succeeded, 16, output);
journal = Open(policy);
var pending = await journal.ReadPendingComputationAsync(binding, token);
Check(pending == new PendingMeteredComputation(binding, request, permitDigest, wireDigest,
    Digest(Encoding.UTF8.GetBytes(output)), 144, 16, 0.50m, policy.PriceVersion),
    "restart authenticates the exact bound computation");
Check(await journal.LookupAsync(binding, token) is null &&
    await journal.ReadRetainedEngineeringOutputAsync(binding, token) is null,
    "pending evidence has no final debit or settled output authority");
Check(await journal.ReadPendingComputationAsync(binding with { LeaseEpoch = 2 }, token) is null &&
    await journal.ReadPendingComputationAsync(binding with { ReservationDigest = new string('e', 64) }, token) is null &&
    await journal.ReadPendingComputationAsync(binding with { WorkRevision = "changed" }, token) is null,
    "lease, reservation and revision substitutions are refused");

var strict = Open(policy with { RetainPendingComputation = false });
var strictBinding = binding with { Dispatch = Guid.NewGuid() };
await Observe(strict, strictBinding, ProviderTerminalOutcome.Succeeded, 16, output);
Check(await strict.ReadPendingComputationAsync(strictBinding, token) is null &&
    await strict.LookupAsync(strictBinding, token) is null, "strict routes require independent final debit");

foreach (var (status, outputTokens, text) in new (ProviderTerminalOutcome, int, string?)[]
         {
             (ProviderTerminalOutcome.Failed, 16, output),
             (ProviderTerminalOutcome.Succeeded, 0, output),
             (ProviderTerminalOutcome.Succeeded, 16, null)
         })
{
    var unknown = binding with { Dispatch = Guid.NewGuid() };
    await Observe(journal, unknown, status, outputTokens, text);
    Check(await journal.ReadPendingComputationAsync(unknown, token) is null, "incomplete computation is refused");
}

var final = new DedicatedMeteredOutcomeJournal.FinalizedDebit(1, DedicatedMeteredOutcomeJournal.FinalizationOperation,
    binding, permitDigest, request, ProviderTerminalOutcome.Succeeded, 144, 16, 0.007m, policy.PriceVersion, "USD");
var inbox = Path.Combine(directory, $"{binding.Dispatch:N}.dedicated-metered-debit-inbox");
await File.WriteAllBytesAsync(inbox, [0]);
Check(await journal.ReadPendingComputationAsync(binding, token) is null &&
    await journal.LookupAsync(binding, token) is null, "unreadable receipt blocks both outcomes");
await Stage(final);
Check(await journal.ReadPendingComputationAsync(binding, token) is null &&
    (await journal.LookupAsync(binding, token))?.Receipt == request, "independent actual debit supersedes pending evidence");
await journal.WriteFinalizedAsync(binding, Sign(final), token);
await Stage(final);
Check((await Open(policy).LookupAsync(binding, token))?.Receipt == request,
    "equivalent independently signed debit copies survive restart");
await Stage(final with { Amount = 0.008m });
Check(await Open(policy).LookupAsync(binding, token) is null &&
    await journal.ReadPendingComputationAsync(binding, token) is null, "conflicting independent receipts block both outcomes");
return 0;

DedicatedMeteredOutcomeJournal Open(DedicatedMeteredOutcomeJournal.Policy selected) =>
    new(directory, new FileEngineeringCandidateStore(directory), selected, reconciliationKey, permitKey);

Task Observe(DedicatedMeteredOutcomeJournal target, ProviderDispatchBinding dispatch,
    ProviderTerminalOutcome status, int count, string? text) =>
    target.WriteObservedAsync(dispatch, permitDigest, request, status, new TokenUsage(144, 0, null, count, null),
        0.50m, token, text, 512, 0.010m, wireDigest);

QualifiedGateway.Envelope Sign(DedicatedMeteredOutcomeJournal.FinalizedDebit debit)
{
    var payload = JsonSerializer.SerializeToUtf8Bytes(debit, QualifiedGateway.Json);
    return new(1, "ES256", payload, reconciliation.SignData(payload, HashAlgorithmName.SHA256,
        DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
}

Task Stage(DedicatedMeteredOutcomeJournal.FinalizedDebit debit) =>
    File.WriteAllBytesAsync(inbox, JsonSerializer.SerializeToUtf8Bytes(Sign(debit), QualifiedGateway.Json));

static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
static void Check(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
}
