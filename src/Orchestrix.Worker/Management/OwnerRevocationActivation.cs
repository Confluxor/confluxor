using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static class OwnerRevocationActivation
{
    // This namespace and the OwnerPrincipal receipt field isolate revocations from installation grants.
    private static string Ledger(string declaration) => declaration + ".bootstrap-owner-v1";
    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static (string Revision, Func<VerifiedApiToken, Guid, bool> Allows) ReadDeclaration(string path)
    {
        using var source=OperatingSystem.IsWindows()?WindowsManagementStorage.OpenPrivateFile(path):PosixPrivateStorage.OpenDeploymentFile(path);
        if(source.Length is < 1 or > 65536) throw new InvalidDataException("Invalid owner revocation declaration size.");
        var bytes=new byte[(int)source.Length];
        source.ReadExactly(bytes);
        if(source.ReadByte()!= -1) throw new InvalidDataException("Owner revocation declaration changed.");
        // Authorize with the very bytes whose digest was checked; the mutable pathname
        // cannot supply a different revocation set between check and use.
        return (Digest(bytes), ManagementIdentity.ReadRevocationDecision(bytes));
    }

    internal sealed class Lease(IDisposable lockHandle,string declaration,InstallationGrantActivation.Receipt receipt, Func<VerifiedApiToken, Guid, bool> allows) : IDisposable
    {
        internal InstallationGrantActivation.Receipt Receipt { get; }=receipt;
        internal bool Allows(VerifiedApiToken token, Guid principal) => allows(token, principal);
        internal bool Current()
        {
            try {return ReadDeclaration(declaration).Revision == Receipt.Revision;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) {return false;}
        }
        public void Dispose()=>lockHandle.Dispose();
    }

    internal static Lease HoldCurrent(ManagementIdentity identity)
    {
        var declaration=identity.OwnerRevocationFile ?? throw new InvalidDataException("Missing owner revocation declaration.");
        var owner=identity.Owner?.Principal ?? throw new InvalidDataException("Missing owner binding.");
        var path=Ledger(declaration);
        var handle=InstallationGrantActivation.Hold(path,writer:false);
        try
        {
            var active=InstallationGrantActivation.Active(path,Guid.Empty,owner);
            var verified = ReadDeclaration(declaration);
            if(active==null || verified.Revision != active.Revision) throw new InvalidDataException("Owner revocation activation is unavailable.");
            return new(handle,declaration,active,verified.Allows);
        }
        catch {handle.Dispose();throw;}
    }

    internal static async Task<Guid> Activate(ManagementIdentity identity,string expected,string approved,IOwnerBootstrapFenceStore store,CancellationToken token)
    {
        var declaration=identity.OwnerRevocationFile ?? throw new InvalidDataException("Missing owner revocation declaration.");
        var owner=identity.Owner?.Principal ?? throw new InvalidDataException("Missing owner binding.");
        var path=Ledger(declaration);
        using var handle=InstallationGrantActivation.Hold(path,writer:true);
        var prior=InstallationGrantActivation.Active(path,Guid.Empty,owner);
        var database=await store.CurrentOwnerFenceAsync(owner,token);
        // A prior partially committed activation is recoverable only by retrying its exact
        // approval. A new declaration must never skip an authoritative database transition.
        if(database!=prior?.Id && (prior==null || prior.Revision!=approved || database!=prior.Previous))
            throw new InvalidDataException("Reconcile the exact prior owner activation.");
        var id=InstallationGrantActivation.ActivateLocked(path,Guid.Empty,owner,expected,approved,()=>ReadDeclaration(declaration).Revision);
        var active=InstallationGrantActivation.Active(path,Guid.Empty,owner);
        if(active==null || active.Id!=id || active.Revision!=ReadDeclaration(declaration).Revision ||
            !await store.AdvanceOwnerFenceAsync(new(owner,id,active.Previous,active.Revision,Digest(Encoding.UTF8.GetBytes(active.Operator))),token))
            throw new InvalidDataException("Owner activation has not received database acknowledgment.");
        // Read the original declaration again to catch an out-of-band replacement during the DB commit.
        if(active.Revision!=ReadDeclaration(declaration).Revision) throw new InvalidDataException("Owner declaration changed during acknowledgment.");
        return id;
    }

    internal static async Task<int> Run(string[] args)
    {
        try
        {
            if(args is not (["activate",_,_,_] or ["status",_])) throw new InvalidDataException();
            var profile=args[1];
            if(!Path.IsPathFullyQualified(profile) || profile!=Path.GetFullPath(profile)) throw new InvalidDataException();
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var configured=Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_IDENTITY_FILE");
            if(configured!=profile) throw new InvalidDataException("Use the configured management identity profile.");
            var epochPath=Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_CREDENTIAL_EPOCH_FILE");
            var pin=Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_CREDENTIAL_EPOCH_SHA256");
            if((epochPath==null)!=(pin==null)) throw new InvalidDataException();
            var epoch=epochPath==null?null:new CredentialEpochFence(epochPath,pin!);
            var recovery=Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_RECOVERY_REVOCATIONS_SHA256");
            using var input=OperatingSystem.IsWindows()?WindowsManagementStorage.OpenPrivateFile(profile):PosixPrivateStorage.OpenDeploymentFile(profile);
            if(input.Length is < 1 or > 262144) throw new InvalidDataException();
            var bytes=new byte[(int)input.Length];
            input.ReadExactly(bytes);
            if(input.ReadByte()!=-1) throw new InvalidDataException();
            if(epoch?.Selects("oidc")==true) epoch.RequireArtifact("oidc",bytes);
            var identity=ManagementIdentity.Load(new MemoryStream(bytes),recovery);
            var databaseProfile=Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_CLARIFICATION_DB");
            if(databaseProfile is not ("portable" or "portable-test-loopback")) throw new InvalidDataException("A configured management database is required.");
            await using var db=ManagementHost.CreateClarificationDatabase(databaseProfile=="portable-test-loopback",false,epoch);
            var store=new PostgreSqlOrchestrationPersistence(db);
            Guid receipt;
            if(args[0]=="activate") receipt=await Activate(identity,args[2],args[3],store,deadline.Token);
            else
            {
                using var lease=HoldCurrent(identity);
                receipt=lease.Receipt.Id;
                if(await store.CurrentOwnerFenceAsync(identity.Owner!.Principal,deadline.Token)!=receipt) throw new InvalidDataException();
            }
            Console.WriteLine(receipt.ToString("D"));
            return 0;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or
            ArgumentException or JsonException or PostgreSqlPersistenceException or OperationCanceledException)
        {
            Console.Error.WriteLine("Owner revocation activation has not been confirmed. Check the exact receipt, private declaration and database.");
            return 2;
        }
    }
}
