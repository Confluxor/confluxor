# Portable hosting and verification

## Native operation

The .NET solution and the configuration probe use portable runtime APIs.
Use an SDK and runtime built for the host architecture. ARM64 macOS has
fresh offline evidence. Linux and Windows commands and the other
architectures await execution on their respective hosts.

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
The worker remains the heartbeat entry point. [Configuration](../configuration.md)

| Lifecycle | Preparation after platform acceptance |
| --- | --- |
| launchd | Use a dedicated non-root service identity and a property list with absolute `ProgramArguments` for a published worker and the selected runtime. Test shutdown and restart within the account that owns the workload. Interactive Keychain evidence does not establish service-session access. |
| systemd | Use a dedicated `User=` and an absolute `ExecStart=` for a framework-dependent worker. Set an explicit working directory and review filesystem permissions, restart and log retention before creating a service unit. |
| Windows Services | Use a service account with scoped rights when the worker gains verified Windows Service lifetime integration. Today the framework-dependent worker can be run as a foreground .NET process. |
| Containers | Use the one-shot probe for configuration acceptance. A future running service needs a separate health contract, service identity, signal handling, persistent volumes and verified credential injection. |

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
Hosted execution is authorised by the current session mandate. All six labels
are documented standard private-repository runners, but actual remaining
Actions capacity cannot yet be read with the current credential scope. The
browser was signed out. Do not launch before verifying included capacity; no
credential scope or billing setting was changed. Exact initial protected-file
admission is now approved and reconciled. [Publication gates](../verification/milestone-p-publication-readiness.md). Enforcement remains
deferred under the [public-release gate](../../ROADMAP.md#mandatory-public-release-governance-gate).
[Governance](../governance.md) ·
[GitHub-hosted runner matrix](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)

## Planned observability operations

Final I follows G's basic UI and H's release/security gates. Select the telemetry
backend through an ADR before adding services. Record versions, licences,
deployment costs, storage/retention and operational tradeoffs, then measure idle
and loaded impact on the reference Mac mini. A runbook must cover redaction,
scoped access, evidence retention/retrieval, backup/recovery, alert delivery,
drift investigation and authorised rollback. Validate with synthetic known costs,
quality regressions and intentional drift. No candidate stack is mandatory.
[Measurable acceptance](../../ROADMAP.md#milestone-i--observability-platform)
