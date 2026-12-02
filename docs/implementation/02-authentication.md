# Phase 2 · Subscription authentication

Historical live exploration confirmed ChatGPT subscription sign-in with `codex login status` and non-interactive inference with `codex exec`. JSONL execution events exposed turn token usage. A trivial smoke prompt used roughly 20,000 input tokens in one observation. Agent startup overhead belongs in routing and quota estimates. Repeating full implementation prompts to verify state wastes capacity.

Model availability was discovered dynamically for the signed-in environment. App-server protocol schemas were generated locally to inspect the installed version. The schema-only command can be used without inference:

```bash
codex app-server generate-json-schema --out diagnostics/codex-schema
```

This phase verified the CLI directly. Its result does not establish live compatibility for the [Phase 4 adapter](04-codex-adapter.md). Keep login state, raw JSONL and generated diagnostics out of Git.

[Versioned app-server protocol and schema reference](https://github.com/openai/codex/blob/rust-v0.173.0/codex-rs/app-server/README.md).
