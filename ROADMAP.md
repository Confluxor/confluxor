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

## Planned implementation

| Phase | Deliverable |
| --- | --- |
| Later | Atomic budget reservation and reconciliation before monetary dispatch |
| Later | Investigate preventive runtime containment and policy binding for delegated agents |
| 8 | OpenAI API inference provider, Amazon Bedrock and Ergo provider, and optional local model providers |
| 9 | Persistent Codex app-server execution |
| 10 | Provider capability negotiation |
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
