using System.Security.Cryptography;
using System.Text;
using NpgsqlTypes;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    public async Task<bool> DeliverOperationalResponseAsync(OperationalDisclosure input, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken,Task> beginWrite, CancellationToken token)
    {
        if (!input.Valid || payload.IsEmpty) throw new ArgumentException("Invalid operational disclosure scope.", nameof(input));
        var request = Guid.NewGuid();
        var resource = input.ResourceDigest();
        var digest = Convert.ToHexStringLower(SHA256.HashData(payload.Span));
        GovernanceAttribution? accepted = null;
        return await OperationalResponseDelivery.RunAsync(Mediate, beginWrite, () => RecordGovernanceDecisionAsync(
            accepted! with { Outcome = GovernanceOutcome.Resolved }, SecurityDecision.AuthorityAllowed, token));

        async Task<bool> Mediate(GovernanceOutcome phase, Func<CancellationToken,Task>? handoff)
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
                    // The registration for each run is immutable. Task assignment, revision, freshness and
                    // recipient membership may have changed while the page was assembled.
                    if (allowed && input.Runs.Count > 0)
                        allowed = await MatchesRegistrationsAsync(db, input, ct);
                    if (allowed)
                    {
                        foreach (var target in input.Runs.DistinctBy(target => (target.Task, target.Revision)))
                        {
                            var current = await ReadBacklogAuthorityAsync(db, input.Workspace, target.Task, input.Actor, ct);
                            if (current?.Scope.Revision == target.Revision && current.Requester == input.Actor) continue;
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
                        var (evidence, _) = await ReadCurrentProviderEvidenceAsync(db, input.Workspace, input.Actor, input.Runs.Single(), ct);
                        allowed = evidence.SequenceEqual(input.ExpectedProviderEvidence!);
                    }
                    allowed = allowed && currentIdentity();
                    var decision = Evidence(allowed ? phase : GovernanceOutcome.Denied, member?.Revision);
                    var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                        ?? throw new InvalidOperationException("The database clock is unavailable."));
                    await AppendOperationalEventsAsync(db, [SecurityEvent(allowed ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied,
                        allowed ? input.Workspace : null, null, null, null, null, new DateTimeOffset(now)) with { Governance = decision }], ct);
                    if (allowed && !currentIdentity()) throw new DisclosureIdentityWithdrawn();
                    if (allowed && handoff != null)
                    {
                        ct.ThrowIfCancellationRequested();
                        // Worker aborts the transport if the local handoff misses its deadline.
                        await handoff(ct);
                        accepted = decision;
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
