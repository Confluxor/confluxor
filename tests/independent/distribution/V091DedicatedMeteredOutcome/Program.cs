using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Workflows;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

if (OperatingSystem.IsWindows() || args.Length > 1)
    return 2;
var directory = args.Length == 1 ? args[0] : Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "metered-outcome-artifacts"),
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
    return 2;

using var reconcile = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var permit = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var reconciliationKey = reconcile.ExportSubjectPublicKeyInfo();
var permitKey = permit.ExportSubjectPublicKeyInfo();
var policy = new DedicatedMeteredOutcomeJournal.Policy("qualification", "bounded-funding", "bedrock",
    "fixture-model", "fixture-price", "USD", 4096, 1024, 0.025m, Digest(reconciliationKey), Digest(permitKey)) { MaximumOutputBytes = 64 };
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
var imported = dispatch with { Dispatch = Guid.NewGuid() };
var pending = final with { Dispatch = imported };
var inbox = Path.Combine(directory, $"{imported.Dispatch:N}.dedicated-metered-debit-inbox");
var importedFinalPath = Path.Combine(directory, $"{imported.Dispatch:N}.dedicated-metered-debit");
var factoryJournal = store.CreateDedicatedMeteredOutcomeJournal(policy, reconciliationKey, permitKey);
await StageInbox(inbox, Sign(pending));
Require(await factoryJournal.LookupAsync(imported, token) is null && !File.Exists(importedFinalPath),
    "staged debit must wait for observed usage");
await factoryJournal.WriteObservedAsync(imported, permitSha256, receipt, ProviderTerminalOutcome.Succeeded, usage, 0.01m, token);
await StageInbox(inbox, Sign(pending, permit));
Require(await factoryJournal.LookupAsync(imported, token) is null && !File.Exists(importedFinalPath),
    "forged inbox envelope must hold");
await StageInbox(inbox, Sign(pending with { Dispatch = dispatch }));
Require(await factoryJournal.LookupAsync(imported, token) is null && !File.Exists(importedFinalPath),
    "foreign dispatch inbox envelope must hold");
Pass("staged debit requires definitive usage and authentic exact dispatch evidence");

await StageInbox(inbox, Sign(pending));
var stagedBytes = await File.ReadAllBytesAsync(inbox);
var importedOutcome = await factoryJournal.LookupAsync(imported, token);
Require(importedOutcome?.Receipt == receipt && !File.Exists(importedFinalPath) &&
    (await File.ReadAllBytesAsync(inbox)).SequenceEqual(stagedBytes),
    "valid staged debit must produce an authoritative observation without publishing a local finalization");
var reopened = new FileEngineeringCandidateStore(directory)
    .CreateDedicatedMeteredOutcomeJournal(policy, reconciliationKey, permitKey);
var repeated = await reopened.LookupAsync(imported, token);
Require(!File.Exists(importedFinalPath) && repeated?.Dispatch == imported && repeated.Receipt == receipt &&
    repeated.Observations.SequenceEqual(importedOutcome!.Observations), "read-only inbox verification must survive restart");
Pass("verified inbox lookup is read-only and keeps its staged input");

await reopened.WriteFinalizedAsync(imported, Sign(pending), token);
var durableBytes = await File.ReadAllBytesAsync(importedFinalPath);
await StageInbox(inbox, Sign(pending with { Amount = 0.009m }));
var conflictingInbox = await reopened.LookupAsync(imported, token);
Require(conflictingInbox?.Observations.SequenceEqual(importedOutcome!.Observations) == true &&
    (await File.ReadAllBytesAsync(importedFinalPath)).SequenceEqual(durableBytes),
    "conflicting or duplicate inbox must not supersede the first finalization");
await File.WriteAllBytesAsync(importedFinalPath, new byte[] { 0 });
Require(await reopened.LookupAsync(imported, token) is null &&
    (await File.ReadAllBytesAsync(importedFinalPath)).SequenceEqual(new byte[] { 0 }),
    "corrupt immutable finalization must hold and the inbox must not repair it");
await File.WriteAllBytesAsync(importedFinalPath, Array.Empty<byte>());
Require(await reopened.LookupAsync(imported, token) is null &&
    new FileInfo(importedFinalPath).Length == 0,
    "unreadable finalized evidence is not an absent receipt");
Pass("duplicate staging and corrupt immutable finalization cannot overwrite accepted evidence");

const string boundedOutput = "Reviewed café response.";
var retained = await ObserveAndStageDebitAsync(boundedOutput);
var outputPath = Path.Combine(directory, $"{Digest(Encoding.UTF8.GetBytes(boundedOutput))}.response");
var expectedRef = Path.Combine(directory, $"{retained.Dispatch:N}.response-ref");
Require(await ((IEngineeringOutputStore)store).ReadAsync(retained.Dispatch, token) == boundedOutput &&
    (await reopened.LookupAsync(retained, token)) is { RetainedEngineeringOutputVerified: true, Outcome: ProviderTerminalOutcome.Succeeded },
    "exact valid successful response must survive restart as verified retained output");
