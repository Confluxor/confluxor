using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Orchestrix.Worker.Management;

if(OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("POSIX custody order requires a POSIX host.");
var root=Directory.CreateTempSubdirectory("orx-identity-custody-");
var principal=Guid.NewGuid();
const string scope="identity:read",issuer="https://issuer.invalid";
using var rsa=RSA.Create(2048);
var profile=Path.Combine(root.FullName,"identity.json");
var revoked=Path.Combine(root.FullName,"revocations.json");
var alias=Path.Combine(root.FullName,"linked.json");
var checks=0;
void Check(bool observed,string description)
{
    if(!observed)throw new InvalidDataException(description);
    Console.WriteLine("PASS "+description);checks++;
}
void Refused(Action action,string description)
{
    try {action();} catch(IOException){Check(true,description);return;}
    throw new InvalidDataException(description);
}
void Revocations(params Guid[] principals)
{
    var data=JsonSerializer.SerializeToUtf8Bytes(new {Version=1,Issuers=Array.Empty<string>(),Keys=Array.Empty<string>(),Principals=principals});
    File.WriteAllBytes(revoked+".next",data);
    File.Move(revoked+".next",revoked,true);
}
try
{
    Revocations();
    File.WriteAllBytes(profile,Profile(rsa,"test-key",revoked));
    var userMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
    File.SetUnixFileMode(profile,userMode);File.SetUnixFileMode(revoked,userMode);
    var identity=ManagementIdentity.LoadDeployed(profile,null);
    Check(Admits(identity,rsa,"test-key"),"trusted declaration and current revocations admit enrolled signer");
    var pin=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(revoked)));
    var recovered=ManagementIdentity.LoadDeployed(profile,pin);
    Check(Admits(recovered,rsa,"test-key"),"recovery digest selects exact trusted declaration bytes");
    Revocations(principal);
    Check(!Admits(identity,rsa,"test-key") && !Admits(recovered,rsa,"test-key"),"atomic live revocation withdraws both existing boundaries");
    Revocations();
    File.SetUnixFileMode(revoked,userMode|UnixFileMode.GroupWrite);
    Check(!Admits(identity,rsa,"test-key"),"grant recheck with externally writable revocation data refuses signer");
    Refused(()=>ManagementIdentity.LoadDeployed(profile,null),"startup refuses externally writable revocation data");
    File.SetUnixFileMode(revoked,userMode);
    File.CreateSymbolicLink(alias,profile);
    Refused(()=>ManagementIdentity.LoadDeployed(alias,null),"startup refuses symbolic link to trust declaration");
    File.SetUnixFileMode(profile,userMode|UnixFileMode.OtherWrite);
    Refused(()=>ManagementIdentity.LoadDeployed(profile,null),"startup refuses externally writable issuer and principal declaration");
    File.SetUnixFileMode(profile,userMode);
    Check(Admits(ManagementIdentity.LoadDeployed(profile,null),rsa,"test-key"),"restored trusted public configuration can be read by a new runtime");
}
finally {root.Delete(true);}
Console.WriteLine($"POSIX identity custody checks: {checks} passed, 0 failed, 0 skipped.");

byte[] Profile(RSA rsa,string id,string revocations) => JsonSerializer.SerializeToUtf8Bytes(new {Resource="fixture",MaximumLifetimeSeconds=300,RevocationFile=revocations,
    Transport="Classical",Signature="Classical",Issuers=new[]{new {Issuer=issuer,Provider="auth0",Clients=new[]{"human"},
    Keys=new[]{new {Id=id,PublicKeyPem=rsa.ExportSubjectPublicKeyInfoPem()}}}},Links=new[]{new {Issuer=issuer,Subject="user",PrincipalId=principal,Kind="User"}}});
bool Admits(ManagementIdentity id,RSA rsa,string kid)
{
    var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var header=Encode(JsonSerializer.SerializeToUtf8Bytes(new {typ="at+jwt",alg="RS256",kid}));
    var payload=Encode(JsonSerializer.SerializeToUtf8Bytes(new {iss=issuer,sub="user",client_id="human",aud="fixture",scope,iat=now,exp=now+90}));
    var signature=rsa.SignData(Encoding.ASCII.GetBytes(header+"."+payload),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
    return id.Authorize("Bearer "+header+"."+payload+"."+Encode(signature),scope,ApiIdentityKind.User,CryptoEvidence.VerifiedClassical)?.PrincipalId==principal;
}
static string Encode(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
