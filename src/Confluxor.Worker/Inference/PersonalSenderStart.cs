using System.Net.Sockets;
using System.Runtime.Versioning;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>
/// What a personal sender under its own account starts with: the installer's settings and public route. Both are read once.
/// Whoever replaces them must start the sender again.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class PersonalSenderStart
{
    private PersonalSenderStart(PersonalSenderService service, PersonalSenderRoute route, TimeProvider clock) =>
        (Service, Route, Proofs) = (service, route, new(route, clock));

    internal PersonalSenderService Service { get; }
    internal PersonalSenderRoute Route { get; }
    /// <summary>The general proofs that arrive with the requests. They decide whether the route is current.</summary>
    internal PersonalProofSource Proofs { get; }

    /// <summary>Reads both files, or throws when they do not describe the same sender or this program is not that sender.</summary>
    internal static PersonalSenderStart Load(string servicePath, string routePath, TimeProvider clock, uint installer = 0)
    {
        var service = PersonalSenderService.Load(servicePath, installer);
        var route = PersonalSenderRoute.Load(routePath, installer);
        return service.Permits(route.Sender, route.Installation, service.SenderDirectory, PosixPrivateStorage.User)
            ? new(service, route, clock) : throw new InvalidDataException("The personal sender's installed files do not match.");
    }

    internal PersonalGuardedRoute Guard(Func<Func<Socket, Uri, HttpMessageHandler>> prepare) =>
        new(Service, Route.Trust.Binding, Proofs.Verifier, new PersonalGuardClient(Service), prepare);

    /// <summary>Only the offline checks name another client.</summary>
    internal PersonalGuardedRoute Guard(Func<Socket, Uri, HttpMessageHandler> transport, PersonalGuardClient? guard = null) =>
        new(Service, Route.Trust.Binding, Proofs.Verifier, guard ?? new PersonalGuardClient(Service), transport);
}
