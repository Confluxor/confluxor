# Codex provider

[CodexProvider](../../src/Orchestrator.Providers.Codex/CodexProvider.cs) implements the Core catalogue, quota, execution and health contracts. Connect with `ConnectAsync` and dispose asynchronously when done. The [configuration guide](../configuration.md) describes executable selection and timeouts. The standalone `CodexExecutionAdapter` implements execution without an app-server connection.

## Discovery

The provider starts `codex app-server --listen stdio://` and performs the `initialize` request followed by the `initialized` notification. Its asynchronous transport serialises writes, correlates concurrent pending requests by ID, handles responses and notifications in wire order, drains stderr and monitors subprocess exit. Cancellation and request timeouts remove pending requests, so late replies can be ignored. Disposal closes stdin and bounds process cleanup. Unsolicited server requests receive a method-unavailable response. The health check requests a small model page.

- `model/list` requests pages of up to 100 from the OpenAI model provider, follows cursors and rejects repeated cursors. Hidden models are filtered unless explicitly requested. Choose from the discovered catalogue and supported reasoning efforts.
- `account/rateLimits/read` replaces the current snapshot. Sparse rate-limit notifications merge into the matching bucket, preserving applicable prior fields. An account-update notification invalidates the cache. Quota state can be unknown or partial.
- Usage credit balances preserve the provider’s decimal string. The numeric `decimal` view is populated only when it can represent the amount exactly. Reset grants and monetary API credit have independent types. The adapter reads quota and exposes no redemption operation.

## Agent execution

Execution checks the CLI’s ChatGPT login status, then uses a separate `codex exec --json` subprocess. Prompts go through stdin. Child processes remove the OpenAI/Codex API-key and access-token variables and the base URL override covered by the adapter, and use explicit ChatGPT-backed configuration. Execution forces the default service tier, disables fast and ultrafast modes, hooks, plugins and apps, and uses an approval policy of `never`. Callers can request read-only or workspace-write mode. The workspace-write configuration disables network access and supplies no additional writable roots.

JSONL events supply the final agent response and turn usage. Input and output totals include the applicable cached or reasoning components. Optional cache-write and reasoning counters are reported separately, and total tokens are input plus output. An execution timeout or caller cancellation interrupts the subprocess and triggers bounded process-tree cleanup. Outcomes distinguish success, cancellation, timeout, start failure, unavailable authentication, process failure, agent failure and invalid output. The result retains an exit code when available.

The adapter is [offline verified](../verification/phase-04.md). Live CLI execution was observed in Phase 2 and live discovery through the separate probe in Phase 3. Production-adapter inference and CLI compatibility beyond the observed version remain unverified.

[Codex app-server documentation for CLI 0.173.0](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/app-server/README.md).
