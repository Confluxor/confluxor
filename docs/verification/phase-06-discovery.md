# Phase 6 - Live discovery and security investigation

## Live production provider verification

The production Codex provider was exercised through
tools/CodexSmokeTest.

Verified:

- App-server startup.
- JSON-RPC initialisation.
- Provider health checking.
- Dynamic model discovery.
- Reasoning effort discovery.
- Service tier discovery.
- Subscription quota retrieval.
- Reset timestamp parsing.
- Sanitised terminal output.

Health and discovery commands both returned exit code 0.

Eight visible models were discovered on the tested account.
Model availability remains account-specific and dynamic.

Production adapter inference has not yet been verified.

## Dependency verification

A previous NU1900 warning indicated unavailable NuGet
vulnerability information.

Independent HTTPS connectivity checks succeeded.

A forced restore completed successfully without the
previous warning.

NuGet auditing remained enabled.

All six projects built successfully and all 24 offline
regression tests passed.

## Execution isolation experiments

Tested against Codex CLI 0.173.0.

Observed:

1. An empty mcp_servers configuration did not remove
   all effective MCP servers.

2. Partial server-specific enabled=false overrides
   produced an invalid transport configuration error.

3. Disabling plugins, apps, browser and computer-use
   features removed several MCP integrations, but
   node_repl remained enabled.

4. Disabling shell_tool and unified_exec resulted in
   shell_tool being disabled while unified_exec
   remained enabled.

These observations demonstrate that requested feature
configuration alone is insufficient evidence of
effective execution isolation.

The exact configuration precedence and feature
dependencies remain under investigation.

## Security acceptance boundary

Do not claim that external tools or shell execution
are prohibited unless effective enforcement has
been demonstrated.

Prompt instructions are not security controls.

Subscription quota preflight is not an atomic guarantee
against additional usage-credit consumption.

## Repository hygiene

Added .gitattributes and .editorconfig.

Normalised staged text line endings to LF.

Staged whitespace validation passed.

Representative private paths were excluded from Git.

Added ADR 0008 for explicit tool authorisation and
ADR 0009 for context orchestration.

No live inference was performed by the smoke-test
application during this verification phase.

## Protocol capability investigation

Generated protocol schemas using Codex CLI 0.173.0:

- Standard schemas: 332.
- Experimental schemas: 484.
- Additional experimental schemas: 152.

Standard protocol capabilities include thread configuration,
ephemeral threads, turn-level model and reasoning selection,
sandbox policies, structured output and workflow attribution.

Experimental capabilities include named permission profiles,
environment selection, dynamic tools, context injection,
workspace roots and thread sampling.

Thread sampling requires an existing thread and source turn.
Its MCP disabling capability is conditional.

Clearing additional context does not remove previously
recorded conversation history.

Bedrock discovery exposes environment credential and AWS
profile information rather than a model catalogue.

These capabilities were inspected through generated schemas.
Their runtime behaviour has not been verified.

## Prompt overhead investigation

Model-visible prompt inspection completed successfully.

Baseline serialised prompt: 79,298 bytes.
Restricted serialised prompt: 63,497 bytes.
Reduction: 15,801 bytes (19.93 percent).

This measures serialised prompt size, not token consumption,
subscription usage or monetary cost.

## Architectural outcome

Retain the CLI execution adapter.

Plan a separate app-server execution adapter.

Keep experimental thread sampling and native context
optimisations outside mandatory MVP dependencies.

Use provider-independent context retrieval and execution
policy enforcement.

See ADRs 0008, 0009 and 0010.

## Phase 6.12 · Execution adapter hardening

The installed executable reported `codex-cli 0.173.0`.
`codex exec --help` confirmed JSONL, sandbox selection,
`--ignore-user-config` with authentication through `CODEX_HOME`,
and `--ephemeral`. The tagged configuration schema confirmed the
feature flags and top-level `web_search="disabled"` mode.
The adapter passes these arguments while preserving subscription,
approval, service tier and sandbox settings. It retains sandboxed shell
access. [Codex CLI 0.173.0 schema](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/core/config.schema.json)

The CLI has separate user-configuration and exec-policy loading
controls. The tagged loader also shows that a project rule layer can
depend on trust saved in user config. The adapter leaves rule loading
enabled and declines execution before login if it finds project rule
files in the workspace ancestry or cannot inspect those paths.
The fixture harness verifies refusal for ordinary and symlinked workspace
paths on the tested host, and permits the same files when they belong to
`CODEX_HOME`. The check does not read rule contents or persist trust.
It covers the state visible during preflight.
[Configuration loader](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/config/src/loader/mod.rs),
[execution policy loader](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/core/src/exec_policy.rs)

