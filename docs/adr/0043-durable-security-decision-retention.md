# ADR 0043 — Retain security decisions independently of operational telemetry

Status: implemented in V06 development. Exact-candidate and independent release qualification remain open.

## Context

The V05 security-decision records share the PostgreSQL operational outbox. Routine event expiry and the runtime database identity's DELETE grant could remove those records. The product requires durable decision evidence even when optional telemetry is disabled. Existing event delivery and reconciliation contracts remain in use.

## Decision

Add one migration to each supported lineage. The migration enables PostgreSQL row-level security for the existing operational events table and binds read, insert and limited delete policies to the configured runtime role. Runtime expiry can remove ordinary operational events. Security decisions require custodian authority. Existing role grants prohibit updates and truncation. Database owners and administrators remain responsible for storage integrity and are outside the product operator trust boundary.

The portable catalog verifier checks the policy, its role and its expressions on every verified checkout. A management worker with its database enabled explicitly requires the new retention stage. Read-only compatibility tooling can inspect historical stages; the new worker cannot treat an older or missing policy as sufficient. Startup records the control profile before accepting traffic. Readiness requires the configured database to pass this boundary check.

## Consequences

The governed Worker also uses this retained decision journal for the two
direct self-identity routes. Their versioned route grant, verified actor,
recipient and exact response digest bind intent, an unconfirmed pre-write
receipt and the observed local HTTP result. The standalone CORE identity
profile has no scheduler store or governance deployment ID and authenticates
only its minimal self projection under this contract.
[Self-identity boundary](../verification/v06-self-identity-disclosure.md)

Named team creation appends an actor-attributed installation decision in
the same transaction as canonical membership and the initial name. Its
exact operation receipt identifies the created workspace to its authorized
Administrator. The installation audit projection retains the bound resource
digest. [Team workspace boundary](../frontend/v06.1/team-workspace-creation.md)

Recipient-scoped provider-read grant changes tie their exact actor, target,
workspace and command digest to one scheduler transaction and retained
decision. The protected policy response records its own attributable
handoff under current authority. [Delegation boundary](../frontend/v06.1/workspace-provider-delegations.md)

Deployment upgrades the catalog before enabling a V06 management worker. Review binary rollback against schema compatibility. Restoring an older application must preserve all decisions and reconcile ambiguous effects before resuming. The migration does not introduce a second outbox, immutable proof store, global retention limit or operator exception path. Independent evidence custody, safe retention policy and end-to-end journal completeness remain qualification requirements.

[Enforcement map](../audit/v06-enforcement-map.md) · [Recovery and upgrade](../deployment/recovery.md)
