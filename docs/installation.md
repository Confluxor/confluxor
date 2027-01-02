# Developer installation

For the standalone CLI, native installers, portable bundles and runtime service
setup, see the [private distribution guide](deployment/distribution.md). This
page covers installation from a source checkout.

To install the native packages on an Apple Silicon Mac, follow the [macOS guide](deployment/macos-setup.md).

To install from the .tar.gz or .deb packages instead of building from source, see [Linux packages](deployment/linux-packages.md).

On macOS, keep the published runtime configuration beside the app binaries when installing or replacing the Worker, engineer CLI or standalone migrator. Launchd uses the same Worker artifact as manual startup. The portable file-based tools select the outbound .NET 10 TLS backend during startup. [Transport prerequisites](adr/0044-macos-client-transport-initialization.md)

The personal product target is distinct from developer tool installation. The personal runtime uses an ordinary OS account and protected local sessions. OS authorization for a system package or tool installation is a separate exact operation. V09 local installed acceptance is closed at its accepted candidate. The retained V09.1 provider, V09.2 hosted engineering and V09.3 remediation scopes are accepted at their historical revisions. Final actual provider, hosted and integrated acceptance remains under V12.1; see [current status](current-status.md). [ADR 0049](adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md)

## Prerequisites

The automated bootstrap currently runs on native Apple Silicon macOS. A reference installation used a 24 GB Apple Silicon Mac mini. There is no established product hardware minimum. The full offline verification and scoped live acceptance evidence apply to the reference environment. [Verification](verification/milestone-a-final.md)

## Installation targets

| Option | Availability |
| --- | --- |
| Native macOS | Current native ARM64 bootstrap with offline and full profiles. The script rejects x64. Manual x64 setup and native hosted portable verification are available; the ARM64 bootstrap is unchanged. |
| Native Linux | Manual .NET installation and portable startup commands. ARM64 and x64 hosted portable suites and configuration checks passed. For step-by-step commands on Ubuntu 24.04 x64, see [Linux source setup](deployment/linux-source-setup.md). |
| Native Windows | Manual .NET installation and portable startup commands. ARM64 and x64 hosted portable suites and configuration checks passed. |
| Docker Compose | One-shot configuration probe with ARM64/x64 Linux container evidence; x64 ran under emulation. |
| Kubernetes | Target deployment. Manifests, setup and acceptance are planned. |
| Manual .NET deployment | Configuration probe verified on six native targets; heartbeat startup retains reference scope. See the [portable hosting guide](deployment/portable-hosting.md) for other targets. |

