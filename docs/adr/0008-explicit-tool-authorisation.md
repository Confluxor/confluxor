# ADR 0008 - Explicit tool authorisation

## Status

Accepted. Phase 7.3 implements static provider-independent policy evaluation and verifies it offline. Phase 7.5 binds eligible requests to confirmed execution interfaces. Runtime containment depends on verified provider controls. [Phase 7.3 evidence](../verification/phase-07.3.md)

Phase 6.12 applies targeted Codex CLI configuration restrictions
and records retrospective tool activity. Phase 7.1 records preventive guarantees independently of telemetry and distinguishes unsupported and unverified controls. [Phase 7.1 evidence](../verification/phase-07.1.md)

## Context

Inference providers may inherit tools, plugins, MCP servers,
network capabilities and execution settings from their host
environment.

Host configuration must not implicitly authorise tools for
unattended engineering workflows.

## Decision

Evaluate task requirements against explicit caller grants and registered provider metadata. Default to denying every mode and access dimension without a grant. Require confirmed preventive controls for omitted access and for effective workspace, path and MCP restrictions. Keep telemetry independent of preventive controls. Hard denials precede approval requirements.

Use separate exact path allowlists for reads and writes, an optional workspace boundary and separate MCP server and server-tool allowlists. The coordinator passes effective scope to capable interfaces. Runtime containment remains the responsibility of provider adapters. Direct callers retain their existing execution behavior. [Policy decision flow and scope](../implementation/07.3-execution-policy.md)

The workspace is a ceiling over exact path grants. Lexical checks validate policy identifiers. Verified runtime enforcement must cover resolved filesystem access. The current contract has no workspace-wide access grant or destination-bounded task network grant. A caller must keep a task requiring either scope ineligible until it can express and verify that scope.

Trusted composition authorises the selected inference recipient and the actual input. Task-initiated networking, onward disclosure and external side effects each require their own grants. External side effects also require explicit human approval. Funding authorisation provides no data-sharing grant. [Policy clarification](../implementation/07.7.2-policy-clarification.md)

## Execution profiles

Provide profiles for pure inference, structured inference, read-only repository analysis, workspace implementation, code review, context retrieval, external research and supervised operational execution. A profile defines task requirements and an access ceiling. The caller independently grants the required access. Deployment and other external side effects require explicit human approval.

## Codex integration

Investigate and verify:

- Ignoring inherited user configuration.
- Explicit feature controls.
- MCP configuration overrides.
- Dedicated execution profiles.
- Ephemeral execution.
- Effective configuration inspection.

A prompt instruction is not a security enforcement mechanism.

Read-only filesystem sandboxing does not by itself prohibit
shell execution or external MCP access.

The Phase 7.6 smoke command specifies agent execution with no tool access grants. The current Codex descriptor lacks confirmed preventive controls for that scope. The coordinator therefore denies it before acquisition. A separate zero-observed-activity acceptance check applies after dispatch for eligible providers and supplies retrospective evidence. [Phase 7.6 acceptance](../implementation/07.6-codex-coordinator.md#acceptance-and-evidence)

## Consequences

Execution becomes more predictable, auditable and portable.

Provider capabilities must be verified before unattended use.

Unsupported policies must fail closed.

## Milestone E draft

The standalone managed path binds explicit operation and target grants in a
trusted, task-local session. It restricts repository inspection to immutable
projected text and supplies a fixed synthetic operation with no external
capabilities. The managed path does not change provider descriptors or
coordinated delegation requirements. [Scope and limitations](../implementation/milestone-e.md)
