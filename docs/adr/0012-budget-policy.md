# ADR 0012 · Deterministic budget preflight

**Status** Accepted. Phase 7.4 implements and verifies offline evaluation. Phase 7.5 uses the unchanged engine for initial and final budget decisions and records observed consumption. [Verification evidence](../verification/phase-07.4.md)

Evaluate resource budgets after static execution eligibility using the existing registration, quota and token contracts. Funding is explicit metadata on the registered execution configuration. Subscription windows and usage credits, prepaid monetary debits, metered expenditure, tokens, duration, attempts and local capacity retain their own accounting units. Require explicit grants for subscription inference, additional usage credits, monetary spend, paid fallback and premium service tiers. Credit redemption remains disabled.

Monetary requests need a currency-matched estimate and a finite caller-authorised ceiling. Check all applicable configured limits against caller-supplied remaining amounts. Prepaid execution also needs a compatible balance. Supply the evaluation instant and the age of quota evidence explicitly. Merge sparse duplicate windows by identity and deny contradictory or missing required evidence. Apply hard denials before deferral. Use provider-reported reset times only. Confirmed preventive credit enforcement is separate from best-effort quota protection.

Keep preflight pure and leave direct provider invocation behavior intact. The coordinator binds authorisations to the selected execution. Monetary dispatch stays disabled pending atomic reservations and reconciliation. Subscription quotas remain non-atomic. Budget estimates carry no provider-side guarantee. [Policy details](../implementation/07.4-budget-policy.md)

Phase 8.1 defines atomic storage of the execution outcome and observed consumption. This is evidence for future reconciliation. Phase 9 retains responsibility for atomic reservations and settlement, and monetary dispatch remains disabled. [ADR 0014](0014-postgresql-persistence.md)

The current [roadmap](../../ROADMAP.md) assigns the historical Phase 9 reservation and reconciliation work to Milestone B.

## Milestone B acceptance update

[ADR 0021](0021-atomic-accounting-and-durable-scheduling.md) extends this decision
with atomic reservations, durable eligibility/leases and idempotent reconciliation.
New migrations 3/1003 preserve earlier immutable SQL. Implementation has local
database verification, full regression and six native hosted targets; exact
protected-test approval is applied and the private B branch is published. Monetary dispatch remains disabled. Earlier phase statements above retain
their historical scope. [B evidence](../verification/milestone-b.md)

## V02.8 operator clarification

The personal reference deployment opts into subscription-first. Organizations choose their own funding, authentication, runtime and eligible routes. Historical receipts above retain their original scope. [Current decision and acceptance boundaries](0036-engineering-recipients-and-funding.md)
