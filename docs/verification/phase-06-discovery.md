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
