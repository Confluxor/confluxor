# Engineering Orchestrator roadmap

| Milestone | Deliverable | Status |
| --- | --- | --- |
| A | PostgreSQL persistence, immutable migrations, scoped repositories, opt-in coordinator persistence and acceptance harness | **Accepted within test scope.** [Implementation](docs/implementation/08-milestone-a.md) · [Final evidence](docs/verification/milestone-a-final.md) |
| B | Atomic budget accounting, reservations and reconciliation, durable scheduling and recovery | Planned, next |
| C | Native inference providers, with commercial APIs evaluated under explicit spending controls and optional AWS and local adapters | Planned |
| D | Context intelligence over repository and reviewed history, with optional AWS Context and MCP | Planned |
| E | Managed agent tools with explicit authorisation and verified Codex containment | Planned |
| F | Intelligent provider and model routing, multi-agent execution and independent verification | Planned |
| G | Dashboard, management API and unattended operation | Planned |
| H | Hardening, benchmarking, portability and release | Planned |

## Historical foundation

The initial implementation established the Apple Silicon development environment, ChatGPT authentication, Codex discovery and a direct agent adapter. The provider-independent foundation added execution modes, capability contracts, registry, static policy, budget preflight and a coordinator for one explicitly selected provider. These foundations support later milestones. They do not establish native inference, durable scheduling or successful policy-bound Codex execution. [Implementation history](docs/implementation/) · [Phase 7 checkpoint](docs/verification/phase-07-final.md) · [Codex evidence](docs/verification/phase-06-discovery.md)

## Accepted scope and remaining gates

Milestone A records 392 offline tests across nine solution projects, 48 live operational security assertions and 11 live persistence groups. No required checks failed or were skipped. The test database has migrations 1 and 2. Production remains unmigrated. Interactive native Keychain retrieval passed. Clean-install provisioning, unattended Keychain retrieval and same-user process isolation remain open. [Final acceptance](docs/verification/milestone-a-final.md)

Before monetary dispatch, the platform needs atomic reservations and reconciliation. Coordinated Codex dispatch remains gated on confirmed preventive controls. Routing must treat policy compatibility as mandatory and use trusted evidence for provider and model selection. Repository context and reviewed execution evidence come first. Transfers to external context services require authorisation.

The repository remains private. Public release and licensing require explicit operator approval. [Architecture and decisions](docs/architecture/overview.md) · [Security guidance](SECURITY.md)
