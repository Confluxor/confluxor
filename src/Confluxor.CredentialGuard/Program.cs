using System.Runtime.InteropServices;
using System.Text.Json;
using Confluxor.CertificateLists;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;

if (args is not ["serve", var settings])
{
    Console.Error.WriteLine("Usage: Confluxor.CredentialGuard serve SETTINGS");
    return 2;
}
try
{
    if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    var configuration = GuardConfiguration.Load(settings);
    // A diagnostic connection could read the credential from memory.
    if (PosixPrivateStorage.User != configuration.GuardUserId ||
        Environment.GetEnvironmentVariable("DOTNET_EnableDiagnostics") != "0")
        throw new InvalidOperationException();

    var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    void Stop(PosixSignalContext signal) { signal.Cancel = true; stop.TrySetResult(); }
    using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
    using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
    // An operation that is not listed is answered with "unavailable".
    var handlers = new Dictionary<GuardOperation, GuardHandler>();
    GuardExit? exit = null; // A sign-out ends its calls.
    Func<HttpMessageHandler>? transport = null; // The guard's own connection rules.
    if (configuration.RevocationListDirectory is { } folder)
    {
        var lists = new StoredCertificateLists(folder); // Refuses a missing folder, and one that its group or others may write.
        transport = () => GuardRenewal.Transport(lists: lists.Read);
    }
    using var proofKey = configuration.ProofKeyDirectory is { } keys ? new GuardProofKey(keys) : null;
    using var signIn = configuration.SignInDirectory is { } home ? new GuardSignIn(home, TimeProvider.System, transport,
        signedOut: () => exit?.CloseAll(), callsClosed: () => exit?.ClosedAsync() ?? Task.CompletedTask) : null;
    using var portal = signIn is null ? null : new GuardPortal(signIn, new(signIn, TimeProvider.System, transport),
        new(configuration.OwnerApprovalKey!, configuration.Proof!.Deployment, TimeProvider.System), TimeProvider.System);
    if (signIn is not null && portal is not null)
    {
        var proof = new GuardProof(configuration.Proof!, Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), proofKey!, signIn, signIn.Confirmed, TimeProvider.System, transport);
        exit = proof.Exit;
        handlers[GuardOperation.Token] = signIn.TokenAsync;
        handlers[GuardOperation.Announce] = exit.AnnounceAsync;
        handlers[GuardOperation.Connect] = exit.ConnectAsync;
        handlers[GuardOperation.Renew] = proof.RenewAsync;
        foreach (var operation in new[] { GuardOperation.Status, GuardOperation.SignIn, GuardOperation.Confirm, GuardOperation.Cancel,
            GuardOperation.SignOut, GuardOperation.Challenge, GuardOperation.Approve, GuardOperation.Decline })
            handlers[operation] = portal.HandleAsync;
    }
    await using var door = GuardFrontDoor.Open(configuration.SocketDirectory, configuration.Callers, handlers);
    await stop.Task;
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException or
    UnauthorizedAccessException or ArgumentException or NotSupportedException)
{
    Console.Error.WriteLine("The credential guard refused to start.");
    return 1;
}
