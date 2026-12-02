# ADR 0002 · Subscription-first providers

**Status** Accepted. The Codex adapter and provider registry are implemented and verified offline. Multi-provider routing is planned. [ADR 0011](0011-provider-registry.md)

Expose catalogue, quota, agent execution and health as separate Core contracts so providers can support the capabilities they offer. Prefer suitable subscription-backed capacity for remote inference and permit low-cost commercial APIs under explicit spending policy. Keep AWS and local inference optional.

The Codex adapter discovers the catalogue dynamically and uses the CLI’s ChatGPT subscription sign-in. CLI or account availability may vary. Paid-provider eligibility and fallback will require explicit authorisation and enforceable caps.
