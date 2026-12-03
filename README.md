# Orchestrix

**Provider-independent execution, policy and evidence for engineering workflows.**

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![PostgreSQL 17 reference database](https://img.shields.io/badge/PostgreSQL-17%20reference-4169E1)
[![Apache 2.0 licence](https://img.shields.io/badge/licence-Apache%202.0-2D6A4F)](LICENSE)

Orchestrix is a .NET foundation for running model-backed engineering work
under explicit access and spending policies. Its Core defines execution,
provider and persistence contracts. Provider adapters and deployment choices
sit outside those contracts.

This repository is private pending operator-approved public release.

## Table of Contents

- [Start Here](#start-here)
- [Capabilities](#capabilities)
- [Architecture](#architecture)
- [Provider and platform compatibility](#provider-and-platform-compatibility)
- [Documentation](#documentation)
- [Contributing](#contributing)
- [Licence](#licence)

## Start Here

The shortest verified path starts the heartbeat worker on the Apple Silicon
macOS reference host. Use Git, Bash, Python 3.9+ and a stable .NET 10.0 SDK.
You need read access to the private repository. New checkouts use the
`orchestrix` directory name.

```bash
git clone https://github.com/mmeshref/orchestrix.git orchestrix
cd orchestrix
```

On the reference host, the offline bootstrap reuses compatible tools and can
install missing dependencies through Homebrew. Check your PATH if your shell
does not select the SDK after bootstrap.

```bash
bash scripts/bootstrap.sh --offline
dotnet restore src/Orchestrix.Worker
DOTNET_hostBuilder__reloadConfigOnChange=false \
  dotnet run --project src/Orchestrix.Worker --no-restore --no-launch-profile
```

Look for `Application started` and a recurring `Worker running at` log entry.
Press Ctrl+C to stop. The checked-in settings provide logging defaults.
The worker needs no provider authentication, PostgreSQL connection or
secret configuration. The command disables settings reload for environments
where the file watcher cannot start.

The worker is a heartbeat scaffold. Task submission and a first engineering
task through the worker are planned. For the separately authorised Codex
discovery workflow, follow the provider guide. Native installers and Docker
Compose remain planned.

[Installation and PATH setup](docs/installation.md) ·
[Configuration](docs/configuration.md) ·
[Worker troubleshooting](docs/troubleshooting.md#worker-startup) ·
[Codex authentication](docs/configuration.md#codex)

## Capabilities

- Define execution requirements, register providers and evaluate authorisation
  and budget before dispatch.
- Discover Codex models and quota through the delegated provider adapter.
  Strict coordinated Codex dispatch remains blocked by capability checks.
- Record execution intent, lifecycle stages and outcomes through an opt-in
  PostgreSQL adapter. Milestone A has live acceptance evidence in the
  reference test environment. Production remains unmigrated.
- Use synthetic fixtures for application, persistence and PostgreSQL tooling
  regression checks.

[Detailed capability matrix](docs/architecture/overview.md#capability-overview) ·
[Milestone A evidence](docs/verification/milestone-a-final.md)

## Architecture

```mermaid
flowchart LR
    Caller["Library caller"] --> Core["Core coordinator<br/>Execution, access and budget policy"]
    Core --> Provider["Optional provider adapter<br/>Codex implemented"]
    Core --> Store["Optional persistence adapter<br/>PostgreSQL"]
    Worker["Current worker"] --> Heartbeat["Heartbeat logs"]
```

[Architecture overview](docs/architecture/overview.md) ·
[Detailed diagrams](docs/architecture/diagrams.md)

## Provider and platform compatibility

| Area | Current scope |
| --- | --- |
| Providers | Codex delegated execution adapter and discovery. Native commercial APIs, AWS integrations and local inference are optional targets. |
| Deployment | Native Apple Silicon macOS is the verified reference. Linux, Windows, other architectures and container deployments await validation. |
| Defaults | Subscription-first routing, Codex preference and the Mac mini reference profile guide future configurable composition. The current library accepts explicit caller composition. |
| Persistence | PostgreSQL 17 reference deployment. Remote deployments require verified TLS and appropriate authentication. |

[Provider ecosystem](docs/architecture/providers.md#provider-ecosystem) ·
[Default profile](docs/deployment/default-profile.md) ·
[Platform support](docs/architecture/platform-portability.md)

## Documentation

- [Technical documentation index](docs/README.md)
- [Developer build and offline verification](docs/installation.md#developer-verification)
- [Test integrity and GitHub activation](docs/governance.md)
- [Roadmap](ROADMAP.md) and [changelog](CHANGELOG.md)

## Contributing

Follow the [contribution guide](CONTRIBUTING.md) and
[agent instructions](AGENTS.md). Use synthetic fixtures and keep concrete
provider and platform dependencies behind adapters. Report vulnerabilities
through the [private security process](SECURITY.md#reporting-a-vulnerability).

## Licence

Apache License, Version 2.0. See [LICENSE](LICENSE), [NOTICE](NOTICE),
[COPYRIGHT](COPYRIGHT) and [third-party notices](THIRD-PARTY-NOTICES.md).
