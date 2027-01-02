using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>
/// The Worker's connection from the portal's ChatGPT sign-in to the credential guard. The Worker runs as the
/// installation owner, so the guard accepts these requests from it. No answer holds a credential, a sign-in link or an
/// account identifier, and an answer in any other form is refused.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class PersonalGuardSignIn(PersonalGuardClient guard, bool activationPending) : IProviderSignInGuard
{
    internal const string SettingsVariable = InstallationManagementApi.SenderServiceVariable;
    // The portal's own deadline. The guard answers each of these requests without waiting for OpenAI.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    internal bool ActivationPending => activationPending;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true
    };

    private sealed record Named(Guid Operation);
    private sealed record Change(Guid Operation, string Revision);
    private sealed record Open(string Kind, Guid Operation, long Deadline);
    private sealed record Ended(string Kind, Guid Operation, string Result);
    private sealed record Status(string Revision, string State, long? ConfirmBy, Open? Attempt, Ended? LastAttempt, string? RemoteSignOut);

    /// <summary>
    /// The guard for this Worker, or null: then there is no sign-in route. The page needs a managed, account-backed
    /// personal installation, because only its sessions receive the sign-in scopes. Settings that cannot be trusted,
    /// that name another installation, or that stand beside the sender which keeps its own token stop the start.
    /// </summary>
    internal static PersonalGuardSignIn? Select(Func<string, string?> environment, bool managedAccount, Guid? deployment, uint user,
        uint installer = 0)
    {
        if (environment(SettingsVariable) is not { } path || !managedAccount) return null;
        // That sender would keep sending after the guard has reported signed out.
        if (environment("CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_DIRECTORY") is not null)
            throw Refused("The personal credential guard cannot be used while the sender that keeps its own token is configured.");
        var service = PersonalSenderService.Load(path, installer);
        if (service.Deployment != deployment || service.OwnerUserId != user)
            throw Refused("The personal sender settings belong to another installation or owner.");
        var routeFile = environment(PersonalCatalogueSelection.SenderRouteVariable);
        if (routeFile is not null)
        {
            var route = PersonalSenderRoute.Load(routeFile, installer);
            if (!Matches(service, route.Installation, route.Sender.SenderUid))
                throw Refused("The personal sender route and the sender settings name different senders.");
        }
        // Without a route the sender is not set up yet. The route is read at start, so activation needs a restart.
        return new(new PersonalGuardClient(service), routeFile is null);

        static InvalidOperationException Refused(string message) => new(message);
    }

    /// <summary>Whether the route's sender is the one whose guard the settings name.</summary>
    internal static bool Matches(PersonalSenderService service, PersonalSenderInstallation installation, uint senderUser) =>
        installation == new PersonalSenderInstallation(service.Deployment, service.Profile) && senderUser == service.SenderUserId;

    public Task<ProviderSignInStatus> ReadAsync(CancellationToken token) => AskAsync("status", null, token);

    public async Task<ProviderSignInStatus?> RequestAsync(ProviderSignInRequest request, CancellationToken token)
    {
        var (operation, details) = request.Action switch
        {
            ProviderSignInAction.SignIn => ("sign-in", (object)new Change(request.Operation, request.ExpectedRevision!)),
            ProviderSignInAction.Confirm => ("confirm", new Change(request.Operation, request.ExpectedRevision!)),
            ProviderSignInAction.SignOut => ("sign-out", new Change(request.Operation, request.ExpectedRevision!)),
            ProviderSignInAction.Cancel => ("cancel", new Named(request.Operation)),
            _ => throw new InvalidOperationException("Unknown provider sign-in action.")
        };
        try { return await AskAsync(operation, details, token); }
        catch (PersonalGuardRefusal refusal) when (refusal.Reason is "guard-outdated" or "guard-conflict") { return null; }
    }

    private async Task<ProviderSignInStatus> AskAsync(string operation, object? details, CancellationToken token)
    {
        var answer = await guard.OwnerAsync(operation, details, Limit, token);
        try
        {
            if (answer.ValueKind == JsonValueKind.Object && answer.Deserialize<Status>(Json) is { } status)
                return new(status.Revision, status.State, status.ConfirmBy is { } confirmBy ? Utc(confirmBy) : null,
                    status.Attempt is { } open ? new(open.Kind, open.Operation, Utc(open.Deadline)) : null,
                    status.LastAttempt is { } ended ? new(ended.Kind, ended.Operation, ended.Result) : null, status.RemoteSignOut,
                    activationPending);
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException) { }
        throw new PersonalGuardRefusal(PersonalGuardRefusal.InvalidAnswer);

        static DateTimeOffset Utc(long milliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
    }
}
