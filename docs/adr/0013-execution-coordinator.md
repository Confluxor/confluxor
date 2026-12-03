# ADR 0013 · Provider-independent execution coordination

**Status** Accepted. Phase 7.5 implements the Core coordinator with offline fixtures. Phase 7.6 composes the Codex smoke command and verifies the path offline. Controlled live verification is blocked by preventive capability requirements. [Verification evidence](../verification/phase-07.5.md)

Milestone P verifies a native tool-free request through the coordinator and includes the specific capability reason when a mode is denied before acquisition. [ADR 0018](0018-portable-composition-and-database-lineage.md)

## Decision

Use one explicitly selected registry registration and one execution proposal per coordinated request. Evaluate request validity, static compatibility, execution authorisation and budget restrictions before provider acquisition. The initial budget decision can identify absent subscription quota evidence after static restrictions pass. Treat that decision as permission to proceed to evidence discovery only after execution policy allows the proposal. A missing human approval blocks acquisition. Static hard denials take precedence over approval and temporary deferral.

Use the existing health and quota interfaces. Require source-recorded observation time and enough current quota evidence to pass the unchanged budget engine. Evaluate the entire budget again at a fresh instant before dispatch. Monetary branches stop before acquisition even when the budget engine finds them eligible. Runtime monetary execution requires atomic reservation and reconciliation.

Keep provider lifetime with the registry. Bound the caller's wait with an injected clock and an end-to-end deadline. An explicit execution timeout and any shorter execution budget duration also bound the dispatch wait. Forward cancellation without waiting for arbitrary provider callbacks. Registry shutdown drains tracked provider operations before disposal and can wait on non-cooperative implementations.

Pass the original execution request to a confirmed mode-specific implementation. Per-request workspace and tool allowlists, structured output and named tiers require confirmed support for the policy-bound execution overload. Existing configured preventive guarantees must cover any policy control relied on by the base interface. Telemetry supplies retrospective evidence and can disqualify an otherwise successful result.

Phase 7.7.2 records the boundary between requested scope, caller grants, registered capability declarations and verified preventive enforcement. Unconfirmed policy binding stops acquisition for per-request scopes. A provider must enforce the effective policy across its runtime before dispatch is eligible. [Compatibility evidence](../verification/phase-07.7.2.md)

## Consequences

Policy, acquisition, dispatch and acceptance are individually visible in typed evidence. The caller supplies grants and estimates. The provider establishes actual preventive controls and reports observations. The coordinator validates reported outcomes and captures consumption even when the run is rejected. Its subscription check is non-atomic. Concurrent requests may race for the same quota. The smoke CLI uses the coordinator. Direct provider calls retain their original boundary. [Implementation details](../implementation/07.5-execution-coordinator.md)

Phase 7.6 opts the smoke request into model and effort catalogue validation after static checks. It also opts into retrospective acceptance criteria and a post-execution quota read within the overall deadline. The provider-independent coordinator reports acceptance, attempts and numeric evidence separately from provider status and application output. Existing callers retain their prior lifecycle when they omit these options. [Phase 7.6 implementation](../implementation/07.6-codex-coordinator.md)

Phase 8.1 defines optional persistence for lifecycle evidence and consumption with separate coordinator, provider and durable lifecycle outcomes. Integration is deferred. A database commit cannot establish that the external provider accepted, completed or billed an interrupted request. [ADR 0014](0014-postgresql-persistence.md)

## Milestone A durable execution

Trusted composition can inject `IOrchestrationPersistence` and attach a stable invocation UUID to a request. The coordinator creates a pending record and waits for acknowledged durable intent after policy and budget pass and before invoking the provider. Provider calls run outside database transactions. Settlement records local outcomes and observed usage, and classifies a possibly invoked request as interrupted when the provider outcome is uncertain. Storage failure yields an explicit result the caller can reconcile by invocation UUID. Direct provider calls and production Codex containment keep their existing entry points and controls. [Persistence contracts and failure semantics](../implementation/08-milestone-a.md#coordinator-integration)
