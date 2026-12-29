using System.Runtime.InteropServices;
using System.Text.Json;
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
    using var signIn = configuration.SignInDirectory is { } home ? new GuardSignIn(home, TimeProvider.System) : null;
    if (signIn is not null)
    {
        handlers[GuardOperation.Token] = signIn.TokenAsync;
        handlers[GuardOperation.Status] = signIn.StatusAsync;
        handlers[GuardOperation.SignOut] = signIn.SignOutAsync;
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
