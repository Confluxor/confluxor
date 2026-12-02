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
| 7.1 | Provider-independent execution modes and capability contracts | Offline verified |
| 7.2 | Provider registry and static capability discovery | Offline verified |
| 7.3 | Execution policy and explicit tool authorisation | Offline verified |
| 7.4 | Subscription, monetary budget and resource consumption policy | Offline verified |
| 7.5 | Provider-independent execution coordinator and deterministic lifecycle | Offline verified |
| 7.6 | Codex smoke CLI integration with the execution coordinator | Offline verified. Controlled live execution blocked by preventive policy. |
| 7.7.1 | Codex security compatibility audit | Source audit recorded. |
| 7.7.2 | Targeted policy contract clarification and security compatibility regressions | Offline verification recorded. Production coordinated Codex execution remains blocked. |

Phase 6 production discovery is live verified.
Production adapter agent execution is live verified.

Phase 6.12 Codex execution adapter hardening is implemented and offline
verified. It adds per-run integration restrictions and retrospective tool
telemetry. Complete tool isolation remains unverified.

See [Phase 6 discovery evidence](docs/verification/phase-06-discovery.md).

Phase 7 establishes the provider-independent orchestration foundation. Phase 7.1 adds explicit execution modes and capability declarations while retaining the existing Codex agent path. [Phase 7.1 implementation](docs/implementation/07.1-execution-contracts.md)

Phase 7.2 adds explicit provider enablement, static discovery and registry-owned lazy initialisation. Codex is registered as agent execution only. [Phase 7.2 implementation](docs/implementation/07.2-provider-registry.md)

Phase 7.3 evaluates task requirements and explicit caller grants against confirmed static provider capabilities. Direct provider invocation retains its existing behavior. [Phase 7.3 implementation](docs/implementation/07.3-execution-policy.md)

Phase 7.4 adds provider-independent budget evaluation over supplied estimates and snapshots. Concurrent monetary execution requires future atomic reservation and reconciliation. [Phase 7.4 implementation](docs/implementation/07.4-budget-policy.md)

Phase 7.5 adds the application execution coordinator with ordered policy and budget checks, bounded waits and sanitised lifecycle evidence. It prohibits monetary dispatch. [Phase 7.5 implementation](docs/implementation/07.5-execution-coordinator.md)

Phase 7.6 moves smoke execution behind static authorisation, live catalogue discovery for eligible requests and the subscription budget policy. The production smoke request fails closed before acquisition because Codex lacks confirmed preventive controls for its requested access scope. [Phase 7.6 implementation](docs/implementation/07.6-codex-coordinator.md)

Phase 7.7.2 clarifies execution mechanisms, authorised inference transport and task permissions. It adds independent coverage for the nine preventive capability gaps and documents a proposed bounded engineering profile. [Sanitised audit](docs/verification/phase-07.7.1-security-audit.md) · [Policy clarification](docs/implementation/07.7.2-policy-clarification.md) · [Offline verification](docs/verification/phase-07.7.2.md)

## Persistence and planned implementation

