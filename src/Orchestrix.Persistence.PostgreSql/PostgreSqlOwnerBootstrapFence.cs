using System.Data;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Observability;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IOwnerBootstrapFenceStore
{
    public Task<Guid?> CurrentOwnerFenceAsync(Guid owner, CancellationToken token) =>
        ReadAsync<Guid?>(async (db, ct) =>
        {
            using var cmd=db.Command("SELECT owner_id,receipt_id FROM orchestration.bootstrap_owner_fence ORDER BY revision DESC LIMIT 1");
            await using var reader=await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            if (reader.GetGuid(0)!=owner) throw new InvalidOperationException("Configured owner differs from the active bootstrap fence.");
            return reader.GetGuid(1);
        },token);

    // Kept inside the scheduler transaction: an old process cannot commit after a newer
    // acknowledged activation, even if its filesystem authority is on a stale host.
    private static async Task<bool> OwnerFenceCurrentAsync(Session db,Guid owner,Guid receipt,CancellationToken ct) =>
        await db.ScalarAsync("""
            SELECT owner_id=$1 AND receipt_id=$2 FROM orchestration.bootstrap_owner_fence ORDER BY revision DESC LIMIT 1
            """,ct,Uuid(owner),Uuid(receipt)) is true;

    public Task<bool> AdvanceOwnerFenceAsync(OwnerBootstrapFence fence,CancellationToken token)
    {
        if (fence.Owner==Guid.Empty || fence.Receipt==Guid.Empty || fence.Previous==Guid.Empty ||
            !Digest(fence.Revision) || !Digest(fence.OperatorDigest)) throw new ArgumentException("Invalid bootstrap authority fence.");
        return UseAsync(async (connection,committing,ct)=>
        {
            await using var transaction=await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
            var db=new Session(connection,transaction);
            await CheckSchedulingFormatAsync(db,true,ct);
            long priorVersion=0;
            Guid? prior=null;
            using(var cmd=db.Command("SELECT revision,owner_id,receipt_id,declaration_sha256,operator_sha256 FROM orchestration.bootstrap_owner_fence ORDER BY revision DESC LIMIT 1"))
            await using(var reader=await cmd.ExecuteReaderAsync(ct))
            {
                if(await reader.ReadAsync(ct))
                {
                    if(reader.GetGuid(1)!=fence.Owner) return false;
                    priorVersion=reader.GetInt64(0); prior=reader.GetGuid(2);
                    if(prior==fence.Receipt) return reader.GetString(3)==fence.Revision && reader.GetString(4)==fence.OperatorDigest;
                }
            }
            if(prior!=fence.Previous || priorVersion==long.MaxValue) return false;
            await RequireOneAsync(db,"""
                INSERT INTO orchestration.bootstrap_owner_fence(revision,owner_id,receipt_id,previous_receipt,declaration_sha256,operator_sha256)
                VALUES($1,$2,$3,$4,$5,$6)
                """,ct,Big(priorVersion+1),Uuid(fence.Owner),Uuid(fence.Receipt),Uuid(fence.Previous),Text(fence.Revision),Text(fence.OperatorDigest));
            var now=await DirectoryClockAsync(db,ct);
            await AppendOperationalEventsAsync(db,[SecurityEvent(SecurityDecision.AuthorityAllowed,null,null,null,null,null,now) with {
                Governance=new(GovernanceRule.MembershipAuthority,GovernanceOutcome.Changed,fence.Receipt,
                    ArtifactDigest:fence.OperatorDigest,PolicyDigest:fence.Revision){Recipient=fence.Owner}
            }],ct);
            committing(); await transaction.CommitAsync(ct);return true;
        },token);
        static bool Digest(string value)=>value is {Length:64} && value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    }
}
