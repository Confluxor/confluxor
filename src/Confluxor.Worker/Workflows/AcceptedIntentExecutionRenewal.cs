using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;

namespace Confluxor.Worker.Workflows;

// An optional, deployment-pinned replacement for the expired local execution
// window. Intake, the sealed source and the original Build policy stay intact.
internal sealed record AcceptedIntentExecutionRenewal(Guid Workspace, Guid Principal, Guid Operation, Guid Run,
    Guid Project, Guid Profile, long ProfileRevision, Guid Task, string TaskRevision, string RequestDigest,
    string ExecutionPolicy, string SourceDigest, string Qualification, DateTimeOffset StartsAt, DateTimeOffset ExpiresAt,
    AcceptedIntentExecutionRenewal.CredentialContinuity? Continuity = null,
    string? CurrentTaskRevision = null, string? ProviderIssueRevision = null, string? InstructionSha256 = null, Confluxor.Core.Scheduling.AcceptedAuthorRecovery? AuthorRecovery = null,
    string? AdmittedGrantRevision = null)
{
    internal sealed record CredentialContinuity(string PreviousCatalogueFile, string PreviousCredentialSha256)
    {
        internal bool Valid => !string.IsNullOrEmpty(PreviousCatalogueFile) &&
            Path.IsPathFullyQualified(PreviousCatalogueFile) && QualifiedGateway.ValidDigest(PreviousCredentialSha256);
    }
    internal AcceptedTaskProjection? Projection => CurrentTaskRevision is not null &&
        ProviderIssueRevision is not null && InstructionSha256 is not null
        ? new(CurrentTaskRevision, ProviderIssueRevision, InstructionSha256, SourceDigest) : null;

    // A renewal covers at most the remaining stages of one run, so it lasts no longer than the longest personal Build
    // lease. The former fixed 12 minutes predates 900-second routes: every personal stage needs the route's whole
    // execution bound of grant left at dispatch, so a 12-minute renewal could never dispatch a 900-second stage.
    internal static readonly TimeSpan MaximumWindow = TimeSpan.FromSeconds(Confluxor.Core.PersonalBuildTechnicalBounds.MaximumLeaseSeconds);

    internal bool Valid =>
        (Projection is { Valid: true } ? CurrentTaskRevision != TaskRevision :
            CurrentTaskRevision is null && ProviderIssueRevision is null && InstructionSha256 is null) &&
        Workspace != Guid.Empty && Principal != Guid.Empty && Operation != Guid.Empty && Run != Guid.Empty &&
        Project != Guid.Empty && Profile != Guid.Empty && ProfileRevision > 0 && Task != Guid.Empty &&
        TaskRevision is { Length: > 0 and <= 256 } && !TaskRevision.Any(char.IsControl) &&
        EngineeringGenerationInventory.Digest(RequestDigest) && EngineeringGenerationInventory.Digest(ExecutionPolicy) &&
        EngineeringGenerationInventory.Digest(SourceDigest) && QualifiedGateway.ValidDigest(Qualification) &&
        (AdmittedGrantRevision is null || EngineeringGenerationInventory.Digest(AdmittedGrantRevision)) &&
        (Continuity is null || Continuity.Valid) &&
        (AuthorRecovery is null || AuthorRecovery.Valid &&
            (Continuity is null ? AuthorRecovery.PreviousQualification is null :
                AuthorRecovery.PreviousQualification is { } previous && previous != Qualification)) &&
        StartsAt.Offset == TimeSpan.Zero && ExpiresAt.Offset == TimeSpan.Zero && StartsAt > DateTimeOffset.UnixEpoch &&
        ExpiresAt > StartsAt && ExpiresAt - StartsAt <= MaximumWindow;

    internal bool Replaces(DateTimeOffset originalExpiry) => StartsAt >= originalExpiry;

    internal bool Current(DateTimeOffset now, DateTimeOffset providerExpiresAt) =>
        now >= StartsAt && now < ExpiresAt && ExpiresAt <= providerExpiresAt;

    internal bool MatchesIntent(EngineeringRunIntent intent) =>
        intent is { Imported: true, Mode: WorkflowMode.Build, Policy.SourceKind: "remote-git" } &&
        intent.MatchesProfileTask() &&
        intent.Workspace == Workspace && intent.Principal == Principal && intent.Operation == Operation && intent.Run == Run &&
        intent.Project == Project && intent.Profile == Profile && intent.ProfileRevision == ProfileRevision &&
        intent.Task == Task && intent.TaskRevision == TaskRevision && intent.RequestDigest == RequestDigest &&
        intent.Policy.ExecutionPolicy == ExecutionPolicy;

    internal bool Matches(EngineeringRunIntent intent, EngineeringSourceBaseline source) =>
        MatchesIntent(intent) && source.Valid && source.Workspace == Workspace &&
        source.Run == Run && source.Repository == intent.Policy.Repository && source.SourcePolicy == intent.Policy.SourcePolicy &&
        source.Digest == SourceDigest;

    private string ProjectionBinding => Projection is { } proof
        ? $"|projection-v1|{proof.CurrentTaskRevision.Length}:{proof.CurrentTaskRevision}|{proof.ProviderIssueRevision.Length}:{proof.ProviderIssueRevision}|{proof.InstructionSha256}|{proof.SourceDigest}"
        : "";

    internal string Bind(string originalGrantRevision) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"personal-accepted-intent-execution-v1|{originalGrantRevision}|{StartsAt.UtcTicks}|{ExpiresAt.UtcTicks}{ProjectionBinding}{AuthorRecoveryBinding}"))));

    private string AuthorRecoveryBinding => AuthorRecovery is { } proof
        ? $"|author-recovery-v1|{proof.Job:D}|{proof.Dispatch:D}|{proof.PermitSha256}" +
            (proof.PreviousQualification is { } previous ? $"|previous-qualification-v1|{previous}" : "") : "";
}