Homebrew is used by the macOS bootstrap for missing tools. Codex and Keychain are dependencies of the corresponding live workflows. Both are optional for the offline profile. [Platform support and evidence](architecture/platform-portability.md#target-support-and-evidence)

### Reference tool requirements

| Profile | Requirements |
| --- | --- |
| Offline development | Bash and Git to clone and run scripts, a stable .NET 10.0 SDK selected by [global.json](../global.json), Python 3.9+ for the full offline suite, and standard tools such as `awk`, `mktemp` and `tee`. |
| Full local integration | PostgreSQL 17 server and tools, matching libpq, an interactive macOS service-owner session and Keychain. Apple's Swift compiler is required to build the provisioning helper. |
| Codex | Codex CLI and local ChatGPT subscription login for live operations. |
| Optional | AWS CLI is informational in the full doctor. No AWS CLI or local inference packages are installed by bootstrap. |

`10.0.100` is the existing solution SDK floor. The file-based configuration probe and independent suite require `10.0.300` or later in the stable 10.0 line. The tests and scripts use PostgreSQL major 17. The runbook declares Python 3.9+ and bootstrap checks that constraint. The recorded .NET SDK `10.0.404`, PostgreSQL `17.12` and Codex CLI `0.173.0` are observed versions. Npgsql `10.0.4` is restored as a project package. [Reference versions](implementation/01-environment.md) · [Persistence package declaration](../src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj)

## Install or check dependencies

Clone using the [quick start](../README.md#start-here). Run one profile from the checkout.

```bash
bash scripts/bootstrap.sh --offline
```

```bash
bash scripts/bootstrap.sh
```

The offline profile needs Git, Python and .NET. The full profile adds PostgreSQL 17 tools and Codex CLI. Add `--check` to either command to check executables without installing. Install modes reuse compatible tools, use Homebrew for missing packages and may require network access or interaction. If Git or Apple's Command Line Tools are missing, run `xcode-select --install`, complete the macOS dialog and retry. Installing the PostgreSQL formula can initialise Homebrew's default cluster. Service startup and sensitive setup are explicit operator steps.

The bootstrap locates its checkout from the script path and makes PATH changes within its own process. It never starts the database or runs inference, and does not edit shell startup files. The root-level [historical bootstrap](../bootstrap-confluxor.sh) belongs to the initial scaffolding phase and changes shell and database state. Use `scripts/bootstrap.sh` for an existing checkout.

## PATH setup

Keep already compatible tool installations on your PATH. If you use the default Apple Silicon Homebrew installation and `brew` is unavailable in the current shell:

```bash
eval "$(/opt/homebrew/bin/brew shellenv)"
```

If your Homebrew `.NET` or PostgreSQL versioned formula is installed but its tools are not selected, add the relevant directory. Keep the versioned PostgreSQL executable directory together for the setup scripts.

```bash
# PostgreSQL integration, when using the Homebrew formula
export PATH="$(brew --prefix)/opt/postgresql@17/bin:$PATH"

# .NET, when using the Homebrew dotnet@10 formula
export PATH="$(brew --prefix)/opt/dotnet@10/bin:$PATH"
export DOTNET_ROOT="$(brew --prefix)/opt/dotnet@10/libexec"
```

Open a new shell after changing login configuration, apply the PATH settings there if needed, and run `bash scripts/doctor.sh --offline` from the checkout. Run `bash scripts/verify-milestone-offline.sh` to build and verify the solution. The default tests use synthetic fixtures. Package restore and auditing may contact configured NuGet feeds. Equivalent tools on other platforms are candidates for Milestone P validation. The [original default profile](deployment/default-profile.md) records the reference choices. [Platform portability](architecture/platform-portability.md) records alternative deployment targets and evidence. Automated installation and full live verification are scoped to the reference platform.

## Native startup

Use the [Microsoft .NET installation guide](https://learn.microsoft.com/en-us/dotnet/core/install/)
to select an SDK for the OS and architecture. From the checkout, validate
the effective settings without provider or database acquisition.

```bash
python3 -I -B scripts/check-portable.py check
```

Use `python` on Windows. For the native macOS reference settings, append
`config/providers.json` to the command. The probe exits after configuration
validation. To start the reference heartbeat worker, use the existing
native workflow from the checkout.

```bash
dotnet restore src/Confluxor.Worker
DOTNET_hostBuilder__reloadConfigOnChange=false \
  dotnet run --project src/Confluxor.Worker --no-restore --no-launch-profile
```

Expect `Application started` and `Worker running at`. Stop with Ctrl+C.
See [lifecycle and container guidance](deployment/portable-hosting.md).

## Database integration

For a fresh portable PostgreSQL 17 deployment, follow the
[portable provisioning and test procedure](deployment/portable-postgresql.md).
The legacy reference procedure below covers existing macOS installations
and fresh installations that intentionally use the legacy identities.

First pass offline verification from the checkout. The live harness uses the restored .NET projects. Use a maintenance window and the existing service-owner account, without `sudo`. Review the [cluster prerequisites and recovery instructions](../scripts/postgresql/README.md#before-running). The runbook expects a dedicated PostgreSQL 17 service on IPv4 and IPv6 loopback at port 5432, the `/tmp` Unix socket, English server messages, TLS disabled for this local deployment, and SCRAM password encryption.

If the dedicated Homebrew service is not already running and startup is authorised:

```bash
brew services start postgresql@17
```

The full `bash scripts/doctor.sh` checks Codex login and issues a PostgreSQL readiness probe. A Codex login is optional for database integration. Use the database-specific runbook checks when testing PostgreSQL alone.

### Fresh dedicated cluster

Run each command separately and confirm its outcome before the next. Obtain operator authorisation for service, authentication, role, database and credential changes.

| Order | Command | Purpose |
| --- | --- | --- |
| 1 | `bash scripts/postgresql/inspect.sh` | Inspect the pristine baseline and confirm expected cluster state. |
| 2 | `bash scripts/postgresql/prepare-recovery.sh` | Back up the original authentication rules and create protected rollback material. |
| 3 | `python3 -I "$HOME/.engineering-orchestrator/postgresql-recovery/rollback.py" --check` | Validate the recovery material. |
| 4 | `bash scripts/postgresql/harden-authentication.sh --apply CONFIRM_AUTHENTICATION_CHANGE` | Harden authentication before adding the login roles. |
| 5 | `bash scripts/postgresql/configure-roles.sh` | Configure dedicated owner, migrator and runtime roles. |
| 6 | `bash scripts/postgresql/configure-databases.sh` | Create and isolate the dedicated production and test databases. For supported pristine database adoption, see the runbook. |
| 7 | `bash scripts/postgresql/provision-credentials.sh` | Provision distinct local credentials and verify logins. |
| 8 | `bash scripts/postgresql/verify-security.sh --mode provisioning` | Verify the configured empty databases. Expect 46 passing assertions. |

Migration 1 must already be applied to test before the live milestone harness can run. The current migrator applies its entire pending embedded catalog, so a fresh test database receives all pending embedded migrations in the next step. In an interactive service-owner session, after authorising **test** migration, use the existing native Keychain lookup directly into the migrator's private stdin. The literals identify the repository's test migration credential purpose. Keep the lookup inside the pipe and the shell free of command tracing. The migrator rejects an absent or malformed credential.

```bash
(
  set -o pipefail
  /usr/bin/security find-generic-password -a orchestrator_test_migrator \
    -s engineering-orchestrator.postgresql.test-migrator -w |
    dotnet run --project tools/DatabaseMigrator --no-build -- apply --environment test --allow-migration
)
```

Check that the command exits 0 and reports the test migrations committed. For partial or uncertain outcomes, reconcile the migration history and checksums with the migration runbook before proceeding. [DatabaseMigrator CLI](implementation/08.3.2-migration-infrastructure.md#cli-authorisation-and-credential-input)

### Existing secured or migrated environment

Keep the original recovery materials and existing credentials. Pristine-cluster setup assumes empty databases. Use the [operational verification mode](../scripts/postgresql/README.md#security-verification-modes) for already migrated environments. The standalone operational verifier performs rollback-only privilege probes in both databases. Use the milestone command for its test-only mutation scope and observational production checks. Resolve any drift or interrupted attempt before deciding which setup step is applicable.

### Authorised live acceptance

With offline verification passing, test migration 1 confirmed, and the operator authorising test migrations and fixtures, run:

```bash
bash scripts/postgresql/verify-milestone.sh --environment test --authorize CONFIRM_TEST_MIGRATION_AND_FIXTURES --credential-backend native
```

The harness accepts test with migration 2 pending or already applied. It exercises 48 operational security assertions and 11 persistence integration groups on success. Its scope includes access to four existing credentials, test migration and test fixtures, and production authentication and selected metadata observations. Clean-cluster provisioning and the direct native-to-migrator onboarding example have not been live verified end to end. [Milestone A evidence](verification/milestone-a-final.md) · [Live acceptance runbook](../scripts/postgresql/README.md#milestone-a-live-acceptance)

## Developer verification

These are offline product checks, separate from live acceptance. The recovered
portable runners now use a conventional SDK project and disposable outputs;
never convert checkout source paths with the SDK. [Recovery and evidence limits](project-context.md#recovery-and-governance-evidence)

From the checkout, using the installed .NET SDK and Python:

```bash
bash scripts/doctor.sh --offline
bash scripts/verify-milestone-offline.sh
python3 -I -B tests/independent/governance/test_integrity.py
python3 -I -B governance/architecture.py src/Confluxor.Core/Confluxor.Core.csproj
python3 -I -B scripts/check-portable.py tests
python3 -I -B scripts/check-portable-p2.py
python3 -I -B tests/independent/portable/test_schema_contract.py
```

The existing verifier builds all solution projects, runs the two .NET
harnesses and the Python PostgreSQL fixture suite, and checks migration
checksums and Git whitespace. See the separate
[test integrity workflow](governance.md) for checking protected assets.

### Diagnostics and current CLI tools

| Command or tool | Behaviour |
| --- | --- |
| `bash scripts/bootstrap.sh --offline --check` | Check dependencies without package installation. |
| `python3 -I -B scripts/check-portable.py check [file]` | Validate typed profiles and registration without live acquisition. |
| `bash scripts/doctor.sh --offline` | Inspect the caller's environment, SDK and checkout without database readiness or Codex login probes. |
| `bash scripts/doctor.sh` | Full diagnostics, including a PostgreSQL readiness probe and Codex login status. |
| `bash scripts/verify.sh` | Build and run both offline .NET harnesses. |
| `bash scripts/verify-milestone-offline.sh` | Add offline Python fixtures, migration checksums and Git whitespace validation. |
| `dotnet run --project tools/CodexSmokeTest --no-build --` | List `health`, `discover` and `execute`. Health and discovery use a live Codex session. Execution has explicit CLI guards and the strict coordinated profile currently denies dispatch. |
| [DatabaseMigrator](implementation/08.3.2-migration-infrastructure.md#cli-authorisation-and-credential-input) | Run `status`, `plan`, `validate` or explicitly authorised `apply` for a selected environment using credential input on redirected stdin. |
| [DatabaseOperations](deployment/portable-postgresql.md#run-authorised-test-migration-and-runtime-checks) | Run the same migration operations using a typed configuration file, a selected lineage and purpose-bound credentials. |
| [CodexProbe](../tools/CodexProbe/Program.cs) | Developer protocol diagnostic. Keep raw output private because it can include account data. |

Start the default worker after building and stop it with Ctrl+C. It logs a
heartbeat about once a second. The separate [management candidate](deployment/portable-hosting.md#management-candidate) uses the ASP.NET Core shared runtime and has unverified startup and lifecycle behavior.

```bash
dotnet run --project src/Confluxor.Worker --no-build --no-launch-profile
```

[Worker startup troubleshooting](troubleshooting.md#worker-startup) · [Full troubleshooting guide](troubleshooting.md)

## B verification boundary

The B branch adds library accounting/scheduling and migrations 3/1003, with no new
startup command or default. The onboarding above remains applicable to the B
branch. The exact protected catalog patch is approved and full local regression passes.
Six native hosted targets passed; local database evidence is recorded separately.
[Current B status](verification/milestone-b.md)

## Engineer CLI and operator tools

The [engineer CLI](deployment/distribution.md#install-a-client) can connect to an existing installation. The portal is optional. The configuration probe, smoke CLI and database migrator are separate operator tools.

### V02 reference runtime

The stock management host can run the [engineering rehearsal](../deploy/engineering/README.md) after the documented isolated database, repository, identity, work-source and artifact directories have been provisioned. The [installed reference acceptance procedure](verification/v02-runtime-acceptance.md) uses disposable prerequisites. Real subscription inference remains gated. The standalone [engineer CLI](../tools/ConfluxorCli/README.md) is available from source.

For an unattended macOS product service, select the intended launchd domain and identity before rendering the [agent or system daemon template](../deploy/pilot/README.md). GUI, explicit user Background, system supervision and genuine pre-login qualification each have distinct receipts. The default interactive macOS workflow remains available.
