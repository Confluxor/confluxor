# Engineering Orchestrator roadmap

## Completed foundation

| Phase | Deliverable | Status |
| --- | --- | --- |
| 1 | Environment bootstrap | Verified on initial host |
| 2 | Subscription authentication | Verified |
| 3 | Protocol discovery | Verified |
| 4 | Codex provider | Offline verified |
| 5 | Documentation and reproducibility | Implemented |
| 6 | Live provider verification and hardening | In progress |

Phase 6 production discovery is live verified.
Production adapter agent execution is live verified.

Phase 6.12 Codex execution adapter hardening is implemented and offline
verified. It adds per-run integration restrictions and retrospective tool
telemetry. Complete tool isolation remains unverified.

See [Phase 6 discovery evidence](docs/verification/phase-06-discovery.md).

## Planned implementation

| Phase | Deliverable |
| --- | --- |
| 7 | OpenAI API inference provider |
| 8 | Amazon Bedrock and Ergo provider |
| 9 | Persistent Codex app-server execution |
| 10 | Provider capability negotiation and execution policy engine |
| 11 | PostgreSQL persistence |
| 12 | Durable job scheduler |
| 13 | Provider-independent context management |
| 14 | Local repository and historical context providers |
| 15 | Optional AWS documentation MCP integration |
| 16 | Optional AWS Context integration |
| 17 | Intelligent model and reasoning-effort routing |
| 18 | Multi-agent workflow engine |
| 19 | Quality gates and independent verification |
| 20 | Benchmarking and validated knowledge feedback |
| 21 | Dashboard and observability |
| 22 | Unattended execution and recovery |
| 23 | CI/CD, portability and public release |

## Experimental optimisation backlog

- Codex thread sampling and context reuse.
- Native context injection.
- Cache-preserving model and reasoning-effort changes.
- Native multi-agent execution.
- Named permission profiles.
- Dynamic tool registration.
- Environment-scoped execution.
- Native runtime telemetry.

Experimental capabilities require compatibility testing,
runtime verification and demonstrated value before adoption.

## Architectural constraints

- Subscription-first inference where appropriate.
- Paid inference requires explicit authorisation.
- Security compatibility is a hard routing constraint.
- External tools are denied by default.
- Context retrieval is independent of inference.
- AWS and local inference remain optional.
- Deterministic operations should not require LLM inference.
- Knowledge promotion requires verification and review.

See [architecture overview](docs/architecture/overview.md)
and the [architecture decisions](docs/adr/).
