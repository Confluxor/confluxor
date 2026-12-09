using Orchestrix.Worker.Management;

var identity = ManagementIdentity.LoadEpoch(args[2], new CredentialEpochFence(args[0], args[1]), null);
Console.WriteLine("ready");
while (Console.ReadLine() is { } bearer)
{
    var actor = identity.Authorize("Bearer " + bearer, "identity:read", ApiIdentityKind.User, CryptoEvidence.VerifiedClassical);
    Console.WriteLine(actor is null ? "denied" : "allowed");
}
