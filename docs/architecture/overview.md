# Architecture overview

See the [architecture diagrams](diagrams.md) and [documentation index](../README.md).

Engineering Orchestrator is an open-source, hardware-independent control plane for model-backed engineering work. Its design prioritises subscription capacity, explicitly budgeted API access and measurable routing outcomes. The .NET core remains independent of host operating system, CPU architecture, provider and credential backend. The Apple Silicon Mac mini is the reference development environment. Native and containerised targets use common orchestration contracts and platform adapters, with equivalent security gates. AWS and local inference are optional. [Platform portability](platform-portability.md) · [Portability ADR](../adr/0015-hardware-and-platform-independence.md)

| Component | Current responsibility |
| --- | --- |
| [Orchestrator.Core](../../src/Orchestrator.Core/ProviderContracts.cs) | Provider-independent execution coordinator, registry, static execution and budget policies, and capability, catalogue, quota, execution and health contracts. Model descriptors expose reasoning efforts, service tiers, modalities and visibility. Execution requests specify a mode, sandbox, deadline and model. Results include status, duration, token usage and observed tool activity with event stream coverage. Quota contracts represent rate-limit windows and credits separately from monetary API credit. |
| [Orchestrator.Providers.Codex](../../src/Orchestrator.Providers.Codex/CodexProvider.cs) | Discovers models and subscription quota over app-server stdio. Runs agent tasks through a separate CLI subprocess. |
| [Orchestrator.Persistence.PostgreSql](../implementation/08.3.1-npgsql-infrastructure.md) | Validates the four database/login purposes and owns Npgsql connection pools for explicit asynchronous acquisition. References Core, which stays independent of Npgsql. Contains the embedded migration catalog, planner and PostgreSQL repositories for execution, accounting and quota evidence. |
| [DatabaseMigrator](../implementation/08.3.2-migration-infrastructure.md) | Operator CLI for explicit validation, planning and authorised apply. The catalog embeds schema migration 1 and application table migration 2. |
| [Orchestrator.Worker](../../src/Orchestrator.Worker/Worker.cs) | A hosted heartbeat scaffold. Provider wiring, persistence and job scheduling are planned. |
| [CodexProbe](../../tools/CodexProbe/Program.cs) | Historical live discovery tool. Its raw outputs can contain sensitive data and belong outside Git. |
| [CodexSmokeTest](../implementation/06-live-verification.md) | Standalone CLI for production-provider health, sanitised discovery and explicitly authorised, quota-gated subscription inference. Command-line guards are verified offline. Controlled agent execution is live verified. |
| [Offline harness](../../tests/Orchestrator.Providers.Codex.Tests/Program.cs) | Runs coordinator, budget, policy, registry, transport, discovery and execution tests using fake providers, fake processes and synthetic fixtures. |

Phase 7.1 defines `PureInference` and `AgentExecution`. Existing requests default to `AgentExecution`. Capability descriptors identify a provider and declare support for execution modes, discovery, reporting, sandbox options and preventive tool isolation. Capability states distinguish supported, unsupported, unverified and unknown.

Codex supports agent execution only. The execution adapter rejects unsupported modes before starting login or execution subprocesses. It requests ephemeral sessions, skips user configuration and narrows integrations per run while keeping sandboxed shell access. Observed tool items inform retrospective smoke-test acceptance. Complete event coverage and external tool isolation remain unverified. [ADR 0010](../adr/0010-execution-modes.md) · [Phase 7.1 verification evidence](../verification/phase-07.1.md)

Phase 7.2 adds a static registry keyed by provider identifier. Listings and mode filtering read registration metadata without activating adapters. Explicit acquisition shares a lazy instance for each enabled provider. Health, catalogue and quota remain runtime observations through their existing interfaces. Enabled mode matches are candidates for task policy evaluation. The smoke CLI composes the Codex registration and owns the registry lifetime. [ADR 0011](../adr/0011-provider-registry.md) · [Phase 7.2 verification evidence](../verification/phase-07.2.md)

Phase 7.3 evaluates static task eligibility from the registered metadata, task requirements and explicit caller authorisation. It checks preventive guarantees for the effective access scope, with hard denials before human approval. It treats runtime health, quota, cost and retrospective observations independently. [Phase 7.3 implementation](../implementation/07.3-execution-policy.md) · [Verification evidence](../verification/phase-07.3.md)

Phase 7.4 evaluates budgets after static execution eligibility. Core uses explicit funding, grants, resource estimates and supplied quota and capacity snapshots. It checks every applicable monetary scope and evaluates subscription windows against the same reserve independently. Budget decisions supply no atomic reservation or preventive provider spending control. Direct invocation stays outside this policy. Monetary execution requires atomic reservation and reconciliation. [ADR 0012](../adr/0012-budget-policy.md) · [Phase 7.4 implementation](../implementation/07.4-budget-policy.md)