Require(!File.Exists(Path.Combine(directory, $"{retained.Dispatch:N}.dedicated-metered-debit")),
    "verifying retained output and staged debit must remain read-only");
const string differentOutput = "different repeat response";
await Reject(() => journal.WriteObservedAsync(retained, permitSha256, receipt, ProviderTerminalOutcome.Succeeded,
    usage, 0.01m, token, differentOutput));
Require(!File.Exists(Path.Combine(directory, $"{Digest(Encoding.UTF8.GetBytes(differentOutput))}.response")),
    "conflicting response replay must not stage additional output");
Pass("exact bounded retained output is verified only with independently signed debit");

await File.WriteAllTextAsync(outputPath, "altered response");
var altered = await reopened.LookupAsync(retained, token);
Require(altered is { RetainedEngineeringOutputVerified: false } &&
    altered.Observations.Any(row => row.Resource.Kind == ResourceKind.MonetarySpend && row.Amount == final.Amount),
    "tampered response must not promote protected work, while the signed debit remains authoritative");
File.Delete(expectedRef);
Require(await reopened.LookupAsync(retained, token) is { RetainedEngineeringOutputVerified: false },
    "missing response locator must not promote protected work");
Pass("missing or tampered retained response preserves only signed monetary evidence");

var oversized = await ObserveAndStageDebitAsync(new string('é', 33));
var invalidUtf8 = await ObserveAndStageDebitAsync(new string((char)0xD800, 1));
var failed = await ObserveAndStageDebitAsync("failed output", ProviderTerminalOutcome.Failed);
foreach (var unusable in new[] { oversized, invalidUtf8, failed })
    Require(!File.Exists(Path.Combine(directory, $"{unusable.Dispatch:N}.response-ref")) &&
        await reopened.LookupAsync(unusable, token) is { RetainedEngineeringOutputVerified: false },
        "failed, oversize UTF-8, or invalid UTF-16 result must not stage an output");
Pass("failed, oversized, or invalid UTF-8 responses cannot stage protected output");

var conflict = dispatch with { Dispatch = Guid.NewGuid() };
await ((IEngineeringOutputStore)store).StageAsync(conflict.Dispatch, "different root artifact", token);
await journal.WriteObservedAsync(conflict, permitSha256, receipt, ProviderTerminalOutcome.Succeeded,
    usage, 0.01m, token, "intended response");
await StageInbox(Path.Combine(directory, $"{conflict.Dispatch:N}.dedicated-metered-debit-inbox"),
    Sign(final with { Dispatch = conflict }));
Require(await reopened.LookupAsync(conflict, token) is { RetainedEngineeringOutputVerified: false },
    "conflicting existing output must not block debit or be promoted");
Pass("staged output conflict retains definitive accounting without promoting output");

async Task<ProviderDispatchBinding> ObserveAndStageDebitAsync(string response,
    ProviderTerminalOutcome terminal = ProviderTerminalOutcome.Succeeded)
{
    var selected = dispatch with { Dispatch = Guid.NewGuid() };
    await journal.WriteObservedAsync(selected, permitSha256, receipt, terminal, usage, 0.01m, token, response);
    Require(await reopened.LookupAsync(selected, token) is null, "retained output alone does not settle or promote");
    await StageInbox(Path.Combine(directory, $"{selected.Dispatch:N}.dedicated-metered-debit-inbox"),
        Sign(final with { Dispatch = selected, Outcome = terminal }));
    return selected;
}
Console.WriteLine("V09.1 dedicated metered outcome journal: 13 passed, 0 failed, 0 skipped.");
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
static async Task StageInbox(string path, QualifiedGateway.Envelope envelope)
{
    if (OperatingSystem.IsWindows())
        throw new PlatformNotSupportedException();
    await using var file = new FileStream(path, new FileStreamOptions
    {
        Access = FileAccess.Write, Mode = FileMode.Create, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
    });
    await JsonSerializer.SerializeAsync(file, envelope, QualifiedGateway.Json);
    file.Flush(flushToDisk: true);
}
QualifiedGateway.Envelope Sign(DedicatedMeteredOutcomeJournal.FinalizedDebit record, ECDsa? signer = null)
{
    var data = JsonSerializer.SerializeToUtf8Bytes(record, QualifiedGateway.Json);
    return new(1, "ES256", data, (signer ?? reconcile).SignData(data, HashAlgorithmName.SHA256,
        DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
}
