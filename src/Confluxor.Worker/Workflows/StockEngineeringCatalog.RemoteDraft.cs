using System.Collections.Immutable;
using System.Globalization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Workflows;

public sealed partial class StockEngineeringCatalog : IIntentDraftPublication
{
    private string? remoteDraftRepositoryKey;

    internal void ConfigureRemoteDrafts(string repositoryKey) => remoteDraftRepositoryKey = repositoryKey;

    internal bool RemoteDraftsEnabled => remoteDraftRepositoryKey is not null && DraftTarget is not null;

    private async Task<(EngineeringIntentExecution Binding, ClarificationEvent Checkpoint, string Reference)?> ReadRemoteDraftAsync(
        Guid workspace, Guid task, Guid run, Guid actor, CancellationToken token)
    {
        if (workspace != Workspace || !RemoteDraftsEnabled || DraftTarget is not { } draftTarget ||
            !draftTarget.Reviewers.Contains(actor) || storage is not IEngineeringSchedulingReads reads ||
            storage is not IEngineeringIntentScheduling intents || storage is not IRemoteBuildVerification verification) return null;
        var state = await reads.ReadEngineeringRunAsync(run, token);
        if (state.Job is not { State: ScheduledState.Completed, TerminalConfirmed: true, DispatchId: { } dispatch } ||
            state.Current is not { Kind: ClarificationEventKind.Dispatched, Inputs.EngineeringIntent: { } binding } checkpoint ||
            state.HasConflictingReceipt ||
            checkpoint.Inputs.Definition?.Boundaries.Contains(WorkflowBoundary.PreparePublication) != true ||
            binding.Intent is not { Mode: WorkflowMode.Build, Policy.SourceKind: "remote-git" } intent ||
            intent.Imported && checkpoint.Inputs.StageGraph is null ||
            intent.Workspace != workspace || intent.Task != task || intent.Run != run || intent.Principal != actor ||
            !RemoteDraftGrantCurrent(binding) ||
            !(intent.Policy.BuildPolicy is not null ? await intents.IsAdmittedBuildCurrentAsync(intent, binding.Source, token)
                : await intents.IsEngineeringIntentCurrentAsync(intent, binding.Source, token))) return null;
        var reference = checkpoint.Inputs.StageGraph is not null ? state.AcceptedIntegratedCandidate
            : state.HasExactReceipt ? await verification.ReadRemoteBuildVerificationAsync(run, dispatch, token) : null;
        return reference is null ? null : (binding, checkpoint, reference);
    }

    private bool RemoteDraftGrantCurrent(EngineeringIntentExecution binding) =>
        binding.Intent.Policy.BuildPolicy is not null
            ? SelectLocal(binding.Intent) is not null && ExactIntentSource(binding.Intent, binding.Source)
            : binding.Intent.Imported
            ? SelectLocal(binding.Intent) is { } selected && MatchesRecordedIntentGrant(selected, binding)
            : IsIntentCurrent(binding);

    public async Task<(ReviewedBuild Review, RemoteDraftSource Source)?> ReadIntentDraftReviewAsync(
        EngineeringPresentationBinding presentation, CancellationToken token)
    {
        if (OperatingSystem.IsWindows() || presentation.Kind != EngineeringPresentationKind.Review ||
            await ReadRemoteDraftAsync(presentation.Workspace, presentation.TaskId, presentation.Run, presentation.Actor, token)
                is not { } admission ||
            admission.Reference != presentation.CandidateReference ||
            admission.Checkpoint.Inputs.EngineeringPolicyDigest != presentation.Policy ||
            admission.Binding.Intent.TaskRevision != presentation.Revision ||
            SelectLocal(admission.Binding.Intent) is not { } selected ||
            remoteDraftRepositoryKey is not { } key || DraftTarget is not { } target ||
            await ReadLocalVerifiedBuildAsync(admission.Binding.Intent, token) is not { } review ||
            await selected.Capture.ReadAsync(admission.Binding.Source, token) is not { Remote: { } source } ||
            source.RepositoryId.ToString(CultureInfo.InvariantCulture) != target.RepositoryId ||
            source.RepositoryName != target.Repository || source.Branch != target.TargetBranch)
            return null;
        return (review, new(admission.Binding.Source.Repository, admission.Binding.Source.Digest, key, target.RepositoryId,
            source.Commit, admission.Reference));
    }

