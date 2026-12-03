# ADR 0003 · App-server discovery and CLI execution

**Status** Accepted. Both paths are implemented and verified offline.

Use a persistent stdio JSON-RPC app-server connection for model, quota and health discovery. Run each agent request through a separate `codex exec --json` subprocess with explicit per-run sandbox, model, timeout and authentication checks. The discovery connection handles protocol messages and metadata. The execution subprocess supplies a bounded lifecycle and JSONL telemetry.

The two paths independently depend on CLI compatibility. Use locally generated schemas and fake processes for offline verification. Phase 6 recorded production discovery and a controlled direct-adapter run. Phase 7.6 routes smoke execution through the coordinator. Verified preventive controls for its access policy remain a prerequisite for another controlled live run. See the [Codex provider guide](../providers/codex.md).

Phase 7.7.2 classifies Codex CLI execution as a delegated agent runtime. The strict smoke request supplies a fail-closed regression and is ineligible for live connectivity verification. A proposed bounded engineering run needs confirmed policy binding and independently verified preventive controls. The adapter's current declarations remain unchanged. [Compatibility audit](../verification/phase-07.7.1-security-audit.md) · [Bounded profile](../implementation/07.7.2-policy-clarification.md#proposed-bounded-engineering-agent-profile)

This decision applies to the Codex adapter. Provider selection and the scope of the original default profile are governed by [ADR 0016](0016-opinionated-defaults-and-architectural-independence.md).
