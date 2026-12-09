using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Orchestrix.Worker.Management;

var root = Directory.CreateTempSubdirectory("orchestrix-epochs-");
var cases = 0;
const string scope = "identity:read";
const string issuer = "https://issuer.invalid";
var principal = Guid.NewGuid();
using var original = RSA.Create(2048);
using var next = RSA.Create(2048);
var firstProfile = Profile(original,"original");
var nextProfile = Profile(next,"replacement");
byte[] firstRoots = Encoding.UTF8.GetBytes("pinned synthetic root bundle v1");
byte[] nextRoots = Encoding.UTF8.GetBytes("pinned synthetic root bundle v2");
var marker = Path.Combine(root.FullName,"credential-epoch.json");
string[] names = ["IDENTITY_FILE","IDENTITY_VERSIONS","DB_CA_FILE","DB_CA_VERSIONS","TLS_VERSIONS","CERT_PEM","KEY_PEM","WINDOWS_CERT_SHA256"];
foreach(var name in names) Set(name,null);
try
{
    Set("IDENTITY_VERSIONS",root.FullName);
    Set("DB_CA_VERSIONS",root.FullName);
    WriteArtifact(firstProfile,"identity.json"); WriteArtifact(nextProfile,"identity.json");
    WriteArtifact(firstRoots,"roots.pem"); WriteArtifact(nextRoots,"roots.pem");
    var first = Epoch(1, firstProfile,firstRoots);
    var auth = Identity(first);
    Check("current issuer and signing key authorize the enrolled principal",Admits(auth,original,"original"));
    Check("unenrolled future signing key denied",!Admits(auth,next,"replacement"));
    Check("old VerifyFull root bytes selected",Roots(first).SequenceEqual(firstRoots));
    Set("IDENTITY_FILE", Path.Combine(root.FullName,"alternate.json"));
    Refused("ambiguous identity sources refused",()=>EpochArtifactMount.Identity(first));
    Set("IDENTITY_FILE",null);
    Set("DB_CA_FILE", Path.Combine(root.FullName,"ambient.pem"));
    Refused("ambient database trust cannot override a version",()=>EpochArtifactMount.DatabaseTrust(first));
    Set("DB_CA_FILE",null);
    Check("missing epoch cannot select identity",Fails(()=>EpochArtifactMount.Identity(null)));
    File.WriteAllText(marker,"{}");
    Check("old identity refused after fence even on an existing connection",!Admits(auth,original,"original"));
    Check("withdrawn identity is no longer a verified workspace user",!auth.IsVerifiedUser(principal));
    Refused("fenced runtime cannot reopen its former root bundle",()=>Roots(first));
    var replacement = Epoch(2,nextProfile,nextRoots);
    var active = Identity(replacement);
    Check("replacement admits newly enrolled key",Admits(active,next,"replacement"));
    Check("replacement denies former key",!Admits(active,original,"original"));
    Check("replacing key material under the same key identifier is refused",!Admits(active,original,"replacement"));
    Check("replacement root bytes selected",Roots(replacement).SequenceEqual(nextRoots));
    File.WriteAllBytes(EpochArtifactMount.Identity(replacement)!, firstProfile);
    Refused("wrong profile bytes under an approved name refused",()=>Identity(replacement));
    var prior = Epoch(3,firstProfile,firstRoots);
    Check("confirmed rollback admits independently restaged original identity",Admits(Identity(prior),original,"original"));
    Check("rollback cannot revive an old process",!Admits(auth,original,"original"));
    Check("replacement process loses authority at rollback",!Admits(active,next,"replacement"));
    Check("rollback selects original root bundle",Roots(prior).SequenceEqual(firstRoots));
    File.WriteAllBytes(EpochArtifactMount.DatabaseTrust(prior)!,nextRoots);
    Refused("same-path trust-root substitution refused",()=>Roots(prior));
    Set("TLS_VERSIONS",root.FullName);
    Refused("target without a management TLS epoch cannot load a mounted listener",()=>ManagementHost.LoadEpochListener(prior));
    Set("IDENTITY_VERSIONS",Path.Combine(root.FullName,".","untrusted"));
    Refused("noncanonical version mount refused",()=>EpochArtifactMount.Identity(prior));
    Console.WriteLine($"Credential mount checks: {cases} passed, 0 failed, 0 skipped.");
}
finally
{
    foreach(var name in names) Set(name,null);
    root.Delete(true);
}

byte[] Profile(RSA rsa,string id) => JsonSerializer.SerializeToUtf8Bytes(new {Resource="fixture",MaximumLifetimeSeconds=300,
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
CredentialEpochFence Epoch(int generation,byte[] profile,byte[] roots)
{
    var bytes=JsonSerializer.SerializeToUtf8Bytes(new {version=1,generation,phase="active",artifacts=new Dictionary<string,string>
        {["oidc"]=Pin(profile),["postgres-trust"]=Pin(roots)}});
    File.WriteAllBytes(marker,bytes);
    return new(marker,Pin(bytes));
}
void WriteArtifact(byte[] bytes,string name)
{
    var directory=Directory.CreateDirectory(Path.Combine(root.FullName,Pin(bytes)));
    File.WriteAllBytes(Path.Combine(directory.FullName,name),bytes);
}
static byte[] Roots(CredentialEpochFence epoch)
{
    using var trust=epoch.OpenApprovedPublicArtifact("postgres-trust",EpochArtifactMount.DatabaseTrust(epoch)!,256*1024);
    using var bytes=new MemoryStream();
    trust.CopyTo(bytes);
    return bytes.ToArray();
}
static ManagementIdentity Identity(CredentialEpochFence epoch)=>ManagementIdentity.LoadEpoch(EpochArtifactMount.Identity(epoch)!,epoch,null);
static string Pin(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
static string Encode(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
static void Set(string name,string? value)=>Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_"+name,value);
static bool Fails(Action operation)
{
    try {operation();return false;}
    catch(InvalidOperationException){return true;}
}
void Refused(string label,Action operation)=>Check(label,Fails(operation));
void Check(string label,bool test)
{
    if(!test)throw new InvalidDataException(label);
    Console.WriteLine("PASS "+label);
    cases++;
}
