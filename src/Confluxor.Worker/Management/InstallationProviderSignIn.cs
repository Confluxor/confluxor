using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Confluxor.Core.Observability;

namespace Confluxor.Worker.Management;

/// <summary>The separate credential guard. It owns the provider grant and performs every credential operation.
/// No member can carry a credential, sign-in address, account identifier or custody path.
/// An implementation gives the guard's revision as a lowercase SHA-256 digest and every time in UTC.</summary>
internal interface IProviderSignInGuard
{
    Task<ProviderSignInStatus> ReadAsync(CancellationToken token);

    /// <summary>Requests one operation. The guard applies a repeated operation once, until it restarts.
    /// Null means that the expected revision is stale, or that the operation conflicts with the current state or an earlier one.</summary>
    Task<ProviderSignInStatus?> RequestAsync(ProviderSignInRequest request, CancellationToken token);
}

internal enum ProviderSignInAction { SignIn, Confirm, Cancel, SignOut }
/// <summary>Sign-in, confirm and sign-out carry a new operation and the revision that the owner saw.
/// Cancel names the operation of the sign-in to end, and no revision.</summary>
internal sealed record ProviderSignInRequest(ProviderSignInAction Action, Guid Operation, string? ExpectedRevision);
/// <summary>An open request that the owner still has to finish. The kind is sign-in or confirm.</summary>
internal sealed record ProviderSignInAttempt(string Kind, Guid Operation, DateTimeOffset ExpiresAtUtc);
internal sealed record ProviderSignInResult(string Kind, Guid Operation, string Result);
internal sealed record ProviderSignInStatus(string Revision, string State, DateTimeOffset? ConfirmByUtc,
    ProviderSignInAttempt? Attempt, ProviderSignInResult? LastAttempt, string? RemoteSignOut, bool ActivationPending = false)
{
    /// <summary>An unrecognized or contradictory report is unavailable. It is never shown as signed out.</summary>
    internal bool Valid => InstalledCredentialReferences.IsDigest(Revision) &&
        State is "signed-out" or "signed-in" or "confirmation-needed" or "sign-in-needed" or "signing-out" &&
        (RemoteSignOut is null || (RemoteSignOut is "confirmed" or "unconfirmed") && State is "signed-out" or "signing-out") &&
        (ConfirmByUtc is null || ConfirmByUtc.Value.Offset == TimeSpan.Zero && State != "signed-out") &&
        (Attempt is null || Attempt.Kind is "sign-in" or "confirm" && Attempt.Operation != Guid.Empty && Attempt.ExpiresAtUtc.Offset == TimeSpan.Zero && State != "signing-out") &&
        (LastAttempt is null || LastAttempt.Kind is "sign-in" or "confirm" && LastAttempt.Operation != Guid.Empty && LastAttempt.Operation != Attempt?.Operation &&
            LastAttempt.Result is "completed" or "cancelled" or "timed-out" or "declined" or "different-account" or "failed");
}

internal sealed partial class InstallationManagementApi
{
    internal const string SenderServiceVariable = "CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_SENDER_SERVICE_FILE";
    internal const string ProviderSignInRead = "installation.providers.sign-in.read";
    internal const string ProviderSignInManage = "installation.providers.sign-in.manage";
    internal const string ProviderSignInReadScope = "platform:providers:sign-in:read";
    internal const string ProviderSignInManageScope = "platform:providers:sign-in:manage";
    private const string ProviderSignInPath = "/api/v1/platform/providers/sign-in";
    private static readonly TimeSpan ProviderSignInDeadline = TimeSpan.FromSeconds(5);

    private sealed record ProviderSignInCommand([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        string? ExpectedRevision = null);
    private sealed record ProviderSignInView(int Version, string Revision, string State, DateTimeOffset? ConfirmByUtc,
        ProviderSignInAttempt? Attempt, ProviderSignInResult? LastAttempt, string? RemoteSignOut, bool ActivationPending);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
    [JsonSerializable(typeof(ProviderSignInCommand))]
    [JsonSerializable(typeof(ProviderSignInView))]
    private sealed partial class ProviderSignInWire : JsonSerializerContext;

    private static async Task<GenerationReply> ProviderSignInLifecycle(HttpContext context, string? effect, IProviderSignInGuard guard,
        GovernanceAttribution decision, Func<GovernanceAttribution, bool, Task> record,
        Func<GovernanceAttribution, bool, Task> recordCompleted, Func<bool> current, Func<IDisposable> hold)
    {
        ProviderSignInRequest? request = null;
        if (effect is not null)
        {
            if (await ReadProviderChange(context, ProviderSignInWire.Default.ProviderSignInCommand) is not { Version: 1 } input ||
                input.Operation == Guid.Empty ||
                (effect == "cancel" ? input.ExpectedRevision is not null : !InstalledCredentialReferences.IsDigest(input.ExpectedRevision)))
                return await Refuse(400, GovernanceOutcome.Denied);
            request = new(effect switch
            {
                "start" => ProviderSignInAction.SignIn,
                "confirm" => ProviderSignInAction.Confirm,
                "cancel" => ProviderSignInAction.Cancel,
                "sign-out" => ProviderSignInAction.SignOut,
                _ => throw new InvalidOperationException("Unknown provider sign-in action.")
            }, input.Operation, input.ExpectedRevision);
            decision = decision with { Request = input.Operation };
        }
        using var grantLease = hold();
        if (!current()) return await Refuse(403, GovernanceOutcome.Denied);
        // The guard can act before a response is lost, so the journal keeps this intent when the outcome is uncertain.
        if (request is not null) await record(decision with { Outcome = GovernanceOutcome.Unconfirmed }, true);
        if (!current()) return await Refuse(403, GovernanceOutcome.Denied);
        ProviderSignInStatus? status;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(ProviderSignInDeadline);
        try
        {
            status = await (request is null ? Read() : guard.RequestAsync(request, deadline.Token)).WaitAsync(deadline.Token);
            async Task<ProviderSignInStatus?> Read() => await guard.ReadAsync(deadline.Token);
        }
        catch (Exception error) when (error is not OutOfMemoryException && !context.RequestAborted.IsCancellationRequested)
        {
            return await Unavailable();
        }
        // The guard has answered, so a disconnect does not cancel the entry for its answer.
        if (status is null)
        {
            if (request is null) return await Unavailable();
            await recordCompleted(decision with { Outcome = GovernanceOutcome.Conflict }, false);
            return new(409);
        }
        if (!status.Valid) return await Unavailable();
        // The effect is recorded before delivery, which can still be refused.
        if (request is not null) await recordCompleted(decision with { Outcome = GovernanceOutcome.Resolved }, true);
        return new(200, JsonSerializer.SerializeToUtf8Bytes(new ProviderSignInView(1, status.Revision, status.State,
            status.ConfirmByUtc, status.Attempt, status.LastAttempt, status.RemoteSignOut,
            status.ActivationPending), ProviderSignInWire.Default.ProviderSignInView), request?.Operation);

        async Task<GenerationReply> Refuse(int code, GovernanceOutcome outcome)
        {
            await record(decision with { Outcome = outcome }, false);
            return new(code);
        }
        async Task<GenerationReply> Unavailable() =>
            request is null ? await Refuse(503, GovernanceOutcome.Unavailable) : new(503);
    }
}
