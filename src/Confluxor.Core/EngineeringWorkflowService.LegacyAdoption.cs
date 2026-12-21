using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public sealed partial class EngineeringWorkflowService
{
    private IEngineeringSourceEquivalence? sourceEquivalence;

    public void ConfigureSourceEquivalence(IEngineeringSourceEquivalence verifier) =>
        sourceEquivalence = sourceEquivalence is null ? verifier :
            throw new InvalidOperationException("Source equivalence is already configured.");

    /// <summary>Adopt a completed legacy author without dispatching either stage.</summary>
    public async Task<bool> AdoptLegacyBuildAuthorAsync(Guid workspace, Guid task, Guid principal,
        Guid successorRun, Func<bool> currentIdentity, CancellationToken token)
    {
        if (storage is not ILegacyBuildAuthorAdoptionStore adoptionStore || sourceEquivalence is null ||
            plans is not IQualifiedImportedBuildStages qualified || outputs is null ||
            !currentIdentity() ||
            await scheduler.ReadCheckpointAsync(successorRun, 0, token) is not
                { Job: { State: ScheduledState.Queued } successorJob, Current: { } checkpoint } ||
            checkpoint.Inputs.EngineeringIntent is not { } binding ||
            binding.Intent is not { Imported: true, Mode: WorkflowMode.Build, Supersedes: { } predecessor,
                Policy: { BuildPolicy: not null, SourceKind: "remote-git" } } intent ||
            intent.Run != successorRun || intent.Workspace != workspace || intent.Task != task ||
            intent.Principal != principal || successorJob.Work.Id != successorRun ||
            checkpoint.Inputs.StageGraph is not { QualifiedIntentGrant: not null } graph)
            return false;

        var original = await scheduler.ReadCheckpointAsync(predecessor, 0, token);
        if (original.Job is not { } oldParent || original.Current is not { } oldCheckpoint ||
            oldCheckpoint.Inputs.EngineeringIntent is not { } oldBinding ||
            oldBinding.Intent is not { Imported: true, Mode: WorkflowMode.Build, Policy.BuildPolicy: null } oldIntent ||
            oldIntent.Run != predecessor || oldIntent.Workspace != workspace || oldIntent.Task != task ||
            oldIntent.Principal != principal ||
            oldBinding.Source.Repository != binding.Source.Repository ||
            oldBinding.Source.SourcePolicy != binding.Source.SourcePolicy ||
            oldIntent.TaskContentRevision is not null && oldIntent.TaskContentRevision != intent.TaskContentRevision ||
            !await sourceEquivalence.SameContentAsync(oldBinding.Source, binding.Source,
                intent.TaskContentRevision, token))
            return false;

        var authorPrefix = $"v02-stage:{predecessor:N}:{oldCheckpoint.Id:N}:author:";
        var reviewPrefix = $"v02-stage:{predecessor:N}:{oldCheckpoint.Id:N}:review:";
        var authorRef = await scheduler.ReadPriorStageAsync(authorPrefix, token);
        var reviewRef = await scheduler.ReadPriorStageAsync(reviewPrefix, token);
        if (authorRef is null || reviewRef is null) return false;
        var author = await scheduler.ReadEngineeringRunAsync(authorRef.Job, token);
        var review = await scheduler.ReadEngineeringRunAsync(reviewRef.Job, token);
        if (author.Job?.DispatchId is not { } authorDispatch ||
            !author.HasExactReceipt || author.HasConflictingReceipt ||
            !author.ConfirmsGeneratedStage(oldParent, oldCheckpoint, "author", authorDispatch) ||
            review.Job is not { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false,
                DispatchId: { } reviewDispatch } || review.HasExactReceipt || review.HasConflictingReceipt ||
            !SchedulingTransaction.TryGeneratedStage(review.Job.Work.WorkReference,
                out var reviewParent, out var reviewCheckpoint, out var reviewRole) ||
            reviewParent != predecessor || reviewCheckpoint != oldCheckpoint.Id || reviewRole != "review")
            return false;

        var response = await ReadPersistedOutputAsync(author, authorDispatch, token);
        var policy = await qualified.ReadAdmittedBuildInputsAsync(binding, graph, token);
        if (response is null || policy is null ||
            policy.RebindVerifiedAuthorResponse(response, oldBinding.Source.Digest) is null ||
            !currentIdentity()) return false;
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(response)));
        var adoption = new LegacyBuildAuthorAdoption(successorRun, predecessor, authorRef.Job, authorDispatch,
            reviewRef.Job, reviewDispatch, binding.Source.Digest, digest);
        return await adoptionStore.AdoptLegacyBuildAuthorAsync(binding, checkpoint.Id, adoption,
            oldBinding.Source.Digest, currentIdentity, token);
    }
}
