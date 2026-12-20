using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    private static async Task<bool> BuildDraftMutationAllowedAsync(Session db, Guid run, string seal,
        bool approval, CancellationToken token, BuildStage effect = BuildStage.PushBranch)
    {
        if ((await ReadCheckpointEventAsync(db, run, false, token))?.Inputs.EngineeringIntent?.Intent is not
            { Policy.BuildPolicy: { } policy } intent) return !await IsUnclassifiedLegacyBuildAsync(db, run, token);

        if (await ReadBuildStageClockAsync(db, intent, policy.Digest(), token) is not { Revoked: false } clock ||
            await db.ScalarAsync("""
                SELECT EXISTS (SELECT FROM orchestration.engineering_stage_outputs
                    WHERE run_id=$1 AND stage=$2 AND job_id=$1 AND output_digest=$3)
                """, token, Uuid(run), Small((short)BuildStage.CreateCommit), Text(seal.ToLowerInvariant())) is not true)
            return false;

        if (!approval)
            return clock is { State: BuildRunState.Publishing } && clock.Deadlines(policy, effect) is not null;

        // Replaying an existing approval is safe and cannot extend a publication deadline.
        if (clock.State is BuildRunState.Publishing or BuildRunState.Published)
            return await db.ScalarAsync("""
                SELECT EXISTS (SELECT FROM orchestration.draft_publication_intents WHERE digest=$1)
                """, token, Text(seal)) is true;

        return clock is { State: BuildRunState.AwaitingApproval, Stage: BuildStage.PushBranch } &&
            clock.ObservedAt < clock.AdmittedAt.AddSeconds(policy.RunSeconds) &&
            (policy.ApprovalSeconds is not { } seconds || clock.ObservedAt < clock.StageAvailableAt.AddSeconds(seconds));
    }

    // The existing draft mutation and this position update share the scheduler writer transaction.
    private static async Task RecordBuildDraftTransitionAsync(Session db, SchedulingMutation? mutation,
        DateTimeOffset now, CancellationToken token)
    {
        var transition = mutation switch
        {
            SchedulingMutation.ApproveDraft approval => (approval.Manifest.Run, BuildStage.PushBranch, BuildRunEventKind.PublicationApproved),
            SchedulingMutation.AdvanceDraft { Stage: DraftContinuationStage.BranchReconciled } branch =>
                (branch.Run, BuildStage.PushBranch, BuildRunEventKind.BranchConfirmed),
            SchedulingMutation.DraftReceipt receipt => (receipt.Run, BuildStage.CreateDraft, BuildRunEventKind.DraftConfirmed),
            _ => ((Guid, BuildStage, BuildRunEventKind)?)null
        };
        if (transition is not { } saved) return;
        var (run, stage, kind) = saved;
        if ((await ReadCheckpointEventAsync(db, run, false, token))?.Inputs.EngineeringIntent?.Intent is not
            { Policy.BuildPolicy: { } policy } intent) return;

        using var select = db.Command("""
            SELECT state,stage,stage_ordinal FROM orchestration.engineering_runs
            WHERE run_id=$1 AND policy_digest=$2 FOR UPDATE
            """, Uuid(run), Text(policy.Digest()));
        BuildRunPosition current;
        await using (var row = await select.ExecuteReaderAsync(token))
        {
            if (!await row.ReadAsync(token)) throw new InvalidOperationException("The typed draft has no durable Build position.");
            current = new((BuildRunState)row.GetInt16(0), (BuildStage)row.GetInt16(1), row.GetInt32(2));
        }

        // An exact effect receipt can arrive after revocation. Keep the evidence and the run fence.
        if (current.State == BuildRunState.Blocked && kind is BuildRunEventKind.BranchConfirmed or BuildRunEventKind.DraftConfirmed)
            return;
        if (BuildRunMachine.Next(current, new(kind, stage), policy, now, DateTimeOffset.MaxValue) is not { } next)
            throw new InvalidOperationException("The draft effect does not match the durable Build position.");
        await RequireOneAsync(db, """
            UPDATE orchestration.engineering_runs SET state=$2,stage=$3,version=version+1,updated_at=GREATEST(updated_at,$4)
            WHERE run_id=$1
            """, token, Uuid(intent.Run), Small((short)next.State), Small((short)next.Stage), Time(now));
    }
}
