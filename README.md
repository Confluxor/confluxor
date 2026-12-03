# Orchestrix


**Provider-independent execution, policy and evidence for engineering workflows.**

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![PostgreSQL 17 reference database](https://img.shields.io/badge/PostgreSQL-17%20reference-4169E1)
[![Apache 2.0 licence](https://img.shields.io/badge/licence-Apache%202.0-2D6A4F)](LICENSE)

Orchestrix is a provider-agnostic AI engineering orchestration platform for
coordinating models, agents, context and resources under security, financial
constraints and deterministic quality gates. The current .NET 10 foundation
implements execution, policy and persistence contracts; the complete workflow
remains [planned](docs/project-context.md#milestones-and-next-actions).

This repository is private pending operator-approved public release. Milestone P
has [scoped acceptance](docs/verification/milestone-p-closure.md) on its private
branch; main is not merged. B follows the verified P publication.

## Table of Contents

- [Start Here](#start-here)
- [Capabilities](#capabilities)
- [Architecture](#architecture)
- [Provider and platform compatibility](#provider-and-platform-compatibility)
- [Documentation](#documentation)
- [Contributing](#contributing)
- [Licence](#licence)

## Start Here

Start with the offline configuration check. Use Git, Python 3.9+ and a stable
.NET SDK 10.0.300 or later in the 10.0 line. Read access to the private
repository is required.

```bash
git clone https://github.com/mmeshref/orchestrix.git orchestrix
cd orchestrix
git switch milestone/p-acceptance-20261203
```

```bash
python3 -I -B scripts/check-portable.py check
```

The runner builds an SDK project with disposable outputs; package restore and
auditing may use configured NuGet feeds. No SDK source conversion is needed.
Expect `Configuration valid` with zero enabled providers. The check validates
settings and registers eligible adapters without acquiring credentials,
connecting to PostgreSQL or invoking a provider. On Windows use `python`
for the same command. The native probe and portable suites passed on macOS, Linux and Windows ARM64/x64. ARM64 macOS remains the reference.

On macOS, use the [reference profile](config/providers.json) to check the
subscription-first settings and inspect the [native startup workflow](docs/installation.md#native-startup).
The worker logs a heartbeat. Task submission and unattended hosting remain
planned.

[Installation and PATH setup](docs/installation.md) ·
[Configuration](docs/configuration.md) ·
[Startup troubleshooting](docs/troubleshooting.md#worker-startup) ·
[Codex authentication](docs/configuration.md#codex)

## Capabilities

- Define execution requirements, register providers and evaluate authorisation
  and budget before dispatch.
- Discover Codex models and quota through the delegated provider adapter.
  Strict coordinated Codex dispatch remains blocked by capability checks.
- Record execution intent, lifecycle stages and outcomes through an opt-in
  PostgreSQL adapter. Milestone A has live acceptance evidence in the
  reference test environment. Production remains unmigrated.
- Exercise native tool-free execution through a test-only transport alongside
  the delegated Codex fixtures. Production native inference adapters remain planned.

[Detailed capability matrix](docs/architecture/overview.md#capability-overview) ·
[Milestone A evidence](docs/verification/milestone-a-final.md)

## Architecture

**Current implementation.** The worker is separate from the library coordinator.
The [planned end state](docs/architecture/diagrams.md#planned-end-state) adds
scheduling, context, agents, verification, routing and final observability.

```mermaid
flowchart LR
    Profile["Deployment profile and settings"] --> Host["Composition and startup check"]
    Host --> Registry["Provider registry"]
    Caller["Trusted library caller"] --> Core["Core coordinator<br/>Execution, access and budget policy"]
    Registry --> Core
    Core --> Provider["Optional adapter<br/>Codex production · native fixture in tests"]
    Core --> Store["Optional PostgreSQL persistence"]
    ConfiguredMigration["Operator migration CLI"] --> Store
    Worker["Worker"] --> Heartbeat["Heartbeat logs"]
```

[Architecture overview](docs/architecture/overview.md) ·
[Detailed diagrams](docs/architecture/diagrams.md)

## Provider and platform compatibility

| Area | Current scope |
| --- | --- |
| Providers | Codex discovery and delegated execution. The native test adapter is available only to the offline suite. |
| Deployment | Native macOS, Linux and Windows ARM64/x64 passed portable hosted verification. Linux ARM64/x64 containers have separate scoped evidence; x64 containers used emulation. |
| Defaults | The optional Mac mini profile keeps native macOS, local PostgreSQL, Keychain and subscription-first Codex preference. The portable profile starts with inference disabled. |
| Persistence | Legacy deployments retain migrations 1 and 2. Fresh PostgreSQL 17 targets can explicitly select the portable lineage and default or custom identities. Local default/custom portable database, TLS, isolation and migration-fault acceptance is recorded. External target-network acceptance is unverified. |

[Provider ecosystem](docs/architecture/providers.md#provider-ecosystem) ·
[Default profile](docs/deployment/default-profile.md) ·
[Platform support](docs/architecture/platform-portability.md)

## Documentation

- [Project context: decisions, status, evidence and next steps](docs/project-context.md)
- [Technical documentation index](docs/README.md)
- [Developer build and offline verification](docs/installation.md#developer-verification)
- [Test integrity and GitHub activation](docs/governance.md)
- [Portable PostgreSQL provisioning](docs/deployment/portable-postgresql.md) and [P.2 verification](docs/verification/milestone-p2.md)
- [Roadmap](ROADMAP.md), including final cost, quality and drift observability after H, and [changelog](CHANGELOG.md)

## Contributing

Follow the [contribution guide](CONTRIBUTING.md) and
[agent instructions](AGENTS.md). Use synthetic fixtures and keep concrete
provider and platform dependencies behind adapters. Report vulnerabilities
through the [private security process](SECURITY.md#reporting-a-vulnerability).

## Licence

Apache License, Version 2.0. See [LICENSE](LICENSE), [NOTICE](NOTICE),
[COPYRIGHT](COPYRIGHT) and [third-party notices](THIRD-PARTY-NOTICES.md).
