# Provider architecture

Core owns shared execution and evidence contracts. Adapters own authentication, transport and protocol handling, model catalogue discovery, quota interpretation, usage reporting, error translation, execution controls and capability declarations. Trusted composition supplies enabled registrations and their factories. PostgreSQL persistence receives sanitised evidence through its own boundary. [Provider contracts](../../src/Confluxor.Core/ProviderContracts.cs) · [ADR 0016](../adr/0016-opinionated-defaults-and-architectural-independence.md)

## Registration and lifecycle

Today a caller registers an ordinal provider ID, a static descriptor, an immutable enablement flag and a deferred factory. Listing and static capability checks leave factories inactive. Explicit acquisition of an enabled registration shares lazy initialisation and reuses the successful instance. The registry owns disposal and drains tracked operations. Cancellation of one waiter does not cancel shared initialisation. A failed factory can be acquired again explicitly. Non-cooperative operations can delay shutdown. The standalone smoke CLI composes Codex directly. The configuration probe composes declared registrations through a separate entry point. The heartbeat worker remains independent of both. [Registry lifecycle](../adr/0011-provider-registry.md) · [Configuration](../configuration.md)

The configuration probe builds known registrations from effective configuration. Each adapter declares its own capabilities and funding. A disabled or unknown adapter cannot be acquired. Authentication and startup happen within the selected adapter's authorised scope. Disabled providers and unused secret backends stay inactive. Missing credentials mark the affected provider unavailable or deny the request. They confer no authority to activate another provider, send data elsewhere or spend money. [Default profile](../deployment/default-profile.md)

## Capabilities and execution modes

Declare support only for capabilities the adapter implements. Preserve supported, unsupported, unknown and unverified as distinct states. Static metadata narrows eligibility without contacting a provider. Health, model availability and applicable quota are runtime observations through the existing interfaces. A transient health problem and an unsupported mode require different handling. Current model descriptors carry reasoning-effort options, service tiers, modalities and visibility when available. Execution requests specify mode, deadline and model. A native tool-free request can omit the agent workspace, sandbox setting and reasoning control. An explicit sandbox requirement still needs confirmed enforcement. Results can include status, duration, observed token consumption and tool activity with event stream coverage. Retrospective telemetry cannot establish preventive enforcement.

| Mechanism | Contract and enforcement | Status |
| --- | --- | --- |
| Native pure inference | `PureInference` for tool-free model execution | V02.8 exercises qualified gateway author/reviewer dispatch through the stock scheduler with synthetic transport. The existing loopback chat and optional native Apple adapters have separate deployment gates. |
| Orchestrator-managed agents | `AgentExecution` with task tool mediation and policy enforcement in the orchestrator | E drafts a standalone managed tool boundary for snapshot reads and fixed synthetic execution. Agent loop integration remains planned. |
| Delegated external agents | `AgentExecution` with enforcement supplied by the selected runtime and verified for the requested scope | Codex adapter implemented. Live discovery and earlier direct agent execution have evidence. Strict coordinated dispatch is denied. |

[Execution mode decision](../adr/0010-execution-modes.md) · [Codex technical reference](../providers/codex.md)

## Selection and accounting

The current coordinator evaluates a caller-selected enabled provider. It checks static requirements and initial budget before acquisition, then checks applicable runtime health, catalogue and quota evidence, performs fresh budget and funding checks and dispatches at most once when eligible. Target routing ranks eligible routes using configured preferences, task requirements and reviewed outcomes. Preferences never confer access, disclosure or funding authority. [Coordinator decision](../adr/0013-execution-coordinator.md) · [Routing decision](../adr/0007-evidence-based-routing.md)

Adapters translate reported data with explicit units and provenance. Keep quota windows, consumption tokens, additional usage credits, reset grants and monetary costs distinct. Preserve unavailable measurements as unknown. An estimate, a quota change and observed usage describe different facts. B implements atomic reservations and reconciliation in its accepted scope. V02.8 requires an independently qualified per-invocation monetary limit, a scoped grant and durable reservations before monetary invocation. [Accounting ADR](../adr/0004-quota-and-cost-accounting.md) · [Budget policy](../adr/0012-budget-policy.md)

## Integration scope and extension

The target categories are subscription-backed services, commercial APIs, managed cloud inference, local inference, remote self-hosted inference and custom providers. Codex is the first implemented adapter and the original profile's preferred provider. OpenAI API and optional AWS Bedrock adapters are planned. C drafts an OpenAI-compatible loopback subset. Anthropic, Gemini, Ergo, Azure AI, Vertex AI, and dedicated Ollama, llama.cpp and vLLM integrations remain capability-dependent. No model ID, price, quota, version or capability is implied by inclusion.

