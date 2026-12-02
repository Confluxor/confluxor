# Troubleshooting

| Symptom | Check or recovery |
| --- | --- |
| A downloaded script returns permission denied | Use `bash scripts/bootstrap.sh` from the checkout or pass its full path. |
| Codex, Homebrew or PostgreSQL 17 is missing in a fresh terminal | Open a new login shell after setting PATH as shown in [installation](installation.md). If multiple installations exist, confirm `codex --version`, `psql --version` and `pg_isready --version` resolve to the intended executables. |
| .NET 11 is installed but the build reports an SDK selection error | Run `dotnet --list-sdks` and `dotnet --version` from the checkout. Install a compatible .NET 10.0 SDK alongside the other SDK and confirm it is reachable from the same host or is first on PATH. Keep [global.json](../global.json) in place. |
| Doctor reports a Codex authentication failure | Confirm the selected CLI has an active ChatGPT login. The doctor expects the CLI’s ChatGPT status marker and suppresses raw output. A CLI version that changes the marker requires a compatibility review. |
| Doctor reports PostgreSQL is unavailable | Check that the local service is running and listening on `127.0.0.1:5432`. The readiness probe checks acceptance only. It supplies no password and does not test application login, schema, or the server’s major version. A sandbox may block loopback connections. |
| MSBuild cannot start worker sockets in a sandbox | Run `bash scripts/verify.sh`. It uses one MSBuild node, disables persistent build servers and disables shared compilation. Keep the execution sandbox enabled. |
| NuGet sources or vulnerability feeds are unreachable | Use a permitted environment with feed access or existing caches. Record any restore or audit limitation. Keep NuGet auditing enabled. The fixture harness avoids a separate test-framework dependency, while application package references still need restore. |
| Tests return exit 0 with no cases reported | Use `bash scripts/verify.sh` and check for individual test passes and the harness summary. Restore and build success alone supply no test evidence. |
| A small live prompt consumes substantial capacity | A historical trivial smoke test used roughly 20,000 input tokens. Budget for agent startup overhead and avoid replaying full implementation prompts to check progress. |
| External tool isolation is required for live Codex verification | Use a CLI environment with external tools disabled. The production adapter has no switch to suppress all host-configured MCP servers. See [Phase 6.2 safety boundaries](implementation/06-live-verification.md#safety-boundaries-and-acceptance-criteria). |

[PostgreSQL readiness semantics](https://www.postgresql.org/docs/17/app-pg-isready.html) and [.NET build options](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-build).
