namespace Orchestrix.Core.Observability;

/// <summary>Durable V1 classifications. No caller text, subject, token, account or provider payload.</summary>
public enum SecurityDecision
{
    AuthenticationDenied = 1, AuthorizationDenied, CryptoPolicyIncompatible, StaleLease, AuthorityDenied,
    RecoveredLease, ReconciliationRequired, FinancialReplay, ConflictingEvidence, PublicationConflict,
    ContainmentDenied, RepeatedPublication, AuthorityAllowed
}

public interface IOperationalSecurityStore
{
    Task RecordSystemDecisionAsync(SecurityDecision decision, CancellationToken token);
}