Phase 7.5 makes the coordinator the application entry point for an explicitly selected execution. It applies static policy and initial budget checks before acquisition and requires runtime health and applicable quota evidence before a fresh budget decision. It forwards required constraints and handles one dispatch under a finite coordination deadline. Provider status, coordinated acceptance and observed consumption remain distinct. Monetary dispatch is disabled and subscription quota is non-atomic. The Codex smoke CLI now uses that entry point. [ADR 0013](../adr/0013-execution-coordinator.md) · [Phase 7.5 implementation](../implementation/07.5-execution-coordinator.md)

Phase 8.1 adds optional Core persistence contracts for execution identity, dispatch intent, bounded history, typed lifecycle and policy evidence, observed consumption and numeric quota observations. Execution finalisation and observed consumption form one atomic storage operation. Provider inference lies outside that transaction and an interrupted attempt can leave an uncertain outcome. Milestone A implements the PostgreSQL adapter and optional constructor injection into the coordinator. Durable execution requires a caller-stable UUID and acknowledged dispatch intent. Core retains its provider-independent persistence contract. [ADR 0014](../adr/0014-postgresql-persistence.md) · [Phase 8.1 implementation](../implementation/08.1-persistence-contracts.md)

Phase 8.2.8 captures the previously verified manual PostgreSQL security setup in explicit operator scripts. Separate owner, migration and runtime roles protect dedicated production and test databases. Peer, SCRAM, default-deny authentication and protected local recovery stay outside Core, as does the macOS Keychain helper. Scripts have offline fixture evidence. [Database security](database-security.md) · [Verification](../verification/phase-08.2.md)

Future scheduling will use durable PostgreSQL state. Routing will consume provider capabilities, quota, monetary cost and reviewed outcomes. Context retrieval will expose provider-independent interfaces and prioritise local repository content and reviewed historical evidence. Hosted services and MCP are optional integrations subject to data-sharing approval.

Phase 8.3.2 adds versioned PostgreSQL migration infrastructure with exact-byte checksums, prefix validation and a session advisory lock. The CLI uses external credential injection and assumes the mapped owner only inside transactions. Apply creates and checks its own history infrastructure before any application migrations run. Operator-reported live evidence covers test status, plan, validate, contention, rollback, apply, effective privileges, drift and idempotency. [Live evidence](../verification/phase-08.3-live.md) · [Migration implementation](../implementation/08.3.2-migration-infrastructure.md) · [Verification](../verification/phase-08.3.2.md)

Phase 8.3.3 reserves `metadata` for migration history and infrastructure. Application boundaries are `orchestration` for projects, tasks, executions, attempts and future scheduling, `accounting` for consumption, tokens, credits, money and future reservations, and `observability` for lifecycle and policy evidence, provider observations and historical quota snapshots. Immutable migration 1 defines these schemas and their access rules for both databases. Migration 2 adds the application tables, history indexes and object-level grants. The `public` schema remains restricted and unused. [Initial schemas](../implementation/08.3.3-initial-schemas.md)

Phase 8.3.4.9.2 separates the operator security verifier's empty-database provisioning default from operational checks after migration. Both use the same exact database, role, ACL and authentication rules. Operational checks compare selected catalog metadata and inspect probe residue. DatabaseMigrator owns migration-specific validation. The operator reported all 48 operational security assertions passed using the native Keychain backend in the test-only Milestone A acceptance command. PostgreSQL repository failures expose fixed operation and category information, with an allowlisted SQLSTATE when available. Final test acceptance also passed all 11 live persistence groups. Production remains unmigrated. [Final evidence](../verification/milestone-a-final.md) [Milestone A](../implementation/08-milestone-a.md) · [Verification modes](database-security.md#security-verification-modes)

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

Phase 7.6 adds optional model and reasoning-effort validation after static authorisation, before quota-gated dispatch. The coordinator consumes an explicit Codex quota read with a local receipt timestamp and checks optional retrospective response, tool, token and post-quota requirements. Reported quota evidence contains numeric windows, status and provenance. The registry owns the sole provider instance. Codex agent execution supplies sandbox configuration and telemetry. The smoke request is denied before acquisition because the adapter lacks confirmed preventive controls required by the access policy. [Phase 7.6 implementation](../implementation/07.6-codex-coordinator.md)

Phase 7.7.2 distinguishes native tool-free inference (`PureInference`), managed agents (`AgentExecution`) and delegated runtimes (`AgentExecution`). Trusted composition authorises submission of approved input to the selected inference recipient. The task policy separately governs network access, onward disclosure and side effects. A workspace ceiling and exact path grants require runtime enforcement. The strict Codex request remains a fail-closed regression, and the proposed bounded profile remains ineligible for production Codex dispatch. [Policy clarification](../implementation/07.7.2-policy-clarification.md) · [Capability gaps](../verification/phase-07.7.1-security-audit.md)
