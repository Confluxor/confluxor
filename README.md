# Engineering Orchestrator

Engineering Orchestrator is a .NET project for coordinating engineering work across inference providers. It aims to use subscription-backed remote inference first, consider inexpensive commercial APIs where authorised, and make routing decisions from measured capability, cost and quality. Local inference and AWS integrations are optional parts of the target design.

## Contents

- [Why this project exists](#why-this-project-exists)
- [Current implementation](#current-implementation)
- [Quick start](#quick-start)
- [Installation and requirements](#installation-and-requirements)
- [Target architecture](#target-architecture)
- [PostgreSQL and credentials](#postgresql-and-credentials)
- [Provider configuration and runtime behaviour](#provider-configuration-and-runtime-behaviour)
- [Testing and operational commands](#testing-and-operational-commands)
- [Troubleshooting](#troubleshooting)
- [Repository and documentation](#repository-and-documentation)
- [Development and contribution](#development-and-contribution)
- [Roadmap](#roadmap)
- [Security model](#security-model)
- [Known limitations](#known-limitations)
- [Licensing](#licensing)

## Why this project exists

Engineering workflows can span subscriptions, API accounts and agent runtimes with different quotas, costs, tool capabilities and security controls. The goal is to make those differences explicit before dispatch and retain enough evidence to explain and verify outcomes afterward.

The intended users are developers integrating inference into engineering workflows, operators responsible for credentials and budgets, and contributors building provider adapters, scheduling or verification. The project prioritises portable provider contracts, explicit permissions, durable execution evidence and local repository context. Reviewed outcomes may inform later routing and shared knowledge.

## Current implementation

**Milestone A is accepted within test scope.** The recorded checkpoint built nine .NET projects and passed 392 offline tests, 48 live operational security assertions and 11 live persistence integration groups. No required checks failed or were skipped. PostgreSQL migrations 1 and 2 are applied to the reference test database. Production remains unmigrated. Native macOS Keychain retrieval passed in an interactive service-owner session. [Final acceptance evidence](docs/verification/milestone-a-final.md)

| Capability | Current state |
| --- | --- |
| Provider contracts, registry, execution policy and budget preflight | Implemented and offline verified. The coordinator evaluates one explicitly selected provider and can dispatch once when eligible. |
| PostgreSQL persistence | Test-live verified. Typed records cover projects, tasks, execution attempts, lifecycle and completion evidence, observed consumption and quota. Opt-in coordinator persistence requires a stable invocation UUID and acknowledged dispatch intent. |
| Codex provider | App-server health, model and quota discovery and earlier direct adapter agent execution have live evidence. Current coordinated Codex smoke execution is denied before acquisition because its policy requires preventive controls the adapter cannot confirm. |
| Worker | A .NET hosted service logs a heartbeat about once a second. There is no task ingestion, provider wiring or database wiring in the worker. |
| Scheduling, routing, context and interfaces | Durable scheduling, atomic monetary reservations, evidence-driven routing, context retrieval, management API and dashboard are planned. |

## Quick start

### Offline developer path

On native Apple Silicon macOS, use the authorised clone URL supplied by the maintainer. Replace the placeholder before running the first command.

```bash
git clone '<repository-url>' EngineeringOrchestrator
cd EngineeringOrchestrator
bash scripts/bootstrap.sh --offline
```

If bootstrap installed tools that the current shell cannot find, apply the [PATH instructions](docs/installation.md#path-setup) and continue in the checkout.

```bash
bash scripts/doctor.sh --offline
bash scripts/verify-milestone-offline.sh
dotnet run --project tools/CodexSmokeTest --no-build --
```

The offline verifier builds the solution with NuGet auditing enabled, runs both .NET harnesses and the Python script suite, checks both migration hashes and validates Git whitespace. Expect exit code 0 and, at the accepted checkpoint, 231 application, 87 persistence and 74 script tests passed. The final command prints the smoke CLI usage without starting Codex. Restore and audit can contact configured NuGet feeds. The tests use synthetic inputs and need no provider login, database, cloud account or inference.

### Full database integration path

Follow the [dedicated PostgreSQL setup](docs/installation.md#database-integration) for a fresh cluster or the instructions for an already managed environment. After passing offline verification and confirming migration 1 is applied to test, the operator may explicitly authorise the live run.

```bash
bash scripts/postgresql/verify-milestone.sh --environment test --authorize CONFIRM_TEST_MIGRATION_AND_FIXTURES --credential-backend native
```

This command can apply pending migration 2 and create and clean up test fixtures. It retrieves existing credentials and includes observational production checks. Expect 48 operational security assertions and 11 persistence groups on success. [Live acceptance runbook](scripts/postgresql/README.md#milestone-a-live-acceptance)

## Installation and requirements

| Scope | Dependencies |
| --- | --- |
| Offline development | Git, Bash, stable .NET 10 SDK and Python 3.9 or later for the full suite. The verification scripts also use standard shell utilities. |
| Automated installation | Native Apple Silicon macOS. Homebrew supplies missing packages when needed. Building or installing host tools can require Apple Command Line Tools. |
| PostgreSQL integration | A dedicated Homebrew PostgreSQL 17 cluster, matching tools and libpq, an interactive service-owner session and macOS Keychain. The Swift credential helper requires Apple's Swift compiler when built. |
| Codex | Codex CLI and ChatGPT subscription authentication for the live discovery and delegated agent paths. |
| Optional | AWS CLI for future provider work. The offline workflow also treats PostgreSQL and Codex as optional. |

`global.json` sets the SDK floor at `10.0.100` and allows later stable .NET 10.0 feature bands. The persistence library pins Npgsql `10.0.4`. The reference host was an Apple Silicon Mac mini with 24 GB of memory, .NET SDK `10.0.404`, PostgreSQL `17.12` and Codex CLI `0.173.0`. These host observations establish neither a hardware minimum nor a Codex compatibility range. See [installation and PATH setup](docs/installation.md) for diagnostics, platform scope and full integration sequencing.

## Target architecture

```mermaid
flowchart LR
    CLI["I · Codex smoke CLI"]
    UI["P · Dashboard and management API"]
    SUB["P · General task submission"]
    SCHED["P · Durable scheduler"]
    ROUTE["P · Evidence-driven routing"]
    CTX["P · Context orchestration"]
    COORD["I · Execution coordinator"]
    POLICY["I · Execution policy"]
    BUDGET["I · Budget preflight"]
    RESERVE["P · Atomic budget reservations"]
    REG["I · Provider registry"]
    CX["L · Codex adapter"]
    NATIVE["P · Native provider adapters"]
    SQL["L · PostgreSQL persistence on test"]
    OBS["I · Typed lifecycle and quota evidence"]
    SERVICES["X · Remote inference services"]
    CONTEXT["X · Optional context services and MCP"]
    UI --> SUB --> SCHED --> ROUTE --> CTX --> COORD
    CLI -->|"Smoke request via library"| COORD
    SCHED -.->|"Future scheduler state"| SQL
    ROUTE -.->|"Reviewed outcomes"| OBS
    CTX -.-> CONTEXT
    COORD --> POLICY
    COORD --> BUDGET
    BUDGET -.-> RESERVE
    COORD --> REG
    REG --> CX --> SERVICES
    REG -.-> NATIVE -.-> SERVICES
    COORD --> OBS --> SQL
    COORD -->|"Opt-in execution persistence"| SQL
```

See the [complete architecture diagrams](docs/architecture/diagrams.md) for detailed execution, persistence, deployment and security views.

The target connects submission and durable scheduling to a provider-independent coordinator. Routing will select eligible providers using reviewed evidence, capabilities, quota and cost. Context orchestration will prioritise local repository material and reviewed history. Optional external context and MCP integrations require separate approval.

| Diagram | Scope |
| --- | --- |
| [Overall architecture](docs/architecture/diagrams.md#overall-system) | Interfaces, submission, scheduling, routing, context, policies, providers, storage and observability |
| [Execution lifecycle](docs/architecture/diagrams.md#execution-lifecycle) | Gates, dispatch, verification, accounting and persistence |
| [PostgreSQL persistence](docs/architecture/diagrams.md#postgresql-persistence) | Actual schemas, runtime repository, migrator and foreign keys |
| [Reference deployment](docs/architecture/diagrams.md#reference-deployment) | macOS, the worker, PostgreSQL, Keychain and inference services |
| [Security and trust boundaries](docs/architecture/diagrams.md#security-and-trust-boundaries) | Credentials, environment isolation, disclosure and spending |

The stack is C# and .NET 10, PostgreSQL 17 and Npgsql for persistence, Bash and Python for operator tooling, and Swift and macOS Keychain for local credential support. Codex uses JSON-RPC over stdio for app-server discovery and a separate CLI subprocess with JSONL output for agent execution. [Architecture overview and ADR index](docs/architecture/overview.md)

## PostgreSQL and credentials

The dedicated local deployment separates test and production at the database, login and owner levels. Runtime logins have scoped application grants. Migrators use dedicated logins and assume their environment's non-login owner within migration transactions. Authentication uses peer for the service-owner socket administrator, SCRAM for scoped logins and default deny for other access. The [security runbook](scripts/postgresql/README.md) covers recovery, roles, database isolation, credential provisioning and verification.

The adapter requires an explicit connection purpose and TLS mode. It uses pool defaults of 10 for production runtime, 5 for test runtime and 1 for each migrator. The connection and command timeouts default to 5 and 30 seconds. Credentials are supplied outside connection strings. The operator scripts support Swift Keychain access and explicit native retrieval of existing items. The migrator accepts an externally supplied credential through redirected stdin. [Configuration reference](docs/configuration.md#postgresql)

## Provider configuration and runtime behaviour

The [provider JSON](config/providers.json) is a scaffold with all providers disabled, unset models and zero paid caps. The worker does not load it. Trusted callers configure actual registry enablement, execution grants, budget rules, options and timeouts through the [configuration contracts](docs/configuration.md).

- `AgentExecution` covers managed agents and delegated runtimes. The Codex adapter is a delegated agent runtime with read-only or workspace-write sandbox options and retrospective tool telemetry. The current coordinator fails closed on required controls the adapter cannot establish.
- `PureInference` represents native model calls without task tools. Codex agent execution cannot satisfy this mode. Native inference providers are planned.
- Subscription inference requires an explicit grant. Additional usage credits, Fast, Priority and monetary fallback require independent authorisation in policy. The coordinator blocks monetary dispatch, quota-reset redemption is disabled, and hard prevention of additional usage-credit consumption by Codex remains unverified.

See the [Codex operator and adapter reference](docs/providers/codex.md) for authentication, discovery and compatibility limits.

## Testing and operational commands

| Command | Purpose and side effects |
| --- | --- |
| `bash scripts/bootstrap.sh --offline --check` | Test local dependency availability without package installation. |
| `bash scripts/doctor.sh --offline` | Check caller PATH, SDK and checkout without PostgreSQL or Codex login probes. |
| `bash scripts/verify.sh` | Build and run the two offline .NET harnesses with audited restore. |
| `bash scripts/verify-milestone-offline.sh` | Run full offline verification, including Python fixtures, migration checksums and Git whitespace. |
| `dotnet run --project src/Orchestrator.Worker --no-build --no-launch-profile` | Start the heartbeat scaffold after building. Stop with Ctrl+C. [Startup troubleshooting](docs/troubleshooting.md#worker-startup) |
| `dotnet run --project tools/CodexSmokeTest --no-build --` | Print available subcommands. `health` and `discover` require a live Codex session. |
| `bash scripts/doctor.sh` | Check the full baseline, including Codex login status and a PostgreSQL readiness probe. |
| [DatabaseMigrator](docs/implementation/08.3.2-migration-infrastructure.md#cli-authorisation-and-credential-input) | `status`, `plan`, `validate` and explicitly authorised `apply`, using a selected environment and private stdin. |
| [PostgreSQL operator commands](scripts/postgresql/README.md) | Inspect, prepare recovery, configure security, provision credentials and verify. Follow the runbook order and authorisation requirements. |

Keep discovery output private. `CodexProbe` is a developer diagnostic that emits raw protocol data, which can include account information. The [documentation index](docs/README.md) links evidence and operational references.

## Troubleshooting

| Symptom | First check |
| --- | --- |
| Missing tools or SDK mismatch | Check PATH in the shell where you run the commands and check `dotnet --version` from the checkout. [Installation](docs/installation.md#path-setup) |
| Restore or audit failure | Check access to configured NuGet feeds and review audit findings. [Troubleshooting](docs/troubleshooting.md) |
| PostgreSQL or Keychain fails verification | Check the environment, operator session and selected backend. Preserve the sanitised result and reconcile partial state before retrying. [PostgreSQL runbook](scripts/postgresql/README.md#partial-failure-and-rollback) |
| Coordinated Codex smoke execution is denied | The current strict profile fails before provider acquisition. [Policy compatibility](docs/providers/codex.md#coordinated-smoke-execution) |

## Repository and documentation

| Path | Purpose |
| --- | --- |
| [src/Orchestrator.Core](src/Orchestrator.Core/) | Provider-neutral contracts, policy, budgeting and coordination |
| [src/Orchestrator.Persistence.PostgreSql](src/Orchestrator.Persistence.PostgreSql/) | Npgsql persistence, connection purposes and migrations |
| [src/Orchestrator.Providers.Codex](src/Orchestrator.Providers.Codex/) | Codex discovery and delegated execution |
| [src/Orchestrator.Worker](src/Orchestrator.Worker/) | Heartbeat host |
| [tools](tools/) | Smoke CLI, protocol probe and migration CLI |
| [tests](tests/), [scripts](scripts/), [config](config/) | Test projects, operational scripts and config scaffold |
| [docs](docs/README.md) | Architecture, ADRs, milestones, verification and troubleshooting |

## Development and contribution

Read [AGENTS.md](AGENTS.md), [CONTRIBUTING.md](CONTRIBUTING.md), and the relevant architecture and ADRs. Keep provider-specific behaviour behind Core contracts. Use synthetic fixtures, run focused checks and the full offline suite, and record any separately authorised live evidence in the verification documents.

## Roadmap

| Milestone | Deliverable | Status |
| --- | --- | --- |
| A | PostgreSQL persistence | Accepted within test scope |
| B | Atomic budget accounting and durable scheduling | Planned, next |
| C | Inference providers | Planned |
| D | Context intelligence and AWS Context/MCP | Planned |
| E | Managed agent tools and Codex containment | Planned |
| F | Intelligent routing and multi-agent execution | Planned |
| G | Dashboard, API and unattended operation | Planned |
| H | Hardening, benchmarking and release | Planned |

See the [roadmap](ROADMAP.md) for deliverables and the distinction between historical foundation work and milestone acceptance.

## Security model

Task access is denied by default. Trusted callers grant execution and spending authority separately, and coordinator policy checks confirmed preventive capabilities before acquisition. Approval to send specified input to the inference recipient is separate from task network access and onward disclosure. Keep raw account data, credentials, prompts, traces and diagnostics out of Git and external context services. [Security architecture](docs/architecture/diagrams.md#security-and-trust-boundaries) · [Security reporting](SECURITY.md#reporting-a-vulnerability)

## Known limitations

- Production rollout and migrations remain pending operator authorisation. The accepted test checkpoint provides test-scope evidence only.
- Clean-install database provisioning and unattended Keychain access lack live verification. Same-user process isolation remains outstanding.
- Provider inference and database storage do not share a transaction. Ambiguous commit recovery has offline evidence only.
- Codex containment and hard usage-credit protection remain unverified. Subscription quota checks are non-atomic. Atomic reservations, scheduling, routing, context retrieval and unattended operation remain planned.

## Licensing

The repository is private. Open-source release is intended and requires explicit operator approval. The repository currently has no project licence.
