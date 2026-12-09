# T08 · Optional adoption, outcomes and coaching

Status: scoped integrated offline acceptance passed; privately integrated at `f5a9bd9`.
Baseline: verified T07 `a8554611bd68c4ec48938707aa3c3bc109d9e01b`.

Implement the canonical [T08 contract](../team-platform/spec.md#t08--ai-adoption-outcomes-and-coaching-foundation)
through existing management API, standalone CLI and optional team portal. Preserve
all T01–T07 product controls and unsupported-target disclosures.

## Receipt inventory

- First Registered clarification: immutable requester, owner, revision and mode.
- Membership history: time-bound eligibility; explicit human classification is new.
- B scheduling/settlement and execution receipts: attempts and token consumption,
  inclusive cache/reasoning semantics; no duplicate billing source.
- T05 review: exact candidate/report evidence, never inferred acceptance from PR state.
- I telemetry: existing reason vocabulary; process-local decisions cannot substitute
  for durable human outcome confirmation.
- New bounded evidence: observed intake metadata, reviewed disposition/correction,
  substantiated regression/rework and follow-up, and otherwise missing regime facts.

## Acceptance evidence required

Canonical adoption 6/10 and repeat 3/4; 12 tasks / 8 accepted / 96,000 tokens = 12,000
per accepted task; partial/zero/incompatible suppression; replay/correction and
historical requester attribution; mature regression 1/6 plus 2 pending; current
resource rights and anti-differencing disclosure; deterministic evidence-backed
coaching; matching API/CLI/browser chart/table output; reporting disabled without
execution disruption; versioned aggregate-only idempotent sink and disabled sends.

New migrations are additive. Existing SQL and integrity history remain immutable.
Real disposable PostgreSQL tests must establish both-lineage persistence and runtime
grants. Live vendor transmission and production deployment are outside this phase.

[Architecture decision](../adr/0034-rebuildable-outcome-reporting.md).

[Executed acceptance and limitations](../verification/t08-outcomes.md) · [V1 readiness](../verification/v1-readiness.md).

## V06 mutation receipts

The outcome, annotation and redaction POSTs keep their success status and revision
shape. Production requires an acknowledged exact-row check and separate current
recipient grant before the bounded response body. Reconcile uncertain delivery by
resending the same operation and inputs after restoring access. If a historical
redaction marker lacks actor provenance, the receipt returns an empty 404 and the
redaction remains effective. [Evidence and native fixture](../verification/v06-report-mutation-receipts.md)
