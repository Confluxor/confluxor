# ADR 0004 · Independent quota and monetary accounting

**Status** Accepted. The Core quota types and Codex parsing are implemented. Phase 7.4 adds deterministic budget preflight. Phase 7.5 coordinates preflight and observed consumption. Phase 8.1 defines optional persistence for sanitised quota and observed consumption. Durable metering and atomic reservation remain planned. [ADR 0012](0012-budget-policy.md)

Represent subscription windows, Codex usage credits, rate-limit reset grants and monetary API credits independently. Preserve quota percentages, reset times and unknown values as reported. Retain the exact credit text and supply a decimal value only when it is representable without rounding. There is no established fixed weekly token allowance.

Track paid spend and monetary credit in their native currency. Routing must handle stale or missing quota and spending evidence explicitly. A quota observation supplies no authority to spend or redeem a reset grant.

Phase 7.6 records the transport's local receipt of Codex quota responses and notifications independently of provider-generated timestamps. An explicit read establishes the snapshot freshness time. Sparse notifications preserve the age of inherited fields. Notification-only snapshots have no aggregate timestamp adequate for coordinated budget checks. Cached access preserves observation age. Credit-balance differences are reported as observations in Codex usage credits. Monetary valuation and attribution to a single request remain unavailable. [Quota provenance](../implementation/07.6-codex-coordinator.md#quota-provenance)

Phase 8.1 stores typed observed-resource evidence separately from estimates. Finalisation and its consumption record must commit together. Interrupted dispatch can leave unknown consumption. No quota percentage or usage-credit value is interpreted as money or attributed from a quota delta. [ADR 0014](0014-postgresql-persistence.md)

## Milestone B acceptance update

[ADR 0021](0021-atomic-accounting-and-durable-scheduling.md) extends this decision
with atomic reservations, durable eligibility/leases and idempotent reconciliation.
New migrations 3/1003 preserve earlier immutable SQL. Implementation has local
database verification, full regression and six native hosted targets; exact
protected-test approval is applied and the private B branch is published. Monetary dispatch remains disabled. Earlier phase statements above retain
their historical scope. [B evidence](../verification/milestone-b.md)
