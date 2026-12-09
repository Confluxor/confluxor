using System.Security.Cryptography;
using System.Text;

namespace Orchestrix.Core.Workflows;

/// <summary>Only the deployment's public engineering stops. Credentials, long-lived exceptions and money are separate authorities.</summary>
public sealed record InstallationStopPolicy(bool AdmissionEnabled, bool DispatchEnabled, bool PublicationEnabled, string[] DisabledProviders)
{
    // Declarations predating qualified gateway IDs can start with punctuation.
    public static bool ValidProviderReference(string? value) =>
        Scheduling.WorkspaceProviderPolicy.ValidProvider(value) ||
        value is { Length: > 0 and <= 128 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public bool Valid => DisabledProviders is { Length: <= 128 } &&
        DisabledProviders.All(ValidProviderReference) &&
        string.Join(',', DisabledProviders).Length <= 4096 && DisabledProviders.Distinct(StringComparer.Ordinal).Count() == DisabledProviders.Length;

    public string Revision => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join('\n', "orchestrix-management-controls-v1", AdmissionEnabled.ToString(), DispatchEnabled.ToString(),
            PublicationEnabled.ToString(), string.Join(',', DisabledProviders.Order(StringComparer.Ordinal))))));

    public bool Within(InstallationStopPolicy outer) => Valid && outer.Valid &&
        (!AdmissionEnabled || outer.AdmissionEnabled) && (!DispatchEnabled || outer.DispatchEnabled) &&
        (!PublicationEnabled || outer.PublicationEnabled) && !outer.DisabledProviders.Except(DisabledProviders, StringComparer.Ordinal).Any();
}

public enum InstallationControlAction : short { Stage = 1, Activate = 2, Rollback = 3 }

public sealed record InstallationControlCommand(Guid Operation, long ExpectedVersion, string ExpectedBase,
    InstallationControlAction Action, long SourceVersion, InstallationStopPolicy? Proposal);

public sealed record InstallationControlEvent(long Version, Guid Operation, Guid Actor, InstallationControlAction Action,
    long SourceVersion, string BaseRevision, InstallationStopPolicy Value);

public sealed record InstallationControlState(long Version, InstallationControlEvent? Selected, InstallationControlEvent? Latest)
{
    public long[] RollbackVersions { get; init; } = [];
}

public interface IInstallationStopPolicyStore
{
    Task<InstallationControlState> ReadStopPolicyAsync(Guid deployment, CancellationToken token);
    Task<(int Status, InstallationControlEvent? Event)> ChangeStopPolicyAsync(Guid deployment, Guid actor, string grantRevision,
        InstallationStopPolicy baseline, InstallationControlCommand command, Func<bool> current, CancellationToken token);
}

public static class InstallationStopPolicyTransitions
{
    public static (int Status, InstallationControlEvent? Event) Decide(InstallationStopPolicy baseline,
        InstallationControlState state, InstallationControlEvent? prior, InstallationControlEvent? source, Guid actor,
        InstallationControlCommand command)
    {
        if (actor == Guid.Empty || command.Operation == Guid.Empty || !baseline.Valid || command.ExpectedVersion < 0 ||
            command.ExpectedBase is not { Length: 64 } || command.ExpectedBase.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
            !Enum.IsDefined(command.Action) || command.SourceVersion < 0 ||
            (command.Action == InstallationControlAction.Stage ? command.SourceVersion != 0 || command.Proposal is not { Valid: true }
                : command.Proposal != null)) return (400, null);
        if (command.ExpectedBase != baseline.Revision) return (409, null);
        if (prior != null)
        {
            var same = prior.Actor == actor && prior.Action == command.Action && prior.BaseRevision == command.ExpectedBase &&
                prior.Version - 1 == command.ExpectedVersion && prior.SourceVersion == command.SourceVersion &&
                (command.Proposal == null || prior.Value.Revision == command.Proposal.Revision);
            return same ? (200, prior) : (409, null);
        }
        if (state.Version != command.ExpectedVersion || state.Version == long.MaxValue) return (409, null);
        var value = command.Action switch
        {
            InstallationControlAction.Stage => command.Proposal,
            InstallationControlAction.Activate when source is { Action: InstallationControlAction.Stage } &&
                source.Version == command.SourceVersion && source.BaseRevision == command.ExpectedBase => source.Value,
            InstallationControlAction.Rollback when state.Selected != null && command.SourceVersion == 0 => baseline,
            InstallationControlAction.Rollback when source != null && source.Action != InstallationControlAction.Stage &&
                state.Selected != null && source.Version == command.SourceVersion && source.Version < state.Selected.Version => source.Value,
            _ => null
        };
        if (value == null) return (409, null);
        if (!value.Within(baseline)) return (422, null);
        return (201, new(state.Version + 1, command.Operation, actor, command.Action, command.SourceVersion,
            command.ExpectedBase, value with { DisabledProviders = value.DisabledProviders.Order(StringComparer.Ordinal).ToArray() }));
    }
}
