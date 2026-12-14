# ADR 0016 · Opinionated defaults and architectural independence

**Status** Accepted product direction. Configuration-driven composition has offline evidence in [Milestone P](../../ROADMAP.md#milestone-p--platform-and-provider-independence).

Milestone P implements an explicit portable profile and the original macOS reference profile. Its startup probe composes provider registrations without acquisition. [ADR 0018](0018-portable-composition-and-database-lineage.md)

## Context

The original Apple Silicon macOS workflow gives the product a useful reference deployment. Other operators need to choose different providers, hardware, operating systems and deployment models while reusing the same orchestration and policy.

## Decision

**Opinionated defaults. Configurable preferences. Independent abstractions. Mandatory security invariants.**

- Preserve the [original default profile](../deployment/default-profile.md). Subscription-first and Codex remain intended preferences. Provider enablement and grants remain explicit. Every deployment can choose different preferences or operate with inference disabled.
- Keep concrete providers and host-specific dependencies outside Core. Adapters translate authentication, protocols, discovery, accounting, errors and execution controls into shared contracts. The trusted composition root selects configured implementations and owns their lifetime. Adapters declare only capabilities they can support and distinguish supported, unsupported, unknown and unverified.
- Resolve preferences deterministically from product defaults, a deployment profile, user configuration, environment overrides and permitted task preferences. Resolve secrets independently through explicitly selected, purpose-bound backends. Apply mandatory policy at selection and execution.
- Keep the orchestration host independent of the inference host. Preserve the platform boundaries and evidence requirements in [ADR 0015](0015-hardware-and-platform-independence.md).
- Keep PostgreSQL as the persistence technology. Allow local, remote, managed and containerised deployment under equivalent least privilege, production/test separation, verified remote TLS and appropriate authentication. Plaintext remains restricted to loopback.
- Keep security and funding evidence mandatory. Require confirmed preventive controls for the requested scope. Missing credentials deny or mark the requested provider unavailable without silently activating another provider. Capabilities, data-sharing authorisation, budgets, quotas and operator restrictions constrain every strategy. Subscription quota, usage credits and monetary cost retain distinct units. Automatic unauthorised fallback, spending and quota-reset redemption remain prohibited.

## Relationship to earlier decisions

This decision supersedes readings of [ADR 0002](0002-subscription-first-providers.md) that require subscription-first routing, a subscription or Codex for all deployments. [ADR 0003](0003-codex-discovery-and-execution.md) governs the Codex adapter. [ADR 0015](0015-hardware-and-platform-independence.md) retains its portability and security decisions and gains a preserved reference profile and provider independence acceptance scope. Existing accounting, authorisation, coordinator and persistence guarantees remain in force.

## Consequences

Milestone P audits the foundation and accepted Milestone A before dependent work. Correct confirmed inappropriate coupling, preserve legitimate adapters and applied migrations, and collect fresh regression and cross-platform evidence for affected behaviour. Validate the abstraction using two substantially different execution mechanisms. The [roadmap acceptance criteria](../../ROADMAP.md#milestone-p-acceptance-criteria) record the verified checks and remaining gates.

## V06 client transport

The macOS outbound TLS backend is selected at process startup through distribution and portable composition. Linux and Windows retain their native backends, and provider, authentication and funding choices remain deployment decisions. [ADR 0044](0044-macos-client-transport-initialization.md)

## V02.8 operator clarification

The personal reference deployment opts into subscription-first. Organizations choose their own funding, authentication, runtime and eligible routes. Historical receipts above retain their original scope. [Current decision and acceptance boundaries](0036-engineering-recipients-and-funding.md)

## V09 identity and privilege clarification

The personal reference uses OS-account-backed, transparent local sessions. Shared and remote deployments require explicit authentication. The identity choice leaves subscription routing, provider qualification and funding independent. [ADR 0049](0049-local-first-personal-identity-and-on-demand-privilege-elevation.md)
