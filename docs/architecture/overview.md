# Architecture overview

Engineering Orchestrator is a control plane for remote inference. Its design prioritises subscription capacity, explicitly budgeted API access and measurable routing outcomes. The Apple Silicon host is the initial deployment environment. AWS and local inference are optional.

| Component | Current responsibility |
| --- | --- |
| [Orchestrator.Core](../../src/Orchestrator.Core/ProviderContracts.cs) | Independent catalogue, quota, execution and health interfaces. Model descriptors expose reasoning efforts, service tiers, modalities and visibility. Execution contracts carry the requested sandbox, deadline and model plus result status, duration, token usage and observed tool activity with event stream coverage. Quota contracts represent rate-limit windows and credits separately from monetary API credit. |
| [Orchestrator.Providers.Codex](../../src/Orchestrator.Providers.Codex/CodexProvider.cs) | Discovers models and subscription quota over app-server stdio. Runs agent tasks through a separate CLI subprocess. |
| [Orchestrator.Worker](../../src/Orchestrator.Worker/Worker.cs) | A hosted heartbeat scaffold. Provider wiring, persistence and job scheduling are planned. |
| [CodexProbe](../../tools/CodexProbe/Program.cs) | Historical live discovery tool. Its raw outputs can contain sensitive data and belong outside Git. |
| [CodexSmokeTest](../implementation/06-live-verification.md) | Standalone CLI for production-provider health, sanitised discovery and explicitly authorised, quota-gated subscription inference. Command-line guards are verified offline. Controlled agent execution is live verified. |
| [Offline harness](../../tests/Orchestrator.Providers.Codex.Tests/Program.cs) | Runs the transport, discovery and execution tests using fake processes and synthetic fixtures. |

The Codex CLI path is an agent execution adapter. Phase 6.12 requests ephemeral sessions, skips user configuration and narrows integrations per run while keeping sandboxed shell access. Observed tool items inform retrospective smoke-test acceptance. Complete event coverage for all tools and live enforcement remain unverified. Pure inference is a separate execution mode under [ADR 0010](../adr/0010-execution-modes.md). Provider-wide tool policy enforcement remains planned. [Phase 6 verification evidence](../verification/phase-06-discovery.md)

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
