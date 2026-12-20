using System.Collections.Immutable;
using System.Data;
using System.Diagnostics;
using System.Text.Json;
using NpgsqlTypes;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IDispatchAuthorityReader, ISubscriptionInputDispatchHandoffStorage
{
    public Task<DispatchAuthorityEvidence?> ReadDispatchAuthorityAsync(LeaseIdentity lease, Guid dispatch, CancellationToken token) =>
        UseAsync(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = AuthoritySession(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: false, ct) != BuildReasonCode.None) return null;
            var evidence = await ReadDispatchAuthorityAsync(db, lease, dispatch, ct);
            await transaction.RollbackAsync(ct);
            return evidence;
        }, token);

    public Task<Task<T>?> BeginDispatchHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
        Func<CancellationToken, Task<T>> begin, CancellationToken token) =>
        BeginDispatchHandoffAsync(lease, dispatch, null, begin, token);

    public Task<Task<T>?> BeginSubscriptionInputHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
        SubscriptionInputDispatchCheck check, Func<CancellationToken, Task<T>> begin, CancellationToken token) =>
        BeginDispatchHandoffAsync(lease, dispatch, check, begin, token);

    private static async Task<bool> OriginalAuthorStillUnresolvedAsync(Session db, AcceptedAuthorRecovery recovery,
        CancellationToken token) => await db.ScalarAsync("""
        SELECT EXISTS (
          SELECT 1 FROM orchestration.scheduled_jobs j
          WHERE j.job_id=$1 AND j.dispatch_id=$2 AND j.state=4 AND j.reason=10
            AND j.governed AND j.claims=1
            AND NOT j.terminal_confirmed AND j.lease_expires_at <= clock_timestamp()
            AND EXISTS (
              SELECT 1 FROM (
                SELECT e.payload FROM orchestration.clarification_events e
                WHERE e.job_id=j.job_id ORDER BY e.job_version DESC LIMIT 1
              ) latest
              WHERE latest.payload->'PersonalProviderManagedSubscription'='true'::jsonb
                AND latest.payload#>>'{ProviderDispatch,Dispatch}'=j.dispatch_id::text
                AND COALESCE(latest.payload->'RetainsEngineeringOutput', 'false'::jsonb)='false'::jsonb)
            AND NOT EXISTS (
              SELECT 1 FROM accounting.settlement_events e
              WHERE e.job_id=j.job_id AND (e.terminal_confirmed OR EXISTS (
                SELECT 1 FROM jsonb_array_elements(e.observations) observation
                WHERE observation->>'Amount' IS NOT NULL
                  AND (observation#>>'{Resource,Kind}' IS DISTINCT FROM '11' OR observation->>'Amount'<>'0'))))
            AND NOT EXISTS (SELECT 1 FROM accounting.resource_reservations r
              WHERE r.job_id=j.job_id AND r.lease_epoch=j.lease_epoch
                AND (r.held_amount<>r.reserved_amount OR r.actual_amount IS NOT NULL))
            AND 4=(SELECT count(DISTINCT (a.scope,a.resource_kind))
              FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING(account_id)
              WHERE r.job_id=j.job_id AND r.lease_epoch=j.lease_epoch
                AND (a.scope=0 OR a.scope=1 AND a.scope_id=j.provider_id)
                AND (a.resource_kind=9 AND r.held_amount=1 OR a.resource_kind=5 AND r.held_amount=(
                  SELECT (resource->>'Amount')::numeric FROM jsonb_array_elements(j.resource_bounds) resource
                  WHERE resource#>>'{Resource,Kind}'='5')))
        )
        """, token, Uuid(recovery.Job), Uuid(recovery.Dispatch)) is true;

    private static async Task<bool> OriginalAuthorQualificationMatchesAsync(Session db, Guid job, string qualification,
        CancellationToken token) => await db.ScalarAsync("""
        SELECT (SELECT e.payload#>>'{ProviderDispatch,Qualification}'
          FROM orchestration.clarification_events e
          WHERE e.job_id=$1 ORDER BY e.job_version DESC LIMIT 1)=$2
        """, token, Uuid(job), Text(qualification)) is true;

    private async Task<Task<T>?> BeginDispatchHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
        SubscriptionInputDispatchCheck? check, Func<CancellationToken, Task<T>> begin, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(begin);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        return await UseAsync<Task<T>?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = AuthoritySession(connection, transaction);
            await db.ExecuteAsync("""
                SET LOCAL lock_timeout = '2s';
                SET LOCAL statement_timeout = '2s';
                SET LOCAL idle_in_transaction_session_timeout = '3s';
                """, ct);
            // Membership, workspace policy, and source/parent/job mutations share this lock.
            // The existing durable intent survives failure or loss of the transient handoff.
            await CheckSchedulingFormatAsync(db, true, ct);
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: true, ct) != BuildReasonCode.None) return null;
            var evidence = await ReadDispatchAuthorityAsync(db, lease, dispatch, ct, starting: true);
            if (evidence?.ParentCheckpoint?.Inputs.EngineeringIntent?.AuthorRecovery is { } recovery &&
                (!await OriginalAuthorStillUnresolvedAsync(db, recovery, ct) ||
                 recovery.PreviousQualification is { } previous &&
                    !await OriginalAuthorQualificationMatchesAsync(db, recovery.Job, previous, ct)))
                return null;
            if (check is not null)
            {
                if (evidence is null || evidence.Job.Work.Funding != ExecutionFunding.Subscription ||
                    check.Provider != evidence.Job.Work.ProviderId ||
                    (check.CommittedDispatch is { } binding &&
                     (binding.Dispatch != dispatch || binding.LeaseEpoch != lease.Epoch ||
                      binding.ReservationDigest is not { Length: 64 } || !binding.ReservationDigest.All(char.IsAsciiHexDigit) ||
                      evidence.Latest.ProviderDispatch != binding)) ||
                    !Guid.TryParseExact(evidence.Registered.Inputs.Authority.Scope.Workspace, "D", out var workspace))
                    return null;
                var ceiling = check.Deployment == Guid.Empty ? check.Baseline :
                    (await ReadInputCeilings(db, check.Deployment, ct)).Ceilings.SingleOrDefault(entry => entry.Provider == check.Provider)?.Limits ?? check.Baseline;
                if (check.PersonalBuild) ceiling = check.Baseline.Tighten(ceiling);
                else ceiling = ceiling.ForLegacyRoute();
                if (!check.AllowsHandoff(evidence.ProviderPolicy?.EffectiveSubscriptionInputLimits(check.Provider, ceiling) ?? ceiling,
                        evidence.Latest.Inputs.ContextReceipt))
                    return null;
            }
            var sampleStarted = Stopwatch.GetTimestamp();
            var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable."));
            Task<T>? pending = null;
            if (evidence is not null)
            {
                // Wait for the synchronous launch only. A provider may continue asynchronously after the lock is released.
                var start = Task.Factory.StartNew(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    // Include queue and clock-query delay so stale evidence cannot become valid at launch.
                    var latestPossible = new DateTimeOffset(now) + Stopwatch.GetElapsedTime(sampleStarted);
                    return SchedulingTransaction.MayBeginProviderHandoff(evidence, lease, dispatch, latestPossible)
                        ? begin(ct) : null;
                }, ct, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
                pending = await start.WaitAsync(ct);
            }
            await transaction.RollbackAsync(ct);
            return pending;
        }, budget.Token);
    }

    private static async Task<DispatchAuthorityEvidence?> ReadDispatchAuthorityAsync(Session db, LeaseIdentity lease,
        Guid dispatch, CancellationToken ct, bool starting = false)
    {
        var job = await ReadAuthorityJobAsync(db, lease.JobId, ct);
        if (job is not { State: ScheduledState.Dispatching, Governed: true } || job.Lease != lease || job.DispatchId != dispatch)
            return null;

        var registration = await ReadCheckpointEventAsync(db, job.Work.Id, true, ct);
        var latest = await ReadCheckpointEventAsync(db, job.Work.Id, false, ct);
        if (latest is null || registration is null ||
            !Guid.TryParse(registration.Inputs.Authority.Scope.Workspace, out var workspace))
            return null;
        var intent = registration.Inputs.EngineeringIntent;
        if (!await GeneratedStageAuthorityCurrentAsync(db, job.Work.WorkReference, ct, job.Work.Id, starting: starting) ||
            latest.Inputs.EngineeringIntent != intent ||
            latest.Inputs.BuildAttempt is not null && await BuildProviderRevokedAsync(db, latest.ProviderDispatch, ct) ||
            intent is not null && (await IsRunSupersededAsync(db, intent.Intent.Run, ct) ||
                !await IntentBindingIsCurrentAsync(db, intent.Intent, intent.Source, ct, committedDispatch: !starting)))
            return null;
        var principal = registration.Inputs.Authority.Requester;
        var authority = await ReadJobAuthorityAsync(db, job, latest, ct);
        if (authority.ParentCheckpoint?.Inputs.StageGraph?.QualifiedIntentGrant is not null &&
            !await QualifiedStageReservationsCurrentAsync(db, job, lease, latest, ct))
            return null;
        var (usesCredit, enrollment, account, hold) = await ReadAuthorityCreditAsync(db, lease, workspace, principal, ct);
        return new(job, registration, latest, authority.Parent, authority.ParentCheckpoint, authority.Members,
            authority.TaskSource, usesCredit, enrollment, account, hold) { ProviderPolicy = authority.ProviderPolicy };
    }

    private static async Task<bool> QualifiedStageReservationsCurrentAsync(Session db, ScheduledJob job,
        LeaseIdentity lease, ClarificationEvent latest, CancellationToken token)
    {
        if (latest.ProviderDispatch is not { } dispatch || latest.Inputs.ContextReceipt is not { } context)
            return false;
        using var command = db.Command("""
            SELECT r.account_id,a.scope,a.scope_id,a.resource_kind,a.currency,a.quota_window,
                r.reserved_amount,r.held_amount,r.actual_amount
            FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING (account_id)
            WHERE r.job_id=$1 AND r.lease_epoch=$2
            """, Uuid(lease.JobId), Big(lease.Epoch));
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<(Guid, ResourceKey, decimal)>();
        bool globalTokens = false, providerTokens = false, providerSlot = false;
        bool globalUsd = false, providerUsd = false, workspaceUsd = false;
        var funding = job.Work.Funding;
        while (await reader.ReadAsync(token))
        {
            var scope = (CapacityScope)reader.GetInt16(1);
            var resource = new ResourceKey((ResourceKind)reader.GetInt16(3), OptionalText(reader, 4), OptionalText(reader, 5));
            var reserved = reader.GetDecimal(6);
            if (reserved != reader.GetDecimal(7) || !reader.IsDBNull(8)) return false;
            if (resource.Kind == ResourceKind.OutputTokens)
            {
                if (reserved != context.Budget.ReservedOutputTokens) return false;
                globalTokens |= scope == CapacityScope.Global && reader.IsDBNull(2);
                providerTokens |= scope == CapacityScope.Provider && OptionalText(reader, 2) == job.Work.ProviderId;
            }
            if (resource.Kind == ResourceKind.LocalComputeSlots)
            {
                if (reserved != 1) return false;
                providerSlot |= scope == CapacityScope.Provider && OptionalText(reader, 2) == job.Work.ProviderId;
            }
            if (resource.Kind == ResourceKind.MonetarySpend)
            {
                if (funding != ExecutionFunding.MeteredMonetary ||
                    resource != new ResourceKey(ResourceKind.MonetarySpend, "USD") ||
                    latest.Inputs.UsageQuote?.MaximumUsd != reserved || reserved <= 0) return false;
                globalUsd |= scope == CapacityScope.Global && reader.IsDBNull(2);
                providerUsd |= scope == CapacityScope.Provider && OptionalText(reader, 2) == job.Work.ProviderId;
                workspaceUsd |= scope == CapacityScope.Project &&
                    OptionalText(reader, 2) == CapacityDefinition.WorkspaceFundingScope(dispatch.Workspace);
            }
            rows.Add((reader.GetGuid(0), resource, reserved));
        }
        return globalTokens && providerTokens && (funding switch
        {
            ExecutionFunding.Local => providerSlot,
            ExecutionFunding.Subscription => latest.Inputs.UsageQuote?.MaximumUsd == 0,
            ExecutionFunding.MeteredMonetary => globalUsd && providerUsd && workspaceUsd,
            _ => false
        }) &&
            SchedulingTransaction.ComputeReservationDigest(rows) == dispatch.ReservationDigest;
    }

    private static async Task<ScheduledJob?> ReadAuthorityJobAsync(Session db, Guid id, CancellationToken token)
    {
        using var command = db.Command(JobSelect + " WHERE j.job_id=$1", Uuid(id));
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? ReadJob(reader) : null;
    }

    private static async Task<ImmutableArray<WorkspaceMembership>> ReadCurrentMembersAsync(Session db, Guid workspace,
        HashSet<Guid> principals, CancellationToken token)
    {
        using var command = db.Command("""
            SELECT p.principal_id, m.revision, m.member_role, m.member_status
            FROM unnest($2::uuid[]) AS p(principal_id)
            CROSS JOIN LATERAL (
                SELECT revision, member_role, member_status FROM orchestration.workspace_membership_events
                WHERE workspace_id=$1 AND principal_id=p.principal_id ORDER BY revision DESC LIMIT 1
            ) AS m
            """, Uuid(workspace), Param(NpgsqlDbType.Array | NpgsqlDbType.Uuid, principals.ToArray()));
        await using var reader = await command.ExecuteReaderAsync(token);
        var members = ImmutableArray.CreateBuilder<WorkspaceMembership>();
        while (await reader.ReadAsync(token))
            members.Add(new(workspace, reader.GetGuid(0), reader.GetInt64(1),
                (WorkspaceRole)reader.GetInt16(2), (MembershipStatus)reader.GetInt16(3)));
        return members.ToImmutable();
    }

    private static async Task<WorkSourceState?> ReadAuthoritySourceAsync(Session db, Guid task, CancellationToken token)
    {
        if (await db.ScalarAsync("SELECT to_regclass('orchestration.work_sources') IS NOT NULL", token) is not true)
            return null;
        // Task identity is global. Search all workspaces so a foreign imported task cannot appear to be local.
        // Return only its current task and relevant mappings, never the source's change history or its other issues.
        using var command = db.Command("""
            SELECT s.workspace_id,s.connection_id,s.container_id,jsonb_build_object(
                'Registration', s.payload->'Registration', 'Checkpoint', s.payload->'Checkpoint',
                'Tasks',jsonb_build_array(t.task),'Mappings',coalesce((
                    SELECT jsonb_agg(mapping) FROM jsonb_array_elements(s.payload->'Mappings') mapping
                    WHERE (t.task->'Issue'->'Assignees') ? (mapping->>'Account')
                ),'[]'::jsonb),'History','[]'::jsonb,'MappingVersion',s.payload->'MappingVersion','Enabled',s.payload->'Enabled')::text
            FROM orchestration.work_sources s
            CROSS JOIN LATERAL jsonb_array_elements(s.payload->'Tasks') t(task)
            WHERE (s.payload->'Tasks') @> jsonb_build_array(jsonb_build_object('Id',$1::text))
                AND t.task->>'Id'=$1 LIMIT 2
            """, Text(task.ToString("D")));
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        var source = JsonSerializer.Deserialize(reader.GetString(3), SchedulingTypes.WorkSourceState);
        if (source is null || source.Registration.Key != new WorkSourceKey(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2)) ||
            source.Tasks is not [var selected] || selected.Id != task || selected.Source != source.Registration.Key ||
            await reader.ReadAsync(token)) throw new InvalidOperationException("Invalid imported task authority.");
        return source;
    }

    private static async Task<(bool Required, MemberCreditEvent? Enrollment, CapacityDefinition? Account, ResourceReservation? Hold)> ReadAuthorityCreditAsync(
        Session db, LeaseIdentity lease, Guid workspace, Guid principal, CancellationToken token)
    {
        if (await db.ScalarAsync("SELECT to_regclass('accounting.member_credit_events') IS NOT NULL", token) is not true)
            return (false, null, null, null);
        using var command = db.Command("""
            SELECT EXISTS(SELECT FROM accounting.member_credit_events WHERE payload->>'Workspace'=$1),
                (SELECT payload::text FROM accounting.member_credit_events
                 WHERE payload->>'Workspace'=$1 AND payload->>'Member'=$2 AND payload#>>'{Command,Change}'=$3)
            """, Text(workspace.ToString("D")), Text(principal.ToString("D")), Text(((int)MemberCreditChange.EnrolPilot).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        MemberCreditEvent? grant;
        bool required;
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            if (!await reader.ReadAsync(token)) throw new InvalidOperationException("Allowance policy unavailable.");
            required = reader.GetBoolean(0);
            grant = reader.IsDBNull(1) ? null : JsonSerializer.Deserialize(reader.GetString(1), SchedulingTypes.MemberCreditEvent)
                ?? throw new InvalidOperationException("Invalid member allowance enrollment.");
        }
        if (grant is null) return (required, null, null, null);
        // The domain checks the account definition and the hold against the acknowledged enrollment.
        using var query = db.Command("""
            SELECT r.reserved_amount,r.held_amount,r.actual_amount,a.scope,a.scope_id,a.resource_kind,a.currency,
                a.quota_window,a.capacity,a.initial_consumed,a.starts_at,a.ends_at,a.task_project_id
            FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING (account_id)
            WHERE r.job_id=$1 AND r.lease_epoch=$2 AND r.account_id=$3
            """, Uuid(lease.JobId), Big(lease.Epoch), Uuid(grant.Command.Operation));
        await using var holds = await query.ExecuteReaderAsync(token);
        if (!await holds.ReadAsync(token)) return (required, grant, null, null);
        var account = new CapacityDefinition(grant.Command.Operation, (CapacityScope)holds.GetInt16(3), OptionalText(holds, 4),
            new((ResourceKind)holds.GetInt16(5), OptionalText(holds, 6), OptionalText(holds, 7)), holds.GetDecimal(8),
            holds.GetDecimal(9), OptionalTime(holds, 10), OptionalTime(holds, 11), OptionalText(holds, 12));
        var hold = new ResourceReservation(lease.JobId, lease.Epoch, grant.Command.Operation,
            holds.GetDecimal(0), holds.GetDecimal(1), holds.IsDBNull(2) ? null : holds.GetDecimal(2));
        return (required, grant, account, hold);
    }
}
