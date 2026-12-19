using System.Collections.Immutable;
using System.Data;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEligibleSchedulingReader
{
    // The order includes a unique final key. Continue past denied candidates instead of limiting before authority.
    private const string DueJobs = """
         WHERE (j.state IN (0,1) AND j.eligible_at <= $1 {0}) AND
            ($2::integer IS NULL OR (-j.priority,j.enqueued_at,j.job_id) > (-$2,$3::timestamptz,$4::uuid))
        """;
    private const string PendingRemoteVerification = """
         OR (j.state=5 AND j.terminal_confirmed AND EXISTS (
            SELECT FROM orchestration.remote_build_verification v
            WHERE v.run_id=j.job_id AND v.dispatch_id=j.dispatch_id
                AND v.verified IS NULL AND v.next_attempt_at <= $1))
        """;
    private const string EngineeringParents = """
         AND j.governed AND j.work_reference NOT LIKE 'v02-stage:%' AND EXISTS (
            SELECT FROM orchestration.clarification_events c WHERE c.job_id=j.job_id
                AND c.payload->'Inputs'->>'EngineeringPolicyDigest' IS NOT NULL)
        """;
    private const string QueueOrder = " ORDER BY j.priority DESC,j.enqueued_at,j.job_id LIMIT $5";

    public Task<ImmutableArray<EligibleSchedulingCandidate>> ReadEligibleCandidatesAsync(bool engineering, int? limit,
        CancellationToken token)
    {
        if (engineering ? limit is not null : limit is null or < 1 or > 200)
            throw new ArgumentOutOfRangeException(nameof(limit));
        return UseAsync(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            var now = await db.ScalarAsync("""
                SELECT transaction_timestamp() FROM orchestration.scheduler_state WHERE singleton AND format_version=1
                """, ct) is DateTime timestamp ? new DateTimeOffset(timestamp) :
                throw new InvalidOperationException("Unsupported scheduling storage format.");
            var eligible = ImmutableArray.CreateBuilder<EligibleSchedulingCandidate>();
            ScheduledJob? cursor = null;
            // The historical supported schemas predate profile-bound remote verification.
            var remoteVerification = engineering && await db.ScalarAsync(
                "SELECT to_regclass('orchestration.remote_build_verification') IS NOT NULL", ct) is true;
            var due = string.Format(System.Globalization.CultureInfo.InvariantCulture, DueJobs,
                remoteVerification ? PendingRemoteVerification : "");
            var lifecycle = engineering && await BuildLifecycleSchemaAvailableAsync(db, ct)
                ? FormattableString.Invariant($" AND NOT EXISTS (SELECT FROM orchestration.engineering_runs r WHERE r.run_id=j.job_id AND r.state={(short)BuildRunState.Blocked})")
                : "";
            var query = JobSelect + " " + due + (engineering ? " " + EngineeringParents : "") + lifecycle + QueueOrder;
            while (true)
            {
                var size = Math.Min(32, limit - eligible.Count ?? 32);
                var page = new List<ScheduledJob>(size);
                using (var command = db.Command(query, Time(now), NullableInt(cursor?.Work.Priority), Time(cursor?.EnqueuedAt),
                    Uuid(cursor?.Work.Id), Int(size)))
                await using (var reader = await command.ExecuteReaderAsync(ct))
                    while (await reader.ReadAsync(ct)) page.Add(ReadJob(reader));

                foreach (var job in page)
                {
                    if (job.Work.WorkReference == PersonalProviderQualification.WorkReference) continue;
                    var checkpoint = job.Governed ? await ReadCheckpointEventAsync(db, job.Work.Id, false, ct) : null;
                    if (checkpoint?.Inputs.EngineeringIntent is { } intent &&
                        (!engineering || await IsRunSupersededAsync(db, intent.Intent.Run, ct) || !await IntentBindingIsCurrentAsync(db, intent.Intent, intent.Source, ct))) continue;
                    var authority = await ReadJobAuthorityAsync(db, job, checkpoint, ct);
                    if (!engineering && authority.ParentCheckpoint?.Inputs.EngineeringIntent is not null) continue;
                    if (job.State == ScheduledState.Completed
                        ? SchedulingTransaction.MayResumeRemoteBuildVerification(authority, now)
                        : SchedulingTransaction.IsDueAndAuthorized(authority, now))
                        eligible.Add(new(job, checkpoint));
                }
                if (page.Count < size || eligible.Count == limit) break;
                cursor = page[^1];
            }
            await transaction.RollbackAsync(ct);
            return eligible.ToImmutable();
        }, token);
    }

    private static async Task<JobAuthorityEvidence> ReadJobAuthorityAsync(Session db, ScheduledJob job,
        ClarificationEvent? checkpoint, CancellationToken token)
    {
        var source = Guid.TryParse(job.Work.TaskId, out var task) ? await ReadAuthoritySourceAsync(db, task, token) : null;
        if (checkpoint is null) return new(job, null, null, null, false, [], source);
        ScheduledJob? parent = null;
        ClarificationEvent? parentCheckpoint = null;
        if (DispatchAuthorityEvidence.ReferencedParent(job.Work) is { } parentId)
        {
            parent = await ReadAuthorityJobAsync(db, parentId, token);
            parentCheckpoint = await ReadCheckpointEventAsync(db, parentId, false, token);
        }
        if (!Guid.TryParse(checkpoint.Inputs.Authority.Scope.Workspace, out var workspace))
            return new(job, checkpoint, parent, parentCheckpoint, false, [], source);
        var members = await ReadSourceMembersAsync(db, workspace, source, checkpoint.Inputs.Authority.Requester, token);
        var exists = !members.IsEmpty || await db.ScalarAsync("""
            SELECT EXISTS(SELECT FROM orchestration.workspace_membership_events WHERE workspace_id=$1)
            """, token, Uuid(workspace)) is true;
        return new(job, checkpoint, parent, parentCheckpoint, exists, members, source)
        { ProviderPolicy = exists ? await ReadProviderPolicyAsync(db, workspace, token) : null };
    }

    private static async Task<ImmutableArray<WorkspaceMembership>> ReadSourceMembersAsync(Session db, Guid workspace,
        WorkSourceState? source, Guid requester, CancellationToken token)
    {
        var principals = new HashSet<Guid> { requester };
        if (source?.Tasks is [var imported])
        {
            foreach (var mapping in source.Mappings) principals.Add(mapping.Principal);
            if (imported.Assignment is { } assignment)
            {
                principals.Add(assignment.Owner);
                if (assignment.Delegate is { } delegated) principals.Add(delegated);
            }
        }
        return await ReadCurrentMembersAsync(db, workspace, principals, token);
    }
}
