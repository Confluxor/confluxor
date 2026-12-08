# Proposed V06.1 decision · Scope-bound static browser application

**Status.** Proposed for reconciliation after V06.

Use a single static React application with three route namespaces and separate instance/workspace authorization lifetimes. The Worker owns every permission and side effect. The native platform operations API has its own management credential, while engineering and workspace administration share public OAuth issuer registration and independently verified membership. The optional static integration serves fully compiled versioned assets. It operates with the original Worker, which retains its legacy optional clients and direct/remote deployment checks.

Use local CSS, native SVG and semantic tables for charts and graphs. This choice retains a strict CSP, keeps deployment portable and removes the need for external renderers or remote assets. Poll existing read endpoints conservatively according to their scope and visibility. Audit data, financial ledgers, qualification and execution remain on the server. New instance configuration requires scoped authoritative configuration APIs and independent activation evidence.

ADR 0016 and ADR 0039 remain controlling. This proposal adds no provider-specific runtime dependencies or external telemetry components. Record final asset identity and exact integrated acceptance before enabling the new distribution.