Implement the relevant existing contracts outside Core. Keep provider authentication, transport, configuration and error mapping with the adapter. Add its registrations at the composition root and keep generic coordination tests on synthetic providers. Adapter contract tests should verify descriptor/interface agreement, fail-closed unsupported modes and controls, authentication failures, health, cancellation, cleanup, redacted errors and usage provenance. The [Milestone P suite](../verification/milestone-p.md) exercises native inference offline alongside the protected delegated-adapter fixtures. Live scope requires separate authorisation and recorded evidence.

## Provider ecosystem

The operator can select commercial-only, local-only or mixed qualified recipients. Core ranks eligible registrations without an implicit funding preference. An explicit reference profile may prefer subscriptions. [Capability investigation](../verification/v02-8-provider-capabilities.md) · [Funding and enforcement](../verification/v02-8-financial-boundaries.md)

| Integration | Mechanism | Availability |
| --- | --- | --- |
| Qualified inference gateway | Pinned HTTPS, exact run scope and independently assessed local, prepaid or metered funding contract | Transport and synthetic scheduling/settlement implemented. No external deployment accepted. |
| Apple on-device language model | Optional macOS 27 native helper | Non-generating probe and synthetic protocol tests only. Unknown variant blocks reference deployment. |
| Direct subscription | Sign in with ChatGPT and streaming Responses | OAuth and local output acceptance are implemented. The preview cannot cap generated output. This subscription-only V1 limitation is tracked in [issue #19](https://github.com/Confluxor/confluxor/issues/19). Installed engineering and preventive plan-only funding still need qualification. |
| Codex subscription | Delegated agent execution via Codex CLI. App-server JSON-RPC over stdio handles discovery, and a separate CLI subprocess returns execution events as JSONL. | **Implemented.** Live health, model and quota discovery and earlier direct adapter execution are recorded. Current strict coordinated dispatch is denied. |
| OpenAI-compatible local chat | Tool-free, non-streaming chat on an explicitly selected loopback listener. | **C draft.** Protocol and live runtime acceptance pending. |
| OpenAI API | Native, tool-free inference through an API adapter. | **Planned.** A ChatGPT subscription and API funding are independent. |
| AWS Bedrock | Optional native inference via AWS. | A tool-free Converse wire adapter with an injected signing transport exists. Commercial deployment qualification, a stock Bedrock engineering route and live acceptance remain outstanding. |
| Ergo | Planned adapter category. | **Planned · capability-dependent.** Adapter and execution contract remain to be established. |
| Other commercial and managed services | Anthropic, Gemini, Azure AI and Vertex AI. | **Planned · capability-dependent.** Contracts and compatibility await evaluation. |
| Local inference | Optional native provider backed by CPU or accelerator runtimes such as llama.cpp, Ollama or MLX. | **Planned · capability-dependent.** Ollama and llama.cpp are planned categories; MLX remains an optional candidate. Runtime verification remains open. |
| Remote inference servers | A native adapter may connect to runtimes such as vLLM or OpenAI-compatible endpoints running on independently provisioned hardware. | **Planned · capability-dependent.** Endpoint and runtime compatibility remain unverified. |

**Native inference** uses `PureInference` for model requests without task tools. **Managed agent execution** uses `AgentExecution` with the orchestrator mediating proposed tool calls. **Delegated external agent execution** also uses `AgentExecution`, with a separate runtime responsible for enforcement. The Codex adapter follows the delegated path. Its observed tool telemetry supports retrospective checks. Policy requires confirmed preventive guarantees for the requested scope. [Execution modes](../adr/0010-execution-modes.md) · [Provider architecture](providers.md) · [Codex provider](../providers/codex.md)

## Planned team integration boundaries

Keep inference behind the existing registry and coordinator, including the
optional Bedrock adapter for the pilot's OpenAI model. A provider selection
requires model capability, permitted disclosure and bounded funding evidence.
Authentication, Jira/GitHub source reads and GitHub publication use separate
server-side contracts and scoped credentials. Only the publisher can create
the approved candidate branch and draft PR. Clients use the management API
and do not receive backend credentials. [Target reuse map](../team-platform/spec.md#reuse-map-for-the-existing-milestones)

## V03 route support

The [current provider matrix](../verification/v03-provider-contracts.md) supersedes the historical status labels above for the V03 candidate. Registrations select a protocol and authenticated recipient under independent funding evidence. The worker can compare several exact grants and persist the selected route and evidence with its stage. [Selection and accounting](../verification/v03-routing-and-scheduling.md) · [Operator acceptance gates](../verification/v03-live-acceptance-register.md)
