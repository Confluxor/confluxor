# Engineering Orchestrator

A portable engineering orchestration project for remote inference. The design prioritises subscription-backed providers, explicitly authorised commercial APIs, and routing informed by measured outcomes. Local inference is optional.

The current solution includes provider contracts for pure inference and agent execution, a provider-independent [execution coordinator](docs/implementation/07.5-execution-coordinator.md), a Codex agent adapter, a historical discovery probe, a [coordinated Codex smoke-test CLI](docs/implementation/07.6-codex-coordinator.md), offline tests, and a Worker scaffold. Codex discovery and agent execution have historical live verification. Phase 8.1 adds optional [provider-independent persistence contracts](docs/implementation/08.1-persistence-contracts.md). Phase 8.3.1 adds [PostgreSQL connection infrastructure](docs/implementation/08.3.1-npgsql-infrastructure.md) with Npgsql 10.0.4. Phase 8.3.2 adds an explicit [PostgreSQL migration CLI](docs/implementation/08.3.2-migration-infrastructure.md). The first embedded migration defines three application schemas and their access rules. The operator applied it to the test database and reported 175 live migration assertions. Production remains unmigrated. Milestone A implements migration 2, PostgreSQL repositories and opt-in coordinator persistence. The operator reported all 48 operational security checks passed and migration 2 applied to test only. The live persistence run passed six check groups, failed the repository round trip and skipped four groups. Live persistence acceptance remains pending. [Milestone A verification](docs/verification/milestone-a.md) Native inference adapters and durable scheduling are planned. [Milestone A implementation](docs/implementation/08-milestone-a.md) · [Historical live evidence](docs/verification/phase-08.3-live.md) The coordinated `execute` command currently stops at static policy because the registered Codex adapter lacks confirmed preventive controls required by the smoke request. [Initial schemas](docs/implementation/08.3.3-initial-schemas.md)

## Start here

From the root of an existing checkout with the .NET 10 SDK installed:

```bash
bash scripts/verify-milestone-offline.sh
```

The milestone script builds the solution, runs both .NET offline harnesses and the Python PostgreSQL script fixtures, and checks both immutable migrations and Git whitespace. Restore and vulnerability auditing may contact configured NuGet feeds. Offline verification uses fake providers, processes and credentials. The operator live command requires separate test authorisation. [Verification](docs/verification/milestone-a.md) · [Operator live command](scripts/postgresql/README.md#milestone-a-live-acceptance)

- [Getting started](docs/getting-started.md), [installation](docs/installation.md), [configuration](docs/configuration.md), and [troubleshooting](docs/troubleshooting.md)
- [Architecture and decisions](docs/architecture/overview.md) and [Codex provider](docs/providers/codex.md)
- [Local PostgreSQL security and recovery](scripts/postgresql/README.md) · [Provisioning and operational verification](scripts/postgresql/README.md#security-verification-modes)
- [Implementation history and roadmap](ROADMAP.md) and [changelog](CHANGELOG.md)
- [Contributing](CONTRIBUTING.md) and [security](SECURITY.md)

<!-- milestone-a-final-acceptance -->

## Current implementation checkpoint

Milestone A has passed offline and live test-environment
acceptance: 392 offline tests, 48 live security assertions
and 11 live persistence verification groups.

[Final verification evidence](docs/verification/milestone-a-final.md).
