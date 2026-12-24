using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Observability;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

/// <summary>
/// The runtime store also owns atomic scheduling transitions. The singleton row serializes all
/// admissions and settlements across processes. A separate bounded lease orders provider handoff.
/// </summary>
public sealed partial class PostgreSqlOrchestrationPersistence : IAtomicSchedulingStorage, IWorkspaceMutationCommit
{
    private static readonly JsonSerializerOptions SchedulingJson = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8,
        TypeInfoResolver = SchedulingJsonContext.Default
    };

    private static readonly SchedulingJsonContext SchedulingTypes = new(SchedulingJson);
    public PersonalQualificationQuarantine? QualificationQuarantine { private get; set; }
    public PersonalQualificationQuarantine? ThirdQualificationQuarantine { private get; set; }
    public PersonalQualificationQuarantine? FourthQualificationQuarantine { private get; set; }
    public PersonalQualificationQuarantine? FifthQualificationQuarantine { private get; set; }
    public PersonalQualificationQuarantine? AdditionalQualificationQuarantine { private get; set; }
    public Func<bool>? QualificationQuarantineCurrent { private get; set; }

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default) =>
        TransactAsync(transition, null, cancellationToken);

    public async Task<T> TransactWorkspaceMutationAsync<T>(Func<SchedulingTransaction, T> transition,
        Func<bool> hasCurrentRequestAuthority, T denied, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(transition);
        ArgumentNullException.ThrowIfNull(hasCurrentRequestAuthority);
        var checkedAtCommit = false;
        try
        {
            var result = await TransactAsync(tx => hasCurrentRequestAuthority() ? transition(tx) : denied, null, token,
                beforeCommit: _ =>
                {
                    // The writer lock still holds. A withdrawal rolls back the effect and its success audit together.
                    if (!hasCurrentRequestAuthority()) throw new WorkspaceMutationAuthorityWithdrawn();
                    checkedAtCommit = true;
                });
            // No-write replays have no commit callback. Check current authority before returning their result.
            return checkedAtCommit || hasCurrentRequestAuthority() ? result : denied;
        }
        catch (WorkspaceMutationAuthorityWithdrawn)
        {
            return denied;
        }
    }

    public Func<PersonalOutputAdmission?>? ReadPersonalOutputPolicy { private get; set; }

    private sealed class WorkspaceMutationAuthorityWithdrawn : Exception;

    private Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, MutationDependencies? dependencies,
        CancellationToken cancellationToken, SchedulingMutation? operation = null,
        Func<T, DateTimeOffset, OperationalEvent>? acknowledged = null, Action<T>? beforeCommit = null,
        Func<Session,T,CancellationToken,Task>? checkBeforeCommit = null,
        Func<Session,CancellationToken,Task<bool>>? mayApply = null, Func<T>? deny = null)
    {
        ArgumentNullException.ThrowIfNull(transition);
        return UseAsync(async (connection, markCommitting, token) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
            var db = AuthoritySession(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, token);
            var requireLive = operation is { Registration: not null } or SchedulingMutation.Acquire or SchedulingMutation.Dispatch or
                SchedulingMutation.GovernedDispatch or SchedulingMutation.ResumeGeneratedBuild or SchedulingMutation.ApproveDraft or
                SchedulingMutation.ClaimDraft or SchedulingMutation.AdvanceDraft { Stage: DraftContinuationStage.DraftIntent };
            var custody = await CheckBuildRuntimeFenceAsync(db, requireLive, token);
            if (custody != BuildReasonCode.None)
                return typeof(T) == typeof(SchedulingResult)
                    ? (T)(object)new SchedulingResult(SchedulingStatus.Deferred, SchedulingReason.PolicyDeferred) { BuildReason = custody }
                    : throw new InvalidOperationException("The runtime Build custody epoch changed. Restart under the current installation state.");
            var now = (DateTime) (await db.ScalarAsync("SELECT clock_timestamp()", token)
                ?? throw new InvalidOperationException("The database clock is unavailable."));
            var selected = dependencies is null ? null : await dependencies.ReadIdsAsync(db, new DateTimeOffset(now), token);
            var personalOutput = ReadPersonalOutputPolicy?.Invoke();
            if (QualificationQuarantine is not null && operation is SchedulingMutation.Acquire ||
                personalOutput is not null && operation is (SchedulingMutation.RegisterEngineeringIntent or SchedulingMutation.Settle or SchedulingMutation.Reconcile))
                selected = null;
            // A competing lease must see active imported commitments and the child debits
            // that offset them. Pick the scope under the scheduler writer lock.
            if (selected is not null && operation is SchedulingMutation.Acquire && await db.ScalarAsync("""
                SELECT EXISTS (
                    SELECT FROM orchestration.scheduled_jobs j
                    JOIN orchestration.clarification_events e USING (job_id)
                    WHERE j.state NOT IN (5,6,7) AND e.event_kind=5
                      AND e.payload #>> '{Inputs,StageGraph,QualifiedIntentGrant}' IS NOT NULL
                      AND ((e.payload #>> '{Inputs,EngineeringIntent,MaximumAllowanceUsd}')::numeric > 0
                           OR e.payload #>> '{Inputs,StageGraph,ProviderManagedSubscriptionCompute}' = 'true'))
                """, token) is true)
                selected = null;
            var before = await LoadSchedulingAsync(db, token, selected, dependencies, new DateTimeOffset(now));
            var outside = selected is null || before.Accounts.IsEmpty ? ImmutableDictionary<Guid, ReservationTotals>.Empty :
                await ReadOutsideTotalsAsync(db, selected, before.Accounts.Select(a => a.Definition.Id).ToArray(), token);
            var held = new Dictionary<Guid, PendingMeteredComputation>();
            Guid? stageParent = operation switch
            {
                SchedulingMutation.CompleteIntentBuild complete => complete.Job.Work.Id,
                { Registration.Work: { } registering } => DispatchAuthorityEvidence.ReferencedParent(registering),
                SchedulingMutation.GovernedDispatch dispatch => DispatchAuthorityEvidence.ReferencedParent(dispatch.Job.Work),
                SchedulingMutation.Acquire acquire when before.Jobs.SingleOrDefault(j => j.Work.Id == acquire.Job) is { } work =>
                    DispatchAuthorityEvidence.ReferencedParent(work.Work),
                _ => null
            };
            if (stageParent is { } parent && db.HeldComputationReader is not null)
                foreach (var job in before.Jobs.Where(j => j.State == ScheduledState.ReconciliationRequired &&
                             DispatchAuthorityEvidence.ReferencedParent(j.Work) == parent))
                    if (await VerifyHeldComputationAsync(db, before, job, token) is { } proof)
                        held.Add(job.Work.Id, proof);
            var changes = new SchedulingTransaction(before, new DateTimeOffset(now), outside)
                {
                    VerifiedHeldComputations = held, QualificationQuarantine = QualificationQuarantine, PersonalOutputPolicy = personalOutput,
                    AdditionalQualificationQuarantine = AdditionalQualificationQuarantine,
                    ThirdQualificationQuarantine = ThirdQualificationQuarantine,
                    FourthQualificationQuarantine = FourthQualificationQuarantine,
                    FifthQualificationQuarantine = FifthQualificationQuarantine,
                    QualificationQuarantineCurrent = QualificationQuarantineCurrent
                };
            var result = mayApply is null || await mayApply(db, token)
                ? transition(changes) : (deny ?? throw new InvalidOperationException("A scheduling authority gate requires a denial outcome."))();
            var after = changes.Snapshot;
            // Recheck published rows and account conservation including independently summed omitted reservations.
            _ = new SchedulingTransaction(after, new DateTimeOffset(now), outside);
            var changed = await SaveSchedulingAsync(db, before, after, token,
                (operation as SchedulingMutation.RegisterEngineeringIntent)?.Binding);
            if (changed && operation is SchedulingMutation.CompleteIntentBuild verificationCompletion &&
                verificationCompletion.Binding.Intent.Policy.BuildPolicy is { } policy &&
                result is SchedulingResult { Job.State: ScheduledState.Completed, Job.TerminalConfirmed: true })
                await RecordBuildVerificationAsync(db, verificationCompletion, policy, new DateTimeOffset(now), token);
            if (changed && operation is SchedulingMutation.CompleteIntentBuild { RevisionRequest: { } failedChecks } returned &&
                returned.Binding.Intent.Policy.BuildPolicy is { } revisionPolicy &&
                result is SchedulingResult { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Queued })
                await RecordFailedBuildVerificationAsync(db, returned, failedChecks, revisionPolicy, new DateTimeOffset(now), token);
            if (changed && operation is SchedulingMutation.RejectBuildOutput rejection &&
                result is SchedulingResult { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Rejected })
                await RecordRejectedBuildOutputAsync(db, rejection, new DateTimeOffset(now), token);
            if (changed && result is SchedulingResult { Status: SchedulingStatus.Applied })
                await RecordBuildDraftTransitionAsync(db, operation, new DateTimeOffset(now), token);
            if (changed && operation is SchedulingMutation.RecordProviderOutcome
                { Observation: { SenderAttestedNotSent: true, Dispatch: { } exact } } &&
                (result is SchedulingResult { Status: SchedulingStatus.Applied } ||
                 result is ReconciliationDecisionResult { Resolution.Status: SchedulingStatus.Applied }))
                await RequireOneAsync(db, """
                    UPDATE orchestration.scheduled_jobs SET outcome_class=$3
                    WHERE job_id=$1 AND dispatch_id=$2 AND terminal_confirmed AND step_key IS NOT NULL
                    """, token, Uuid(exact.Job), Uuid(exact.Dispatch), Small((short)BuildAttemptOutcome.NotSent));
            var audit = acknowledged?.Invoke(result, new DateTimeOffset(now)) ??
                (result is SchedulingResult status ? AuditSchedulingDecision(operation, status, before, new DateTimeOffset(now)) : null);
            if (!changed && audit is null)
            {
                await transaction.RollbackAsync(token);
                return result;
            }
            if (changed)
            {
                await AppendOperationalEventsAsync(db, SchedulingEventProjection.Changes(before, after, new DateTimeOffset(now)), token);
                await AdvanceSchedulingVersionAsync(db, new DateTimeOffset(now), token);
            }
            if (audit is not null) await AppendOperationalEventsAsync(db, [audit], token);
            token.ThrowIfCancellationRequested();
            if (checkBeforeCommit!=null) await checkBeforeCommit(db,result,token);
            beforeCommit?.Invoke(result);
            markCommitting();
            await transaction.CommitAsync(token);
            return result;
        }, cancellationToken);
    }

    private static Task AdvanceSchedulingVersionAsync(Session db, DateTimeOffset now, CancellationToken token) =>
        RequireOneAsync(db, """
            UPDATE orchestration.scheduler_state SET version = version + 1, last_transition_at = GREATEST(last_transition_at, $1)
            WHERE singleton AND format_version = 1
            """, token, Time(now));

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) =>
        UseAsync(async (connection, markCommitting, token) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
            var db = AuthoritySession(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", token);
            await CheckSchedulingFormatAsync(db, false, token);
            var snapshot = await LoadSchedulingAsync(db, token);
            _ = new SchedulingTransaction(snapshot, new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero));
            await transaction.RollbackAsync(token);
            return snapshot;
        }, cancellationToken);

    private static async Task CheckSchedulingFormatAsync(Session db, bool write, CancellationToken token)
    {
        var sql = write
            ? "SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR UPDATE"
            : "SELECT format_version FROM orchestration.scheduler_state WHERE singleton";
        if (await db.ScalarAsync(sql, token) is not short version || version != SchedulingTransaction.FormatVersion)
            throw new InvalidOperationException("Unsupported scheduling storage format.");
    }

    private const string JobSelect = """
            SELECT j.job_id, t.task_id, t.project_id, j.provider_id, j.work_reference, j.work_version, j.format_version,
                j.funding, j.resource_bounds::text, j.requested_eligible_at, j.priority, j.maximum_claims,
                j.enqueued_at, j.eligible_at, j.state, j.claims, j.version, j.lease_owner, j.lease_token, j.lease_epoch,
                j.lease_expires_at, j.dispatch_id, j.terminal_confirmed, j.reason, j.governed
            FROM orchestration.scheduled_jobs j JOIN orchestration.tasks t USING (task_key)
            """;

    private static ScheduledJob ReadJob(NpgsqlDataReader reader)
    {
        if (reader.GetInt16(6) != SchedulingTransaction.FormatVersion)
            throw new InvalidOperationException("Unsupported scheduled work format.");
        var id = reader.GetGuid(0);
        var work = new ScheduledWork(id, reader.GetString(3), reader.GetString(1), OptionalText(reader, 2),
            reader.GetString(4), reader.GetString(5), (ExecutionFunding)reader.GetInt16(7),
            JsonSerializer.Deserialize(reader.GetString(8), SchedulingTypes.ImmutableArrayResourceQuantity),
            reader.GetFieldValue<DateTimeOffset>(9), reader.GetInt32(10), reader.GetInt32(11));
        var lease = reader.IsDBNull(17) ? null : new LeaseIdentity(id, reader.GetString(17), reader.GetGuid(18), reader.GetInt64(19));
        return new(work, (ScheduledState)reader.GetInt16(14), reader.GetFieldValue<DateTimeOffset>(12),
            OptionalTime(reader, 13), reader.GetInt32(15), reader.GetInt64(16), lease, OptionalTime(reader, 20),
            reader.IsDBNull(21) ? null : reader.GetGuid(21), reader.GetBoolean(22), (SchedulingReason)reader.GetInt16(23), reader.GetBoolean(24));
    }

    private static async Task<SchedulingSnapshot> LoadSchedulingAsync(Session db, CancellationToken token, Guid[]? selected = null,
        MutationDependencies? dependencies = null, DateTimeOffset? clock = null, EngineeringPresentationKind? presentation = null)
    {
        if (presentation.HasValue && selected == null) throw new ArgumentException("Engineering presentation requires exact jobs.");
        var registration = dependencies?.Registration;
        var digest = dependencies?.Digest;
        NpgsqlCommand JobRows(string sql, string column, string order = "") => selected is null ?
            db.Command(sql + order) : db.Command(sql + $" WHERE {column}=ANY($1)" + order, Ids(selected));
        var jobs = ImmutableArray.CreateBuilder<ScheduledJob>();
        using (var command = JobRows(JobSelect, "j.job_id"))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token)) jobs.Add(ReadJob(reader));

        var reservations = ImmutableArray.CreateBuilder<ResourceReservation>();
        using (var command = JobRows("""
            SELECT job_id, lease_epoch, account_id, reserved_amount, held_amount, actual_amount, settlement_basis
            FROM accounting.resource_reservations
            """, "job_id"))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
                reservations.Add(new(reader.GetGuid(0), reader.GetInt64(1), reader.GetGuid(2), reader.GetDecimal(3),
                    reader.GetDecimal(4), reader.IsDBNull(5) ? null : reader.GetDecimal(5))
                    { SettlementBasis = reader.IsDBNull(6) ? null : (BuildSettlementBasis)reader.GetInt16(6) });

        var settlements = ImmutableArray.CreateBuilder<RecordedSettlement>();
        const string settlementColumns = "event_id, job_id, format_version, terminal_confirmed, observations::text, evidence_reference, recorded_at";
        var settlementQuery = $"SELECT {settlementColumns} FROM accounting.settlement_events";
        using (var command = presentation.HasValue
            ? db.Command($"""
                SELECT event.* FROM unnest($1::uuid[]) AS selected(id)
                CROSS JOIN LATERAL (
                    {settlementQuery} WHERE job_id=selected.id AND ($2 OR terminal_confirmed AND starts_with(evidence_reference,'t04-candidate:'))
                    ORDER BY recorded_at DESC,event_id DESC LIMIT 1
                ) event
                """,Ids(selected!),Param(NpgsqlDbType.Boolean,presentation==EngineeringPresentationKind.Graph))
            : JobRows(settlementQuery, "job_id"))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
                settlements.Add(new(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetBoolean(3),
                    JsonSerializer.Deserialize(reader.GetString(4), SchedulingTypes.ImmutableArrayResourceObservation),
                    reader.GetString(5), reader.GetInt16(2)), reader.GetFieldValue<DateTimeOffset>(6)));
        var clarifications = ImmutableArray.CreateBuilder<ClarificationEvent>();
        using (var command = presentation.HasValue
            ? db.Command("""
                SELECT current.payload::text FROM unnest($1::uuid[]) AS selected(id)
                CROSS JOIN LATERAL (
                    SELECT payload FROM orchestration.clarification_events WHERE job_id=selected.id ORDER BY job_version DESC LIMIT 1
                ) current
                """, Ids(selected!))
            : JobRows("SELECT payload::text FROM orchestration.clarification_events", "job_id", " ORDER BY job_id, job_version"))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
                clarifications.Add(JsonSerializer.Deserialize(reader.GetString(0), SchedulingTypes.ClarificationEvent)
                    ?? throw new InvalidOperationException("Invalid clarification event."));
        var acceptedBuildStageJobs = ImmutableHashSet.CreateBuilder<Guid>();
        var buildStageIds = clarifications.Where(entry => entry.Inputs.BuildAttempt is not null)
            .Select(entry => entry.JobId).Distinct().ToArray();
        if (buildStageIds.Length > 0)
        {
            using var command = db.Command("SELECT job_id FROM orchestration.engineering_stage_outputs WHERE job_id=ANY($1)",
                Ids(buildStageIds));
            await using var rows = await command.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token)) acceptedBuildStageJobs.Add(rows.GetGuid(0));
        }
        var adoptedBuildAuthors = ImmutableDictionary.CreateBuilder<Guid, LegacyBuildAuthorAdoption>();
        if (await db.ScalarAsync("SELECT to_regclass('orchestration.legacy_build_author_adoptions') IS NOT NULL", token) is true)
        {
            using var command = selected is null ? db.Command("""
                SELECT successor_run,predecessor_run,author_job,author_dispatch,review_job,review_dispatch,source_digest,output_digest
                FROM orchestration.legacy_build_author_adoptions
                """) : db.Command("""
                SELECT successor_run,predecessor_run,author_job,author_dispatch,review_job,review_dispatch,source_digest,output_digest
                FROM orchestration.legacy_build_author_adoptions WHERE successor_run=ANY($1)
                """, Ids(selected));
            await using var rows = await command.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
            {
                var adopted = new LegacyBuildAuthorAdoption(rows.GetGuid(0), rows.GetGuid(1), rows.GetGuid(2),
                    rows.GetGuid(3), rows.GetGuid(4), rows.GetGuid(5), rows.GetString(6), rows.GetString(7));
                adoptedBuildAuthors.Add(adopted.SuccessorRun, adopted);
            }
        }
        if (presentation == EngineeringPresentationKind.Graph)
        {
            // The child pins the original parent checkpoint. It can differ from the current
            // parent projection after restart or completion of another stage.
            var parentCheckpoints = new HashSet<Guid>();
            foreach (var job in jobs.Where(j => j.State is ScheduledState.ReconciliationRequired or ScheduledState.Completed &&
                         j.Work.Funding == ExecutionFunding.MeteredMonetary))
                if (SchedulingTransaction.TryGeneratedStage(job.Work.WorkReference, out var parent, out var checkpoint, out _) &&
                    selected!.Contains(parent) && !clarifications.Any(c => c.JobId == parent && c.Id == checkpoint))
                    parentCheckpoints.Add(checkpoint);
            if (parentCheckpoints.Count > 0)
            {
                using var command = db.Command("""
                    SELECT payload::text FROM orchestration.clarification_events
                    WHERE event_id=ANY($1) AND job_id=ANY($2)
                    """, Ids(parentCheckpoints.ToArray()), Ids(selected!));
                await using var reader = await command.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token))
                    clarifications.Add(JsonSerializer.Deserialize(reader.GetString(0), SchedulingTypes.ClarificationEvent)
                        ?? throw new InvalidOperationException("Invalid clarification event."));
                clarifications.Sort((left, right) => left.Version.CompareTo(right.Version));
            }
            var completedMetered = jobs.Where(j => j.State == ScheduledState.Completed &&
                j.Work.Funding == ExecutionFunding.MeteredMonetary &&
                SchedulingTransaction.TryGeneratedStage(j.Work.WorkReference, out _, out _, out _))
                .Select(j => j.Work.Id).ToArray();
            if (completedMetered.Length != 0)
            {
                // The latest event remains the scheduler settlement. Retain the
                // original held-computation event separately for private readback.
                using var command = db.Command($"""
                    SELECT event.* FROM unnest($1::uuid[]) AS selected(id)
                    CROSS JOIN LATERAL (
                        {settlementQuery} WHERE job_id=selected.id AND NOT terminal_confirmed
                            AND starts_with(evidence_reference,'held-computation:')
                        ORDER BY recorded_at DESC,event_id DESC LIMIT 1
                    ) event
                    """, Ids(completedMetered));
                await using var reader = await command.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token))
                    if (!settlements.Any(row => row.Evidence.Id == reader.GetGuid(0)))
                        settlements.Insert(0, new(new(reader.GetGuid(0), reader.GetGuid(1), false,
                            JsonSerializer.Deserialize(reader.GetString(4), SchedulingTypes.ImmutableArrayResourceObservation),
                            reader.GetString(5), reader.GetInt16(2)), reader.GetFieldValue<DateTimeOffset>(6)));
            }
        }
        var workspaces = clarifications.Select(c => c.Inputs.Authority.Scope.Workspace)
            .Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty)
            .Append(registration?.Workspace ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToArray();
        NpgsqlCommand ScopeRows(string sql, string predicate, string[] values, string order = "") => selected is null ?
            db.Command(sql + order) : db.Command(sql + " WHERE " + predicate + order, Param(NpgsqlDbType.Array | NpgsqlDbType.Text, values));

        var allowanceMembers = new HashSet<(Guid Workspace, Guid Member)>();
        if (registration is not null)
        {
            // These balances support validation of any already-reserved jobs and the engineering
            // requester's enrollment. A new plain or governed job has no allowance reservation.
            foreach (var entry in clarifications)
                if (Guid.TryParse(entry.Inputs.Authority.Scope.Workspace, out var owner))
                    allowanceMembers.Add((owner, entry.Inputs.Authority.Requester));
            if (registration.Workspace is { } ownerWorkspace && registration.AllowanceMember is { } member)
                allowanceMembers.Add((ownerWorkspace, member));
        }
        var accounts = ImmutableArray.CreateBuilder<CapacityAccount>();
        const string accountRows = """
            SELECT account_id, scope, scope_id, task_project_id, resource_kind, currency, quota_window,
                capacity, initial_consumed, consumed, reserved, starts_at, ends_at,
                CASE WHEN scope=0 AND resource_kind IN (0,1) THEN
                    (SELECT c.ceiling FROM accounting.global_funding_ceilings c
                     WHERE c.account_id=capacity_accounts.account_id ORDER BY c.version DESC LIMIT 1)
                WHEN scope=2 AND resource_kind IN (0,1) AND currency='USD' AND scope_id LIKE '@workspace:%' THEN
                    (SELECT p.ceiling FROM accounting.funding_allocation_positions p
                     WHERE p.account_id=capacity_accounts.account_id ORDER BY p.version DESC LIMIT 1) END,
                (SELECT COALESCE(SUM(r.reserved_amount),0) FROM accounting.resource_reservations r
                 WHERE r.account_id=capacity_accounts.account_id AND r.settlement_basis=2)
                FROM accounting.capacity_accounts
            """;
        var accountWorkspaces = workspaces.Select(id => id.ToString("N")).ToArray();
        // Registering work creates no hold. Existing relevant jobs still need their exact backing
        // accounts for replay, history validation, and any capacity waiter projections.
        var target = jobs.FirstOrDefault(j => j.Work.Id == dependencies?.Target)?.Work;
        var workspaceText = clarifications.FirstOrDefault(c => c.JobId == target?.Id &&
            c.Kind == ClarificationEventKind.Registered)?.Inputs.Authority.Scope.Workspace;
        var fundingScope = Guid.TryParse(workspaceText, out var ownerId) ? CapacityDefinition.WorkspaceFundingScope(ownerId) : null;
        var backing = reservations.Select(r => r.AccountId).Distinct().ToArray();
        using (var command = selected is null ? db.Command(accountRows) :
            presentation.HasValue ? db.Command(accountRows + " WHERE account_id=ANY($1)",Ids(backing)) : registration is null
            ? db.Command(accountRows + LifecycleAccountFilter, Ids(backing),
                Param(NpgsqlDbType.Array | NpgsqlDbType.Text, accountWorkspaces), Text(target?.ProviderId),
                Text(target?.ProjectId), Text(target?.TaskId), Text(fundingScope), Time(clock))
            : db.Command(accountRows + " WHERE account_id = ANY($1) OR (resource_kind=11 AND scope_id = ANY($2))",
                Ids(backing), Param(NpgsqlDbType.Array | NpgsqlDbType.Text,
                    allowanceMembers.Select(pair => $"{pair.Workspace:N}:{pair.Member:N}").ToArray())))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
                accounts.Add(new(new(reader.GetGuid(0), (CapacityScope)reader.GetInt16(1), OptionalText(reader, 2),
                    new((ResourceKind)reader.GetInt16(4), OptionalText(reader, 5), OptionalText(reader, 6)),
                    reader.GetDecimal(7), reader.GetDecimal(8), OptionalTime(reader, 11), OptionalTime(reader, 12),
                    OptionalText(reader, 3)), reader.GetDecimal(9), reader.GetDecimal(10))
                    {
                        ManagedCeiling = reader.IsDBNull(13) ? null : reader.GetDecimal(13),
                        AssumedCeilingExposure = reader.GetDecimal(14)
                    });

        if (presentation.HasValue)
            return new(accounts.ToImmutable(),jobs.ToImmutable(),reservations.ToImmutable(),settlements.ToImmutable())
            { Clarifications = clarifications.ToImmutable(), AcceptedBuildStageJobs = acceptedBuildStageJobs.ToImmutable(),
                AdoptedBuildAuthors = adoptedBuildAuthors.ToImmutable() };

        var memberships = ImmutableArray.CreateBuilder<MembershipEvent>();
        using (var command = ScopeRows("""
            SELECT workspace_id, principal_id, revision, member_role, member_status, actor_id, recorded_at
            FROM orchestration.workspace_membership_events
            """, "workspace_id = ANY($1::uuid[])", workspaces.Select(id => id.ToString("D")).ToArray(),
                " ORDER BY recorded_at, workspace_id, principal_id, revision"))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
                memberships.Add(new(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2),
                    (WorkspaceRole)reader.GetInt16(3), (MembershipStatus)reader.GetInt16(4)),
                    reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.GetFieldValue<DateTimeOffset>(6)));
        var sources = ImmutableArray.CreateBuilder<WorkSourceState>();
        if (selected is not null)
        {
            // Assemble the immutable current task registrations required by Core. Source audit
            // history and unrelated imported tasks never enter these scheduling transitions.
            var matched = new List<WorkSourceState>();
            foreach (var task in jobs.Select(j => Guid.TryParse(j.Work.TaskId, out var id) ? id : Guid.Empty)
                         .Append(Guid.TryParse(registration?.Work.TaskId, out var proposedTask) ? proposedTask : Guid.Empty)
                         .Append(registration?.EngineeringTask ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct())
                if (await ReadAuthoritySourceAsync(db, task, token) is { } state) matched.Add(state);
            foreach (var group in matched.GroupBy(s => s.Registration.Key))
                sources.Add(group.First() with
                {
                    Tasks = group.SelectMany(s => s.Tasks).ToImmutableArray(),
                    Mappings = group.SelectMany(s => s.Mappings).Distinct().ToImmutableArray()
                });
        }
        else if (await db.ScalarAsync("SELECT to_regclass('orchestration.work_sources') IS NOT NULL", token) is true)
        {
            using (var command = db.Command("""
                SELECT workspace_id, connection_id, container_id, payload::text
                FROM orchestration.work_sources ORDER BY workspace_id, connection_id, container_id
                """))
            await using (var reader = await command.ExecuteReaderAsync(token))
                while (await reader.ReadAsync(token))
                {
                    var source = JsonSerializer.Deserialize(reader.GetString(3), SchedulingTypes.WorkSourceState);
                    if (source is null || source.Registration.Key != new WorkSourceKey(reader.GetGuid(0),
                            reader.GetGuid(1), reader.GetString(2)))
                        throw new InvalidOperationException("Invalid work source state.");
                    sources.Add(source);
                }
        }
        var memberCredits = ImmutableArray.CreateBuilder<MemberCreditEvent>();
        if (await db.ScalarAsync("SELECT to_regclass('accounting.member_credit_events') IS NOT NULL", token) is true)
        {
            const string creditRows = "SELECT payload::text FROM accounting.member_credit_events";
            using var command = registration is null
                ? ScopeRows(creditRows, "payload->>'Workspace' = ANY($1)", workspaces.Select(id => id.ToString("D")).ToArray(), " ORDER BY event_order")
                : db.Command(creditRows + """
                     WHERE (payload->>'Workspace',payload->>'Member') IN (SELECT * FROM unnest($1::text[],$2::text[]))
                     ORDER BY event_order
                    """, Param(NpgsqlDbType.Array | NpgsqlDbType.Text, allowanceMembers.Select(pair => pair.Workspace.ToString("D")).ToArray()),
                    Param(NpgsqlDbType.Array | NpgsqlDbType.Text, allowanceMembers.Select(pair => pair.Member.ToString("D")).ToArray()));
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                memberCredits.Add(JsonSerializer.Deserialize(reader.GetString(0), SchedulingTypes.MemberCreditEvent)
                    ?? throw new InvalidOperationException("Invalid member credit event."));
        }
        var drafts = selected is null || digest is not null ? await ReadDraftRowsAsync(db, digest, token) :
            new DraftSchedulingHistory([], []);
        var remoteDraftEvidence = ImmutableDictionary.CreateBuilder<Guid, string>();
        var remoteDraftRuns = clarifications.Where(c => c.Inputs.EngineeringIntent?.Intent.Policy.SourceKind == "remote-git")
            .Select(c => c.JobId).Distinct();
        if ((digest is not null || selected is null) && remoteDraftRuns.Any() &&
            await db.ScalarAsync("SELECT to_regclass('orchestration.remote_build_verification') IS NOT NULL", token) is true)
            foreach (var run in remoteDraftRuns)
                if (await ReadCurrentRemoteDraftEvidenceAsync(db, run, token) is { } reference)
                    remoteDraftEvidence.Add(run, reference);
        return new(accounts.ToImmutable(), jobs.ToImmutable(), reservations.ToImmutable(), settlements.ToImmutable())
        {
            Clarifications = clarifications.ToImmutable(), AcceptedBuildStageJobs = acceptedBuildStageJobs.ToImmutable(),
            AdoptedBuildAuthors = adoptedBuildAuthors.ToImmutable(),
            MembershipEvents = memberships.ToImmutable(),
            WorkSources = sources.ToImmutable(),
            CurrentRemoteDraftEvidence = remoteDraftEvidence.ToImmutable(),
            DraftEvents = drafts.Events,
            DraftIntents = drafts.Intents,
            DraftContinuations = drafts.Continuations,
            MemberCreditEvents = memberCredits.ToImmutable(),
            ProviderPolicies = await ReadProviderPoliciesAsync(db, selected is null
                ? memberships.Select(entry => entry.Membership.Workspace).Distinct().ToArray() : workspaces, token)
        };
    }

    private static async Task<bool> SaveSchedulingAsync(Session db, SchedulingSnapshot before, SchedulingSnapshot after,
        CancellationToken token, EngineeringIntentExecution? verifiedIntent = null)
    {
        var changed = false;
        async Task SaveOneAsync(string sql, CancellationToken ct, params NpgsqlParameter[] args)
        {
            await RequireOneAsync(db, sql, ct, args);
            changed = true;
        }

        foreach (var item in after.DraftContinuations.Skip(before.DraftContinuations.Length))
            await SaveOneAsync("""
                INSERT INTO orchestration.draft_publication_continuations(digest, stage) VALUES ($1, $2)
                """, token, Text(item.Digest), Small((short)item.Stage));

        var previousDigests = before.DraftIntents.Select(i => i.Digest).ToHashSet(StringComparer.Ordinal);
        foreach (var intent in after.DraftIntents.Where(i => !previousDigests.Contains(i.Digest)))
            await SaveOneAsync("""
                INSERT INTO orchestration.draft_publication_intents(digest, job_id, payload)
                VALUES ($1, $2, $3)
                """, token, Text(intent.Digest), Uuid(intent.Manifest.Run), Json(JsonSerializer.Serialize(intent, SchedulingTypes.DraftPublicationIntent)));
        foreach (var item in after.DraftEvents.Skip(before.DraftEvents.Length))
            await SaveOneAsync("""
                INSERT INTO orchestration.draft_publication_events(digest, has_receipt, payload)
                VALUES ($1, $2, $3)
                """, token, Text(item.Digest), Bool(item.Receipt is not null), Json(JsonSerializer.Serialize(item, SchedulingTypes.DraftPublicationEvent)));
        var oldSources = before.WorkSources.ToDictionary(source => source.Registration.Key);
        bool? lifecycleAvailable = null;
        foreach (var source in after.WorkSources)
        {
            var key = source.Registration.Key;
            if (ReferenceEquals(source, oldSources.GetValueOrDefault(key))) continue;
            var parameters = new[] { Uuid(key.Workspace), Uuid(key.Connection), Text(key.Container),
                Json(JsonSerializer.Serialize(source, SchedulingTypes.WorkSourceState)) };
            if (lifecycleAvailable ??= await BuildLifecycleSchemaAvailableAsync(db, token))
            {
                var revision = source.Tasks.Length != 0 && source.Tasks.All(task => task.Issue.ContentRevision is not null)
                    ? HashPersonal("work-source-content/v1\n" + string.Join('\n', source.Tasks.OrderBy(task => task.Id)
                        .Select(task => $"{task.Id:N}:{task.Issue.ContentRevision}"))) : null;
                await SaveOneAsync("""
                    INSERT INTO orchestration.work_sources (workspace_id, connection_id, container_id, payload, content_revision)
                    VALUES ($1, $2, $3, $4, $5)
                    ON CONFLICT (workspace_id, connection_id, container_id) DO UPDATE
                    SET payload = EXCLUDED.payload, content_revision = EXCLUDED.content_revision
                    """, token, [.. parameters, Text(revision)]);
            }
            else
                await SaveOneAsync("""
                    INSERT INTO orchestration.work_sources (workspace_id, connection_id, container_id, payload)
                    VALUES ($1, $2, $3, $4)
                    ON CONFLICT (workspace_id, connection_id, container_id) DO UPDATE SET payload = EXCLUDED.payload
                    """, token, parameters);
        }
        foreach (var item in after.MembershipEvents.Skip(before.MembershipEvents.Length))
        {
            var member = item.Membership;
            await SaveOneAsync("""
                INSERT INTO orchestration.workspace_membership_events
                    (workspace_id, principal_id, revision, member_role, member_status, actor_id, recorded_at)
                VALUES ($1, $2, $3, $4, $5, $6, $7)
                """, token, Uuid(member.Workspace), Uuid(member.Principal), Big(member.Revision),
                Small((short)member.Role), Small((short)member.Status), Uuid(item.Actor), Time(item.RecordedAt));
        }
        for (var i = before.MemberCreditEvents.Length; i < after.MemberCreditEvents.Length; i++)
            await SaveOneAsync("""
                INSERT INTO accounting.member_credit_events (event_order, payload) VALUES ($1, $2)
                """, token, Big(i + 1L), Json(JsonSerializer.Serialize(after.MemberCreditEvents[i], SchedulingTypes.MemberCreditEvent)));
        var oldAccounts = before.Accounts.ToDictionary(x => x.Definition.Id);
        foreach (var account in after.Accounts)
        {
            var d = account.Definition;
            if (!oldAccounts.TryGetValue(d.Id, out var old))
                await SaveOneAsync("""
                    INSERT INTO accounting.capacity_accounts (account_id, scope, scope_id, task_project_id, resource_kind,
                        currency, quota_window, capacity, initial_consumed, consumed, reserved, starts_at, ends_at)
                    VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)
                    """, token, Uuid(d.Id), Small((short)d.Scope), Text(d.ScopeId), Text(d.TaskProjectId), Small((short)d.Resource.Kind),
                    Text(d.Resource.Currency), Text(d.Resource.QuotaWindow), Number(d.Limit), Number(d.InitialConsumed),
                    Number(account.Consumed), Number(account.Reserved), Time(d.StartsAt), Time(d.EndsAt));
            else if (account != old)
                await SaveOneAsync("UPDATE accounting.capacity_accounts SET consumed = $2, reserved = $3 WHERE account_id = $1",
                    token, Uuid(d.Id), Number(account.Consumed), Number(account.Reserved));
        }
        var oldJobs = before.Jobs.ToDictionary(x => x.Work.Id);
        foreach (var job in after.Jobs)
        {
            var w = job.Work;
            if (!oldJobs.TryGetValue(w.Id, out var old))
            {
                var registration = after.Clarifications.FirstOrDefault(item => item.JobId == w.Id &&
                    item.Kind == ClarificationEventKind.Registered);
                if (registration?.Inputs.EngineeringIntent is { } intent
                    ? intent != verifiedIntent || intent.Intent.Run != w.Id
                    : !await MayUseLegacyRunIdAsync(db, w.Id, token))
                    throw new InvalidOperationException("A server-issued run requires verified intent registration.");
                if (registration?.Inputs.EngineeringPolicyDigest is not null)
                    await db.ExecuteAsync("""
                        INSERT INTO orchestration.tasks (task_key, task_id, project_id, registered_at)
                        SELECT $1, $2, $3, $4
                        WHERE $3 IS NULL OR EXISTS (SELECT FROM orchestration.projects WHERE project_id = $3)
                        ON CONFLICT (project_id, task_id) DO NOTHING
                        """, token, Uuid(Guid.NewGuid()), Text(w.TaskId), Text(w.ProjectId), Time(job.EnqueuedAt));
                var insert = """
                    INSERT INTO orchestration.scheduled_jobs (job_id, task_key, provider_id, work_reference, work_version,
                        format_version, funding, resource_bounds, requested_eligible_at, priority, maximum_claims,
                        enqueued_at, eligible_at, state, claims, version, lease_owner, lease_token, lease_epoch,
                        lease_expires_at, dispatch_id, terminal_confirmed, reason, governed)
                    SELECT $1, task_key, $4, $5, $6, 1, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16,
                        $17, $18, $19, $20, $21, $22, $23, $24
                    FROM orchestration.tasks WHERE task_id = $2 AND project_id IS NOT DISTINCT FROM $3
                    """;
                var parameters = new[] { Uuid(w.Id), Text(w.TaskId), Text(w.ProjectId), Text(w.ProviderId), Text(w.WorkReference), Text(w.WorkVersion),
                    Small((short)w.Funding), Json(JsonSerializer.Serialize(w.Resources, SchedulingTypes.ImmutableArrayResourceQuantity)), Time(w.EligibleAt),
                    Int(w.Priority), Int(w.MaximumClaims), Time(job.EnqueuedAt), Time(job.EligibleAt), Small((short)job.State),
                    Int(job.Claims), Big(job.Version), Text(job.Lease?.WorkerId), Uuid(job.Lease?.Token), Big(job.Lease?.Epoch),
                    Time(job.LeaseExpiresAt), Uuid(job.DispatchId), Bool(job.TerminalConfirmed), Small((short)job.Reason), Bool(job.Governed) };
                if (registration?.Inputs.BuildAttempt is { } attempt)
                {
                    await RegisterBuildStageAttemptAsync(db, job, attempt, token);
                    insert = insert.Replace("reason, governed)", "reason, governed, step_key, attempt)", StringComparison.Ordinal)
                        .Replace("$23, $24", "$23, $24, $25, $26", StringComparison.Ordinal);
                    parameters = [.. parameters, Text(attempt.StepKey), Int(attempt.Number)];
                }
                await SaveOneAsync(insert, token, parameters);
            }
            else if (job != old)
            {
                await SaveOneAsync("""
                    UPDATE orchestration.scheduled_jobs SET eligible_at = $2, state = $3, claims = $4, version = $5,
                        lease_owner = $6, lease_token = $7, lease_epoch = $8, lease_expires_at = $9, dispatch_id = $10,
                        terminal_confirmed = $11, reason = $12 WHERE job_id = $1 AND version = $13
                    """, token, Uuid(w.Id), Time(job.EligibleAt), Small((short)job.State), Int(job.Claims), Big(job.Version),
                    Text(job.Lease?.WorkerId), Uuid(job.Lease?.Token), Big(job.Lease?.Epoch), Time(job.LeaseExpiresAt),
                    Uuid(job.DispatchId), Bool(job.TerminalConfirmed), Small((short)job.Reason), Big(old.Version));
                if (job is { State: ScheduledState.Dispatching, DispatchId: { } dispatch } && dispatch != old.DispatchId &&
                    after.Clarifications.LastOrDefault(item => item.JobId == w.Id && item.Kind == ClarificationEventKind.Dispatched) is
                        { Inputs.BuildAttempt: not null } dispatched)
                    await SaveOneAsync("""
                        UPDATE orchestration.scheduled_jobs SET dispatched_at=$2, credential_generation=$3
                        WHERE job_id=$1 AND dispatch_id=$4
                        """, token, Uuid(w.Id), Time(dispatched.RecordedAt), Uuid(dispatched.ProviderDispatch?.CredentialGeneration), Uuid(dispatch));
            }
        }
        var oldClarifications = before.Clarifications.Select(item => item.Id).ToHashSet();
        foreach (var item in after.Clarifications.Where(item => !oldClarifications.Contains(item.Id)))
            await SaveOneAsync("""
                INSERT INTO orchestration.clarification_events (event_id, job_id, job_version, event_kind, payload)
                VALUES ($1, $2, $3, $4, $5)
                """, token, Uuid(item.Id), Uuid(item.JobId), Big(item.Version), Small((short)item.Kind),
                Json(JsonSerializer.Serialize(item, SchedulingTypes.ClarificationEvent)));
        var oldRows = before.Reservations.ToDictionary(x => (x.JobId, x.Epoch, x.AccountId));
        var buildAttempts = after.Clarifications.Where(entry => entry.Kind == ClarificationEventKind.Registered &&
            entry.Inputs.BuildAttempt is not null).Select(entry => entry.JobId).ToHashSet();
        var resourceKinds = after.Accounts.ToDictionary(account => account.Definition.Id, account => account.Definition.Resource.Kind);
        foreach (var row in after.Reservations)
        {
            oldRows.TryGetValue((row.JobId, row.Epoch, row.AccountId), out var old);
            if (buildAttempts.Contains(row.JobId))
            {
                var occupancy = resourceKinds[row.AccountId] is ResourceKind.ConcurrentExecutions or ResourceKind.LocalComputeSlots;
                if (row == old) continue;
                if (old is null)
                    await SaveOneAsync("""
                        INSERT INTO accounting.resource_reservations
                            (job_id, lease_epoch, account_id, reserved_amount, held_amount, actual_amount, reservation_class)
                        VALUES ($1,$2,$3,$4,$5,$6,$7)
                        """, token, Uuid(row.JobId), Big(row.Epoch), Uuid(row.AccountId), Number(row.Reserved),
                        Number(row.Held), Number(row.Actual), Small((short)(occupancy ? BuildReservationClass.Occupancy : BuildReservationClass.Consumption)));
                else
                {
                    await SaveOneAsync("""
                        UPDATE accounting.resource_reservations SET held_amount=$4, actual_amount=$5,
                            settlement_basis=$6,
                            released_at=CASE WHEN held_amount>0 AND $4=0 THEN COALESCE(released_at,clock_timestamp()) ELSE released_at END
                        WHERE job_id=$1 AND lease_epoch=$2 AND account_id=$3
                        """, token, Uuid(row.JobId), Big(row.Epoch), Uuid(row.AccountId), Number(row.Held), Number(row.Actual),
                        Small((short?)row.SettlementBasis));
                }
                continue;
            }
            if (row == old) continue;
            if (old is null)
                await SaveOneAsync("""
                    INSERT INTO accounting.resource_reservations (job_id, lease_epoch, account_id, reserved_amount, held_amount, actual_amount)
                    VALUES ($1, $2, $3, $4, $5, $6)
                    """, token, Uuid(row.JobId), Big(row.Epoch), Uuid(row.AccountId), Number(row.Reserved), Number(row.Held), Number(row.Actual));
            else
                await SaveOneAsync("""
                    UPDATE accounting.resource_reservations SET held_amount = $4, actual_amount = $5
                    WHERE job_id = $1 AND lease_epoch = $2 AND account_id = $3
                    """, token, Uuid(row.JobId), Big(row.Epoch), Uuid(row.AccountId), Number(row.Held), Number(row.Actual));
        }
        var oldEvents = before.Settlements.Select(x => x.Evidence.Id).ToHashSet();
        foreach (var item in after.Settlements.Where(x => !oldEvents.Contains(x.Evidence.Id)))
        {
            var e = item.Evidence;
            await SaveOneAsync("""
                INSERT INTO accounting.settlement_events (event_id, job_id, format_version, terminal_confirmed, observations, evidence_reference, recorded_at)
                VALUES ($1, $2, $3, $4, $5, $6, $7)
                """, token, Uuid(e.Id), Uuid(e.JobId), Small((short)e.FormatVersion), Bool(e.TerminalConfirmed),
                Json(JsonSerializer.Serialize(e.Observations, SchedulingTypes.ImmutableArrayResourceObservation)), Text(e.EvidenceReference), Time(item.RecordedAt));
            if (after.Jobs.Any(job => job.Work.Id == e.JobId && job.State == ScheduledState.Completed && job.Governed) &&
                await db.ScalarAsync("SELECT to_regclass('orchestration.remote_build_verification') IS NOT NULL", token) is true)
                await QueueRemoteBuildVerificationAsync(db, e.JobId, token);
        }
        return changed;
    }

    private static async Task RequireOneAsync(Session db, string sql, CancellationToken token, params NpgsqlParameter[] parameters)
    {
        if (await db.ExecuteAsync(sql, token, parameters) != 1)
            throw new InvalidOperationException("The scheduling transition could not be recorded.");
    }
    private static NpgsqlParameter Int(int value) => Param(NpgsqlDbType.Integer, value);
    private static NpgsqlParameter Bool(bool value) => Param(NpgsqlDbType.Boolean, value);
    private static string? OptionalText(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
    private static DateTimeOffset? OptionalTime(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetFieldValue<DateTimeOffset>(index);
}
