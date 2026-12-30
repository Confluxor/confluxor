using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.CredentialGuard;

/// <summary>
/// Keeps the ChatGPT sign-in in one private file, renews it and ends it. Only the access token ever leaves, and only to
/// the sender.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GuardSignIn : IDisposable
{
    internal const string FileName = "chatgpt.json";
    internal const string AccountFileName = "chatgpt-account.json";
    internal const string EndingFileName = "chatgpt-signing-out.json"; // While it is there, a sign-out is not finished.
    internal const string SignedOut = "signed-out", SignedIn = "signed-in", SignInNeeded = "sign-in-needed", SigningOut = "signing-out";
    private const string StagedName = "." + FileName + ".stage"; // The name that PublishReceipt uses while it writes.
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(15), LongestWait = TimeSpan.FromMinutes(5), Again = TimeSpan.FromSeconds(1);

    private readonly Lock gate = new();
    private readonly SafeFileHandle folder;
    private readonly TimeProvider clock;
    private readonly Func<HttpMessageHandler> transport;
    private readonly Action? signedOut;
    private readonly GuardAccountApproval? approval;
    private readonly Func<Task>? callsClosed;
    private readonly CancellationTokenSource stopping = new();
    private Task? ending;
    private bool signingOut; // Until the calls are closed and the file is gone.
    private bool noted; // The file says that a renewal was sent.
    private GuardSession? session;
    private bool unusable; // There is a file, but it cannot be trusted.
    private GuardAccount? account;
    private bool accountDamaged;
    private Task? renewal;
    private int change; // Counts sign-ins and sign-outs, so that a renewal never overwrites a later one.
    private (DateTimeOffset Failed, long Counter, TimeSpan Wait)? retry;
    private bool closed;
    private TimeSpan wait = FirstWait;

    /// <summary>Opens the private folder, or throws <see cref="IOException"/> when it is not private or already in use.</summary>
    internal GuardSignIn(string directory, TimeProvider clock, Func<HttpMessageHandler>? transport = null, Action? signedOut = null,
        GuardAccountApproval? approval = null, Func<Task>? callsClosed = null)
    {
        this.callsClosed = callsClosed;
        this.clock = clock;
        this.transport = transport ?? (() => GuardRenewal.Transport());
        this.signedOut = signedOut;
        this.approval = approval;
        folder = PosixPrivateStorage.OpenDirectory(directory); // Also refuses extra macOS access rules.
        try
        {
            PosixPrivateStorage.Lock(folder);
            PosixPrivateStorage.RemoveReceipt(folder, StagedName);
            account = Load<GuardAccount>(AccountFileName, out accountDamaged);
            if (account is { Valid: false }) (account, accountDamaged) = (null, true);
            session = Load<GuardSession>(FileName, out unusable);
            if (session is not null && (!session.Valid || account?.Host != session.Host || account.Client != session.Client ||
                account.AccountSha256 != session.Account))
                (session, unusable) = (null, true);
            using var note = PosixPrivateStorage.OpenReceipt(folder, EndingFileName); // Any file with this name counts. An unsafe one stops the start.
            if (note is null) return;
            (var leaving, session) = (session, null);
            signingOut = true;
            ending = End(leaving, noteSaved: true);
        }
        catch { folder.Dispose(); throw; }
    }

    /// <summary>Whether the access token lasts for a whole call.</summary>
    internal bool Covers(DateTimeOffset deadline)
    {
        lock (gate) return Usable is { } current && deadline <= current.Expires;
    }

    /// <summary>The registration for a new sign-in, and the number that <see cref="Accept"/> takes.</summary>
    internal (GuardAccount Account, int Change) Prepare()
    {
        lock (gate)
        {
            if (accountDamaged) throw new InvalidDataException("The ChatGPT account record is damaged.");
            if (account is null) SaveAccount(GuardAccount.New());
            // Another account gets its own registration at OpenAI.
            return (Approval(account!) is null ? account! : account! with { Client = null }, change);
        }
    }

    internal bool Keep(GuardSession next) => Accept(next, null) == NewSignInResult.Done;

    /// <summary>
    /// Saves a completed sign-in in place of any earlier one. Another account needs an administrator's approval. A
    /// sign-out or another sign-in since the given number wins.
    /// </summary>
    internal NewSignInResult Accept(GuardSession next, int? since)
    {
        if (!next.Valid || next.Renewing) throw new InvalidDataException("The ChatGPT sign-in is invalid.");
        var another = false;
        try
        {
            lock (gate)
            {
                if (accountDamaged || signingOut || since is not null && since != change) return NewSignInResult.Failed;
                var record = account ?? new GuardAccount(1, next.Host);
                if (record.Host != next.Host) return NewSignInResult.AnotherAccount;
                if ((record.AccountSha256 ?? next.Account) != next.Account) // The hash also covers the installation and the client.
                {
                    if (Approval(record) is not { } used) return NewSignInResult.AnotherAccount;
                    record = record with { UsedApproval = used };
                    another = true;
                }
                // The record goes first. If the guard stops in between, the old sign-in no longer matches and is not used.
                record = record with { Client = next.Client, AccountSha256 = next.Account, EndedAtProvider = null };
                if (record != account)
                {
                    (session, unusable) = (null, true);
                    change++; // From here on, a running renewal cannot bring the earlier account back, even if saving fails.
                    SaveAccount(record);
                }
                Save(next);
                session = next;
                unusable = noted = false;
                change++;
                retry = null;
                wait = FirstWait;
            }
            return NewSignInResult.Done;
        }
        finally { if (another) signedOut?.Invoke(); } // The earlier account's calls end.
    }

    /// <summary>Handles the sender's "token". It renews the token first when it might not last for a whole call.</summary>
    /// <remarks>A stopping guard does not cancel a renewal, because its answer would be lost. The renewal has its own limit.</remarks>
    internal async Task<GuardReply> TokenAsync(GuardRequest request, CancellationToken token)
    {
        if (request.Details is not null) return GuardReply.Refused(GuardRefusal.InvalidRequest);
        return await CurrentAsync() is var (current, _)
            ? GuardReply.Done(JsonSerializer.SerializeToElement(new
                { accessToken = current.AccessToken, expiresUnixMs = current.Expires.ToUnixTimeMilliseconds() }))
            : GuardReply.Refused(GuardRefusal.Unavailable);
    }

    /// <summary>The sign-in with a token that works now, and the number that <see cref="IsCurrent"/> takes. Null without one.</summary>
    internal async Task<(GuardSession Session, int Change)?> CurrentAsync()
    {
        Task? running;
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (!closed && renewal is null or { IsCompleted: true } && session is { Renewing: false } current && now >= current.RenewAt && MayTry(now))
                renewal = Renew(current, change);
            running = renewal;
        }
        if (running is not null) await running;
        lock (gate)
            return Working is { } current ? (current, change) : null;
    }

    /// <summary>Whether it is still the same sign-in and its token still works: no sign-out, no new sign-in and no lost renewal since.</summary>
    internal bool IsCurrent(int number)
    {
        lock (gate) return Working is not null && number == change;
    }

    /// <summary>What the owner may know about the sign-in, and the number that <see cref="IsCurrent"/> takes.</summary>
    internal (string State, int Change, DateTimeOffset? Confirmed, string? Email, string? Account, bool? EndedAtProvider) View()
    {
        lock (gate)
            return (signingOut ? SigningOut : session is null && !unusable && !accountDamaged ? SignedOut : Usable is null ? SignInNeeded : SignedIn,
                change, Usable?.Confirmed, Usable?.Email, account?.AccountSha256, session is null && !unusable && !signingOut ? account?.EndedAtProvider : null);
    }

    /// <summary>When the owner confirmed the app limit and "credits off" for exactly this sign-in, or null.</summary>
    internal DateTimeOffset? Confirmed(int number)
    {
        lock (gate) return number == change ? Usable?.Confirmed : null;
    }

    /// <summary>Saves the owner's confirmation. False when that sign-in is over or the file cannot be written.</summary>
    internal bool Confirm(int number, DateTimeOffset at)
    {
        lock (gate)
        {
            if (Usable is not { } current || number != change) return false;
            var next = current with { Confirmed = at };
            try { Save(next with { Renewing = noted }); } // A running renewal keeps its note in the file.
            catch (IOException) { return false; }
            session = next;
            return true;
        }
    }

    /// <summary>The account hash for the proof, or null when that sign-in or its token is over. It is the same hash as the sender's grant binding today.</summary>
    internal string? AccountBinding(int number, string provider, string model)
    {
        lock (gate)
            return Working is { } current && number == change ? Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new[] { provider, model, current.Host, current.Client, current.Subject }))) : null;
    }

    /// <summary>
    /// Forgets the sign-in at once and ends every call. When the calls are closed, it ends the session at OpenAI and then
    /// removes the file, whether OpenAI confirmed or not. A note on the disk makes the next start finish this first. It
    /// never waits for a renewal.
    /// </summary>
    internal Task SignOut()
    {
        Task mine;
        lock (gate)
        {
            if (signingOut) return ending!;
            if (session is null && !unusable && !accountDamaged)
            {
                change++; // Nothing is left to end, and the earlier answer stays. A sign-in that is still open must not be saved.
                return Task.CompletedTask;
            }
            // After an unclear renewal nobody knows which refresh token counts, so the end of the session cannot be confirmed.
            (var leaving, session) = (noted ? null : Usable, null);
            signingOut = true;
            change++;
            mine = ending = End(leaving, noteSaved: false);
        }
        signedOut?.Invoke();
        return mine;
    }

    private async Task End(GuardSession? leaving, bool noteSaved)
    {
        // After a restart OpenAI may already have confirmed, so that only the files are left. A new sign-out never reuses an answer.
        bool? confirmed = noteSaved && account?.EndedAtProvider == true ? true : null;
        while (true)
        {
            try
            {
                if (!noteSaved)
                {
                    // A sign-in that could not be saved leaves the earlier answer in the file. After a restart it would look like this one's.
                    lock (gate) if (account?.EndedAtProvider is not null) SaveAccount(account with { EndedAtProvider = null });
                    PosixPrivateStorage.PublishReceipt(folder, EndingFileName, "{}"u8);
                    PosixPrivateStorage.Sync(folder);
                    noteSaved = true;
                }
                await Task.Yield(); // Ending the calls comes first, and the lock is free meanwhile.
                if (callsClosed is not null) await callsClosed().WaitAsync(stopping.Token);
                confirmed ??= leaving is { Renewing: false } && await GuardRevocation.SendAsync(leaving, transport, stopping.Token);
                lock (gate)
                {
                    stopping.Token.ThrowIfCancellationRequested();
                    if (account is not null) SaveAccount(account with { EndedAtProvider = confirmed });
                    PosixPrivateStorage.RemoveReceipt(folder, StagedName);
                    PosixPrivateStorage.RemoveReceipt(folder, FileName);
                    PosixPrivateStorage.Sync(folder);
                    PosixPrivateStorage.RemoveReceipt(folder, EndingFileName);
                    PosixPrivateStorage.Sync(folder);
                    unusable = signingOut = false;
                    return;
                }
            }
            catch (IOException) { Console.Error.WriteLine("Credential guard could not remove the sign-in yet."); }
            await Task.Delay(Again, stopping.Token);
        }
    }

    // Open calls keep their token while a renewal runs. New requests for a token wait for its result.
    private GuardSession? Usable => session is { Renewing: false } ? session : null;
    private GuardSession? Working => Usable is { } current && clock.GetUtcNow() < current.Expires ? current : null;

    // Starts inside the lock, so the first part is one step with the decision to renew.
    private async Task Renew(GuardSession current, int mine)
    {
        try
        {
            Save(current with { Renewing = true });
            noted = true;
        }
        catch (IOException)
        {
            // Without this note a crash could send the same refresh token twice, so nothing is sent.
            WaitLonger();
            return;
        }
        var (result, next) = await Task.Run(() => GuardRenewal.SendAsync(current, clock, transport));
        lock (gate)
        {
            if (mine != change) return;
            if (result == RenewalResult.Lost)
            {
                session = current with { Renewing = true }; // As in the file.
                return;
            }
            if (result == RenewalResult.NotSent) { next = current; WaitLonger(); }
            else { retry = null; wait = FirstWait; }
            session = next = next! with { Confirmed = session!.Confirmed }; // The owner may have confirmed meanwhile.
            // If this fails, the note stays in the file. After a restart the owner must then sign in again.
            noted = false;
            try { Save(next); }
            catch (IOException) { Console.Error.WriteLine("Credential guard could not save the renewed sign-in."); }
        }
    }

    // Two clocks, because the wall clock can be set back and the elapsed-time counter stands still while a Mac sleeps.
    private bool MayTry(DateTimeOffset now) =>
        retry is not var (failed, counter, pause) || now - failed >= pause || clock.GetElapsedTime(counter) >= pause;

    private void WaitLonger()
    {
        retry = (clock.GetUtcNow(), clock.GetTimestamp(), wait);
        wait = wait * 2 < LongestWait ? wait * 2 : LongestWait;
    }

    private void Save(GuardSession next)
    {
        PosixPrivateStorage.PublishReceipt(folder, FileName, JsonSerializer.SerializeToUtf8Bytes(next, GuardMessages.Json));
        PosixPrivateStorage.Sync(folder);
    }

    private void SaveAccount(GuardAccount next)
    {
        PosixPrivateStorage.PublishReceipt(folder, AccountFileName, JsonSerializer.SerializeToUtf8Bytes(next, GuardMessages.Json));
        PosixPrivateStorage.Sync(folder);
        account = next;
    }

    private Guid? Approval(GuardAccount record) =>
        approval?.Current(record.Host) is { } current && current != record.UsedApproval ? current : null;

    private T? Load<T>(string name, out bool damaged) where T : class
    {
        damaged = false;
        try
        {
            using var handle = PosixPrivateStorage.OpenReceipt(folder, name);
            if (handle is null) return null;
            using var file = new FileStream(handle, FileAccess.Read);
            var bytes = new byte[GuardSession.MaximumBytes + 1];
            var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            var saved = length > GuardSession.MaximumBytes ? null : JsonSerializer.Deserialize<T>(bytes.AsSpan(0, length), GuardMessages.Json);
            damaged = saved is null;
            return saved;
        }
        catch (Exception error) when (error is IOException or JsonException)
        {
            damaged = true;
            return null;
        }
    }

    /// <summary>Waits for a running renewal, because its answer replaces the only refresh token. The renewal has its own limit.</summary>
    public void Dispose()
    {
        Task? running, finishing;
        lock (gate) (closed, running, finishing) = (true, renewal, ending);
        try
        {
            running?.Wait();
            stopping.Cancel();
            finishing?.ContinueWith(_ => { }, TaskScheduler.Default).Wait();
        }
        finally { folder.Dispose(); }
    }
}
