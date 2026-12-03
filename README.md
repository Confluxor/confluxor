# Orchestrix

<!-- BEGIN ORCHESTRIX PLATFORM ACCEPTANCE -->
Platform acceptance: native macOS ARM64, both Linux container architectures and interactive test-purpose Keychain checks have scoped evidence. [Publication readiness](docs/verification/milestone-p-publication-readiness.md) records reconciled protected admission and the remaining hosted-CI gate. P remains open; B has not started.
<!-- END ORCHESTRIX PLATFORM ACCEPTANCE -->

<!-- BEGIN ORCHESTRIX P LOCAL READINESS -->

## Milestone P local integration review

The local database, TLS, environment-isolation, mounted-secret, and migration fault-recovery checks have recorded acceptance evidence. The milestone integration batch consolidates those receipts and reruns the existing offline regression. See [Milestone P readiness](docs/verification/milestone-p-readiness.md) for current counts, integrity status and the documented acceptance review. Earlier pending lists below must be read with this newer evidence. This does not declare every platform or external deployment verified.

<!-- END ORCHESTRIX P LOCAL READINESS -->


<!-- BEGIN ORCHESTRIX LOCAL ACCEPTANCE 20261203 -->

## Local acceptance update - 3 December 2026

Default/custom portable PostgreSQL checks, Linux ARM64 application-container checks, and real mounted-secret connection/rotation checks now have scoped acceptance evidence. See [local portable acceptance](docs/verification/local-portable-acceptance.md) for results, preserved failures and remaining gates. This updates earlier pending statements only for those verified scopes; full Milestone P acceptance remains incomplete.

<!-- END ORCHESTRIX LOCAL ACCEPTANCE 20261203 -->


**Provider-independent execution, policy and evidence for engineering workflows.**

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![PostgreSQL 17 reference database](https://img.shields.io/badge/PostgreSQL-17%20reference-4169E1)
[![Apache 2.0 licence](https://img.shields.io/badge/licence-Apache%202.0-2D6A4F)](LICENSE)

Orchestrix is a provider-agnostic AI engineering orchestration platform for
coordinating models, agents, context and resources under security, financial
constraints and deterministic quality gates. The current .NET 10 foundation
implements execution, policy and persistence contracts; the complete workflow
remains [planned](docs/project-context.md#milestones-and-next-actions).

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

Start with the offline configuration check. Use Git, Python 3.9+ and a stable
.NET SDK 10.0.300 or later in the 10.0 line. Read access to the private
repository is required.

```bash
git clone https://github.com/mmeshref/orchestrix.git orchestrix
cd orchestrix
```

```bash
python3 -I -B scripts/check-portable.py check
```

The runner builds an SDK project with disposable outputs; package restore and
auditing may use configured NuGet feeds. No SDK source conversion is needed.
Expect `Configuration valid` with zero enabled providers. The check validates
settings and registers eligible adapters without acquiring credentials,
connecting to PostgreSQL or invoking a provider. On Windows use `python`
for the same command. ARM64 macOS is the verified reference.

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
| Deployment | Native ARM64 macOS verified offline; Linux ARM64/x64 containers verified in their recorded scope. Native Linux, Windows and macOS x64 hosted acceptance remains open. |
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