The parser recognises these JSONL items:

| JSONL item | Observed activity |
| --- | --- |
| `command_execution` | Shell command |
| `mcp_tool_call` | MCP tool |
| `file_change` | File patch activity |
| `web_search` | Native web search |
| `collab_tool_call`, `todo_list` | Collaboration and aggregated plan activity |

The parser correlates `item.started`, `item.updated` and
`item.completed` by item ID within each category. It counts attempts,
accepts completion-only items and preserves a lower bound when a
recognised item lacks an ID. No raw tool payloads or IDs are carried
into the telemetry result. A completed stream requires a successful
execution with the expected thread and turn markers and terminal
events for all observed tool items. Unknown events remain compatible
with response and token parsing and cause incomplete coverage.
No recognised stream means tool-event coverage is unavailable.
The CLI emitter omits some activity, including hook notifications,
so even a completed stream with zero observed tools provides no
tool-free enforcement guarantee.
[JSONL event contract](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/exec/src/exec_events.rs),
[JSONL emitter](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/exec/src/event_processor_with_jsonl_output.rs)

### Offline verification

```bash
codex --version
codex exec --help
dotnet test tests/Orchestrator.Providers.Codex.Tests/Orchestrator.Providers.Codex.Tests.csproj --disable-build-servers -m:1 -p:UseSharedCompilation=false
bash scripts/verify.sh
```

- The targeted provider harness exited 0 with 29/29 cases passing,
  including all 24 existing cases. Fake subprocesses and synthetic
  fixtures verified argument delivery, authentication environment
  handling, project rule preflight, event classification, deduplication,
  missing and incomplete evidence, unknown events, token accounting,
  cancellation and timeout.
- The solution build exited 0 with six projects built, zero compiler
  warnings and zero errors. The solution-wide offline test command
  exited 0 with 29/29 cases passing. `scripts/verify.sh` exited 0 and
  confirmed harness execution. Restore reported all projects up to
  date and NuGet auditing stayed enabled. The host printed a
  `CSSM_ModuleLoad` diagnostic during restore.
- The [smoke CLI argument checks](../implementation/06-live-verification.md#historical-phase-62-offline-verification)
  passed 2/2 with a fake Codex executable. Usage exited 0 and missing
  authorisation exited 2. Neither started the fake executable.

The smoke CLI requires a completed event stream with zero recognised
tool items for acceptance. Its authorised execution command was omitted.
Production discovery retains the live evidence above. Production
inference, runtime effectiveness of the new configuration and complete
tool isolation remain unverified.

## Phase 6.14 - Live adapter verification

Date: 2026-12-02

Status: PASSED

### Environment

- Codex CLI: 0.173.0
- .NET SDK: 10.0.404
- Authentication: ChatGPT subscription
- Model: gpt-6-luna
- Reasoning effort: low
- Service tier: default
- Execution mode: agent
- Sandbox: read-only

### Observed execution results

| Metric | Result |
| --- | --- |
| Execution status | Succeeded |
| Process exit code | 0 |
| Duration | 3.049 seconds |
| Expected response matched | Yes |
| Input tokens | 9877 |
| Cached input tokens | 0 |
| Cache-write input tokens | 0 |
| Output tokens | 9 |
| Reasoning output tokens | 0 |
| Total tokens | 9886 |
| Tool event coverage | CompletedStream |
| Observed shell commands | 0 |
| Observed MCP calls | 0 |
| Observed file changes | 0 |
| Observed web searches | 0 |
| Other observed tool items | 0 |
| Ordinary subscription usage allowed | Yes |
| Primary quota remaining before | 99% |
| Primary quota remaining after | 99% |
| Observed Codex credit balance delta | 0 |
| Monetary cost | Unavailable |
| Smoke test exit code | 0 |

### Acceptance

The production Codex adapter successfully completed one
explicitly authorised subscription-backed agent execution.

Live model discovery, quota discovery, execution, response
parsing, token accounting and retrospective tool telemetry
were verified.

### Limitations

- Zero observed tool activity does not establish complete
  tool isolation.
- Quota percentages may be rounded or delayed.
- Zero observed credit deduction does not guarantee future
  executions will avoid additional credit consumption.
- Monetary cost was unavailable.
- Pure inference remains a separate planned execution mode.
- Results represent one controlled execution on the tested
  CLI version and host.
- Provider-independent tool policy enforcement remains pending.
