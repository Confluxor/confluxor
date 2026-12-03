# ADR 0007 · Evidence-based model routing

**Status** Accepted design. Direct Codex catalogue and telemetry are implemented. Evaluation and automated routing are planned.

Use provider capabilities, observed model availability, representative task outcomes, test results, token use, latency, quota and authorised monetary cost to inform routing. Account for startup overhead, reasoning effort and the task’s sandbox requirements. Use reviewed evidence with provenance and recency. Treat sparse or stale evidence as uncertainty.

Evaluate candidate routes on comparable tasks and record an auditable reason for route choices. Account-specific catalogue results belong to runtime discovery. Evidence of a good outcome authorises neither additional spend nor quota-reset redemption.

[ADR 0016](0016-opinionated-defaults-and-architectural-independence.md) defines subscription-first as the configurable default strategy. Rank only routes that pass mandatory security, capability, disclosure, availability, quota, budget and operator gates.
