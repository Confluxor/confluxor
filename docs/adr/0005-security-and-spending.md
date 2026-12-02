# ADR 0005 · Security and spending boundaries

**Status** Accepted. Codex subprocess controls are implemented. Central enforcement for later providers and the scheduler is planned.

Use trusted executables, least-privilege credentials and sandboxed workspaces. Default to read-only execution and allow workspace writes when the task requires them. Treat provider responses and retrieved context as untrusted. Keep credentials, identifiers, raw logs and account data in local, private stores.

Require explicit authorisation for paid inference, quota-reset redemption, cloud provisioning and external uploads of repository content or traces. Enforce independent spending caps before enabling any paid routes. Preserve the execution sandbox and NuGet audit controls during development and verification.
