# Provider architecture

Core owns shared execution and evidence contracts. Adapters own authentication, transport and protocol handling, model catalogue discovery, quota interpretation, usage reporting, error translation, execution controls and capability declarations. Trusted composition supplies enabled registrations and their factories. PostgreSQL persistence receives sanitised evidence through its own boundary. [Provider contracts](../../src/Orchestrix.Core/ProviderContracts.cs) · [ADR 0016](../adr/0016-opinionated-defaults-and-architectural-independence.md)

## Registration and lifecycle

Today a caller registers an ordinal provider ID, a static descriptor, an immutable enablement flag and a deferred factory. Listing and static capability checks leave factories inactive. Explicit acquisition of an enabled registration shares lazy initialisation and reuses the successful instance. The registry owns disposal and drains tracked operations. Cancellation of one waiter does not cancel shared initialisation. A failed factory can be acquired again explicitly. Non-cooperative operations can delay shutdown. The standalone smoke CLI composes Codex. The worker has no provider composition and the provider JSON scaffold is inactive. [Registry lifecycle](../adr/0011-provider-registry.md) · [Configuration](../configuration.md)

Target composition builds registrations from effective configuration and selects host adapters independently. Authentication and startup happen within the selected adapter's authorised scope. Disabled providers and unused secret backends stay inactive. Missing credentials mark the affected provider unavailable or deny the request. They confer no authority to activate another provider, send data elsewhere or spend money. [Default profile](../deployment/default-profile.md)

## Capabilities and execution modes

Declare support only for capabilities the adapter implements. Preserve supported, unsupported, unknown and unverified as distinct states. Static metadata narrows eligibility without contacting a provider. Health, model availability and applicable quota are runtime observations through the existing interfaces. A transient health problem and an unsupported mode require different handling. Current model descriptors carry reasoning-effort options, service tiers, modalities and visibility when available. Execution requests specify mode, sandbox, deadline and model. Results can include status, duration, observed token consumption and tool activity with event stream coverage. Retrospective telemetry cannot establish preventive enforcement.

| Mechanism | Contract and enforcement | Status |
| --- | --- | --- |
| Native pure inference | `PureInference` for tool-free model execution | Mode represented in Core. Native adapters are planned. |
| Orchestrator-managed agents | `AgentExecution` with task tool mediation and policy enforcement in the orchestrator | Planned. |
| Delegated external agents | `AgentExecution` with enforcement supplied by the selected runtime and verified for the requested scope | Codex adapter implemented. Live discovery and earlier direct agent execution have evidence. Strict coordinated dispatch is denied. |

[Execution mode decision](../adr/0010-execution-modes.md) · [Codex technical reference](../providers/codex.md)

## Selection and accounting

The current coordinator evaluates a caller-selected enabled provider. It checks static requirements and initial budget before acquisition, then checks applicable runtime health, catalogue and quota evidence, performs fresh budget and funding checks and dispatches at most once when eligible. Target routing ranks eligible routes using configured preferences, task requirements and reviewed outcomes. Preferences never confer access, disclosure or funding authority. [Coordinator decision](../adr/0013-execution-coordinator.md) · [Routing decision](../adr/0007-evidence-based-routing.md)

Adapters translate reported data with explicit units and provenance. Keep quota windows, consumption tokens, additional usage credits, reset grants and monetary costs distinct. Preserve unavailable measurements as unknown. An estimate, a quota change and observed usage describe different facts. Monetary dispatch requires atomic reservations and reconciliation, which are planned. [Accounting ADR](../adr/0004-quota-and-cost-accounting.md) · [Budget policy](../adr/0012-budget-policy.md)

## Integration scope and extension

The target categories are subscription-backed services, commercial APIs, managed cloud inference, local inference, remote self-hosted inference and custom providers. Codex is the first implemented adapter and the original profile's preferred provider. OpenAI API and optional AWS Bedrock adapters are planned. Anthropic, Gemini, Ergo, Azure AI, Vertex AI, Ollama, llama.cpp, vLLM and OpenAI-compatible endpoints are candidates whose concrete contracts and support depend on integration and verification.

Implement the relevant existing contracts outside Core. Keep provider authentication, transport, configuration and error mapping with the adapter. Add its registrations at the composition root and keep generic coordination tests on synthetic providers. Adapter contract tests should verify descriptor/interface agreement, fail-closed unsupported modes and controls, authentication failures, health, cancellation, cleanup, redacted errors and usage provenance. Validate two substantially different execution mechanisms under the [Milestone P acceptance criteria](../../ROADMAP.md#milestone-p-acceptance-criteria). Live scope requires separate authorisation and recorded evidence.

## Provider ecosystem

| Integration | Mechanism | Availability |
| --- | --- | --- |
| Codex subscription | Delegated agent execution via Codex CLI. App-server JSON-RPC over stdio handles discovery, and a separate CLI subprocess returns execution events as JSONL. | **Implemented.** Live health, model and quota discovery and earlier direct adapter execution are recorded. Current strict coordinated dispatch is denied. |
| OpenAI API | Native, tool-free inference through an API adapter. | **Planned.** A ChatGPT subscription and API funding are independent. |
| AWS Bedrock | Optional native inference via AWS. | **Planned.** No AWS dependency for offline development. |
| Ergo | Future integration candidate. | **Potential.** Adapter and execution contract remain to be established. |
| Other commercial and managed services | Anthropic, Gemini, Azure AI and Vertex AI. | **Potential integrations.** Contracts and compatibility await evaluation. |
| Local inference | Optional native provider backed by CPU or accelerator runtimes such as llama.cpp, Ollama or MLX. | **Potential integrations.** Runtime selection and verification remain open. |
| Remote inference servers | A native adapter may connect to runtimes such as vLLM or OpenAI-compatible endpoints running on independently provisioned hardware. | **Potential integrations.** Endpoint and runtime compatibility remain unverified. |

**Native inference** uses `PureInference` for model requests without task tools. **Managed agent execution** uses `AgentExecution` with the orchestrator mediating proposed tool calls. **Delegated external agent execution** also uses `AgentExecution`, with a separate runtime responsible for enforcement. The Codex adapter follows the delegated path. Its observed tool telemetry supports retrospective checks. Policy requires confirmed preventive guarantees for the requested scope. [Execution modes](../adr/0010-execution-modes.md) · [Provider architecture](providers.md) · [Codex provider](../providers/codex.md)
