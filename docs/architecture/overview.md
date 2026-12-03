# Architecture overview

Engineering Orchestrator is a general-purpose control plane for engineering tasks across providers, platforms, hardware and deployment models. Its governing principle is **Opinionated defaults. Configurable preferences. Independent abstractions. Mandatory security invariants.** The default profile expresses the original use case. Core contracts and enforcement apply across deployments. The sections below distinguish current implementation from target design. [Architecture diagrams](diagrams.md) · [Documentation index](../README.md) · [Product architecture decision](../adr/0016-opinionated-defaults-and-architectural-independence.md)

## Default profile and deployment model

The reference profile is an always-on Apple Silicon Mac mini running natively on macOS with local PostgreSQL and macOS Keychain. It prefers subscription-backed inference and Codex, and keeps commercial APIs explicitly budgeted and AWS, Ergo and local inference optional. Native service management, profile-driven routing, and unattended operation are intended behaviours. The current worker is a heartbeat scaffold and the database operator tooling is macOS-specific. [Original default profile](../deployment/default-profile.md)

Target deployments include native macOS, Linux and Windows on ARM64 and x64, Docker on ARM64 and x64, Kubernetes, bare metal and virtual machines. Additional architectures depend on the runtime and dependencies. A CPU-only or GPU-equipped orchestration host can use a separately selected local or remote inference host. Acceleration belongs to the inference runtime. Platform support claims require evidence for each OS, architecture and deployment mode. The recorded reference evidence covers native macOS ARM64. [Platform portability](platform-portability.md)

## Components and composition

