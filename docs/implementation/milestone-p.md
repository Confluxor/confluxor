# Milestone P · Platform and provider independence

> Navigation note: historical source references below are linked to verified Git objects at the legacy paths. This does not update the original evidence or rerun its checks. Unless the exact audit revision is identified, these historical links provide navigation, not proof of the revision tested.

Current status and the complete planned end state are maintained in
[project context](../project-context.md). P/P.2 are accepted within the [recorded P scope](../verification/milestone-p-closure.md):
six native portable targets and the documented local secured deployments. Optional
external deployments and later milestone capabilities keep their separate gates.

The offline implementation adds a typed startup probe, native tool-free
test mechanism and explicit legacy database identity boundary. The
existing macOS reference entry points remain available. [ADR 0018](../adr/0018-portable-composition-and-database-lineage.md) ·
[Verification](../verification/milestone-p.md)

## Retrospective audit

| Boundary and inspected sources | Classification and disposition |
| --- | --- |
| `src/Orchestrix.Core/Orchestrix.Core.csproj`, `ProviderRegistry.cs`, `ProviderContracts.cs`, `ExecutionCoordinator.cs`, `BudgetPolicyEngine.cs`, `SubscriptionBudget.cs`, `DurableExecution.cs` | Core project references are neutral. Subscription evidence and local capacity are legitimate funding-specific branches. Provider IDs are generic opaque keys in the registry and persistence. The coordinator had required agent workspace, reasoning and sandbox fields for native requests. Tool-free requests can now omit them. Early mode denials carry unknown, unsupported or unverified capability detail. |
| `src/Orchestrix.Core/ExecutionPolicy.cs`, `ExecutionPolicyProfiles.cs` | The exact-path policy uses conservative lexical identifiers with slash paths and drive-root forms. A lexical check cannot authorise local filesystem access. Adapter enforcement must resolve paths under host semantics. The protected compatibility contract covers the existing lexical forms. |
| `src/Orchestrix.Providers.Codex/CodexProvider.cs`, `CodexProcess.cs`, `CodexExecutionAdapter.cs`, `CodexJsonRpcClient.cs`, `CodexModels.cs`, `CodexQuota.cs` | Subscription login, ChatGPT endpoint, reasoning and model protocol, tool semantics, subprocess lifecycle, user config and CLI assumptions belong to the Codex adapter. Keep the safeguards and the configured executable. The subprocess environment excludes Orchestrix secret references. Strict coordinated execution still denies dispatch. |
| `tools/CodexProbe/Program.cs`, `tools/CodexSmokeTest/Program.cs`, `src/Orchestrix.Worker/Program.cs`, `appsettings.json`, `config/providers.json` | The probe and smoke CLI are Codex-specific operator tools. The worker composes only hosting and a heartbeat. The provider JSON was inactive. It is now an explicit reference configuration for the separate portable probe. |
| `src/Orchestrix.Persistence.PostgreSql/PostgreSqlConnectionOptions.cs`, `PostgreSqlConnectionSource.cs`, `PostgreSqlOrchestrationPersistence.cs`, `Migrations/PostgreSqlMigrationSession.cs`, `Migrations/MigrationHistorySql.cs`, `tools/DatabaseMigrator/MigratorCli.cs` | Protocol, SCRAM, pooling, privilege checks and migration locking belong to the adapter. Legacy database and login checks were duplicated. They now share the deployment map. The fixed migration lineage, history marker and local operator CLI are legitimate compatibility boundaries. |
| `scripts/postgresql/setup.py`, `scripts/postgresql/Keychain.swift`, adjacent operator wrappers and `scripts/postgresql/README.md` | Fixed PostgreSQL 17 reference identities, loopback HBA, `/tmp` socket, Keychain service names, `/usr/bin/security`, native Swift tooling, protected Unix modes, recovery folder and locks are deliberate reference operator dependencies. They remain separate from the portable connection path. |
| `scripts/bootstrap.sh`, `scripts/doctor.sh`, `bootstrap-orchestrix.sh`, `docs/installation.md`, `docs/deployment/default-profile.md` | Homebrew and Apple Silicon are native setup preferences. The root bootstrap is historical. The portable check uses an installed SDK and Python without Homebrew, a shell, provider or database service. |
| `tests/Orchestrix.Providers.Codex.Tests/`, `tests/Orchestrix.Persistence.Tests/`, `scripts/postgresql/test_offline.py`, `tests/independent/governance/`, `Orchestrix.slnx`, `Directory.Build.targets`, `global.json` | Generic policy and coordination tests share the historical Codex fixture harness. Both .NET harnesses, PostgreSQL fixtures and governance mechanisms remain protected. New portable checks use separate source and runtime registration. |
| `.github/workflows/`, `governance/`, `docs/governance.md`, `docs/architecture/` | The candidate regression and trusted Git-tree inspection have separate permissions and entry points. Proposed platform expansion retains those boundaries. Remote enforcement remains deferred. |
| `ROADMAP.md`, `docs/adr/0015-hardware-and-platform-independence.md`, `docs/adr/0016-opinionated-defaults-and-architectural-independence.md` | AWS Bedrock, Ergo, AWS Context, MCP, inference runtimes, acceleration, managed tools, ranked routing and unattended service operation remain optional roadmap work. |

