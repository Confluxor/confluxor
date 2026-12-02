# ADR 0008 - Explicit tool authorisation

## Status

Accepted architecture. Enforcement implementation pending.

Phase 6.12 applies targeted Codex CLI configuration restrictions
and records retrospective tool activity. Provider-independent policy
enforcement remains pending. [Phase 6 evidence](../verification/phase-06-discovery.md#phase-612--execution-adapter-hardening)

## Context

Inference providers may inherit tools, plugins, MCP servers,
network capabilities and execution settings from their host
environment.

Host configuration must not implicitly authorise tools for
unattended engineering workflows.

## Decision

Introduce a provider-independent execution tool policy.

The policy will express:

- Shell execution permissions.
- Filesystem read and write permissions.
- External network permissions.
- Allowed MCP servers.
- Allowed individual tools.
- Required approval boundaries.

Use deny-by-default semantics for external tools.

Providers must declare their supported enforcement capabilities.

Reject an execution request when a required security policy
cannot be enforced.

Do not silently weaken a requested security boundary.

## Execution profiles

Support explicit profiles for:

- Classification.
- Documentation.
- Repository analysis.
- Implementation.
- Code review.
- Context retrieval.
- Cloud research.
- Infrastructure implementation.
- Deployment.

Deployment and external side effects require explicit approval.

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

## Consequences

Execution becomes more predictable, auditable and portable.

Provider capabilities must be verified before unattended use.

Unsupported policies must fail closed.
