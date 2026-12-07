using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IDraftGovernanceJournal
{
    public Task RecordDraftDecisionAsync(DraftGovernanceStage stage, DraftReviewManifest? scope,
        DraftPublishState? outcome, GovernanceAttribution attribution, CancellationToken token)
    {
        if (!Enum.IsDefined(stage) || outcome.HasValue && !Enum.IsDefined(outcome.Value))
            throw new ArgumentOutOfRangeException(nameof(stage));

        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable."));
            var entry = new OperationalEvent(0, 1, "draft-publication", scope?.Workspace, scope?.Task,
                scope?.Run, scope?.Run, null, null, scope?.Reviewer, null, (int)stage, (int?)outcome,
                new DateTimeOffset(now), default, null, null) { Governance = attribution };
            await AppendOperationalEventsAsync(db, [entry], ct);
            committing();
            await transaction.CommitAsync(ct);
            return true;
        }, token);
    }
}
