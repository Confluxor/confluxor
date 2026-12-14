using System.Security.Cryptography;
using System.Text;
using NpgsqlTypes;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    public Task<bool> DeliverOperationalResponseAsync(OperationalDisclosure input, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken,Task> beginWrite, CancellationToken token) =>
        DeliverWithCurrentAuthorityAsync(input, payload, currentIdentity, (_,ct) => beginWrite(ct), token);

    public async Task<bool> DeliverWithCurrentAuthorityAsync(OperationalDisclosure input, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<Func<bool>,CancellationToken,Task> beginWrite, CancellationToken token)
    {
        if (!input.Valid || payload.IsEmpty) throw new ArgumentException("Invalid operational disclosure scope.", nameof(input));
        var request = Guid.NewGuid();
        var resource = input.ResourceDigest();
        var digest = Convert.ToHexStringLower(SHA256.HashData(payload.Span));
        if (!await Mediate(GovernanceOutcome.Unconfirmed, null)) return false;
        return await Mediate(GovernanceOutcome.Allowed, beginWrite);

        async Task<bool> Mediate(GovernanceOutcome phase, Func<Func<bool>,CancellationToken,Task>? handoff)
        {
            try
            {
                return await UseAsync(async (connection, committing, ct) =>
                {
                    await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
                    var db = new Session(connection, transaction);
                    await CheckSchedulingFormatAsync(db, true, ct);
                    var member = await CurrentMembershipAsync(db, input.Workspace, input.Actor, ct);
                    var allowed = currentIdentity() && member is { Status: MembershipStatus.Active } &&
                        (!input.RequiresAdministrator || member.Role == WorkspaceRole.Administrator);
                    if (allowed && input.ExceptionGrant is { } grant)
                        allowed = await OwnsGuardrailGrantAsync(db, input.Workspace, input.Actor, grant, ct) is true;
                    // The registration for each run is immutable. Task assignment, revision, freshness and
                    // recipient membership may have changed while the page was assembled.
                    DateTimeOffset? earliestExpiry = null;
                    if (allowed && input.Runs.Count > 0)
                        allowed = await MatchesRegistrationsAsync(db, input, ct);
                    if (allowed)
                    {
                        var targets = input.View is "run" or "runs"
                            ? input.Runs
                            : input.Runs.DistinctBy(target => (target.Task, target.Revision));
                        foreach (var target in targets)
                        {
                            if (input.View == "runs" &&
                                (await ReadCheckpointEventAsync(db, target.Run, false, ct))?.Inputs.EngineeringIntent is { Intent.Imported: false })
                            {
                                if (await ReadRunStatusAsync(db, input.Workspace, target.Task, input.Actor, target.Run, ct) is
                                        { VisibleTask: null } direct &&
                                    direct.Inputs.Authority.Scope.Revision == target.Revision)
                                    continue;
                                allowed = false;
                                break;
                            }
                            var window = input.View == "run"
                                ? await ReadEngineeringPresentationWindowAsync(db, input.Workspace, target.Task, input.Actor,
                                    target.Run, ct, allowLocalBuild: true)
                                : await ReadBacklogWindowAsync(db, input.Workspace, target.Task, input.Actor, ct);
                            if (window is { } authorized && authorized.Authority.Scope.Revision == target.Revision &&
                                authorized.Authority.Requester == input.Actor)
                            {
                                if (earliestExpiry is null || authorized.Until < earliestExpiry) earliestExpiry = authorized.Until;
                                continue;
                            }
                            allowed = false;
                            break;
                        }
                    }
                    if (allowed && input.View=="self-unresolved")
                    {
                        var (cases,_) = await ReadCurrentRunCasesAsync(db,input.Workspace,input.Actor,input.Runs.Single(),ct);
                        allowed = cases.SequenceEqual(input.ExpectedRunCases!);
                    }
                    if (allowed && input.View == "self-provider-evidence")
                    {
                        // Preserve lock order: scheduler, retention, workspace stream. A pruning commit or
                        // replacement attributed event cannot invalidate this exact hot-window selection during handoff.
                        allowed = await HoldProviderEvidenceWindowAsync(db, input.Workspace, ct);
                        if (allowed)
                        {
                            var (evidence, _) = await ReadCurrentProviderEvidenceAsync(db, input.Workspace, input.Actor, input.Runs.Single(), ct);
                            allowed = evidence.SequenceEqual(input.ExpectedProviderEvidence!);
                        }
                    }
                    if (allowed && input.View == "self-incidents")
                    {
                        allowed = await HoldProviderEvidenceWindowAsync(db, input.Workspace, ct);
                        if (allowed)
                        {
                            var observed = await ReadCurrentPersonalIncidentsAsync(db, input.Workspace, input.Actor, input.Runs.Single(), ct);
                            allowed = observed.Truncated == input.IncidentsTruncated &&
                                observed.Rows.SequenceEqual(input.ExpectedIncidents!);
                        }
                    }
                    var clock = TimeProvider.System;
                    var started = clock.GetTimestamp();
                    var now = await DirectoryClockAsync(db,ct);
                    var validity = new OperationalDisclosureWindow(earliestExpiry,now,started,clock);
                    bool Current() => currentIdentity() && validity.Open;
                    allowed = allowed && Current();
                    var decision = Evidence(allowed ? phase : GovernanceOutcome.Denied, member?.Revision);
                    await AppendOperationalEventsAsync(db, [SecurityEvent(allowed ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied,
                        allowed ? input.Workspace : null, null, null, null, null, now) with { Governance = decision }], ct);
                    if (allowed && !Current()) throw new DisclosureIdentityWithdrawn();
                    if (allowed && handoff != null)
                    {
                        ct.ThrowIfCancellationRequested();
                        // Worker aborts the transport if the local handoff misses its deadline.
                        using var authority = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        if (validity.Remaining() is { } remaining)
                        {
                            if (remaining <= TimeSpan.Zero) throw new DisclosureIdentityWithdrawn();
                            // A bounded HTTP handoff also has its own subsecond timeout. Never extend the grant.
                            authority.CancelAfter(remaining < TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5));
                        }
                        await handoff(Current,authority.Token);
                        // The client may disconnect after consuming the entire response. Finalize the
                        // authorized handoff and its completion together under a bounded database budget.
                        using var completion = new CancellationTokenSource(source.OperationTimeout);
                        var completedAt = await DirectoryClockAsync(db, completion.Token);
                        await AppendOperationalEventsAsync(db,
                            [SecurityEvent(SecurityDecision.AuthorityAllowed, input.Workspace, null, null, null, null, completedAt)
                                with { Governance = decision with { Outcome = GovernanceOutcome.Resolved } }], completion.Token);
                        committing();
                        await transaction.CommitAsync(completion.Token);
                        return true;
                    }
                    committing();
                    await transaction.CommitAsync(ct);
                    return allowed;
                }, token);
            }
            catch (DisclosureIdentityWithdrawn)
            {
                await RecordGovernanceDecisionAsync(Evidence(GovernanceOutcome.Denied, null), SecurityDecision.AuthorizationDenied, token);
                return false;
            }
        }

        GovernanceAttribution Evidence(GovernanceOutcome outcome, long? revision) => new(GovernanceRule.OperationalMonitoring,
            outcome, request, input.Actor, digest,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
                $"operational-delivery-v1/{resource}/{input.RequiresAdministrator}/{revision}")))))
        { Workspace = outcome == GovernanceOutcome.Denied ? null : input.Workspace, Recipient = outcome == GovernanceOutcome.Denied ? null : input.Actor };
    }

    private static async Task<bool> MatchesRegistrationsAsync(Session db, OperationalDisclosure disclosure, CancellationToken token) =>
        await db.ScalarAsync("""
            SELECT NOT EXISTS(SELECT FROM unnest($1::uuid[],$2::text[],$3::text[]) target(run,task,revision)
                WHERE NOT EXISTS(SELECT FROM orchestration.clarification_events c WHERE c.job_id=target.run AND c.event_kind=$4
                  AND c.payload #>> '{Inputs,MembershipRevision}' IS NOT NULL
                  AND c.payload #>> '{Inputs,EngineeringPolicyDigest}' IS NOT NULL
                  AND c.payload #>> '{Inputs,Authority,Requester}'=$5
                  AND c.payload #>> '{Inputs,Authority,Scope,Workspace}'=$6
                  AND c.payload #>> '{Inputs,Authority,Scope,Task}'=target.task
                  AND c.payload #>> '{Inputs,Authority,Scope,Revision}'=target.revision))
            """, token, Ids(disclosure.Runs.Select(t => t.Run).ToArray()),
            Param(NpgsqlDbType.Array | NpgsqlDbType.Text, disclosure.Runs.Select(t => t.Task.ToString("D")).ToArray()),
            Param(NpgsqlDbType.Array | NpgsqlDbType.Text, disclosure.Runs.Select(t => t.Revision).ToArray()),
            Small((short)ClarificationEventKind.Registered), Text(disclosure.Actor.ToString("D")),
            Text(disclosure.Workspace.ToString("D"))) is true;

    private sealed class DisclosureIdentityWithdrawn : Exception;
}
