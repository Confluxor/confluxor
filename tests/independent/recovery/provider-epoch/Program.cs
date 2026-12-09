using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Management;

if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("POSIX custody fixture required.");
var root = Directory.CreateTempSubdirectory("provider-epoch-");
var manifest = Path.Combine(root.FullName,"selection.json");
var epochPath = Path.Combine(root.FullName,"credential-epoch.json");
var lockPath = Path.Combine(root.FullName,"rotation.lock");
var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
const string providerId = "fixture";
const string model = "fixture-model";
const string endpoint = "https://127.0.0.1:28443/v1/dispatch";
var certificate = new string('B',64);
var count = 0;
var commitments = new Dictionary<Guid,string>();
try
{
    File.WriteAllText(lockPath,""); File.SetUnixFileMode(lockPath,mode);
    var gateway = CreateGateway();
    var old = Guid.NewGuid(); var replacement = Guid.NewGuid();
    var oldPath = Envelope(old,"synthetic-old");
    Envelope(replacement,"synthetic-next");
    var custody = Select(1,old);
    custody.RequireCoverage([gateway]);
    Check(!Accepts(() => custody.RequireCoverage([])));
    var boundary = new Peer();
    async Task<ExecutionStatus> Call(ProviderEpochCredentials selected)
    {
        await using var registry = new ProviderRegistry();
        gateway.Register(registry,selected);
        var capabilities = registry.ListRegistered().Single().Capabilities;
        var adapter = new GatewayInferenceProvider(gateway,capabilities,() => boundary,() =>
            throw new InvalidOperationException("An epoch must never acquire the ambient credential.")) { EpochCredentials = selected };
        var request = ExecutionRequest.ForPureInference("synthetic",model,TimeSpan.FromSeconds(5)) with
            { AuthorityExpiresAt=DateTimeOffset.UtcNow.AddMinutes(1) };
        // As in the existing adapter fixture, supply the synthetic scheduler scope without changing Core authority.
        typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request,
            new ScheduledProviderScope(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),"task","revision"));
        return (await adapter.ExecuteAsync(request,new(ExecutionMode.PureInference),null)).Status;
    }
    Check(await Call(custody) == ExecutionStatus.RateLimited && boundary.Observed.SequenceEqual(["synthetic-old"]));
    using (custody.HoldInvocation())
    {
        using var gate = PosixPrivateStorage.OpenLockFile(root.FullName,"rotation.lock");
        Check(!PosixPrivateStorage.TryLock(gate));
    }
    using (var gate = PosixPrivateStorage.OpenLockFile(root.FullName,"rotation.lock"))
    {
        PosixPrivateStorage.Lock(gate);
        Check(!Accepts(() => { using var denied = custody.HoldInvocation(); }));
    }
    File.WriteAllText(epochPath,"{\"version\":1,\"generation\":2,\"phase\":\"fenced\"}");
    Check(await Call(custody) != ExecutionStatus.RateLimited && boundary.Observed.Count == 1);
    var fresh = Select(2,replacement);
    Check(!Accepts(() => custody.Read(providerId,model,gateway.CredentialVariable)));
    Check(!Accepts(() => fresh.Read("other",model,gateway.CredentialVariable)));
    Check(await Call(fresh) == ExecutionStatus.RateLimited && boundary.Observed.SequenceEqual(["synthetic-old","synthetic-next"]));
    var rollback = Select(3,old);
    Check(!Accepts(() => fresh.Read(providerId,model,gateway.CredentialVariable)));
    Check(await Call(rollback) == ExecutionStatus.RateLimited && boundary.Observed[^1] == "synthetic-old");
    Check(!Accepts(() => Envelope(old,"synthetic-substitution")));
    var original = File.ReadAllBytes(oldPath);
    File.WriteAllBytes(oldPath,File.ReadAllBytes(Path.Combine(root.FullName,replacement.ToString("N")+".cred")));
    Check(await Call(rollback) != ExecutionStatus.RateLimited && boundary.Observed.Count == 3);
    File.WriteAllBytes(oldPath,original);
    Check(await Call(rollback) == ExecutionStatus.RateLimited && boundary.Observed.Count == 4);
    File.SetUnixFileMode(oldPath,mode | UnixFileMode.GroupRead);
    Check(await Call(rollback) != ExecutionStatus.RateLimited && boundary.Observed.Count == 4);
    File.Delete(oldPath);
    Check(await Call(rollback) != ExecutionStatus.RateLimited && boundary.Observed.Count == 4);
    File.CreateSymbolicLink(oldPath,Path.Combine(root.FullName,replacement.ToString("N")+".cred"));
    Check(await Call(rollback) != ExecutionStatus.RateLimited && boundary.Observed.Count == 4);
    Console.WriteLine($"Provider custody checks: {count} passed, 0 failed, 0 skipped.");

    ProviderEpochCredentials Select(int generation,Guid id)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new {version=1,routes=new[]{new {provider=providerId,model,
            binding=gateway.CredentialVariable,credentialVersion=id,commitment=commitments[id]}}});
        File.WriteAllBytes(manifest,bytes);
        var active = JsonSerializer.SerializeToUtf8Bytes(new {version=1,generation,phase="active",
            artifacts=new {provider=Convert.ToHexStringLower(SHA256.HashData(bytes))}});
        File.WriteAllBytes(epochPath,active);
        return new(new(epochPath,Convert.ToHexStringLower(SHA256.HashData(active))),manifest,root.FullName);
    }
}
finally { root.Delete(true); }