| Component | Current responsibility | Target direction |
| --- | --- | --- |
| [Core](../../src/Orchestrator.Core/) | Registry, execution and capability contracts, static execution policy, deterministic budget preflight, explicit-provider coordination and optional persistence contracts | Provider-independent orchestration across verified mechanisms, with routing and durable scheduling |
| [Provider adapters](providers.md) | Codex implements catalogue, health, quota and delegated execution | Independent adapters for subscription-backed, API, cloud, local, remote self-hosted and custom backends |
| [PostgreSQL adapter](../../src/Orchestrator.Persistence.PostgreSql/) | Purpose-bound Npgsql pools, migration catalog and scoped persistence repositories | Portable, explicitly configured connectivity and durable scheduling and accounting |
| [Worker](../../src/Orchestrator.Worker/) and [operator tools](../../tools/) | Worker heartbeat, explicit database migrator and standalone Codex diagnostics and smoke CLI | Trusted composition, general task submission, management and deployment lifecycle |
| [Host infrastructure](platform-portability.md#planned-infrastructure-boundaries) | Provider-specific subprocess handling and reference macOS database operator tooling | Capability detection, credential retrieval, process lifecycle, execution isolation, filesystem conventions and service management |

Target composition resolves product defaults, a selected deployment profile, user configuration, explicit environment overrides and permitted task preferences in a documented order. It selects provider registrations and platform adapters and resolves secrets through a separate purpose-bound channel. Core consumes contracts and policy-relevant evidence. The registry owns lazily acquired providers. Today callers supply registrations and grants explicitly. The worker consumes host logging configuration, and the provider JSON is an inactive scaffold. [Configuration precedence](../configuration.md#target-precedence-and-enforcement) · [Provider lifecycle](providers.md#registration-and-lifecycle)

## Execution lifecycle

The current coordinator accepts an explicitly selected provider and one execution proposal. It verifies static policy and initial budget before acquisition. It checks health and applicable catalogue and quota evidence and evaluates fresh budget before a single eligible dispatch. The caller can opt into persistence by registering a task and supplying a stable invocation UUID. Dispatch then requires fresh acknowledged intent. Result acceptance and observed consumption remain distinct from provider status. Lost acknowledgements or unconfirmed outcomes require reconciliation by invocation identity. [Lifecycle diagrams](diagrams.md#execution-lifecycle) · [Coordinator record](../implementation/07.5-execution-coordinator.md)

The target supports native pure inference, orchestrator-managed agents and delegated external agents. These mechanisms have different enforcement boundaries. The current delegated adapter has earlier direct-execution live evidence. Strict coordinated Codex dispatch stops before provider acquisition because required preventive controls are unconfirmed. [Provider architecture](providers.md) · [Codex evidence and controls](../providers/codex.md)

## Context, routing and resource governance

Planned retrieval starts with permitted repository content, architecture documentation and reviewed historical evidence. Validate provenance, freshness and access, allocate context to the selected request and permit only verified, reviewed outcomes into trusted knowledge. AWS Context and MCP are optional and external transfer requires authorisation. [Context governance](../adr/0009-context-orchestration.md)

Target routing applies required capabilities, provider availability, security, disclosure grants, budget, quota and operator restrictions as eligibility gates before ranking. Subscription-first is the default preference. Operators can choose local-first, cost, quality, latency, privacy, cloud-only, offline-only, explicit selection or custom weighting. Evaluate eligible routes on reviewed outcomes and record the reason. Missing credentials confer no fallback or spending authority. [Routing](../adr/0007-evidence-based-routing.md) · [Configuration](../configuration.md)

Budget preflight exists today. Quota windows, usage credits and currency-denominated spend remain distinct. Monetary dispatch is blocked pending atomic reservation and reconciliation in Milestone B. [Accounting](../adr/0004-quota-and-cost-accounting.md) · [Budget preflight](../adr/0012-budget-policy.md)

## Persistence and security boundaries

PostgreSQL owns durable execution state and evidence. Production and test have separate databases, roles and credentials. The target supports local, remote, managed and containerised PostgreSQL. Verified TLS and appropriate authentication are mandatory for remote connections. Plaintext is restricted to literal loopback profiles. The library exposes verified TLS configuration. The current migrator and operator runbooks use the loopback profile, and remote deployment lacks live verification. [Database security](database-security.md) · [Connection configuration](../configuration.md#postgresql)

Milestone A accepted migrations 1 and 2 on test, scoped repositories, idempotent writes, versioned transitions and atomic finalisation of local execution evidence and observed consumption. Provider dispatch lies outside the transaction. Quota observations append independently. Production remains unmigrated. [Milestone A implementation](../implementation/08-milestone-a.md) · [Acceptance evidence](../verification/milestone-a-final.md)

Trusted callers authorise input and recipient, task access and funding separately. Treat supplier responses and retrieved context as untrusted. Require confirmed preventive controls for the exact scope, validate paths under host semantics and apply equivalent fail-closed defaults across native and containerised deployments. Protect credentials, raw data and identifiers from exported evidence. [Tool authorisation](../adr/0008-explicit-tool-authorisation.md) · [Security and spending](../adr/0005-security-and-spending.md)

## Implementation status and target gates

The provider registry, coordinator, execution and budget policy have offline fixture evidence. Codex discovery and earlier direct delegated execution have scoped live evidence. PostgreSQL test persistence and interactive native Keychain retrieval have scoped live evidence. Remote PostgreSQL, cross-platform operation, unattended credentials and same-user process isolation remain unverified. [Foundation history](../implementation/) · [Coordinator checkpoint](../verification/phase-07-final.md) · [Verification history](../verification/)

Milestone P audits provider and platform coupling in the foundation and accepted Milestone A, then verifies configurable composition, contract independence and portable deployment. Durable scheduling, independent production inference adapters, context intelligence, managed agents, routing, management and unattended operation follow their roadmap gates. [Roadmap and acceptance criteria](../../ROADMAP.md)

## Architecture decisions


1. [.NET 10 and PostgreSQL 17](../adr/0001-dotnet-and-postgresql.md)
2. [Subscription-first providers](../adr/0002-subscription-first-providers.md)
3. [App-server discovery and CLI execution](../adr/0003-codex-discovery-and-execution.md)
4. [Quota and monetary accounting](../adr/0004-quota-and-cost-accounting.md)
5. [Security and spending boundaries](../adr/0005-security-and-spending.md)
6. [Provider-independent context](../adr/0006-provider-independent-context.md)
7. [Evidence-based routing](../adr/0007-evidence-based-routing.md)
8. [Explicit tool authorisation](../adr/0008-explicit-tool-authorisation.md)
9. [Context orchestration](../adr/0009-context-orchestration.md)
10. [Execution modes](../adr/0010-execution-modes.md)
11. [Provider registry and ownership](../adr/0011-provider-registry.md)
12. [Deterministic budget preflight](../adr/0012-budget-policy.md)
13. [Provider-independent execution coordination](../adr/0013-execution-coordinator.md)
14. [PostgreSQL persistence](../adr/0014-postgresql-persistence.md)
15. [Hardware and platform independence](../adr/0015-hardware-and-platform-independence.md)
16. [Opinionated defaults and architectural independence](../adr/0016-opinionated-defaults-and-architectural-independence.md)
