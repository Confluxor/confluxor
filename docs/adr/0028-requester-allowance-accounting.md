# ADR 0028 · Requester allowance accounting

Status: Draft, implementation unverified.

Keep the requester as the immutable allowance principal in the registered
governed work checkpoint. Task ownership and workspace administration grant
no spending delegation. The execution engine continues using its configured
provider account.

Track the allowance as a distinct fixed-point USD resource in the existing B
ledger. Use the same admission lock, reservation rows and settlement
transitions. Keep audited grants, adjustments and ceilings append-only. A
subscription debit is an internal usage rule. For paid work, a trusted
versioned quote supplies the enforced maximum and the existing provider-cost
observation supplies the actual. Preserve uncertainty and the existing
coordinator dispatch gates.

Keep the reporting projection rebuildable from the ledger and durable
execution evidence. [Implementation and integration gates](../implementation/milestone-t03.md)
