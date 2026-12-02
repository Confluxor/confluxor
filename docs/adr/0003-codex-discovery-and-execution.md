# ADR 0003 · App-server discovery and CLI execution

**Status** Accepted. Both paths are implemented and verified offline.

Use a persistent stdio JSON-RPC app-server connection for model, quota and health discovery. Run each agent request through a separate `codex exec --json` subprocess with explicit per-run sandbox, model, timeout and authentication checks. The discovery connection handles protocol messages and metadata. The execution subprocess supplies a bounded lifecycle and JSONL telemetry.

The two paths independently depend on CLI compatibility. Use locally generated schemas and fake processes for offline verification. A production smoke test is still needed. See the [Codex provider guide](../providers/codex.md).
