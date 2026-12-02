# Engineering Orchestrator

A portable engineering orchestration project for remote inference. The design prioritises subscription-backed providers, explicitly authorised commercial APIs, and routing informed by measured outcomes. Local inference is optional.

The current solution includes provider contracts for pure inference and agent execution, a provider-independent [execution coordinator](docs/implementation/07.5-execution-coordinator.md), a Codex agent adapter, a historical discovery probe, a [coordinated Codex smoke-test CLI](docs/implementation/07.6-codex-coordinator.md), offline tests, and a Worker scaffold. Codex discovery and agent execution have historical live verification. Pure inference adapters, durable scheduling and PostgreSQL persistence are planned. The coordinated `execute` command currently stops at static policy because the registered Codex adapter lacks confirmed preventive controls required by the smoke request.

## Start here

From the root of an existing checkout with the .NET 10 SDK installed:

```bash
bash scripts/verify.sh
```

The script builds the solution and requires evidence that the offline tests ran. It may contact configured NuGet feeds during restore and audit. It uses fake Codex processes for tests.

- [Getting started](docs/getting-started.md), [installation](docs/installation.md), [configuration](docs/configuration.md), and [troubleshooting](docs/troubleshooting.md)
- [Architecture and decisions](docs/architecture/overview.md) and [Codex provider](docs/providers/codex.md)
- [Implementation history and roadmap](ROADMAP.md) and [changelog](CHANGELOG.md)
- [Contributing](CONTRIBUTING.md) and [security](SECURITY.md)
