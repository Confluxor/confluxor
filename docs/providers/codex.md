# Codex provider

Codex is the first implemented adapter and the preferred provider in the [original default profile](../deployment/default-profile.md). The [provider architecture](../architecture/providers.md) describes shared contracts and composition.

[CodexProvider](../../src/Confluxor.Providers.Codex/CodexProvider.cs) implements the Core catalogue, quota, execution and health contracts. Connect with `ConnectAsync` and dispose asynchronously when done. The [configuration guide](../configuration.md) describes executable selection and timeouts. The standalone `CodexExecutionAdapter` implements execution without an app-server connection. Direct callers are responsible for authorisation, coordinated quota and budget checks, and acceptance.

`CodexProvider.Descriptor` is available before connecting. It declares model and quota discovery, token usage and retrospective tool activity reporting, and both sandbox options. Monetary cost reporting is unsupported. Shell execution remains available within the sandbox, so guarantees that block shell execution or all tool execution are unsupported. Complete external tool isolation and hard prevention of additional usage-credit consumption remain unverified. The policy-bound overload, exact per-request allowlists, structured-output enforcement and explicit service-tier selection are unsupported.

## V03 engineering admission

The stock worker keeps delegated Codex disabled for engineering tasks whose mandatory preventive controls remain unverified. The separate direct ChatGPT preview integration has its own operator enrollment, consent and credential store. It uses a distinct ChatGPT registration and cannot authorize additional
paid credits. It rejects output above the locally configured acceptance
limit. The provider may generate more tokens and count them against the
included plan. Upstream generation limiting is deferred for the ChatGPT
subscription preview until after public V1. Metered and prepaid
providers retain preventive generation and exposure ceilings.
[ADR 0050](../adr/0050-provider-control-boundary-for-bounded-live-inference.md)
· [Issue #19](https://github.com/Confluxor/confluxor/issues/19) The native Mac mini reference policy can express a preference for subscription and separately authorize Bedrock. [V03 provider contracts](../verification/v03-provider-contracts.md) · [Target acceptance gates](../verification/v03-live-acceptance-register.md)

## Discovery

The provider starts `codex app-server --listen stdio://` and performs the `initialize` request followed by the `initialized` notification. Its asynchronous transport serialises writes, correlates concurrent pending requests by ID, handles responses and notifications in wire order, drains stderr and monitors subprocess exit. Cancellation and request timeouts remove pending requests, so late replies can be ignored. Disposal closes stdin and bounds process cleanup. Unsolicited server requests receive a method-unavailable response. The health check requests a small model page.

- `model/list` requests pages of up to 100 from the OpenAI model provider, follows cursors and rejects repeated cursors. Hidden models are filtered unless explicitly requested. Choose from the discovered catalogue and supported reasoning efforts.
- `account/rateLimits/read` replaces the current snapshot and records when the transport received the reply using an injectable local clock. Rate-limit reset times and reset-credit grant times have their own meanings. The consumed Codex response supplies no provider observation timestamp.
- Sparse rate-limit notifications merge into the matching bucket, preserving prior fields and their effective freshness. The merged snapshot records the latest notification receipt separately from its oldest observation. Notification-only snapshots lack an aggregate observation time. Access through `LatestQuota` marks the evidence as cached and preserves both times. An account-update notification invalidates the cache.
- Usage credit balances preserve the provider’s decimal string. The numeric `decimal` view is populated only when it can represent the amount exactly. Reset grants and monetary API credit have independent types. The adapter reads quota and exposes no redemption operation.

## Coordinated smoke execution

`CodexSmokeTest execute --model <model> --effort <effort> --allow-subscription-inference` submits one read-only `AgentExecution` request with the default tier. The coordinator requires preventive controls for ungranted access. With the current descriptor the request stops before provider acquisition, beginning with unconfirmed prevention of filesystem reads. It is ineligible for controlled live verification. The separate `health` and `discover` commands continue to use registry-owned direct discovery. [Phase 7.6 integration and acceptance](../implementation/07.6-codex-coordinator.md)

The strict request is a fail-closed regression case. Codex is a delegated agent runtime. Approved inference input goes to the selected provider under separate caller authorisation. Task network access, onward disclosure and external side effects remain independently governed. The nine gaps and unsupported policy binding also leave the proposed workspace-scoped engineering profile ineligible for coordinated production dispatch. [Preventive capability matrix](../verification/phase-07.7.1-security-audit.md#preventive-capability-gaps) · [Proposed bounded profile](../implementation/07.7.2-policy-clarification.md#proposed-bounded-engineering-agent-profile)

## Agent execution

The adapter accepts `AgentExecution`, the default for existing requests. `PureInference` and unrecognised mode values return `UnsupportedExecutionMode` before the adapter launches a subprocess. `ConnectAsync` independently starts the discovery app-server without an execution request.

Execution checks the CLI’s ChatGPT login status, then uses a separate `codex exec --json --ignore-user-config --ephemeral` subprocess. Prompts go through stdin. The CLI documents that it skips the user config while still using `CODEX_HOME` for authentication. It runs without persisting the session files. App-server, login and execution children start with an empty environment. The adapter copies only the operator-controlled PATH, CODEX_HOME, and the platform profile location (HOME on Unix, USERPROFILE and SystemRoot on Windows). It pins ChatGPT-backed configuration. The service identity must isolate credentials stored on disk. [V02 security boundaries](../verification/v02-security-boundaries.md)

Execution requests the default service tier, disables fast and ultrafast modes, and uses an approval policy of `never` with the user as approvals reviewer. Callers can request read-only or workspace-write mode. The workspace-write configuration disables network access and supplies no additional writable roots. Shell execution remains available under the selected sandbox. The adapter omits `--ignore-rules`, trust flags and sandbox bypasses.

Codex loads user rules separately from user config and loads project rules only from trusted layers. Skipping user config can remove a saved project trust grant. Before starting a subprocess, the adapter checks workspace ancestors and resolved directory links for project `.codex/rules/*.rules` files. It returns `PolicyUnavailable` if it finds project rules or cannot inspect the paths. It reads no rule contents and grants no trust. The check is a point-in-time preflight for this CLI path. [Codex execution policy loader](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/core/src/exec_policy.rs)

Per-run configuration disables the `hooks`, `plugins`, `apps`, `browser_use`, `browser_use_external`, `browser_use_full_cdp_access`, `computer_use`, `in_app_browser` and `image_generation` features. The top-level `web_search="disabled"` setting disables the native search tool mode. These arguments request restrictions from the CLI. Effective tool availability and enforcement during adapter inference remain unverified, and other tool paths and MCP integrations may remain available. [Codex CLI 0.173.0 configuration schema](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/core/config.schema.json)

JSONL events supply the final agent response and turn usage. Input and output totals include the applicable cached or reasoning components. Optional cache-write and reasoning counters are reported separately, and total tokens are input plus output. An execution timeout or caller cancellation interrupts the subprocess and triggers bounded process-tree cleanup. Outcomes distinguish success, cancellation, timeout, start failure, unavailable authentication, process failure, agent failure and invalid output. The result retains an exit code when available.

The execution result includes category counts for observed shell command, MCP call, file change, web search, collaboration and plan activity. It counts each item once across started, updated and completed events and includes failed or unfinished attempts. The file change category covers explicit patch items. The plan item can represent multiple updates. The telemetry retains no tool arguments, commands, outputs, paths or item IDs in the result. Coverage indicates a completed stream, incomplete evidence or unavailable evidence. Even a completed stream with zero observations cannot certify the absence of tool use. [Codex CLI 0.173.0 JSONL contract](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/exec/src/exec_events.rs)

Phase 6.12 is [offline verified](../verification/phase-06-discovery.md#phase-612--execution-adapter-hardening). Production app-server health, catalogue and subscription quota discovery are live verified. Production-adapter agent execution is live verified on CLI 0.173.0. Compatibility beyond the observed version remains unverified.

[Codex app-server documentation for CLI 0.173.0](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/app-server/README.md).

Eligible subscription authentication is specific to this configured adapter and
account; it is not a product-wide billing assumption or API entitlement. Use
explicit runtime discovery and funding evidence, with no invented model IDs,
quotas or pricing and no silent paid fallback.
[Current product context](../project-context.md)