## Additive verification

The [independent entry point](https://github.com/Confluxor/confluxor/blob/4f9f397f2df4e81d0187c3a8525ae1b5adf74e0b/tools/OrchestrixHost/verification/MilestonePChecks.cs)
uses the existing .NET 10 SDK and project references and adds no test
packages. It reports named cases and exits nonzero if any assertion fails.
It runs by itself with `python3 -I -B scripts/check-portable.py tests`.
The portable runners build with an explicit SDK project and temporary
artifacts. Put new independent P.2 entry points under `tools/OrchestrixHost/tests/`
and declare any new compile inputs and project references in the SDK
project. The candidate CI job calls the same Milestone P entry point. An eventual dedicated `dotnet test` project can
be reviewed with its dependencies, solution registration and CI changes
as a separate exact approval. [Governance](../governance.md)

## Original Milestone P checkpoint

Cross-platform runs and the container build remain unverified. The new
native Keychain reader and remote PostgreSQL require separate live
acceptance. Selecting renamed or custom database identities remains
unavailable until a lineage is authorised and verified. Managed agents,
production native inference adapters and Milestone B remain planned.

## P.2 portability completion

The existing legacy API, PostgreSQL identities, SQL resources and test
entry points retain their original behaviour. Fresh deployments explicitly
select `portableV1` to activate either the Orchestrix identity map or a
custom pair of isolated environments. A new operator CLI loads typed
configuration, obtains one purpose-bound credential, and selects the
corresponding embedded catalogue. The same runner retains the
transaction, locking, rollback and commit-reconciliation semantics.

The portable lineage validates expected role attributes, membership,
database and schema ownership, default privileges and existing history.
Its bootstrap and applied SQL use dedicated identity markers and pinned
resources. The portable schema stages are checked before adoption and
after application within the write transaction. Runtime opens verify the
current catalog boundary with the restricted login. The migration role
verifies actual history with the explicit owner role.

Mounted credentials add optional macOS and Linux checks in host
infrastructure. The container definition packages the probe and database
CLI as independent commands. Neither host feature changes the Core
dependency graph or the subscription-first native defaults.

The additional .NET suite is discoverable locally. The additional Python
schema-contract suite is discoverable through the existing independent
candidate job. Protected CI and Git integrity changes are proposed
separately. [P.2 verification](../verification/milestone-p2.md) ·
[Migration decision](../adr/0019-fresh-portable-postgresql-lineage.md) ·
[Authorised live procedures](../deployment/portable-postgresql.md)

## Recovery and remaining acceptance

The operator approved source restoration and the exact runner correction; both
are applied. The three exact recovered source files and the evidence-reconstructed
P.2 suite match the recorded hashes. The final portable integrity and candidate CI
patches are also approved and present. The retained manifests and review packages
are immutable historical evidence, not new approval requests.
[Recovery provenance](../project-context.md#recovery-and-governance-evidence)

Stored post-application logs report offline regression, governance, portable,
schema and runner-safety cases passing. The independent final historical P.2
suite hash remains unavailable. Final trusted-base integrity consolidation,
portable PostgreSQL live acceptance, container runtime, new .NET Keychain-reader
verification and the OS/architecture matrix remain open. No production migration,
paid dispatch, verified containment or full P acceptance follows from recovery.

## Publication acceptance update, 3 December 2026

Retained local receipts establish the database and ARM64/x64 container scopes.
Both interactive test-purpose .NET Keychain reads passed unchanged. All exact
protected approvals reconcile while preserving historical raw audit exit 1.
The published candidate passed six native hosted targets, full regression and
independent checks: 656 passed, zero failed, 12 documented platform-specific skips.
No completed local database setup or suite was repeated. The closure publication
receives its own checks before B branches from its verified tip.
[Criterion-to-evidence closure](../verification/milestone-p-closure.md).
