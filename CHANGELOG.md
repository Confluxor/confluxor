# Changelog

## Unreleased

- Phase 6.14 verifies live subscription-backed Codex agent execution through the production adapter. The controlled smoke test succeeded in 3.049 seconds with 9886 total tokens, zero observed tool items and zero observed Codex credit deduction. Complete tool isolation remains unverified.

- Phase 6.12 requests ephemeral Codex agent execution with user config skipped and selected integrations and native web search disabled. Adds structured observed tool item counts and coverage to execution results. The smoke test rejects observed tool activity and incomplete or unavailable event evidence. Adapter hardening is offline verified. Production inference and complete tool isolation remain unverified.

- Phase 6.2 adds the Codex smoke-test CLI with sanitised discovery and quota-gated subscription execution. The build and offline command-line guards are verified. Live execution remains unverified.
- Phase 5 documents setup, configuration, troubleshooting, architecture, contribution and security practices, and Phases 1–4 verification history. Seven ADRs record decisions and their current implementation status.
- Added checkout-safe dependency bootstrap, read-only environment diagnostics and solution-wide offline verification scripts. Expanded Git exclusions for private data and generated artifacts.
- Phase 4 implemented the Codex provider contracts, app-server discovery, subscription CLI execution, and offline fixture suite. Live adapter inference remains pending.
- Phases 1–3 established the Apple Silicon macOS environment, verified CLI subscription inference and JSONL telemetry, and exercised live discovery through a separate probe.

- Verified live production Codex health, model catalogue
  discovery and subscription quota retrieval.
- Added repository-wide line ending and editor conventions.
- Resolved the observed NuGet vulnerability feed warning
  through a successful forced restore.
- Recorded explicit tool authorisation, context orchestration
  and separate execution modes in ADRs 0008-0010.
- Inspected standard and experimental Codex protocol schemas.
  Experimental execution capabilities remain unverified.
