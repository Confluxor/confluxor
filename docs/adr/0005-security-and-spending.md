# ADR 0005 · Security and spending boundaries

**Status** Accepted. Codex subprocess controls are implemented. Phase 7.5 implements the application coordinator. Adapter-specific controls and scheduler integration remain planned. Phase 8.1 defines default persistence exclusions and proposes a least-privilege PostgreSQL role model.

Use trusted executables, least-privilege credentials and sandboxed workspaces. Default to read-only execution and allow workspace writes when the task requires them. Treat provider responses and retrieved context as untrusted. Keep credentials, identifiers, raw logs and account data in local, private stores.

Require explicit authorisation for paid inference, quota-reset redemption, cloud provisioning and external uploads of repository content or traces. Enforce independent spending caps before enabling any paid routes. Phase 7.4 implements offline budget preflight and disables redemption. The coordinator prohibits monetary dispatch pending atomic reservation and reconciliation. [ADR 0012](0012-budget-policy.md) Preserve the execution sandbox and NuGet audit controls during development and verification.

The optional persistence boundary allows approved identifiers and typed, sanitised evidence. Credentials, secrets and raw inference or tool data are outside the default records. Replace local trust authentication with verified SCRAM-SHA-256 before storing operational or financial data. [ADR 0014](0014-postgresql-persistence.md)
