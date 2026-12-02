# Architecture overview

Engineering Orchestrator is a control plane for remote inference. Its design prioritises subscription capacity, explicitly budgeted API access and measurable routing outcomes. The Apple Silicon host is the initial deployment environment. AWS and local inference are optional.

| Component | Current responsibility |
| --- | --- |
| [Orchestrator.Core](../../src/Orchestrator.Core/ProviderContracts.cs) | Provider-independent execution coordinator, registry, static execution and budget policies, and capability, catalogue, quota, execution and health contracts. Model descriptors expose reasoning efforts, service tiers, modalities and visibility. Execution requests specify a mode, sandbox, deadline and model. Results include status, duration, token usage and observed tool activity with event stream coverage. Quota contracts represent rate-limit windows and credits separately from monetary API credit. |
| [Orchestrator.Providers.Codex](../../src/Orchestrator.Providers.Codex/CodexProvider.cs) | Discovers models and subscription quota over app-server stdio. Runs agent tasks through a separate CLI subprocess. |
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

Future scheduling will use durable PostgreSQL state. Routing will consume provider capabilities, quota, monetary cost and reviewed outcomes. Context retrieval will expose provider-independent interfaces and prioritise local repository content and reviewed historical evidence. Hosted services and MCP are optional integrations subject to data-sharing approval.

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

Phase 7.6 adds optional model and reasoning-effort validation after static authorisation, before quota-gated dispatch. The coordinator consumes an explicit Codex quota read with a local receipt timestamp and checks optional retrospective response, tool, token and post-quota requirements. Reported quota evidence contains numeric windows, status and provenance. The registry owns the sole provider instance. Codex agent execution supplies sandbox configuration and telemetry. The smoke request is denied before acquisition because the adapter lacks confirmed preventive controls required by the access policy. [Phase 7.6 implementation](../implementation/07.6-codex-coordinator.md)

Phase 7.7.2 distinguishes native tool-free inference (`PureInference`), managed agents (`AgentExecution`) and delegated runtimes (`AgentExecution`). Trusted composition authorises submission of approved input to the selected inference recipient. The task policy separately governs network access, onward disclosure and side effects. A workspace ceiling and exact path grants require runtime enforcement. The strict Codex request remains a fail-closed regression, and the proposed bounded profile remains ineligible for production Codex dispatch. [Policy clarification](../implementation/07.7.2-policy-clarification.md) · [Capability gaps](../verification/phase-07.7.1-security-audit.md)
