# ADR 0010 - Separate inference and agent execution

## Status

Accepted. Phase 7.1 implements the two Core modes, capability descriptors and prelaunch rejection for unsupported Codex execution modes. Additional adapters remain planned. [Phase 7.1 evidence](../verification/phase-07.1.md)

Phase 7.2 uses these descriptors to find explicitly enabled registrations with confirmed support for an execution mode. [ADR 0011](0011-provider-registry.md)

Milestone P verifies a test-only native transport through the existing coordinator. Pure inference can omit agent workspace, sandbox and reasoning fields. Explicit enforcement requirements still apply. [ADR 0018](0018-portable-composition-and-database-lineage.md)

C drafts a production pure-inference transport for explicit loopback chat. [ADR 0022](0022-loopback-chat-inference.md)

## Context

Different engineering tasks require different execution
capabilities.

Autonomous coding agents may introduce significant prompt
overhead, tool access and configuration dependencies.

Simple classification, extraction and summarisation tasks
do not necessarily require autonomous agent execution.

## Decision

Use two provider-independent execution modes.

- `PureInference` covers native inference without task tools.
- `AgentExecution` covers managed agents with orchestrator-controlled tools and external agent runtimes with delegated execution. Existing requests default to this mode.

Managed agents mediate proposed tool calls before execution. Delegated runtimes require verified preventive controls across their available tool paths. These mechanisms use the existing modes and provider interfaces. [Policy clarification](../implementation/07.7.2-policy-clarification.md)

The requested sandbox is independent of the execution mode. Phase 7.3 uses the existing modes for every policy profile, including structured inference and supervised execution. Phase 7.5 requires policy-bound dispatch for structured output and checks returned JSON syntax. Persistent sessions remain planned. [Policy profiles](../implementation/07.3-execution-policy.md#profiles)

Providers must declare supported execution modes and
verified policy enforcement capabilities.

Do not treat a prompt requesting no tool use as an
enforced pure-inference boundary.

## Codex integration

Retain the existing CLI execution adapter as agent execution. Its descriptor declares pure inference unsupported. Requests for unsupported or undeclared modes return `UnsupportedExecutionMode` before execution starts any subprocess.

Introduce app-server execution as a separate adapter
when its benefits and security properties are verified.

Potential benefits include:

- Persistent sessions.
- Thread and turn lifecycle management.
- Context injection.
- Structured output.
- Dynamic reasoning effort.
- Session branching.
- Execution cancellation.
- Workflow attribution.

Experimental protocol capabilities must not become
mandatory dependencies without compatibility and
runtime verification.

## Routing

Select eligible execution mechanisms before selecting
a model.

Security policy compatibility is a hard constraint.

Quality, latency, token consumption and monetary cost
are optimisation criteria.

Prefer lightweight inference mechanisms for tasks that
do not require autonomous agent capabilities.

Validate routing decisions through representative
benchmarks.

## Context management

Context retrieval remains independent of execution.

The orchestrator retrieves, validates, ranks and budgets
context before submitting it to an authorised inference recipient.

External tool access requires separate authorisation.

## Consequences

Multiple execution mechanisms may coexist for the same
intelligence provider.

The architecture gains flexibility at the cost of
additional adapter and capability-management complexity.
