# Configuration

[config/providers.json](../config/providers.json) is a scaffold. It lists disabled providers, unset models, zero daily and monthly paid caps, and a concurrency setting. The Worker does not load those values as provider, scheduling or spending policy. No live provider is wired into the Worker.

The [Codex library options](../src/Orchestrator.Providers.Codex/CodexOptions.cs) are set by the caller. `ExecutablePath` defaults to `codex` on PATH and accepts an absolute path to a trusted executable. Default timeouts are 30 seconds for discovery requests, 10 minutes for execution and 3 seconds for shutdown. An execution request can override its execution timeout. Pass an actual working directory, a discovered model and supported reasoning effort. Use the default read-only sandbox unless workspace writes are required.

For a deliberate future Codex session, use ChatGPT sign-in through the CLI:

```bash
codex login
codex login status
```

Sign-in is optional for offline verification. CLI state belongs in its supported credential store, outside the checkout. Use `bash scripts/doctor.sh` for a pass/fail login check when sharing results. The legacy `config/*.local` executable pointers are private local artifacts. The Phase 5 scripts resolve executables from PATH. OpenAI API and AWS credentials are unnecessary for these phases.

[Codex provider details](providers/codex.md) and [security guidance](../SECURITY.md).
