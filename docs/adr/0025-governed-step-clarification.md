# ADR 0025 · Governed step clarification

Status: Draft. Integration review and execution evidence are pending.

## Context

B already serializes scheduler transitions and fences external dispatch. G
exposes a loopback management host for operational checks. Team workflows need
an owned checkpoint and attributable decision before dependent effects.

## Decision

Commit question history and notification intent in the B transaction. Bind
each governed job to the declared workflow and input revision. Compare the
current scheduler version for mutations and keep prior assignment and answer
events. Retain the original B reconciliation path for ambiguous dispatch.

Keep issuer verification at the management boundary. Link a verified issuer
and subject to a canonical internal actor and forward only that actor into the
store. Pin separate user and service identity links. Verify the listener
transport and token signature independently. Existing strict controls deny
where the required capability is unavailable.

## Consequences

Both PostgreSQL lineages advance additively. Existing jobs acquire no owner
from migration. CORE adds no inference-provider or host-platform dependency to
Core. The optional management composition uses the existing PostgreSQL
adapter. Live deployment and tenant keys stay operator-controlled. Further
workspace lifecycle and publication composition must use these gates.

[Platform independence](0016-opinionated-defaults-and-architectural-independence.md) ·
[Crypto agility](0020-cryptographic-agility-and-post-quantum-readiness.md) ·
[Durable scheduling](0021-atomic-accounting-and-durable-scheduling.md) ·
[Local management](0023-local-management-host.md)
