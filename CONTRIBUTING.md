# Contributing

Read [AGENTS.md](AGENTS.md), the [architecture](docs/architecture/overview.md), and the relevant phase and ADR before making changes. Use a stable .NET 10.0 SDK and keep provider-specific behaviour behind the contracts in [Orchestrator.Core](src/Orchestrator.Core/ProviderContracts.cs).

Run a focused check for the code you change, then run the full offline suite:

```bash
dotnet test tests/Orchestrator.Providers.Codex.Tests/Orchestrator.Providers.Codex.Tests.csproj --disable-build-servers -m:1 -p:UseSharedCompilation=false
bash scripts/verify-milestone-offline.sh
```

The test project runs an executable harness. Look for the named passes, a nonzero test count and the command exit status. Add synthetic fixtures and fake subprocesses where needed. Keep live inference and account responses out of default tests.

Keep the README and diagrams current under [AGENTS.md](AGENTS.md). Update the implementation record, architecture, ADRs where decisions change, changelog, roadmap, troubleshooting and verification evidence for each implementation phase. Record the commands used and distinguish offline checks from live observations. Review every Git candidate for private data before staging and follow the [security guidance](SECURITY.md).
