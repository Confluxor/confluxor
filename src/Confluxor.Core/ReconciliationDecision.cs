using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Observability;
using Confluxor.Core.Persistence;

namespace Confluxor.Core.Scheduling;

public enum ReconciliationPhase { CaseDisclosure = 1, ReceiptAdmission, Settlement, ResultDisclosure }

/// <summary>The caller supplies identifiers. Trusted runtime custody supplies terminal evidence.</summary>
public sealed record ReconciliationDecision(Guid Request, Guid Workspace, Guid Actor, Guid Job, Guid Dispatch,
    long Version, ReconciliationPhase Phase, Guid After = default, int Limit = 0)
{
    internal AuthoritativeProviderOutcome? ProviderOutcome { get; init; }
    public Guid SettlementLookupId => ProviderOutcome?.Receipt ?? Dispatch;

    public SchedulingMutation.RecordProviderOutcome? ProviderSettlement() =>
        Phase == ReconciliationPhase.Settlement && ProviderOutcome is { } observed
            ? new(observed) : null;

    public ReconciliationDecisionResult Evaluate(SchedulingTransaction state, bool currentIdentity, ExecutionRecord? receipt)
    {
        var member = state.FindMembership(Workspace, Actor);
        if (!currentIdentity || member is not { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator })
            return new(new(SchedulingStatus.NotFound));
        if (Phase == ReconciliationPhase.CaseDisclosure)
            return new(new(SchedulingStatus.Applied), member.Revision, state.ReconciliationCases(Workspace, Actor, After, Limit));
        var result = Phase switch
        {
            ReconciliationPhase.ReceiptAdmission or ReconciliationPhase.ResultDisclosure => state.CheckResolution(Workspace, Actor, Job, Dispatch, Version),
            ReconciliationPhase.Settlement when ProviderOutcome is { } outcome && receipt is null =>
                state.ApplyProviderReceipt(Workspace, Actor, Job, Dispatch, Version, outcome),
            ReconciliationPhase.Settlement => state.ApplyReceipt(Workspace, Actor, Job, Dispatch, Version, receipt, Request),
            _ => throw new ArgumentOutOfRangeException(nameof(Phase))
        };
        return new(result, member.Revision);
    }

    public OperationalEvent Evidence(ReconciliationDecisionResult decision, DateTimeOffset time)
    {
        var status = decision.Resolution.Status;
        var (outcome, classification) = status switch
        {
            SchedulingStatus.Applied when Phase == ReconciliationPhase.Settlement => (GovernanceOutcome.Resolved, SecurityDecision.AuthorityAllowed),
            SchedulingStatus.Applied => (GovernanceOutcome.Allowed, SecurityDecision.AuthorityAllowed),
            SchedulingStatus.AlreadyApplied => (GovernanceOutcome.Replayed, SecurityDecision.FinancialReplay),
            SchedulingStatus.Conflict => (GovernanceOutcome.Conflict, SecurityDecision.ConflictingEvidence),
            _ => (GovernanceOutcome.Denied, SecurityDecision.AuthorizationDenied)
        };
        var visible = decision.MembershipRevision.HasValue && status != SchedulingStatus.NotFound;
        var resource = FormattableString.Invariant($"receipt-resolution/v1/{(int)Phase}/{Workspace:N}/{Job:N}/{Dispatch:N}/{Version}/{After:N}/{Limit}");
        var policy = FormattableString.Invariant($"workspace-admin/v1/{Workspace:N}/{Actor:N}/{decision.MembershipRevision}");
        return new OperationalEvent(0, 1, "security-decision", visible ? Workspace : null, null, null,
            visible && Job != Guid.Empty ? Job : null, null, visible && status != SchedulingStatus.Conflict && Dispatch != Guid.Empty ? Dispatch : null,
            null, null, (int)classification, null, time, default, null, null)
        {
            Governance = new(GovernanceRule.FinancialAuthority, outcome, Request, Actor, Seal(resource), Seal(policy),
                After: (int)Phase) { Workspace = visible ? Workspace : null }
        };
    }

    private static string Seal(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

public sealed record ReconciliationDecisionResult(ReceiptResolution Resolution, long? MembershipRevision = null,
    ImmutableArray<ReconciliationCase>? Cases = null);

public interface IReconciliationDecisionStore
{
    /// <summary>Serialize with membership changes. Commit the decision and any settlement in the same transaction.</summary>
    Task<ReconciliationDecisionResult> DecideReconciliationAsync(ReconciliationDecision decision, ExecutionRecord? receipt,
        Func<bool> currentIdentity, CancellationToken token);
}