    public async Task<DraftReviewManifest?> PrepareIntentDraftAsync(Guid workspace, Guid task, Guid run, Guid actor,
        DraftReviewManifest? prior, CancellationToken token)
    {
        var accepted = await ReadRemoteDraftAsync(workspace, task, run, actor, token);
        if (accepted is not { } admission || admission.Checkpoint.Inputs.EngineeringPolicyDigest is not { } policy)
            return null;
        var intent = admission.Binding.Intent;
        var buildPolicy = intent.Policy.BuildPolicy;
        var commits = storage as IBuildCommitStore;
        var budget = TimeSpan.Zero;
        var materializingCommit = false;
        if (buildPolicy is not null)
        {
            if (commits is null || storage is not IBuildStageOutputStore stages ||
                await stages.ReadBuildStageClockAsync(intent, token) is not { Revoked: false } clock)
                return null;
            if (clock.State == BuildRunState.CandidateReady)
            {
                if (prior is not null) return null;
                if (clock.Deadlines(buildPolicy, BuildStage.CreateCommit) is not { } deadlines)
                {
                    if (storage is IBuildRunFaultStore faults)
                        await faults.RecordBuildRunFaultAsync(intent, BuildReasonCode.ExecutionDeadlineExceeded, token);
                    return null;
                }
                budget = deadlines.FinishBy - clock.ObservedAt;
                materializingCommit = true;
            }
            else if (clock.State is BuildRunState.AwaitingApproval or BuildRunState.Publishing or BuildRunState.Published)
                budget = TimeSpan.FromSeconds(buildPolicy.Stage(BuildStage.CreateCommit).StartToCloseSeconds);
            else return null;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (buildPolicy is not null) deadline.CancelAfter(budget);
        var operation = deadline.Token;
        ReviewedBuild? review;
        try
        {
            review = await ReadIntentVerifiedBuildAsync(intent, verifyCurrentRemoteSource: false, operation,
                expectedReference: admission.Reference, requireIntactCandidate: buildPolicy is not null, forPublication: true);
        }
        catch (InvalidDataException) when (buildPolicy is not null && storage is IBuildRunFaultStore faults)
        {
            await faults.RecordBuildRunFaultAsync(intent, BuildReasonCode.ArtifactIntegrityError, token);
            return null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        if (review is null) return null;
        var checks = review.Candidate.Checks.Select(check => check.Name).Order(StringComparer.Ordinal).ToImmutableArray();
        var report = DraftReviewManifest.Report(review.Candidate);
        DraftReviewManifest Manifest(GitReviewBinding git) => new(workspace, task, run, actor,
            admission.Binding.Intent.TaskRevision, git, review.Candidate.DiffDigest, report, policy, admission.Reference, checks);

        try
        {
            if (prior is not null)
            {
                // The publication gateway separately rechecks live SCM authority at the effect.
                return Manifest(prior.Git).Seal() == prior.Seal() ? await Remember(prior, operation) : null;
            }
            return await WithRemoteDraftAsync(admission.Binding, review, Current,
                (git, _, ct) => Remember(Manifest(git), ct), operation, useCallerDeadline: buildPolicy is not null);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (InvalidDataException) when (buildPolicy is not null && storage is IBuildRunFaultStore faults)
        {
            await faults.RecordBuildRunFaultAsync(intent, BuildReasonCode.ArtifactIntegrityError, token);
            return null;
        }

        async Task<DraftReviewManifest?> Remember(DraftReviewManifest manifest, CancellationToken ct)
        {
            if (!await Current(ct)) return null;
            if (buildPolicy is null) return manifest;
            if (SelectLocal(intent) is not { } selected) return null;
            await selected.Artifacts.VerifyRemoteCommitMarkerAsync(manifest, materializingCommit, ct);
            return await commits!.RecordBuildCommitAsync(admission.Binding, admission.Checkpoint.Id, manifest, ct) ? manifest : null;
        }
        async Task<bool> Current(CancellationToken ct) =>
            await ReadRemoteDraftAsync(workspace, task, run, actor, ct) is { } fresh &&
            fresh.Checkpoint.Id == admission.Checkpoint.Id && fresh.Reference == admission.Reference && fresh.Binding == admission.Binding;
    }

    public async Task<bool> CheckIntentDraftAuthorityAsync(DraftReviewManifest manifest, bool requireCurrentBase,
        CancellationToken token)
    {
        if (OperatingSystem.IsWindows() ||
            await ReadRemoteDraftAsync(manifest.Workspace, manifest.Task, manifest.Run, manifest.Reviewer, token) is not { } admission ||
            admission.Reference != manifest.AcceptedEvidence || SelectLocal(admission.Binding.Intent) is not { } selected)
            return false;
        if (admission.Binding.Intent is { Policy.BuildPolicy: { } policy } intent)
        {
            if (storage is not IBuildStageOutputStore stages ||
                await stages.ReadBuildStageClockAsync(intent, token) is not { Revoked: false } clock ||
                requireCurrentBase && !clock.PublicationWindowOpen(policy))
                return false;
        }
        else if (requireCurrentBase && storage is IEngineeringIntentScheduling intents &&
            await intents.IsUnclassifiedLegacyBuildAsync(admission.Binding.Intent, token)) return false;
        return requireCurrentBase
            ? await CheckCapturedRemoteSourceAsync(selected, admission.Binding, token)
            : await selected.Capture.RemoteRepositoryCurrentAsync(admission.Binding, AllowsLoopbackSourceFixture, token);
    }

    /// <summary>The findings that the approved report digest covers, or null when the exact candidate cannot be read.</summary>
    internal async Task<ImmutableArray<string>?> ReadOutstandingRisksAsync(DraftPublicationIntent intent, CancellationToken token) =>
        await ReadApprovedDraftAsync(intent, token) is var (_, review) ? review.Candidate.OutstandingRisks : null;

    private async Task<((EngineeringIntentExecution Binding, ClarificationEvent Checkpoint, string Reference) Admission,
        ReviewedBuild Review)?> ReadApprovedDraftAsync(DraftPublicationIntent intent, CancellationToken token)
    {
        var m = intent.Manifest;
        return await ReadRemoteDraftAsync(m.Workspace, m.Task, m.Run, m.Reviewer, token) is { } admission &&
            admission.Reference == m.AcceptedEvidence && m.Seal() == intent.Digest &&
            await ReadIntentVerifiedBuildAsync(admission.Binding.Intent, verifyCurrentRemoteSource: false, token,
                expectedReference: m.AcceptedEvidence, forPublication: true) is { } review &&
            review.Candidate.DiffDigest == m.DiffDigest && DraftReviewManifest.Report(review.Candidate) == m.ReportDigest
            ? (admission, review) : null;
    }

    internal async Task<bool> UseRemoteDraftObjectsAsync(DraftPublicationIntent intent,
        Func<CancellationToken, Task<bool>> stillAuthorized, Func<string, CancellationToken, Task<bool>> use,
        CancellationToken token)
    {
        var m = intent.Manifest;
        if (await ReadApprovedDraftAsync(intent, token) is not var (admission, review)) return false;
        return await WithRemoteDraftAsync(admission.Binding, review, Current, async (git, directory, ct) =>
        {
            if (git != m.Git || !await Current(ct)) return null;
            return await use(directory, ct) ? git : null;
        }, token, useCallerDeadline: intent.ExecutionPolicy is not null) is not null;

        async Task<bool> Current(CancellationToken ct) => await stillAuthorized(ct) &&
            await ReadRemoteDraftAsync(m.Workspace, m.Task, m.Run, m.Reviewer, ct) is { } fresh &&
            fresh.Checkpoint.Id == admission.Checkpoint.Id && fresh.Reference == admission.Reference && fresh.Binding == admission.Binding;
    }

    private async Task<T?> WithRemoteDraftAsync<T>(EngineeringIntentExecution binding, ReviewedBuild review,
        Func<CancellationToken, Task<bool>> current,
        Func<GitReviewBinding, string, CancellationToken, Task<T?>> consume, CancellationToken token,
        bool useCallerDeadline = false) where T : class
    {
        if (OperatingSystem.IsWindows() || SelectLocal(binding.Intent) is not { } selected ||
            DraftTarget is not { } target || remoteDraftRepositoryKey is not { } key) return null;
        var importedWritablePaths = binding.Intent.Imported ? selected.Configuration.WritablePaths : null;
        if (binding.Intent.Imported && importedWritablePaths is null) return null;
        return await selected.Capture.WithReviewedRemoteSourceAsync(binding, AllowsLoopbackSourceFixture, current,
            async (acquired, source, ct) =>
            {
                if (source.RepositoryId.ToString(CultureInfo.InvariantCulture) != target.RepositoryId ||
                    source.RepositoryName != target.Repository || source.Branch != target.TargetBranch) return null;
                var repository = binding.Source.Repository.ToString("D");
                var materialized = await StockDraftArtifacts.MaterializeRemoteAsync(acquired, review, repository,
                    binding.Source.Digest, current, ct, importedWritablePaths, useCallerDeadline);
                if (materialized is null || !await current(ct)) return null;
                return await consume(new(key, target.RepositoryId, target.Repository, target.TargetBranch,
                    source.Commit, materialized.Commit)
                { CandidateTree = binding.Intent.Imported || binding.Intent.Policy.BuildPolicy is not null ? materialized.Tree : null },
                    materialized.BareRepository, ct);
            }, token, useCallerDeadline);
    }
}
