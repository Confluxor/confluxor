using System.Security.Cryptography;
using System.Text;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

/// <summary>One exact rule supplied by trusted host composition. No rule is eligible in the stock host.</summary>
internal sealed class GuardrailExceptionPolicy(Guid workspace, string rule, string operation, int version, int durationSeconds,
    PostgreSqlOrchestrationPersistence store)
{
    internal string Consequence => FormattableString.Invariant($"For {durationSeconds} seconds, the selected owner can request the selected diagnostic in this workspace. Its financial exposure is zero and it has no external effects.");

    internal async Task<GuardrailDecision?> DecideAsync(ApiActor actor, string selectedRule,
        GuardrailExceptionInput input, Func<bool> currentOwner, CancellationToken token)
    {
        if (actor.Kind != ApiIdentityKind.User || actor.PrincipalId == Guid.Empty ||
            input.Workspace != workspace || workspace == Guid.Empty || selectedRule != rule ||
            GuardrailExceptionApi.Consequence(rule) is not null ||
            durationSeconds is < 1 or > 300 || input.Operation != operation || input.Request == Guid.Empty || version <= 0 ||
            input.Reason != "diagnostic-verification")
            return null;

        var action = input.Action switch
        {
            "preview" when input.Grant == Guid.Empty && input.Acknowledgement is null => GuardrailRequestKind.Preview,
            "activate" when input.Request == input.Grant && input.Acknowledgement == Consequence => GuardrailRequestKind.Activate,
            "use" when input.Grant != Guid.Empty && input.Request != input.Grant &&
                input.Acknowledgement == Consequence => GuardrailRequestKind.Use,
            "revoke" when input.Request == input.Grant && input.Acknowledgement == Consequence
                => GuardrailRequestKind.Revoke,
            _ => (GuardrailRequestKind?)null
        };
        if (!action.HasValue) return null;

        return await store.RecordGuardrailRequestAsync(Bind(action.Value, actor, input), currentOwner, token);
    }

    internal Task<string?> RunDiagnosticAsync(ApiActor actor, GuardrailExceptionInput input, Func<bool> currentOwner,
        Func<string> diagnostic, CancellationToken token) =>
        store.RunGuardrailDiagnosticAsync(Bind(GuardrailRequestKind.Use, actor, input), currentOwner, diagnostic, token);

    private GuardrailRequest Bind(GuardrailRequestKind kind, ApiActor actor, GuardrailExceptionInput input)
    {
        // The reason and consequence are deterministic policy values, never caller text.
        var binding = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            FormattableString.Invariant($"orchestrix-exception-v1\n{workspace:D}\n{actor.PrincipalId:D}\n{rule}\n{operation}\n{version}\n{input.Reason}\n{Consequence}"))));
        return new(kind, workspace, actor.PrincipalId, rule, operation, version,
            input.Request, input.Grant, binding, durationSeconds);
    }
}

internal sealed record GuardrailExceptionInput(string Action, Guid Workspace, string Operation,
    Guid Request, Guid Grant, string Reason, string? Acknowledgement);
