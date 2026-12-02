# Codex provider

[CodexProvider](../../src/Orchestrator.Providers.Codex/CodexProvider.cs) implements the Core catalogue, quota, execution and health contracts. Connect with `ConnectAsync` and dispose asynchronously when done. The [configuration guide](../configuration.md) describes executable selection and timeouts. The standalone `CodexExecutionAdapter` implements execution without an app-server connection.

## Discovery

The provider starts `codex app-server --listen stdio://` and performs the `initialize` request followed by the `initialized` notification. Its asynchronous transport serialises writes, correlates concurrent pending requests by ID, handles responses and notifications in wire order, drains stderr and monitors subprocess exit. Cancellation and request timeouts remove pending requests, so late replies can be ignored. Disposal closes stdin and bounds process cleanup. Unsolicited server requests receive a method-unavailable response. The health check requests a small model page.

- `model/list` requests pages of up to 100 from the OpenAI model provider, follows cursors and rejects repeated cursors. Hidden models are filtered unless explicitly requested. Choose from the discovered catalogue and supported reasoning efforts.
- `account/rateLimits/read` replaces the current snapshot. Sparse rate-limit notifications merge into the matching bucket, preserving applicable prior fields. An account-update notification invalidates the cache. Quota state can be unknown or partial.
- Usage credit balances preserve the provider’s decimal string. The numeric `decimal` view is populated only when it can represent the amount exactly. Reset grants and monetary API credit have independent types. The adapter reads quota and exposes no redemption operation.

## Agent execution

Execution checks the CLI’s ChatGPT login status, then uses a separate `codex exec --json --ignore-user-config --ephemeral` subprocess. Prompts go through stdin. The CLI documents that it skips the user config while still using `CODEX_HOME` for authentication. It runs without persisting the session files. Child processes remove the OpenAI/Codex API-key and access-token variables and the base URL override covered by the adapter, and use explicit ChatGPT-backed configuration.

Execution requests the default service tier, disables fast and ultrafast modes, and uses an approval policy of `never` with the user as approvals reviewer. Callers can request read-only or workspace-write mode. The workspace-write configuration disables network access and supplies no additional writable roots. Shell execution remains available under the selected sandbox. The adapter omits `--ignore-rules`, trust flags and sandbox bypasses.

Codex loads user rules separately from user config and loads project rules only from trusted layers. Skipping user config can remove a saved project trust grant. Before starting a subprocess, the adapter checks workspace ancestors and resolved directory links for project `.codex/rules/*.rules` files. It returns `PolicyUnavailable` if it finds project rules or cannot inspect the paths. It reads no rule contents and grants no trust. The check is a point-in-time preflight for this CLI path. [Codex execution policy loader](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/core/src/exec_policy.rs)

Per-run configuration disables the `hooks`, `plugins`, `apps`, `browser_use`, `browser_use_external`, `browser_use_full_cdp_access`, `computer_use`, `in_app_browser` and `image_generation` features. The top-level `web_search="disabled"` setting disables the native search tool mode. These arguments request restrictions from the CLI. Effective tool availability and enforcement during adapter inference remain unverified, and other tool paths and MCP integrations may remain available. [Codex CLI 0.173.0 configuration schema](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/core/config.schema.json)

JSONL events supply the final agent response and turn usage. Input and output totals include the applicable cached or reasoning components. Optional cache-write and reasoning counters are reported separately, and total tokens are input plus output. An execution timeout or caller cancellation interrupts the subprocess and triggers bounded process-tree cleanup. Outcomes distinguish success, cancellation, timeout, start failure, unavailable authentication, process failure, agent failure and invalid output. The result retains an exit code when available.

The execution result includes category counts for observed shell command, MCP call, file change, web search, collaboration and plan activity. It counts each item once across started, updated and completed events and includes failed or unfinished attempts. The file change category covers explicit patch items. The plan item can represent multiple updates. The telemetry retains no tool arguments, commands, outputs, paths or item IDs in the result. Coverage indicates a completed stream, incomplete evidence or unavailable evidence. Even a completed stream with zero observations cannot certify the absence of tool use. [Codex CLI 0.173.0 JSONL contract](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/exec/src/exec_events.rs)

Phase 6.12 is [offline verified](../verification/phase-06-discovery.md#phase-612--execution-adapter-hardening). Production app-server health, catalogue and subscription quota discovery are live verified. Production-adapter agent execution is live verified on CLI 0.173.0. Compatibility beyond the observed version remains unverified.

[Codex app-server documentation for CLI 0.173.0](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/app-server/README.md).
