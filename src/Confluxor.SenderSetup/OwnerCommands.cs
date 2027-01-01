using System.Diagnostics;
using System.Text.Json;
using Confluxor.Worker.Management;

namespace Confluxor.SenderSetup;

/// <summary>
/// The owner's part of the first sign-in. These commands run as the owner, without sudo. The guard keeps the sign-in, the
/// owner's helper asks for Touch ID, and nothing here ever holds a token.
/// </summary>
internal sealed class OwnerCommands(SetupLayout at, uint owner, GuardClient guard, MacTool ask, TimeSpan? step = null)
{
    internal const string SignIn = "sign-in", Confirm = "confirm";
    private const string Disconnect = "disconnect Confluxor in ChatGPT's settings";
    private readonly TimeSpan step = step ?? TimeSpan.FromMilliseconds(500);

    private sealed record Status(string Revision, string State, Guid? Open, Guid? Last, string? Result, string? RemoteSignOut);

    /// <summary>Asks for a sign-in or a confirmation, lets the owner approve it, and waits for its end.</summary>
    internal void Approve(string kind, string key)
    {
        RequireOwner();
        key = Path.GetFullPath(key);
        if (!File.Exists(key)) throw new SetupException($"The approval key {key} was not found.");
        var now = Look();
        if (now.Open is not null) throw new SetupException("Another request is still open. It ends by itself after a few minutes.");
        if (now.State == "signing-out") throw new SetupException("Signing out has not finished yet. Try again later.");
        if (kind == Confirm && now.State is "signed-out" or "sign-in-needed") throw new SetupException("Sign in first: sender-setup sign-in --key FILE");
        var operation = Begin(kind, now);

        var code = AskForApproval(kind, key, operation);
        if (code != 0)
        {
            // Otherwise the open request would block the next try. The guard ends a confirmation only by itself.
            if (kind == SignIn) guard.Ask("cancel", new { Operation = operation });
            throw new SetupException(code switch
            {
                3 => "The approval key cannot be used. It must be this Mac's key file, which only you can read.",
                4 => "You did not approve the request, or Touch ID was not available.",
                6 => "The browser did not open. Try again.",
                _ => "The guard or the approval helper stopped the request. Try again in a few minutes."
            });
        }
        Status end;
        while ((end = Look()).Open == operation) Thread.Sleep(step); // The guard ends every request after a few minutes.
        if (end.Last != operation) throw new SetupException("The guard has forgotten the request, perhaps after a restart. Try again.");
        if (end.Result != "completed") throw new SetupException(end.Result switch
        {
            "different-account" => "This is another ChatGPT account than the one that was used here before. Sign in with the first account.",
            "declined" => "The sign-in was refused on OpenAI's page.",
            "timed-out" => "The request took too long. Try again.",
            "cancelled" => "The request was cancelled.",
            _ => "The request failed. Try again."
        });
    }

    internal int AskForApproval(string kind, string key, Guid operation)
    {
        if (kind == Confirm) Console.WriteLine("This setup downloads certificate lists regularly. To stop downloads, run sudo sender-setup downloads off");
        return ask(at.OwnerHelper, "chatgpt-approve", key, at.GuardSettings, kind, operation.ToString("D")).Code;
    }

    /// <summary>Signs out. Returns a note for the owner when OpenAI did not confirm it.</summary>
    internal string? SignOut()
    {
        RequireOwner();
        var now = Look();
        if (now.State == "signed-out") throw new SetupException("ChatGPT is not signed in.");
        if (now.State != "signing-out") Begin("sign-out", now);
        for (var began = Stopwatch.GetTimestamp(); (now = Look()).State != "signed-out"; Thread.Sleep(step))
            if (Stopwatch.GetElapsedTime(began) > TimeSpan.FromMinutes(2))
                throw new SetupException($"Signing out has not finished yet. The guard goes on with it. If it never ends, {Disconnect}.");
        return now.RemoteSignOut == "confirmed" ? null : $"The sign-in was deleted on this Mac, but OpenAI did not confirm the end of the session. Also {Disconnect}.";
    }

    /// <summary>The guard's short proof that the sign-in is confirmed. The administrator's finish asks for it.</summary>
    internal string Proof()
    {
        RequireOwner();
        for (var began = Stopwatch.GetTimestamp(); ; Thread.Sleep(step))
        {
            switch (Look().State)
            {
                case "signed-in": break;
                case "confirmation-needed": throw new SetupException("Confirm the sign-in first: sender-setup confirm --key FILE");
                default: throw new SetupException("Sign in first: sender-setup sign-in --key FILE");
            }
            var answer = guard.Ask("renew");
            if (answer.Refused is null && answer.Details.ValueKind == JsonValueKind.Object && answer.Details.TryGetProperty("proof", out var proof) &&
                proof.ValueKind == JsonValueKind.String) return proof.GetString()!;
            // Just after a sign-in or a restart the guard still waits for OpenAI.
            if (Stopwatch.GetElapsedTime(began) > TimeSpan.FromSeconds(45)) throw new SetupException("The guard gives no proof now. Try again later.");
        }
    }

    private void RequireOwner()
    {
        if (PosixPrivateStorage.User != owner) throw new SetupException("Run this without sudo, from the personal account that uses Confluxor.");
    }

    private Guid Begin(string operation, Status now)
    {
        var id = Guid.NewGuid();
        return guard.Ask(operation, new { Operation = id, now.Revision }).Refused switch
        {
            null => id,
            "outdated" or "conflict" => throw new SetupException("Something else has just changed the sign-in, perhaps the portal. Try again."),
            _ => throw Unexpected()
        };
    }

    private Status Look()
    {
        var answer = guard.Ask("status");
        if (answer.Refused is not null) throw Unexpected();
        try
        {
            var (details, attempt, last) = (answer.Details, answer.Details.GetProperty("attempt"), answer.Details.GetProperty("lastAttempt"));
            Guid? Of(JsonElement request) => request.ValueKind == JsonValueKind.Null ? null : request.GetProperty("operation").GetGuid();
            return new(details.GetProperty("revision").GetString()!, details.GetProperty("state").GetString()!, Of(attempt), Of(last),
                last.ValueKind == JsonValueKind.Null ? null : last.GetProperty("result").GetString(), details.GetProperty("remoteSignOut").GetString());
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or FormatException) { throw Unexpected(); }
    }

    private static SetupException Unexpected() => new("The guard refused the request. Run sender-setup status, and check that this account is the owner's.");
}
