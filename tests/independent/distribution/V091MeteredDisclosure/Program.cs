using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

if (OperatingSystem.IsWindows() || args.Length > 1)
    return 2;
var directory = args.Length == 1 ? args[0] : Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "metered-disclosure-artifacts"),
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory) ||
    Directory.EnumerateFileSystemEntries(directory).Any())
    return 2;

using var reconciler = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var sender = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var reconciliationKey = reconciler.ExportSubjectPublicKeyInfo();
var permitKey = sender.ExportSubjectPublicKeyInfo();
var policy = new DedicatedMeteredOutcomeJournal.Policy("qualification", "bounded-funding", "bedrock",
    "fixture-model", "fixture-price", "USD", 4096, 1024, 0.025m, Digest(reconciliationKey), Digest(permitKey))
{
    MaximumOutputBytes = 1024
};
var artifacts = new FileEngineeringCandidateStore(directory);
var journal = new DedicatedMeteredOutcomeJournal(directory, artifacts, policy, reconciliationKey, permitKey);
var dispatch = new ProviderDispatchBinding(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
    policy.Provider, policy.Model, ExecutionFunding.MeteredMonetary, policy.Qualification, policy.FundingAuthority,
    "exact-work-revision", new string('B', 64));
var permitSha256 = new string('C', 64);
var receipt = Guid.NewGuid();
var token = CancellationToken.None;
const string output = "Original independently verified provider output.";

await journal.WriteObservedAsync(dispatch, permitSha256, receipt, ProviderTerminalOutcome.Succeeded,
    new TokenUsage(101, 0, null, 13, null), 0.01m, token, output);
Require(await journal.ReadRetainedEngineeringOutputAsync(dispatch, token) is null, "pending debit exposed output");
var debit = new DedicatedMeteredOutcomeJournal.FinalizedDebit(1, DedicatedMeteredOutcomeJournal.FinalizationOperation,
    dispatch, permitSha256, receipt, ProviderTerminalOutcome.Succeeded, 101, 13, 0.008m, policy.PriceVersion, policy.Currency);
var payload = JsonSerializer.SerializeToUtf8Bytes(debit, QualifiedGateway.Json);
var envelope = new QualifiedGateway.Envelope(1, "ES256", payload,
    reconciler.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
await journal.WriteFinalizedAsync(dispatch, envelope, token);

Require(await journal.LookupAsync(dispatch, token) is { RetainedEngineeringOutputVerified: true },
    "original hash was not verified at lookup");
Require(await journal.ReadRetainedEngineeringOutputAsync(dispatch, token) == output,
    "disclosure did not return original hash-matched content");
Console.WriteLine("PASS disclosure requires a verified debit and returns the original output snapshot");

const string replacement = "Different plausible provider output after settlement.";
var replacementBytes = Encoding.UTF8.GetBytes(replacement);
var replacementDigest = Digest(replacementBytes);
var reference = Path.Combine(directory, $"{dispatch.Dispatch:N}.response-ref");
await File.WriteAllBytesAsync(Path.Combine(directory, replacementDigest + ".response"), replacementBytes, token);
await File.WriteAllTextAsync(reference, replacementDigest, token);
Require(await ((IEngineeringOutputStore)artifacts).ReadAsync(dispatch.Dispatch, token) == replacement,
    "test replacement must be self-consistent under the generic artifact reader");
Require(await journal.ReadRetainedEngineeringOutputAsync(dispatch, token) is null,
    "changed output was disclosed after the original settlement lookup");
Console.WriteLine("PASS post-lookup replacement and matching artifact pointer cannot authorize changed output");

await File.WriteAllTextAsync(reference, Digest(Encoding.UTF8.GetBytes(output)), token);
var finalization = Path.Combine(directory, $"{dispatch.Dispatch:N}.dedicated-metered-debit");
File.Delete(finalization);
Require(await journal.ReadRetainedEngineeringOutputAsync(dispatch, token) is null,
    "removed signed debit was ignored during disclosure");
Console.WriteLine("PASS previously verified output remains private when the signed debit is absent");
Console.WriteLine("PASS V09.1 metered output disclosure (3 checks)");
return 0;

static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

static void Require(bool passed, string message)
{
    if (!passed)
        throw new InvalidOperationException(message);
}
