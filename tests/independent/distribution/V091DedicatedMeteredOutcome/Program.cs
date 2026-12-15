using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

if (args is not [var directory] || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory) ||
    OperatingSystem.IsWindows())
    return 2;

using var reconcile = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var permit = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var reconciliationKey = reconcile.ExportSubjectPublicKeyInfo();
var permitKey = permit.ExportSubjectPublicKeyInfo();
var policy = new DedicatedMeteredOutcomeJournal.Policy("qualification", "bounded-funding", "bedrock",
    "fixture-model", "fixture-price", "USD", 4096, 1024, 0.025m, Digest(reconciliationKey), Digest(permitKey));
var store = new FileEngineeringCandidateStore(directory);
var journal = new DedicatedMeteredOutcomeJournal(directory, store, policy, reconciliationKey, permitKey);
var dispatch = new ProviderDispatchBinding(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
    policy.Provider, policy.Model, ExecutionFunding.MeteredMonetary, policy.Qualification, policy.FundingAuthority,
    "exact-work-revision", new string('b', 64));
var permitSha256 = new string('d', 64);
var receipt = Guid.NewGuid();
var usage = new TokenUsage(101, 0, null, 13, null);
var final = new DedicatedMeteredOutcomeJournal.FinalizedDebit(1, DedicatedMeteredOutcomeJournal.FinalizationOperation,
    dispatch, permitSha256, receipt, ProviderTerminalOutcome.Succeeded, 101, 13, 0.008m, policy.PriceVersion, policy.Currency);
var token = CancellationToken.None;

await Reject(() => journal.WriteFinalizedAsync(dispatch, Sign(final), token));
Require(await journal.LookupAsync(dispatch, token) is null, "finalization without earlier usage must hold exposure");
Pass("signed debit cannot manufacture an observed dispatch");

await journal.WriteObservedAsync(dispatch, permitSha256, receipt, ProviderTerminalOutcome.Succeeded, usage, 0.01m, token);
await journal.WriteObservedAsync(dispatch, permitSha256, receipt, ProviderTerminalOutcome.Succeeded, usage, 0.01m, token);
Require(await journal.LookupAsync(dispatch, token) is null, "usage alone must hold exposure");
await Reject(() => journal.WriteObservedAsync(dispatch, permitSha256, receipt, ProviderTerminalOutcome.Succeeded,
    usage with { OutputTokens = 12 }, 0.01m, token));
Pass("immutable usage retention is replay-safe and cannot settle");

await Reject(() => journal.WriteFinalizedAsync(dispatch, Sign(final, permit), token));
try
{
    _ = new DedicatedMeteredOutcomeJournal(directory, store,
        policy with { PermitAuthorityKeySha256 = policy.ReconciliationKeySha256 }, reconciliationKey, reconciliationKey);
    throw new InvalidOperationException("The permit key was accepted as reconciliation authority.");
}
catch (ArgumentException)
{
}
Pass("permit authority and reconciliation key are independent");

var wrong = new[]
{
    final with { Operation = "authorize-single-use-native-inference" },
    final with { Dispatch = dispatch with { Workspace = Guid.NewGuid() } },
    final with { Dispatch = dispatch with { Principal = Guid.NewGuid() } },
    final with { Dispatch = dispatch with { Job = Guid.NewGuid() } },
    final with { Dispatch = dispatch with { Dispatch = Guid.NewGuid() } },
    final with { Dispatch = dispatch with { LeaseEpoch = dispatch.LeaseEpoch + 1 } },
    final with { Dispatch = dispatch with { Provider = "foreign-provider" } },
    final with { Dispatch = dispatch with { Model = "foreign-model" } },
    final with { Dispatch = dispatch with { Funding = ExecutionFunding.PrepaidMonetaryCredit } },
    final with { Dispatch = dispatch with { Qualification = "foreign-qualification" } },
    final with { Dispatch = dispatch with { FundingAuthority = "foreign-authority" } },
    final with { Dispatch = dispatch with { WorkRevision = "changed-revision" } },
    final with { Dispatch = dispatch with { ReservationDigest = new string('e', 64) } },
    final with { PermitSha256 = new string('c', 64) },
    final with { TerminalReceipt = Guid.NewGuid() },
    final with { Outcome = ProviderTerminalOutcome.Failed },
    final with { InputTokens = 102 },
    final with { OutputTokens = 14 },
    final with { Amount = 0.011m },
    final with { Amount = -0.0001m },
    final with { PriceVersion = "changed-price" },
    final with { Currency = "EUR" }
};
foreach (var foreign in wrong)
    await Reject(() => journal.WriteFinalizedAsync(dispatch, Sign(foreign), token));
Require(await journal.LookupAsync(dispatch, token) is null, "mismatched signed records must hold exposure");
Pass("all signed dispatch usage and monetary fields must match");

var envelope = Sign(final);
await Task.WhenAll(journal.WriteFinalizedAsync(dispatch, envelope, token),
    journal.WriteFinalizedAsync(dispatch, envelope, token));
var restarted = new DedicatedMeteredOutcomeJournal(directory, new FileEngineeringCandidateStore(directory),
    policy, reconciliationKey, permitKey);
var outcome = await restarted.LookupAsync(dispatch, token);
Require(outcome is { Outcome: ProviderTerminalOutcome.Succeeded } && outcome.Dispatch == dispatch &&
    outcome.Receipt == receipt && outcome.Observations.Length == 2 &&
    outcome.Observations.Any(row => row.Resource == new ResourceKey(ResourceKind.MonetarySpend, "USD") && row.Amount == final.Amount) &&
    outcome.Observations.Any(row => row.Resource == new ResourceKey(ResourceKind.OutputTokens) && row.Amount == 13),
    "trusted finalized debit and actual output tokens must survive journal restart");
await Reject(() => restarted.WriteFinalizedAsync(dispatch, Sign(final with { Amount = 0.009m }), token));
Require(await restarted.LookupAsync(dispatch with { LeaseEpoch = 2 }, token) is null, "foreign dispatch lease denied");
Pass("exact finalized debit survives restart and competing finalization is refused");

var signedPath = Path.Combine(directory, $"{dispatch.Dispatch:N}.dedicated-metered-debit");
var corrupt = (byte[])envelope.Signature.Clone();
corrupt[0] ^= 1;
await File.WriteAllBytesAsync(signedPath,
    JsonSerializer.SerializeToUtf8Bytes(envelope with { Signature = corrupt }, QualifiedGateway.Json));
Require(await restarted.LookupAsync(dispatch, token) is null, "corrupted signed receipt must hold exposure");
Pass("corrupted finalized debit holds exposure");
Console.WriteLine("V09.1 dedicated metered outcome journal: 6 passed, 0 failed, 0 skipped.");
return 0;

static string Digest(byte[] key) => Convert.ToHexString(SHA256.HashData(key));
static void Require(bool value, string reason)
{
    if (!value) throw new InvalidDataException(reason);
}
static void Pass(string name) => Console.WriteLine("PASS " + name);
static async Task Reject(Func<Task> operation)
{
    try
    {
        await operation();
    }
    catch (InvalidDataException)
    {
        return;
    }
    throw new InvalidOperationException("The operation should have been refused.");
}
QualifiedGateway.Envelope Sign(DedicatedMeteredOutcomeJournal.FinalizedDebit record, ECDsa? signer = null)
{
    var data = JsonSerializer.SerializeToUtf8Bytes(record, QualifiedGateway.Json);
    return new(1, "ES256", data, (signer ?? reconcile).SignData(data, HashAlgorithmName.SHA256,
        DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
}
