"""Verify the stock identity loader enforces the independently supplied recovery cutoff."""
from pathlib import Path
import subprocess
import tempfile
import unittest
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[3]
PROGRAM = r"""
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Worker.Management;

var directory = args[0];
var config = Path.Combine(directory, "identity.json");
var revocations = Path.Combine(directory, "revocations.json");
var issuer = "https://synthetic.invalid/";
Guid withdrawn = Guid.NewGuid(), retained = Guid.NewGuid();
using var key = RSA.Create(2048);
void Identity(string? file) => File.WriteAllText(config, JsonSerializer.Serialize(new
{
    Resource = "fixture", MaximumLifetimeSeconds = 300, Transport = "Classical", Signature = "Classical",
    Issuers = new[] { new { Issuer = issuer, Provider = "auth0", Clients = new[] { "fixture" },
        Keys = new[] { new { Id = "fixture", PublicKeyPem = key.ExportSubjectPublicKeyInfoPem() } } } },
    Links = new[] { new { Issuer = issuer, Subject = "withdrawn", PrincipalId = withdrawn, Kind = "User" },
                    new { Issuer = issuer, Subject = "retained", PrincipalId = retained, Kind = "User" } },
    RevocationFile = file
}));
void Withdraw(params Guid[] principals)
{
    var pending = revocations + ".new";
    File.WriteAllText(pending, JsonSerializer.Serialize(new
    { Version = 1, Issuers = Array.Empty<string>(), Keys = Array.Empty<string>(), Principals = principals }));
    File.Move(pending, revocations, overwrite: true);
}

var loader = typeof(ManagementIdentity).GetMethod("Load", BindingFlags.Static | BindingFlags.NonPublic,
    [typeof(string), typeof(string)])!;
var verified = typeof(ManagementIdentity).GetMethod("IsVerifiedUser", BindingFlags.Instance | BindingFlags.NonPublic)!;
ManagementIdentity Load(string digest) => (ManagementIdentity)loader.Invoke(null, [config, digest])!;
bool Eligible(ManagementIdentity identity, Guid principal) => (bool)verified.Invoke(identity, [principal])!;
void Denied(Action action)
{
    try { action(); }
    catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException or IOException) { return; }
    throw new InvalidOperationException("Recovery accepted invalid authority.");
}
void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

Withdraw(withdrawn);
var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(revocations)));
Identity(null);
Denied(() => Load(digest));
Identity(revocations);
Denied(() => Load("invalid-digest"));
Withdraw();
Denied(() => Load(digest));
Withdraw(withdrawn);
var identity = Load(digest);
Require(!Eligible(identity, withdrawn) && Eligible(identity, retained), "Cutoff membership was not enforced.");
Withdraw(withdrawn, retained);
Require(!Eligible(identity, retained), "Live withdrawal was ignored.");
Withdraw(retained);
Require(!Eligible(identity, withdrawn) && !Eligible(identity, retained), "Rolled-back authority was accepted.");
File.Delete(revocations);
Require(!Eligible(identity, retained), "Missing authority was accepted.");
Console.WriteLine("Authoritative recovery cutoff passed.");
"""


class RecoveredRevocations(unittest.TestCase):
    def test_authoritative_recovery_cutoff(self):
        with tempfile.TemporaryDirectory(prefix="orchestrix-recovery-identity-") as temporary:
            folder = Path(temporary).resolve()
            project = folder / "RecoveryIdentity.csproj"
            worker = escape(str(ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"))
            project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
<ItemGroup><ProjectReference Include="{worker}" /></ItemGroup>
</Project>""")
            (folder / "Program.cs").write_text(PROGRAM)
            result = subprocess.run(["dotnet", "run", "--project", project, "--disable-build-servers",
                                     "-p:BuildInParallel=false", "--", folder],
                                    cwd=ROOT, capture_output=True, text=True, timeout=180)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertIn("Authoritative recovery cutoff passed.", result.stdout)
