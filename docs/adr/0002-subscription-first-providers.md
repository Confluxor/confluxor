# ADR 0002 · Subscription-first providers

**Status** Accepted. The Codex adapter and provider registry are implemented and verified offline. Multi-provider routing is planned. [ADR 0011](0011-provider-registry.md)

Expose catalogue, quota, agent execution and health as separate Core contracts so providers can support the capabilities they offer. Prefer suitable subscription-backed capacity for remote inference and permit low-cost commercial APIs under explicit spending policy. Keep AWS and local inference optional.

The Codex adapter discovers the catalogue dynamically and uses the CLI’s ChatGPT subscription sign-in. CLI or account availability may vary. Paid-provider eligibility and fallback will require explicit authorisation and enforceable caps.

## Superseding clarification

[ADR 0016](0016-opinionated-defaults-and-architectural-independence.md) supersedes any requirement to use subscription-first routing, a subscription or Codex across deployments. Subscription-first remains the intended default strategy and Codex the preferred initial adapter for the original profile. Alternative strategies remain subject to capability, security and financial gates. The original decision and its adapter evidence are retained above.

## V02.8 operator clarification

The personal reference deployment opts into subscription-first. Organizations choose their own funding, authentication, runtime and eligible routes. Historical receipts above retain their original scope. [Current decision and acceptance boundaries](0036-engineering-recipients-and-funding.md)
