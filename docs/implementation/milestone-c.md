# Milestone C · Native inference adapters

**Private draft.** P and B are on main per the operator. This candidate uses
their available interfaces. See [C review receipt](../verification/milestone-c.md)
for pending checks and exact protected-file review.

## Production path in the candidate

The existing host `check` entry point validates configuration and lists
registrations without opening a connection. The opt-in `infer` entry point
submits one stdin prompt to an explicitly named, enabled local adapter and
model through the coordinator. Its approval flag confirms the caller's
authority for this request and declares one available local slot. It is a
single-invocation application path with caller-supplied capacity. Use the
host's `CreateScheduledExecution` composition seam with B persistence and an
`IScheduledExecutionResolver` for atomic multi-worker admission. The host applies
its existing constraints to the resolved request before B dispatches it.

The adapter checks status at `GET /v1/models` after policy and initial budget
checks. It then sends one non-streaming `POST /v1/chat/completions` with a model
and a user message. Readiness means the companion endpoint returned HTTP 200;
catalogue, model availability and containment are separate. It accepts a
single final assistant text choice ending in `stop`. Unsupported task controls,
tool/function calls, refusals, truncated or malformed output fail closed.
Response headers and buffered JSON are bounded at 32 KiB and 1 MiB. Health and
chat honour cancellation. The adapter bounds each operation by the configured
maximum duration and uses a shorter request deadline when supplied for chat.
Errors surface as typed statuses. Accepted text is application output.

The coordinator receives attempts, duration and optional reported usage.
Inclusive prompt and completion counts can be zero; missing, partial or
inconsistent totals remain unknown. The Core usage shape requires a numeric
cached-input counter, so absent cache detail maps to zero reported cached
tokens and establishes no cache behaviour. Reasoning and cache-write detail can
remain unknown. No currency, subscription delta, credit use or measured slot
count is inferred. B settles attributable token amounts through the existing
result contract; unknown usage keeps applicable holds. Client cancellation
makes no claim that server-side compute stopped, and uncertain dispatch does
not confer retry authority. No preventive token-limit control is advertised.

## Provider scope

| Provider or protocol | C draft scope and remaining work |
| --- | --- |
| OpenAI-compatible loopback chat | Adapter drafted using the explicitly documented wire subset and existing Core/host contracts. Synthetic cases are ready for execution. Runtime compatibility and live acceptance remain open. |
| Ollama, llama.cpp, vLLM | Potential users of the same subset with the operator-confirmed local deployment boundary. Each pinned release must supply both routes and compatible request/response semantics. Dedicated runtime APIs and live compatibility remain open. |
| OpenAI API, Anthropic, Gemini | Remote endpoint, versioned wire/auth contracts, model capabilities, billing provenance and runtime acceptance remain open. The current monetary-dispatch gate applies. |
| Bedrock, Azure, Vertex | Provider-specific authentication, service/region or deployment selection, versioned API contracts, capabilities, billing and runtime acceptance remain open. |
| Ergo | Establish authoritative integration, funding and capability contracts before implementing an adapter. |

[Configuration and operator boundaries](../configuration.md#loopback-chat-draft)
· [Transport decision](../adr/0022-loopback-chat-inference.md)
