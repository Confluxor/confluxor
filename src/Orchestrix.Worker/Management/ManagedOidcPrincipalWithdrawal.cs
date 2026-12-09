using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace Orchestrix.Worker.Management;

internal static partial class ManagedOidcCutover
{
    private const string WithdrawalObservation = "orchestrix-management-oidc-principal-v1";

    private sealed record WithdrawalJournal(int Version, string Epoch, int Generation, string Approval, string Artifact,
        string Revocations, string Witnesses, Guid Principal, string Observation, bool Confirmed);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(WithdrawalJournal))]
    private sealed partial class WithdrawalJsonContext : JsonSerializerContext;

    private static string ObserveWithdrawal(string root, SafeFileHandle directory, JsonElement state,
        JsonElement withdrawal, JsonElement approvalDocument, string approval, string witnessesPath)
    {
        RequireVersion(withdrawal, 3);
        var profile = Text(state.GetProperty("artifacts"), "oidc");
        var floor = Text(withdrawal, "revocations");
        var principal = Text(withdrawal, "principal");
        if (Text(approvalDocument, "operation") != "management-oidc-withdraw-principal" ||
            Text(approvalDocument, "revocations") != floor ||
            !Guid.TryParseExact(principal, "D", out var identity) || identity == Guid.Empty ||
            !Guid.TryParseExact(Text(approvalDocument, "principal"), "D", out var approvedPrincipal) || approvedPrincipal != identity ||
            Text(state.GetProperty("priorArtifacts"), "oidc") != profile)
            throw new InvalidDataException("The observation differs from the fenced principal withdrawal.");
        var managed = ManagedOidcConfiguration.Read(state.GetProperty("managementOidc"));
        var generation = state.GetProperty("generation").GetInt32();
        if (Read(directory, $"credential-{generation}-active.json") is { } checkpoint)
        {
            using var committed = JsonDocument.Parse(checkpoint, StrictJson);
            var active = committed.RootElement;
            if (Text(active, "phase") != "active" || active.GetProperty("generation").GetInt32() != generation ||
                Text(active.GetProperty("artifacts"), "oidc") != profile || Text(active, "oidcRevocations") != floor)
                throw new InvalidDataException("The committed checkpoint differs from the fenced withdrawal.");
        }

        var name = $"credential-{generation}-oidc-principal.json";
        var expected = new WithdrawalJournal(1, Text(approvalDocument, "epoch"), generation, approval, profile, floor,
            ManagedOidcConfiguration.Digest(Text(approvalDocument, "witnesses")), identity, WithdrawalObservation, false);
        if (Read(directory, name) is { } saved)
        {
            using var envelope = JsonDocument.Parse(saved, StrictJson);
            RequireVersion(envelope.RootElement, 10);
            var previous = envelope.RootElement.Deserialize(WithdrawalJsonContext.Default.WithdrawalJournal) ??
                throw new InvalidDataException("Missing principal withdrawal evidence.");
            if (previous with { Approval = expected.Approval, Witnesses = expected.Witnesses, Confirmed = false } != expected)
                throw new InvalidDataException("A different principal withdrawal owns the journal.");
            if (previous.Confirmed)
                return previous.Approval == expected.Approval && previous.Witnesses == expected.Witnesses
                    ? ManagedOidcConfiguration.Seal(saved)
                    : throw new InvalidDataException("The confirmed withdrawal retains its original observation.");
        }

        var (before, after) = ManagementIdentity.RequireManagedOidcFloor(managed, Text(state, "oidcRevocations"), floor, null);
        using var witnesses = ReadApproved(witnessesPath, expected.Witnesses, StateLimit);
        var evidence = witnesses.RootElement;
        RequireVersion(evidence, 4);
        var priorTarget = ReadWitness(evidence.GetProperty("priorTarget"));
        var selectedTarget = ReadWitness(evidence.GetProperty("selectedTarget"));
        var control = ReadWitness(evidence.GetProperty("control"));
        Write(root, directory, name, JsonSerializer.SerializeToUtf8Bytes(expected, WithdrawalJsonContext.Default.WithdrawalJournal));
        ManagementIdentity.ObservePrincipalWithdrawal(managed, profile, before, after, identity, priorTarget, selectedTarget, control);
        ManagementIdentity.RequireExactLiveOidcFloor(managed, floor);
        var confirmed = JsonSerializer.SerializeToUtf8Bytes(expected with { Confirmed = true }, WithdrawalJsonContext.Default.WithdrawalJournal);
        Write(root, directory, name, confirmed);
        return ManagedOidcConfiguration.Seal(confirmed);
    }
}
