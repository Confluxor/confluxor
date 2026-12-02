# Changelog

## Unreleased

- Phase 7 final verification passed with 213 offline tests, zero build warnings and errors, and successful production policy rejection before provider acquisition. Successful coordinated Codex inference remains blocked pending verified runtime enforcement.

- Phase 7.7.2 clarifies execution mechanisms and inference transport authorisation, records the sanitised security audit, and adds independent regressions for nine missing Codex preventive controls. Strict and proposed bounded requests remain ineligible for production coordinated Codex execution. [Offline verification](docs/verification/phase-07.7.2.md)

- Phase 7.6 moves Codex smoke `execute` into the coordinator with local quota receipt provenance, live catalogue validation for eligible requests and sanitised acceptance and accounting evidence. Static policy denies the current production smoke request before acquisition because Codex lacks confirmed preventive controls. [Offline verification](docs/verification/phase-07.6.md)

- Phase 7.5 adds an execution coordinator with static authorisation, runtime evidence checks, bounded waits, single-attempt dispatch and sanitised acceptance and accounting evidence. Monetary dispatch stays disabled. The CLI migration follows in Phase 7.6. [Offline verification](docs/verification/phase-07.5.md)

- Phase 7.4 adds deterministic subscription, spending and resource budget preflight, scoped monetary limits and future reservation contracts. Atomic accounting remains planned. [Offline verification](docs/verification/phase-07.4.md)

- Phase 7.3 adds static execution policy evaluation, explicit grants, preventive enforcement checks, machine-readable decisions and reusable task profiles. [Offline verification](docs/verification/phase-07.3.md)

- Phase 7.2 adds a provider registry with explicit enablement, static capability filtering and shared lazy initialisation. The registry owns provider disposal. The Codex smoke CLI acquires its agent-only provider through the registry. [Offline verification](docs/verification/phase-07.2.md)

- Phase 7.1 adds provider-independent execution modes and capability descriptors. Existing execution requests default to agent execution. Codex rejects pure inference before starting login or execution subprocesses and declares tool telemetry separately from isolation. Offline verification passed all 32 cases.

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