QualifiedGateway CreateGateway()
{
    var now=DateTimeOffset.UtcNow;
    using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var anchor=Path.Combine(root.FullName,"authority.der");
    File.WriteAllBytes(anchor,key.ExportSubjectPublicKeyInfo());
    var payload=JsonSerializer.SerializeToUtf8Bytes(new {version=1,contract="orchestrix-inference-v1",provider=providerId,model,
        funding="local",endpoint,certificateSha256=certificate,recipient="fixture",location="inside",enforcement="contained-offline-v1",
        healthy=true,modelReady=true,assessmentSha256=new string('A',64),localMemoryMiB=256,maximumConcurrent=1,
        priceVersion="fixture-v1",currency="USD",maximumUsd=0,prepaidBalanceUsd=(decimal?)null,inputBytes=4096,inputTokens=4096,outputTokens=128,outputBytes=512,
        verifiedAt=now,statusExpiresAt=now.AddMinutes(5),expiresAt=now.AddMinutes(10),
        observations=new[]{"first","second"}.Select(fixture=>new {fixture,reviewVersion="v1",reviewedAt=now,latencyMs=1,totalTokens=5,passed=true})});
    var path=Path.Combine(root.FullName,"qualification.json");
    File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new {version=1,algorithm="ES256",payload,signature=
        key.SignData(payload,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation)}));
    return QualifiedGateway.Load(path,anchor);
}
string Envelope(Guid id,string token)
{
    var path=Path.Combine(root.FullName,id.ToString("N")+".cred");
    using var input = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new {provider=providerId,endpoint,certificateSha256=certificate,token}));
    commitments[id] = ProviderCredentialVersion.Stage(root.FullName,id,input);
    return path;
}
static bool Accepts(Action action)
{
    try { action(); return true; }
    catch (Exception error) when (error is InvalidOperationException or InvalidDataException or IOException) { return false; }
}
void Check(bool value)
{
    if (!value) throw new InvalidDataException($"Provider custody check {count+1} failed.");
    count++;
}
sealed class Peer : HttpMessageHandler
{
    public List<string> Observed { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        if (!request.RequestUri!.IsLoopback || request.Headers.Authorization?.Parameter is not {} current)
            throw new InvalidDataException("Synthetic recipient binding.");
        Observed.Add(current);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
    }
}