| Phase | Deliverable | Status |
| --- | --- | --- |
| 8.1 | Provider-independent persistence contracts and PostgreSQL design | Implemented and verified offline. [Evidence](docs/verification/phase-08.1.md) |
| 8.2.1–8.2.7 | Dedicated local PostgreSQL security configuration and verification | Manual setup reported live verified (46 checks). |
| 8.2.8 | Reproducible PostgreSQL 17 security scripts and runbook | Implemented and offline verified. Live script execution remains unverified. [Evidence](docs/verification/phase-08.2.md) |
| 8.3.1 | Npgsql dependency, PostgreSQL persistence project and connection infrastructure | Offline verified in the subsequent operator run. [Evidence](docs/verification/phase-08.3.1.md) |
| 8.3.2 | Versioned SQL migration infrastructure and explicit migration CLI | Implemented and verified offline. The operator subsequently exercised migration commands live on test. [Evidence](docs/verification/phase-08.3-live.md) |
| 8.3.3 | Initial application schemas and least-privilege grants | Offline verified. One immutable migration applied and validated on test. Production remains unmigrated. [Evidence](docs/verification/phase-08.3-live.md) |
| 8.3.4 | Live test-database migration verification | Operator reported 175 assertions and a final production inspection. Final acceptance awaits live operational security verification. [Evidence](docs/verification/phase-08.3-live.md) |
| 8.3.4.1.1 | Migration security preflight correction | Offline verified. Runtime metadata drift rejection and acknowledged contention were subsequently exercised live. Lost acknowledgements and ambiguous commits have offline evidence only. [Evidence](docs/verification/phase-08.3-live.md) |
| 8.3.4.9.2 | Operational PostgreSQL security verification and evidence consolidation | Implemented and verified offline. The Swift-backed operational run passed 15 of 48 checks. All four credential retrievals failed. Clean-install scripts remain live-unverified. [Implementation](docs/implementation/08.3.4-live-verification.md) |
| 8 · Milestone A | PostgreSQL repositories, test acceptance harness and optional coordinator persistence | Operator-reported live security 48/48 and migrations 1 and 2 applied to test only. Live persistence 6 passed, 1 failed and 4 skipped. The execution insert binding for the reported `42804` was corrected offline. Operator live acceptance remains pending. [Implementation](docs/implementation/08-milestone-a.md) · [Verification](docs/verification/milestone-a.md) |
| 9 | Atomic budget reservations and consumption reconciliation before monetary dispatch | Planned |
| 10 | Native OpenAI inference | Planned |
| 11 | AWS Bedrock and Amazon Ergo | Optional |
| 12 | Local inference | Optional |
| 13 | Durable scheduling and recovery | Planned |
| 14 | Managed agent tools with explicit authorisation | Planned |
| 15 | Provider-independent context orchestration, local repository and reviewed historical evidence | Planned |
| 16 | AWS Context and documentation MCP integration | Optional |
| 17 | Codex runtime containment, verified policy binding and persistent app-server execution where eligible | Planned |
| 18 | Provider capability negotiation and intelligent model and reasoning-effort routing | Planned |
| 19 | Multi-agent workflows and quality gates with independent verification | Planned |
| 20 | Benchmarking and validated knowledge feedback | Planned |
| 21 | Dashboard and observability | Planned |
| 22 | Unattended execution | Planned |
| 23 | CI/CD, portability and public release | Planned |

Production coordinated Codex inference remains blocked pending verified preventive controls, including filesystem and network containment and policy-bound execution. Retrospective telemetry does not establish prevention, and registry shutdown can wait for non-cooperative providers. Subscription quota checks remain non-atomic, hard additional-credit prevention remains unverified, and quota-reset redemption stays disabled. Monetary preflight does not reserve funds or authorise monetary dispatch. The earlier manual PostgreSQL setup replaced local trust rules with peer and SCRAM. Verify the active rules and runtime grants on each deployment before storing operational or financial data. [Persistence design](docs/adr/0014-postgresql-persistence.md)

## Experimental optimisation backlog

- Codex thread sampling and context reuse.
- Native context injection.
- Cache-preserving model and reasoning-effort changes.
- Native multi-agent execution.
- Native named permission profiles.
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

## Phase 7 final verification checkpoint

The provider-independent orchestration foundation is
implemented and verified offline.

Final verification passed 213/213 tests with no build
warnings or errors.

Production policy rejection was verified before provider
acquisition, with zero inference dispatch attempts.

Successful coordinated Codex inference remains blocked
pending verified runtime enforcement.

See [Phase 7 final verification](docs/verification/phase-07-final.md).

<!-- milestone-a-final-acceptance -->

## Milestone acceptance checkpoint

Milestone A - PostgreSQL persistence: **Accepted**.

Milestone B - Atomic budget accounting and durable
scheduling: Next.

[Final Milestone A evidence](docs/verification/milestone-a-final.md).
