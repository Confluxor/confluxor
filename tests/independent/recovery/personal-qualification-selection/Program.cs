using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Management;

if (!OperatingSystem.IsMacOS() || args is not [var directory]) return 2;
var owner = Guid.NewGuid();
var now = DateTimeOffset.UtcNow;
var scope = new PersonalProviderQualification(Guid.NewGuid(), Guid.NewGuid(), owner,
    new RouteIdentity("fixture", "model"), new string('A', 64), now, now.AddMinutes(2), 1024);
var selection = new PersonalQualificationApi.Selection(1, owner, scope);
var file = Path.Combine(directory, "qualification.json");
var pin = Write(selection);
if (PersonalQualificationApi.Load(file, pin, owner) != selection)
    throw new InvalidOperationException("The exact personal operation did not round-trip.");
Deny(pin, Guid.NewGuid());
Deny(new string('0', 64), owner);
Deny(Write(selection with { Scope = scope with { ExpiresAt = now.AddMinutes(6) } }), owner);
Deny(Write(selection with { Scope = scope with { OutputTokens = 1025 } }), owner);
Deny(Write(selection with { Scope = scope with { Route = scope.Route with { ReasoningEffort = "alternate" } } }), owner);
Deny(Write(new { selection.Version, selection.Installation, selection.Scope, prompt = "substitution" }), owner);
Console.WriteLine("7 personal qualification selection checks passed.");
return 0;

string Write(object row)
{
    if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
    var bytes = JsonSerializer.SerializeToUtf8Bytes(row, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    File.WriteAllBytes(file, bytes);
    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}

void Deny(string digest, Guid principal)
{
    if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
    try { PersonalQualificationApi.Load(file, digest, principal); }
    catch (Exception failure) when (failure is InvalidDataException or JsonException) { return; }
    throw new InvalidOperationException("The altered qualification selection was accepted.");
}
