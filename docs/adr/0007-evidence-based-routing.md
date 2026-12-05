# ADR 0007 · Evidence-based model routing

**Status** Accepted design. Direct Codex catalogue and telemetry are implemented. Milestone F drafts advisory ranking over supplied evidence. Runtime integration is planned.

Use provider capabilities, observed model availability, representative task outcomes, test results, token use, latency, quota and authorised monetary cost to inform routing. Account for startup overhead, reasoning effort and the task’s sandbox requirements. Use reviewed evidence with provenance and recency. Treat sparse or stale evidence as uncertainty.

Evaluate candidate routes on comparable tasks and record an auditable reason for route choices. Account-specific catalogue results belong to runtime discovery. Evidence of a good outcome authorises neither additional spend nor quota-reset redemption.

[ADR 0016](0016-opinionated-defaults-and-architectural-independence.md) defines subscription-first as the configurable default strategy. Rank only routes that pass mandatory security, capability, disclosure, availability, quota, budget and operator gates.

## Milestone F draft

Keep route ranking advisory and require fresh runtime admission independently.
Rank a versioned task-class and mode fixture set with complete reviewed
observations. Record eligibility, provenance, coverage and score margin.
Keep monetary routes outside F while preventive enforcement is unavailable.
Use token efficiency as a resource measure. The companion synthetic
coordination boundary verifies artifacts independently of participant claims
and holds for review. [Implementation](../implementation/milestone-f.md)

## V02.8 operator clarification

The personal reference deployment opts into subscription-first. Organizations choose their own funding, authentication, runtime and eligible routes. Historical receipts above retain their original scope. [Current decision and acceptance boundaries](0036-engineering-recipients-and-funding.md)

## V03 implementation

The stock worker can compare separately granted deployments, preserve complete comparable reviewed cohorts, and bind a selected recipient to the durable stage. Atomic accounting still controls execution. [Route contract](0037-qualified-route-selection.md) · [Verification and scope](../verification/v03-routing-and-scheduling.md)
