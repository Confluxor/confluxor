# Orchestrix roadmap

The Orchestrix foundation work adds a protected-test gate and a shorter
onboarding path ahead of Milestone P. GitHub activation and the coordinated
source rename remain operator decisions. [Foundation evidence](docs/verification/orchestrix-foundation.md)

| Milestone | Deliverable | Status |
| --- | --- | --- |
| A | PostgreSQL persistence, immutable migrations, scoped repositories, opt-in coordinator persistence and acceptance harness | **Accepted within test scope.** [Implementation](docs/implementation/08-milestone-a.md) · [Final evidence](docs/verification/milestone-a-final.md) |
| P | Platform and Provider Independence | **Planned, next** · [Scope](#milestone-p--platform-and-provider-independence) |
| B | Atomic budget accounting, reservations and reconciliation, durable scheduling and recovery | Planned |
| C | Native inference providers, with commercial APIs evaluated under explicit spending controls and optional AWS and local adapters | Planned |
| D | Context intelligence over repository and reviewed history, with optional AWS Context and MCP | Planned |
| E | Managed agents, explicitly authorised tools and verified execution containment, including Codex compatibility | Planned |
| F | Intelligent provider and model routing, multi-agent execution and independent verification | Planned |
| G | Dashboard, management API and unattended operation | Planned |
| H | Hardening, benchmarking and operator-approved public release | Planned |

## Milestone P – Platform and Provider Independence

Milestone P is planned next and establishes the verified independence baseline before dependent functionality. Preserve the accepted Milestone A test scope and original reference workflow. Apply the [product direction ADR](docs/adr/0016-opinionated-defaults-and-architectural-independence.md) and [platform decisions](docs/adr/0015-hardware-and-platform-independence.md).

### Retrospective foundation and Milestone A audit

- Inspect Core project references and source for concrete provider dependencies, hardcoded provider identifiers, mandatory Codex assumptions and subscription-specific fields or assumptions in generic contracts.
- Inspect coordinator, persistence and budget policy paths for provider-specific logic in generic components. Distinguish legitimate subscription accounting and adapter-specific implementation from inappropriate coupling.
- Inspect composition, bootstrap and storage boundaries for mandatory macOS dependencies, hardcoded CPU or GPU assumptions, fixed credential backends, non-portable paths and defaults that cannot be overridden.
- Audit generic coordination, policy, budget, registry and persistence tests housed in provider-specific projects. Keep provider-specific tests with their adapter.
- Correct confirmed coupling before dependent functionality is built. Preserve Milestone A functionality and legitimate provider-specific adapters. Keep applied migration bytes immutable and use new migrations for any necessary schema changes. Run focused and full regression verification for modified functionality.

Initial source observations for the audit include a Core project with zero concrete provider references, explicit caller-selected smoke composition, subscription-oriented contracts and policy in Core, generic fixture suites in the Codex test project, an inactive provider configuration scaffold and reference-specific bootstrap and database operator tooling. These observations define audit inputs. P must determine the necessary corrections and verify them.

### Implementation scope

- Establish deterministic, configuration-driven defaults, provider registration and host adapter selection. Add dependency enforcement and independent provider contract verification.
- Add platform capability detection, credential abstraction and portable database connectivity under existing security boundaries. Validate cross-platform tool and runtime dependencies.
- Provide native and containerised deployment foundations, ARM64 and x64 Docker images and Compose. Define Kubernetes and manual .NET deployment paths and verify claimed support.
- Add cross-platform CI and record OS, architecture and deployment-specific evidence, including reference macOS regression coverage.

### Milestone P acceptance criteria

All criteria below require fresh evidence. They remain open.

| Area | Required evidence |
| --- | --- |
| Core dependency boundary | Core builds without concrete provider dependencies. Adding a provider requires no provider-specific Core changes. Automated architecture checks enforce the boundary. |
| Configured composition | Application starts with zero inference providers enabled. Offline operation works without Codex. Alternative providers are selectable through configuration. Confirm the original default preferences remain available and overridable. |
| Provider contracts | Generic orchestration tests use generic or fake providers. Provider-specific tests remain isolated. Unsupported required capabilities fail safely. Validate the abstraction independently with at least two substantially different execution mechanisms. Synthetic fixtures can prove contract behaviour. Live support claims require separate evidence. |
| Security and finance | Routing preferences cannot bypass security, disclosure grants, budget, quota or operator restrictions. Subscription credits and monetary cost remain distinct. No automatic unauthorised fallback or spending. |
| Portability | Verify each claimed OS, architecture and deployment mode. Check host-semantic paths, credential access, capability detection, least privilege, production/test isolation and verified remote TLS where applicable. Record missing platform evidence. |

Production native inference adapters remain in C. Managed tools and execution containment remain in E. [Provider architecture](docs/architecture/providers.md) · [Platform architecture](docs/architecture/platform-portability.md)

## Historical foundation

The initial implementation established the Apple Silicon development environment, ChatGPT authentication, Codex discovery and a direct agent adapter. The provider-independent foundation added execution modes, capability contracts, registry, static policy, budget preflight and a coordinator for one explicitly selected provider. These foundations support later milestones. They do not establish native inference, durable scheduling or successful policy-bound Codex execution. [Implementation history](docs/implementation/) · [Phase 7 checkpoint](docs/verification/phase-07-final.md) · [Codex evidence](docs/verification/phase-06-discovery.md)

## Accepted scope and remaining gates

Milestone A records 392 offline tests across nine solution projects, 48 live operational security assertions and 11 live persistence groups. No required checks failed or were skipped. The test database has migrations 1 and 2. Production remains unmigrated. Interactive native Keychain retrieval passed. Clean-install provisioning, unattended Keychain retrieval and same-user process isolation remain open. [Final acceptance](docs/verification/milestone-a-final.md)

Before monetary dispatch, the platform needs atomic reservations and reconciliation. Coordinated Codex dispatch remains gated on confirmed preventive controls. Routing must treat policy compatibility as mandatory and use trusted evidence for provider and model selection. Repository context and reviewed execution evidence come first. Transfers to external context services require authorisation.

The project is licensed under Apache-2.0. The repository remains private and public release requires explicit operator approval. [Licence](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md) · [Architecture and decisions](docs/architecture/overview.md) · [Security guidance](SECURITY.md)

## Implementation roadmap diagram

The diagram shows milestone order. Milestone A is accepted within the test scope. P is the next planned milestone, followed by B through H.

```mermaid
flowchart TB
    A["A · Persistence<br/>Accepted within test scope"] --> PORT["P · Platform and Provider Independence<br/>Retrospective audit and portability"]
    PORT --> B["B · Atomic budget and scheduling"]
    B --> C["C · Native inference adapters"]
    C --> D["D · Context intelligence"]
    D --> E["E · Managed tools and containment"]
    E --> F["F · Routing and multi-agent execution"]
    F --> G["G · Management and unattended operation"]
    G --> H["H · Hardening, benchmarks and release"]
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    class A live
    class PORT,B,C,D,E,F,G,H planned
```

## Mandatory public release governance gate

GitHub repository-level enforcement is deferred until public release
because the current private repository plan does not support the
required branch protection and ruleset features.

During private development, deterministic local verification and
explicit operator approval remain mandatory. Local verification
must not be represented as equivalent to remote merge enforcement.

Public release is not complete until:

- [ ] The operator explicitly authorises public visibility.
- [ ] Repository rulesets and branch protection are activated.
- [ ] Direct implementation-agent pushes to main are prohibited.
- [ ] Trusted integrity and regression checks are mandatory.
- [ ] Required check publishers are independently verified.
- [ ] Agent and operator approval identities are separated.
- [ ] Exact-change human approval is verified end to end.
- [ ] Approval withdrawal and stale approval handling are verified.
- [ ] Unauthorised protected test changes demonstrably cannot merge.
- [ ] Legitimate additive tests can be introduced without weakening
      existing behavioural contracts.
- [ ] Governance self-modification and bypass attempts are tested.
- [ ] Third-party licensing and security audits are complete.

These are mandatory Milestone H acceptance criteria.
