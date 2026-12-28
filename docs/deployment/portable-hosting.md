# Portable hosting and verification

> **Current status (2026-12-27):** This guide includes historical platform verification and deployment targets. Those receipts do not establish current release readiness or live deployment qualification. See [current implementation and qualification status](../current-status.md).

The [personal V09 target](../adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md) uses protected local sessions under an ordinary OS account. Operator-prepared shared or remote services retain explicit managed authentication. Service supervision, privilege authorization, TLS and workload containment remain separate controls.

## Native operation

For the self-contained V07 payload and native installer paths, use the
[private distribution guide](distribution.md). The SDK instructions below
are for a source checkout.

The .NET solution and the configuration probe use portable runtime APIs.
Use an SDK and runtime built for the host architecture. Portable probe and policy suites passed on native macOS, Linux and Windows
ARM64/x64. ARM64 macOS retains the full reference regression. [P acceptance](../verification/milestone-p-closure.md).

- **macOS** uses the existing Homebrew route when desired. Use the
  [non-installing prerequisite check](../installation.md#install-or-check-dependencies)
  and the [native startup commands](../installation.md#native-startup).
- **Linux** and **Windows** use a separately installed stable .NET SDK and
  Python. Run the [configuration check](../../README.md#start-here) and the
  [platform-neutral test commands](../installation.md#developer-verification).
  Windows uses `python` for the portable commands. The PostgreSQL operator
  scripts remain native macOS workflows.

The probe reports the selected profile, host OS, process architecture and
registry counts. It exits successfully after static startup validation.
The worker defaults to heartbeat. Its separate [management candidate](#management-candidate) is opt-in. [Configuration](../configuration.md)

| Lifecycle | Preparation after platform acceptance |
| --- | --- |
| launchd | Use the GUI or Background LaunchAgent for an account session, or the system LaunchDaemon with a dedicated non-root service identity and a property list with absolute `ProgramArguments` for a published worker and the selected runtime. Test shutdown and restart within the account that owns the workload. Interactive Keychain evidence does not establish service-session access. |
| systemd | Use a dedicated `User=` and an absolute `ExecStart=` for a framework-dependent worker. Set an explicit working directory and review filesystem permissions, restart and log retention before creating a service unit. |
| Windows Services | Use a scoped service identity with the Windows Service Control Manager lifetime, private NTFS ACLs and a purpose-selected certificate. Native service-session qualification is open. The foreground .NET process remains available. |
| Containers | Use the one-shot configuration probe or the private management service profile. Qualify the selected image, supervisor, credential volumes, TLS readiness and restart on each native architecture. |

## Container configuration probe

[Containerfile](../../deploy/Containerfile) uses the .NET 10 SDK and runtime
base images without a GPU dependency. The image includes the independent
database operations CLI under `/app/database/`. The [Compose example](../../deploy/compose.yaml)
runs a one-shot, non-root configuration check with read-only public
configuration, no network and no database service. Startup exits after
validation. The example contains no secret mount or long-running worker.

The following commands are for a separately authorised environment with
Docker and Compose installed. Building can download base images and NuGet
packages and uses disk, memory and CPU for the two publish operations. Both architectures have recorded probe and portable-suite acceptance on the
ARM64 reference host; x64 used emulation. These results do not establish native
Linux, Windows or macOS x64 execution. [Evidence](../verification/platform-acceptance.md).

```bash
docker compose -f deploy/compose.yaml config --quiet
docker compose -f deploy/compose.yaml build configuration-check
docker compose -f deploy/compose.yaml run --rm --no-deps --pull never configuration-check
```

The run starts a disposable container with only the declared configuration
bind. Exit 0 and `Configuration valid` are evidence for the one-shot probe.
The job requires no network, credential or GPU and does not start a
database or worker. For a clean environment, run the same commands from a
fresh checkout on a dedicated runner with the target architecture and no
private application configuration. For an image built outside Compose,
run the default portable configuration with the same containment options.

```bash
p2_image=$(docker build -q -f deploy/Containerfile .)
docker run --rm --pull=never --network none --read-only --cap-drop=ALL \
  --security-opt=no-new-privileges "$p2_image" check
```

Keep the image ID if collecting runtime and licence evidence. A build
may reuse an existing image ID. On a disposable verification runner it is
safe to retire the runner and its cache. On a shared machine, keep the
cache and image unless you can establish exclusive ownership of them.
The run commands remove their own containers. The database runbook
covers isolated database resources and their exact cleanup.
[Database verification](portable-postgresql.md#disposable-local-postgresql-with-docker)

The database CLI is a separate entry point. To connect it from a container,
an operator must supply the configuration and explicit credential source
and attach an approved database route. A non-loopback route requires
verified TLS. The static Compose definition grants no such route.

Before redistribution, record the actual base-image digests and review
their operating system components, runtime notices and resolved package
licences. [Microsoft .NET container images](https://learn.microsoft.com/en-us/dotnet/core/docker/container-images) ·
[Dependency notices](../../THIRD-PARTY-NOTICES.md)

## Cross-platform CI

Continue the full accepted regression on the macOS reference runner.
Preserve the Core dependency check and the separate Python governance tests.
The approved candidate job runs the original portable .NET suite and
portable configuration check on GitHub-hosted macOS, Linux and Windows
ARM64/x64. It checks the reference profile on macOS. The portable
suite exercises cross-platform settings, synthetic credentials and policy.
The protected .NET harnesses retain their exact registration. The POSIX
PostgreSQL tooling remains covered by the unchanged reference baseline.

The candidate workflow uses read-only permissions, no secret inputs, no
stored checkout credentials and no self-hosted runners. The trusted integrity
workflow reads Git trees independently and never runs candidate code. The
P.2 suite integration and portable integrity patches are approved and applied,
as recorded in the [canonical context](../project-context.md#recovery-and-governance-evidence).
The P.2 Python schema suite is discoverable in the independent Python job.
Hosted execution passed on all six standard runner targets after authenticated
billing verified sufficient included compute. Exact initial protected admission
is reconciled. Windows mounted-secret runtime cases remain unsupported and are
skipped while platform-denial coverage passes. Remote integrity App activation
failed before evaluation; enforcement remains the existing
[H gate](../../ROADMAP.md#mandatory-public-release-governance-gate).
[Candidate and job evidence](../verification/milestone-p-closure.md).
[Governance](../governance.md) ·
[GitHub-hosted runner matrix](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)

## Observability candidate operations

The I journal is optional in G's loopback process and starts empty on restart.
Use the local supervisor and approved G role and TLS boundary. Explicit telemetry
retention applies to the journal only. B's ledger and G's queue snapshot retain
their original lifecycle. Restarting G can leave gaps in task observations.
Keep runtime composition, durable query and any external telemetry sink out of
the deployment until separately approved. Use ADR 0024 for the Mac mini
measurement and backend decision. [I configuration](../configuration.md#management-telemetry-draft) ·
[ADR 0024](../adr/0024-observability-instruments.md)
[Measurable acceptance](../../ROADMAP.md#milestone-i--observability-platform)

## Planned EC2 release pilot

The pilot targets a standalone Confluxor backend on EC2 with server-side
Bedrock access. Keep the Mac mini subscription-first reference profile and
native/container portability. Portal and CLI receive scoped API access only.
Use separate job and publisher identities, purpose-bound database credentials
and verified remote PostgreSQL authentication. T07 requires approved choices
for region, model, price, identity issuer, repo and source scope, networking,
capacity, retention and backup recovery. Rehearse restart, restore and
uncertain-effect reconciliation in an approved disposable environment
before any live acceptance. [Operator decisions and evidence](../team-platform/spec.md#deployment-decisions-still-required-before-a-live-pilot)

## Draft local inference boundary

The container candidate includes the same optional loopback chat adapter as
the native host. The literal address resolves inside the orchestration
process's network namespace. An ordinary peer container or the host's own
loopback listener is outside that namespace. Use a deployment with the trusted
inference listener on the same loopback, and verify the effective isolation
before confirming local inference. The default container command remains a
static check. Cross-platform and container execution for C are pending.
[Configuration and explicit invocation](../configuration.md#loopback-chat-draft)

## Management candidate

The foreground worker's `manage` mode is designed for a supervisor
that provides a dedicated service user, a local private state directory,
TLS files and one explicit credential backend. Treat the ASP.NET Core .NET 10
runtime as a prerequisite for framework-dependent worker binaries. Keep the
listener on literal IPv4 loopback within the same host or network namespace.
Linux systemd and macOS launchd review templates use the same entry point. The
opt-in [management Compose profile](../../deploy/management/README.md) adds a
non-root service image, read-only credential delivery, persistent private state and
TLS readiness. The configuration probe remains independently usable.

After operator approval for a service run, the supervisor's executable is
the published worker with the single argument `manage`. It checks live and
ready separately at `https://127.0.0.1:<port>/health/live` and
`https://127.0.0.1:<port>/health/ready` with normal certificate validation.
Use a normal termination signal and allow time for the 15-second host shutdown
window plus local storage latency before a forced stop. Use restart backoff
and investigate persistent startup failures or loss of readiness. Restart
with the same identity and state directory so pending checks can resume.
Platform-specific supervisor setup and stop/restart evidence are pending.

[Configuration](../configuration.md#management-draft) ·
[Draft receipt](../verification/milestone-g.md)

## H recovery and private acceptance

The [recovery runbooks](recovery.md) cover the G queue, PostgreSQL lineage
and release enforcement. Queue benchmarks use disposable local state and
can run independently of management HTTPS once authorised. Record each
runtime and filesystem separately. Capture negotiated crypto and trust
evidence per target before expanding acceptance. The default worker
heartbeat and subscription-first macOS profile retain their entry points.
[Cryptographic inventory](../architecture/cryptographic-inventory.md)

### T04 Build containment

Use an independently approved local Docker runtime on the Mac mini or
Linux EC2. The trusted launcher talks to Docker. The optional portal and
the workload receive no daemon access. Keep workload networking disabled
and verify isolation from the EC2 metadata and role credential path
before enabling Build. The same test procedure applies to both hosts.
The default native macOS orchestration profile remains in effect, and
Linux requires no developer checkout. [Target verification procedure](../implementation/milestone-t04.md#integration-verification)

### T05 publication deployment gate

Local macOS SHA-1/SHA-256 Git and both-lineage disposable PostgreSQL acceptance are
recorded in [T05 evidence](../verification/t05-acceptance.md). Hosted GitHub and other
publisher platforms remain unverified. The operator must ensure exclusive trusted
materialization, repository-scoped credentials and controls over concurrent privileged
ref/repository changes; GitHub creation does not offer atomic expected-base/head binding.
A claim without a discoverable PR must stay unresolved, without another POST.

## Optional T06 client deployment

The existing management listener remains loopback HTTPS with a private key and
verified identity. `CONFLUXOR_MANAGEMENT_PORTAL=disabled` removes bundled pages,
JavaScript and CSS while preserving API access. Select `team` plus an absolute
public registration file to expose `/team`, or retain the default `operations`
surface. [Configuration](../configuration.md#optional-t06-clients-scoped-local-acceptance).

Install the [engineer .NET tool](../../tools/ConfluxorCli/README.md) separately on
a client with .NET10; no server checkout or browser assets are needed after package
installation. The interactive login session is ephemeral. Browser public clients
need issuer CORS and exact callback registration; those live deployment gates remain
open. No remotely accessible listener, public ingress, live issuer or EC2 service
is enabled by selecting a portal.

### V02 native engineering rehearsal

The optional engineering catalog is loaded by the Worker `manage` entry point. The reference rehearsal uses portable test-runtime database identities on 127.0.0.1, a private artifact directory, the configured bare Git object store and a verified workspace principal. See the [installation and acceptance instructions](../../deploy/engineering/README.md). The server resolves the task from the backlog. Supplying candidate bytes or check commands in a client submission is unsupported.

## V04 native and hosted profiles

The existing management host composes bounded telemetry and scoped dashboards. The hosted profile uses verified database transport and per-instance private state. [Profile files and lifecycle](../../deploy/observability/README.md) · [Native and hosted diagrams](../architecture/diagrams.md#v04-deployment-profiles)

### Linux rootless launcher interruption

A deployment that enables the Docker Build adapter must assign the trusted launcher its own rootless daemon, protected Docker config and private persistent `TMPDIR`. The scheduler, process supervisor and daemon have different lifetimes. The scheduler fences an expired lease before permitting a new claim. Before restarting dispatch, reconcile the launcher's existing container-ID receipts against the same daemon. Configure the launcher supervisor's startup precondition to call the recovery entry point and start the launcher only after exit 0.

```sh
python3 -I -B scripts/recover-container-launcher.py \
  --tmpdir "$private_launcher_tmpdir" --config "$private_docker_config" \
  --socket "$dedicated_rootless_socket" --docker "$qualified_docker_cli" \
  --daemon-id "$approved_daemon_id"
```

The service account owns each directory with mode 0700. Keep the directories, daemon identity and socket binding in root-controlled service configuration separate from writable candidate files. Use persistent disk for the receipt directory. With systemd, `StateDirectory=`, `StateDirectoryMode=0700` and a service-specific `TMPDIR` can bind that directory to the launcher. The API-only unit must retain its existing daemon-socket denial. Stop the previous launcher's process group before reconciliation. Configure the orchestrator to hold dispatch while the daemon is unreachable, its identity differs or any receipt remains unresolved. An unresolved receipt is retained while independently acknowledged attempts are reconciled by their exact ID and name.

The checker locks each attempt, requires its full acknowledged container ID and exact generated name, and checks the dedicated daemon for absence before deleting the receipt. An active lease on the local receipt, a missing ID, an unexpected object, or failed removal leaves recovery incomplete. An interrupted workload does not grant an approval, settle a charge or resolve an ambiguous provider dispatch. An interrupted check whose ID was never acknowledged requires independent operator reconciliation.

Baseline Linux ARM64 evidence observed seccomp filtering, rootless user namespaces, no effective capabilities, no-new-privileges, cgroup v2 resource controls and a `rootlesskit (unconfined)` AppArmor label. Ubuntu's AppArmor user-namespace restriction stayed enabled. There was no independent per-container AppArmor profile. This limits assurance against syscalls or filesystem actions a separate mandatory-access-control policy would deny. A deployment requiring that profile must keep this backend disabled until the exact profile and deny cases qualify on its host. A stopped-launcher recovery check qualifies resource cleanup separately from adversarial workload containment. The default macOS subscription-first route does not require Docker or Linux.

### V06 platform evidence still required

| Native environment | Existing surfaces to exercise with the exact candidate | Specific remaining evidence |
| --- | --- | --- |
| macOS ARM64 and Intel x64 | Framework-dependent Worker, native PostgreSQL 17, Keychain/file/stream delivery as configured, CLI and Chromium | Service supervisor startup, forced stop, revoked service identity, actual TLS, isolated restore and matched architecture. Intel requires a genuine x64 Mac. |
| Linux x64 and ARM64 | Native Worker, private service identity, PostgreSQL 17, engineer CLI, real Chromium, separate rootless Docker daemon | Per-candidate same-host and cross-host TLS, role checks, readiness, revoked access and restore. Keep native host and Linux-container evidence attributable separately. |
| Windows x64 and ARM64 | Matching .NET 10 host, framework-dependent Worker and separately runnable CLI, isolated PostgreSQL endpoint, native browser where available | Windows service account, ACL-protected credentials, supported containment, logs, interruptions and recovery. Qualify remote PostgreSQL when native server or backend support is missing. POSIX backup and launcher adapters require a qualified recovery host or another qualified adapter. |
| Linux containers x64 and ARM64 | Pinned architecture image through the real rootless runtime, private tmpfs and process group | Resource ceilings, network and metadata denial, absent service credentials, abrupt process loss and isolated cleanup on each architecture. |

A native Windows ARM64 guest must report both an ARM64 OS and ARM64 process/runtime. An emulated x64 binary or an ARM64 cross-publish does not qualify that row. Bind each host, source digest, container image digest where applicable, architecture, toolchain, credential boundary and actual commands to the relevant acceptance record.

Windows management has source support for the Service Control Manager lifetime, ACL-checked grant delivery and state files, and SHA-256-pinned certificates from the LocalMachine store. The native service-session access tests require the exact Windows process identity, its NTFS volume and certificate key provider. SCM stop/restart and unattended access still require execution on both Windows architectures. Purpose-bound database credential delivery, the candidate artifact directory backend and equivalent contained jobs need separate Windows evidence and support. The foreground heartbeat verifies its own process lifetime. Full Windows qualification uses the installed Worker and its configured execution backend. At Worker shutdown, all engineering stop fences close together, polling stops, and active iterations have eight seconds to drain before cancellation inside the existing 15-second host budget. The deployment supervisor owns forced termination. Guest completion and orphan cleanup require the guest broker's exact ownership evidence. [Residual lifecycle evidence](../verification/v06-residual-closure.md#publication-acknowledgement-and-drain)

For an opted-in direct Docker Build adapter, set `BuildBackendConfiguration.OwnershipDirectory` and `EngineId` to the dedicated durable state directory and the previously approved Docker engine identity. Linux requires a verified rootless engine. The configured Worker reconciles before serving and preserves exact outcomes against the same store. An unacknowledged create or unattributed object keeps execution fenced. See the [recovery procedure](recovery.md#restore-executable-ownership-before-reopening-dispatch).
