# ADR 0011 · Provider registry and ownership

**Status** Accepted. Implemented and verified offline in Phase 7.2. [Verification evidence](../verification/phase-07.2.md)

## Decision

Use the existing `ProviderCapabilities.ProviderId` as the case-sensitive, ordinal registration key. Each registration contains the existing static descriptor, an immutable enablement flag and a deferred factory returning the existing `IProviderCapabilitySource`. Core remains independent of adapters. The Codex adapter supplies its own descriptor and factory.

The registry shares one initialisation attempt per provider and retains one successful instance until shutdown. A direct caller borrows the instance and completes its work before registry shutdown. Phase 7.5 tracks coordinated operations so shutdown drains operations that outlast the caller before disposing the provider. Factories transfer exclusive ownership on successful return and clean up partial resources on failure or cancellation. Registry shutdown requests factory cancellation, waits for in-flight attempts and disposes every returned instance, including late results.

Caller cancellation ends that caller's wait. Shared initialisation continues for other callers and may complete for later reuse even if all current callers cancel. A failed or cancelled factory leaves the registration available for a subsequent explicit acquisition. There are no automatic retries.

## Consequences

Registration and enablement are static facts. Runtime health, availability, quota and model catalogues use the existing runtime interfaces. A confirmed mode identifies a potential candidate. Phase 7.3 evaluates task eligibility from static registration metadata without acquiring a provider. [Policy evaluation](../implementation/07.3-execution-policy.md)

One registry has a fixed enablement choice per identifier and shares instances without serialising provider operations. Shutdown relies on cooperative factories and provider operations and waits for those that return late. Bounded shutdown remains a lifecycle limitation. Composition code controls registry lifetime and can create a new registry to change configuration. [Phase 7.2 implementation](../implementation/07.2-provider-registry.md)
