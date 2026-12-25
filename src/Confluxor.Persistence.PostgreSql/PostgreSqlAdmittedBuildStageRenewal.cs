using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IAdmittedBuildStageRenewalStore
{
    /// <summary>
    /// Renews an admitted Build run at its current inference stage when that stage's latest attempt was sent and its
    /// outcome remains unresolved, or when that stage was never registered. Returns null when renewed (or already renewed by the same operation), or a
    /// scope-only refusal reason.
    /// </summary>
    /// <remarks>
    /// Every earlier inference stage must have exactly one accepted attempt: Completed, confirmed, exactly received,
    /// terminally settled for its own dispatch only, holding nothing, with its recorded stage output. It is carried to
    /// the renewed checkpoint (the author through <see cref="BuildAuthorCarryover"/>, a review or author revision
    /// through <see cref="BuildStageCarryover"/>) and is never dispatched again. Every attempt of the current stage
    /// must be either attested as never sent or sent and unresolved, and the named dispatch must be the latest one,
    /// registered under the current checkpoint. Nothing of a later stage may exist. Nothing is settled, released or
    /// attested: the unresolved attempts keep their outcome and assumed-ceiling accounting. The renewed checkpoint
    /// names the dispatch, so only an explicitly authorized recovery can retry it, and the renewal resets the run and
    /// stage windows from now under the renewed grant.
    /// Without a dispatch, no attempt of the current stage may have been sent, so no request can be repeated; an
    /// attempt that was sent always needs the named form. An attempt this run already retired is the one exception.
    /// When the latest attempt was attested as never sent, the renewal only reopens the stage: an approved recovery
    /// that names that attempt registers its successor.
    /// In a run blocked with BudgetExhausted the named attempt must instead be confirmed output-limited: Completed,
    /// terminally settled for exactly that reason, holding nothing and without an accepted output. The renewed
    /// checkpoint then records it as retired, once per stage round, and the round may be registered once more as the
    /// next attempt. Its settlement and history stay unchanged, and no recovery can name it.
    /// The final verification is no inference stage. When it never completed, the renewal carries every stage of the run,
    /// the accepting review included, and reopens only the contained local verification.
    /// </remarks>
    public Task<string?> RenewAdmittedStageAsync(EngineeringIntentExecution binding, EngineeringIntentExecution renewedBinding,
        Guid checkpoint, EngineeringStageGraph graph, string policyDigest, BuildStage stage, Guid? uncertainDispatch,
        Guid operatorId, Guid operation, Func<bool> currentIdentity, CancellationToken token)
    {
        var intent = binding.Intent;
        var running = stage switch
        {
            BuildStage.Author => BuildRunState.Authoring,
            BuildStage.AuthorRevision => BuildRunState.Revising,
            BuildStage.Verify => BuildRunState.Verifying,
            _ => BuildRunState.Reviewing
        };
        if (stage is not (BuildStage.Author or BuildStage.Review or BuildStage.AuthorRevision or BuildStage.ReviewRevision or BuildStage.Verify) ||
            stage == BuildStage.Verify && uncertainDispatch is not null ||
            intent is not { Imported: true, Policy.BuildPolicy: { } policy } || checkpoint == Guid.Empty ||
            operation == Guid.Empty || uncertainDispatch == Guid.Empty || operatorId != intent.Principal ||
            policyDigest is not { Length: 64 } || !policyDigest.All(char.IsAsciiHexDigit) || graph.ParallelAuthors ||
            graph.QualifiedIntentGrant != binding.GrantRevision || !graph.Within(binding.MaximumAllowanceUsd) ||
            renewedBinding.Intent != binding.Intent || renewedBinding.Source != binding.Source ||
            renewedBinding.Route != binding.Route || renewedBinding.GrantRevision != binding.GrantRevision ||
            renewedBinding.MaximumAllowanceUsd != binding.MaximumAllowanceUsd ||
            renewedBinding.AuthorRecovery != binding.AuthorRecovery ||
            renewedBinding.StableRouteVersion != binding.StableRouteVersion)
            return Task.FromResult<string?>("request");

        return UseAsync<string?>(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            // The scheduler writer lock precedes the run lock and fences concurrent child registration.
            await CheckSchedulingFormatAsync(db, true, ct);
            var fence = await CheckBuildRuntimeFenceAsync(db, requireLive: false, ct);
            var identityCurrent = currentIdentity();
            var superseded = await IsRunSupersededAsync(db, intent.Run, ct);
            var membership = await CurrentMembershipAsync(db, intent.Workspace, operatorId, ct);
            if (fence != BuildReasonCode.None || !identityCurrent || superseded || membership is not
                    { Status: MembershipStatus.Active })
                return "authority";

            var now = await DirectoryClockAsync(db, ct);
            var parent = await ReadAuthorityJobAsync(db, intent.Run, ct);
            var current = await ReadCheckpointEventAsync(db, intent.Run, false, ct);
            if (current is { Kind: ClarificationEventKind.AuthorityRenewed } prior &&
                prior.ReplacementRevision == operation.ToString("D") &&
                prior.Inputs.EngineeringIntent == renewedBinding &&
                prior.Inputs.DispatchNamedBy(operation) == uncertainDispatch &&
                prior.Inputs.StageGraph is { } priorGraph &&
                priorGraph.QualifiedGrantExpiresAt == graph.QualifiedGrantExpiresAt &&
                priorGraph.Grants.SequenceEqual(graph.Grants))
                return null;
            if (parent is not { State: ScheduledState.Queued, Governed: true } ||
                current is null || current.Id != checkpoint || current.Inputs.EngineeringIntent != binding ||
                current.Inputs.StageGraph is not { } old || old.QualifiedIntentGrant != graph.QualifiedIntentGrant ||
                old.ParallelAuthors || !old.Grants.SequenceEqual(graph.Grants) ||
                graph.QualifiedGrantExpiresAt <= old.QualifiedGrantExpiresAt || graph.QualifiedGrantExpiresAt <= now)
                return "checkpoint";
            // The durable position names the revision round; it is locked here with its state.
            if (await db.ScalarAsync("""
                    SELECT stage_ordinal FROM orchestration.engineering_runs WHERE run_id=$1 AND stage=$2 FOR UPDATE
                    """, ct, Uuid(intent.Run), Small((short)stage)) is not int ordinal ||
                (stage == BuildStage.Verify ? "verify" : BuildStageRole.For(stage, ordinal)) is not { } role)
                return "lifecycle";
            // Verification needs one more claim, and none of the run's earlier ones may be active.
            if (stage == BuildStage.Verify && (parent.Lease is not null || parent.Claims >= parent.Work.MaximumClaims))
                return "verification-claims";
            // Only a confirmed output limit blocks a run with this reason. It retires the named attempt; every other named
            // attempt must be unresolved.
            var retiring = uncertainDispatch is not null && await db.ScalarAsync("""
                SELECT state=$2 AND blocked_reason=$3 FROM orchestration.engineering_runs WHERE run_id=$1
                """, ct, Uuid(intent.Run), Small((short)BuildRunState.Blocked), Small((short)BuildReasonCode.BudgetExhausted)) is true;
            var earlierRoles = (ordinal == 0 && stage == BuildStage.Verify ? ["author", "review"] :
                EngineeringStageGraph.Roles(parallel: false, ordinal)).TakeWhile(r => r != role).ToArray();
            if (await db.ScalarAsync("""
                    SELECT state=$4 OR state=$5 AND resume_to=$4 AND blocked_reason IN ($6,$7,$8,$9)
                    FROM orchestration.engineering_runs
                    WHERE run_id=$1 AND policy_digest=$2 AND stage=$3 FOR UPDATE
                    """, ct, Uuid(intent.Run), Text(policy.Digest()), Small((short)stage), Small((short)running),
                    Small((short)BuildRunState.Blocked), Small((short)BuildReasonCode.ExecutionDeadlineExceeded),
                    Small((short)BuildReasonCode.RunDeadlineExceeded),
                    // A verification has no dispatch or serialized request, so only a deadline can have blocked it.
                    Small((short)(stage == BuildStage.Verify ? BuildReasonCode.RunDeadlineExceeded : BuildReasonCode.UncertainDispatch)),
                    // The oversized request of the current stage was never registered, which the history check below requires.
                    Small((short)(stage == BuildStage.Verify ? BuildReasonCode.RunDeadlineExceeded :
                        uncertainDispatch is null ? BuildReasonCode.InputLimitExceeded :
                        retiring ? BuildReasonCode.BudgetExhausted : BuildReasonCode.UncertainDispatch))) is not true)
                return "lifecycle";
            if (await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM orchestration.legacy_build_author_adoptions WHERE successor_run=$1)
                        OR EXISTS (SELECT FROM orchestration.engineering_stage_outputs WHERE run_id=$1
                            AND (ordinal>$3 OR ordinal=$3 AND stage>=$2))
                    """, ct, Uuid(intent.Run), Small((short)stage), Int(ordinal)) is not false)
                return "history";

            // Every stage attempt of the run, with its accepted output (if any) and its terminal settlements.
            var attempts = new List<(Guid Job, string Role, Guid Checkpoint, Guid? Dispatch, int? Attempt, string? Output,
                bool OtherTerminal, bool Held)>();
            using (var rows = db.Command("""
                    SELECT j.job_id,j.work_reference,j.dispatch_id,j.attempt,o.output_digest,
                        EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id AND s.terminal_confirmed
                            AND s.evidence_reference IS DISTINCT FROM 'execution:' || replace(j.dispatch_id::text,'-','')
                            AND s.evidence_reference IS DISTINCT FROM 'build-not-sent:' || replace(j.dispatch_id::text,'-','')),
                        EXISTS (SELECT FROM accounting.resource_reservations r WHERE r.job_id=j.job_id AND r.held_amount<>0)
                    FROM orchestration.scheduled_jobs j
                    LEFT JOIN orchestration.engineering_stage_outputs o ON o.job_id=j.job_id AND o.run_id=$3
                        AND o.artifact_ref=replace(j.dispatch_id::text,'-','')
                    WHERE j.work_reference >= $1 AND j.work_reference < $2
                    ORDER BY j.job_id LIMIT 65
                    """, Text($"v02-stage:{intent.Run:N}:"), Text($"v02-stage:{intent.Run:N};"), Uuid(intent.Run)))
            await using (var reader = await rows.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct))
                {
                    if (!SchedulingTransaction.TryGeneratedStage(reader.GetString(1), out var run, out var stageCheckpoint,
                            out var stageRole) || run != intent.Run)
                        return "history";
                    attempts.Add((reader.GetGuid(0), stageRole, stageCheckpoint, reader.IsDBNull(2) ? null : reader.GetGuid(2),
                        reader.IsDBNull(3) ? null : reader.GetInt32(3), OptionalText(reader, 4), reader.GetBoolean(5),
                        reader.GetBoolean(6)));
                }
            if (attempts.Count is 0 or > 64) return "history";

            // Dispatches that an earlier admitted stage renewal of this run named while they were unresolved. Each is
            // fenced: no outcome of it can become a stage output, whether it stays unresolved or resolves late.
            var fenced = new HashSet<Guid>();
            using (var rows = db.Command("""
                    SELECT DISTINCT payload#>>'{Inputs,RenewedUncertainDispatch}' FROM orchestration.clarification_events
                    WHERE job_id=$1 AND event_kind=$2 AND payload#>>'{Inputs,RenewedUncertainDispatch}' IS NOT NULL LIMIT 65
                    """, Uuid(intent.Run), Small((short)ClarificationEventKind.AuthorityRenewed)))
            await using (var reader = await rows.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct))
                    if (!Guid.TryParseExact(reader.GetString(0), "D", out var fencedDispatch) || !fenced.Add(fencedDispatch) || fenced.Count > 64)
                        return "history";

            // Attempts that an earlier renewal of this run retired. Each keeps its confirmed output-limit settlement.
            var retiredStages = current.Inputs.RetiredBuildStages is { IsDefault: false } recorded ? recorded : [];
            if (retiredStages.Any(item => !item.Valid) ||
                retiredStages.Select(item => item.Role).Distinct(StringComparer.Ordinal).Count() != retiredStages.Length)
                return "history";
            foreach (var item in retiredStages)
                if (attempts.SingleOrDefault(a => a.Job == item.Job) is not { Output: null, Held: false } limited ||
                    (limited.Role, limited.Checkpoint, limited.Dispatch, limited.Attempt) !=
                        (item.Role, item.Checkpoint, item.Dispatch, item.Attempt) ||
                    !(await ReadEngineeringRunAsync(db, item.Job, ct)).ConfirmedOutputLimited(item.Dispatch))
                    return "history";
            bool Retired(Guid job) => retiredStages.Any(item => item.Job == job);

            // Earlier stages: exactly one accepted attempt each; any other attempt was attested as never sent, was
            // sent and fenced by an earlier stage renewal (it has no accepted output and keeps its own accounting), or
            // was retired after a confirmed output limit.
            var accepted = new Dictionary<string, (Guid Job, Guid Checkpoint, Guid Dispatch, string Output)>(StringComparer.Ordinal);
            foreach (var attempt in attempts.Where(a => a.Role != role))
            {
                if (!earlierRoles.Contains(attempt.Role) || attempt.Dispatch is not { } dispatch || attempt.Held) return "history";
                // A late outcome of a fenced attempt (any terminal settlement) settles only its own accounting.
                if (attempt.Output is null && (fenced.Contains(dispatch) || Retired(attempt.Job))) continue;
                if (attempt.OtherTerminal) return "history";
                var evidence = await ReadEngineeringRunAsync(db, attempt.Job, ct);
                if (evidence.SenderConfirmedNotSent(dispatch) && attempt.Output is null) continue;
                if (attempt.Output is not { } output || !evidence.HasExactReceipt || evidence.HasConflictingReceipt ||
                    evidence.Job is not { State: ScheduledState.Completed, TerminalConfirmed: true, Reason: SchedulingReason.None } ||
                    !accepted.TryAdd(attempt.Role, (attempt.Job, attempt.Checkpoint, dispatch, output)))
                    return "history";
            }
            if (!earlierRoles.All(accepted.ContainsKey)) return "history";

            // The current stage: attested non-sends, sent unresolved attempts and attempts fenced by an earlier renewal;
            // the named one is the latest, unresolved and not yet fenced.
            var stageAttempts = attempts.Where(a => a.Role == role).ToArray();
            if (uncertainDispatch is null && stageAttempts.Length != 0 &&
                stageAttempts.MaxBy(a => a.Attempt ?? int.MaxValue).Job is var last && !Retired(last))
                foreach (var attempt in stageAttempts)
                {
                    if (attempt.Dispatch is not { } unsent) return "stage-attempted";
                    if (attempt.Job != last && (fenced.Contains(unsent) || Retired(attempt.Job))) continue;
                    if (attempt.OtherTerminal || attempt.Held || attempt.Output is not null ||
                        !(await ReadEngineeringRunAsync(db, attempt.Job, ct)).SenderConfirmedNotSent(unsent))
                        return "stage-attempted";
                }
            var named = uncertainDispatch is null ? default : stageAttempts.SingleOrDefault(a => a.Dispatch == uncertainDispatch);
            if (uncertainDispatch is not null && (named.Job == Guid.Empty || named.Checkpoint != checkpoint || named.Attempt is not { } latest ||
                stageAttempts.Any(a => a.Job != named.Job && (a.Attempt is not { } number || number >= latest))))
                return "uncertain-attempt";
            if (retiring && current.Inputs.RetiredStage(role) is not null) return "stage-already-retired";
            foreach (var attempt in stageAttempts)
            {
                if (attempt.Dispatch is not { } dispatch || attempt.Output is not null || attempt.Held) return "uncertain-attempt";
                if (attempt.Job != named.Job && (fenced.Contains(dispatch) || Retired(attempt.Job))) continue;
                if (retiring && attempt.Job == named.Job)
                {
                    if (fenced.Contains(dispatch) || !(await ReadEngineeringRunAsync(db, attempt.Job, ct)).ConfirmedOutputLimited(dispatch))
                        return "output-limited-attempt";
                    continue;
                }
                if (attempt.OtherTerminal) return "uncertain-attempt";
                var evidence = await ReadEngineeringRunAsync(db, attempt.Job, ct);
                if (!(attempt.Job == named.Job ? evidence.SentOutcomeUnresolved(dispatch) && !fenced.Contains(dispatch) :
                        evidence.SentOutcomeUnresolved(dispatch) || evidence.SenderConfirmedNotSent(dispatch)))
                    return "uncertain-attempt";
            }

            // Carry each accepted earlier stage; one already carried by the current checkpoint keeps its record.
            var source = binding.Source.Digest;
            BuildAuthorCarryover? author = current.Inputs.CarriedBuildAuthor;
            if (accepted.TryGetValue("author", out var acceptedAuthor))
            {
                author ??= acceptedAuthor.Checkpoint == checkpoint
                    ? new BuildAuthorCarryover(1, checkpoint, acceptedAuthor.Job, acceptedAuthor.Dispatch, acceptedAuthor.Output, source)
                    : null;
                if (author is null || !author.Valid || author.Checkpoint != acceptedAuthor.Checkpoint ||
                    author.Job != acceptedAuthor.Job || author.Dispatch != acceptedAuthor.Dispatch ||
                    author.OutputDigest != acceptedAuthor.Output || author.SourceDigest != source)
                    return "carry";
            }
            else if (author is not null) return "carry";
            BuildStageCarryover? Carry(string carriedRole, BuildStageCarryover? existing) =>
                !accepted.TryGetValue(carriedRole, out var stageAccepted) ? null :
                existing ?? (stageAccepted.Checkpoint == checkpoint
                    ? new BuildStageCarryover(1, carriedRole, checkpoint, stageAccepted.Job, stageAccepted.Dispatch, stageAccepted.Output)
                    : null);
            var carries = EngineeringStageGraph.Roles(parallel: false, BuildStageRole.MaximumRevisionRounds)
                .Where(carriedRole => carriedRole != "author")
                .Select(carriedRole => (Role: carriedRole, Carry: Carry(carriedRole, current.Inputs.CarriedStage(carriedRole)) ??
                    current.Inputs.CarriedStage(carriedRole))).ToArray();
            foreach (var (carriedRole, carry) in carries)
            {
                if (!accepted.TryGetValue(carriedRole, out var stageAccepted))
                {
                    if (carry is not null) return "carry";
                    continue;
                }
                if (carry is null || !carry.Valid || carry.Role != carriedRole || carry.Checkpoint != stageAccepted.Checkpoint ||
                    carry.Job != stageAccepted.Job || carry.Dispatch != stageAccepted.Dispatch || carry.OutputDigest != stageAccepted.Output)
                    return "carry";
            }
            if (await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM observability.review_observations o
                        JOIN orchestration.scheduled_jobs j ON j.dispatch_id=o.dispatch_id
                        WHERE o.run_id=$1 AND j.work_reference >= $2 AND j.work_reference < $3)
                    """, ct, Uuid(intent.Run), Text($"v02-stage:{intent.Run:N}:{checkpoint:N}:{role}:"),
                    Text($"v02-stage:{intent.Run:N}:{checkpoint:N}:{role};")) is not false)
                return "history";
            if (!await IntentBindingIsCurrentAsync(db, intent, binding.Source, ct, committedDispatch: true))
                return "authority";
            if (await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM orchestration.engineering_revocations e
                        WHERE e.revoked_at <= $4 AND ((e.scope_kind=1 AND e.scope_id='installation') OR
                            (e.scope_kind=4 AND e.scope_id=$1) OR (e.scope_kind=5 AND e.scope_id=$2) OR
                            (e.scope_kind=6 AND e.scope_id=$3)))
                    """, ct, Text(intent.Project.ToString("D")), Text(intent.Principal.ToString("D")),
                    Text(intent.Run.ToString("D")), Time(now)) is true)
                return "authority";

            var review = carries.Single(item => item.Role == "review").Carry;
            var revision = carries.Single(item => item.Role == "author-revision").Carry;
            var rounds = carries.Where(item => item.Role is not ("review" or "author-revision")).Select(item => item.Carry)
                .OfType<BuildStageCarryover>().ToImmutableArray();
            var nextVersion = parent.Version + 1;
            var renewed = new ClarificationEvent(Guid.NewGuid(), intent.Run, nextVersion,
                ClarificationEventKind.AuthorityRenewed, now, operatorId,
                current.Inputs with
                {
                    StageGraph = graph, EngineeringIntent = renewedBinding, EngineeringPolicyDigest = policyDigest,
                    CarriedBuildAuthor = author, CarriedBuildReview = review, CarriedBuildRevision = revision,
                    CarriedBuildRounds = rounds.IsEmpty ? null : rounds,
                    RenewedUncertainDispatch = retiring ? null : uncertainDispatch,
                    RetiredBuildStages = retiring
                        ? retiredStages.Add(new(1, role, checkpoint, named.Job, uncertainDispatch!.Value, named.Attempt!.Value, operation))
                        : current.Inputs.RetiredBuildStages
                }, [], operation.ToString("D"));
            if (author is not null && (await ReadCheckpointEventByIdAsync(db, intent.Run, author.Checkpoint, ct) is not { } authorFrom ||
                    !SchedulingTransaction.CarriedAuthorCheckpointMatches(renewed, authorFrom)))
                return "carry";
            foreach (var (_, carry) in carries)
                if (carry is not null && (await ReadCheckpointEventByIdAsync(db, intent.Run, carry.Checkpoint, ct) is not { } stageFrom ||
                        !SchedulingTransaction.CarriedStageCheckpointMatches(renewed, stageFrom, carry.Role)))
                    return "carry";
            await RequireOneAsync(db, """
                UPDATE orchestration.scheduled_jobs SET version=$2 WHERE job_id=$1 AND version=$3 AND state=$4
                """, ct, Uuid(intent.Run), Big(nextVersion), Big(parent.Version), Small((short)ScheduledState.Queued));
            await RequireOneAsync(db, """
                INSERT INTO orchestration.clarification_events (event_id,job_id,job_version,event_kind,payload)
                VALUES ($1,$2,$3,$4,$5)
                """, ct, Uuid(renewed.Id), Uuid(intent.Run), Big(nextVersion),
                Small((short)renewed.Kind), Json(JsonSerializer.Serialize(renewed, SchedulingTypes.ClarificationEvent)));
            await RequireOneAsync(db, """
                UPDATE orchestration.engineering_runs SET state=$2,blocked_reason=NULL,resume_to=NULL,
                    version=version+1,updated_at=GREATEST(updated_at,$3)
                WHERE run_id=$1 AND stage=$4
                """, ct, Uuid(intent.Run), Small((short)running), Time(now), Small((short)stage));
            await AdvanceSchedulingVersionAsync(db, now, ct);
            await AppendOperationalEventsAsync(db, [new OperationalEvent(0, 1, "job", intent.Workspace,
                intent.Task, intent.Run, renewed.Id, null, null, null, null, null, null, now, default, null, null)
                {
                    Governance = new(GovernanceRule.EngineeringContinuation, GovernanceOutcome.Changed,
                        operation, operatorId, PolicyDigest: policyDigest, After: (int)renewed.Kind)
                        { Workspace = intent.Workspace }
                }], ct);
            if (!currentIdentity()) return "identity";
            committing();
            await transaction.CommitAsync(ct);
            return null;
        }, token);
    }
}
