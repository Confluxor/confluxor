# Platform portability

The Windows stock catalog now uses private NTFS Git object and scratch roots, and the candidate adapter pins verified ancestry for immutable publication. The Windows CMS adapter uses the same recovery format as the POSIX adapter. Both require restricted x64 and ARM64 qualification. General executable workloads require a preventive isolation backend and supervised crash-recovery evidence. [V06 Batch 2](../verification/v06-product-batch2.md)


[Current context](../project-context.md) records applied recovery and governance
work separately from platform acceptance. All six native portable target suites passed; separate ARM64/x64 Linux container
evidence is recorded. The reference Mac mini remains optional. [P closure](../verification/milestone-p-closure.md). The final observability stack must preserve these same boundaries.

Confluxor is a source-available, hardware-independent .NET orchestration platform intended for public release. The design keeps OS-specific infrastructure at the edges and uses common Core contracts for execution policy, provider selection and orchestration. The Apple Silicon Mac mini provides the reference development and verification environment. The design below is accepted direction for Milestone P and subsequent milestones. [Original default profile](../deployment/default-profile.md) · [ADR 0015](../adr/0015-hardware-and-platform-independence.md) · [ADR 0016](../adr/0016-opinionated-defaults-and-architectural-independence.md) · [Roadmap](../../ROADMAP.md#milestone-p--platform-and-provider-independence)

## Target support and evidence

| Deployment target | Scope and evidence |
| --- | --- |
| Native macOS ARM64 and x64 | Both architectures passed hosted portable suites and profile checks. ARM64 retains full reference regression and scoped live evidence. |
| Native Linux ARM64 and x64 | Both architectures passed native hosted portable suites and configuration probes. Service acceptance remains G work. |
| Native Windows ARM64 and x64 | Both architectures passed native hosted portable suites and configuration probes. Both architectures have scoped SCM, NTFS and ACL-backed management-grant evidence. The private NTFS PostgreSQL runtime reader is implemented for the SCM service. Its native qualification and the complete engineering journey remain open. [Windows ARM64 evidence](../verification/v06-windows-arm64.md) · [Windows x64 evidence](../verification/v06-windows-x64.md) |
| Docker ARM64 and x64 and Kubernetes | The one-shot probe and portable suites passed in Linux ARM64 and x64 containers on the ARM64 reference host; x64 used emulation. Kubernetes remains unverified. |
| Bare-metal servers and virtual machines | Targets subject to the supported guest OS, architecture and required runtime capabilities. No separate deployment acceptance is recorded. |
| CPU-only and GPU-equipped machines | Both are targets. Orchestration needs no GPU. Inference acceleration belongs to the selected runtime and hardware. |

Other architectures may be supported where .NET and the required dependencies support them. Each target remains subject to capability and security verification. [Installation](../installation.md) · [Recorded verification](../verification/milestone-a-final.md)

## Planned infrastructure boundaries

Milestone P adds a probe which reports host OS and process architecture,
validates absolute native data and recovery locations, and selects
registrations and database backend settings. The paths are validated as
configuration. Creating or opening sensitive data paths requires additional
host ownership, permission and symlink or reparse point checks. [Configuration](../configuration.md)


| Boundary | Intended responsibility and implementations |
| --- | --- |
| Credential retrieval | Retrieve an explicitly configured, purpose-scoped secret. Implemented choices are the purpose-bound environment reader, legacy Keychain and mounted files on supported macOS and Linux filesystems. Windows Credential Manager, Linux Secret Service and external secret managers are future options. Vault, AWS Secrets Manager, Azure Key Vault and Google Secret Manager are optional candidates. An explicit environment reader has offline fixture evidence. The .NET legacy Keychain reader requires native macOS; both existing test-purpose reads passed interactively with unchanged source. Unattended access remains unverified. The existing interactive native and Swift Keychain paths remain operator tooling. The migrator still accepts bounded redirected stdin. |
| Process execution | Resolve an explicitly selected executable. Pass arguments without shell interpolation and control working directory, environment and standard streams. Supply the appropriate host adapter when process differences require one. The Codex adapter already manages its own subprocesses. |
| Process lifecycle | Enforce timeouts, cancellation, exit and cleanup, including descendants where confirmed by the host. Report uncertainty or limitations when a process can outlive its parent. |
| Execution isolation | Require verified filesystem, process, network and tool controls for the requested scope. Platform sandboxes, managed agents and container isolation are candidates. Container deployment alone gives no assurance that task-level controls are enforced. The E draft uses an immutable text projection with logical keys. Host resource access and delegated runtime containment require separate evidence. |
| Filesystem conventions | Use platform path APIs and explicit or platform-standard roots for configuration, data, logs and temporary files. Validate permissions, case behaviour, symbolic links or reparse points and path containment under actual host semantics. |
| Service management | Target launchd on macOS, systemd where available on Linux, Windows Services and container lifecycle management. Keep startup identity, shutdown, health and restart policies in deployment composition. |
| Platform capability detection | Inspect OS and architecture, executable versions, credential access and effective isolation and service capabilities. Treat OS identity as one input. Gate operations on the specific required capability, with explicit diagnostics when it is unavailable or unverified. |

None of these planned capabilities permits an automatic downgrade in secret handling, access enforcement or other security controls. Keep sensitive inputs out of command arguments, logs, provider prompts and committed configuration. Environment-based injection requires explicit operator configuration and appropriate protection against inheritance and disclosure. [Security and spending boundaries](../adr/0005-security-and-spending.md) · [Execution modes](../adr/0010-execution-modes.md)

## Inference host boundary

The orchestrator sends approved requests through provider interfaces and observes results and resource use. Inference may run locally on CPU, Apple Silicon, NVIDIA, AMD or Intel GPUs, on remote GPU servers, through cloud APIs, or through subscription-backed agents. Runtime and accelerator availability depend on the provider, OS, drivers and hardware. The orchestration host can use a different OS and architecture from a remote inference host.

The existing provider integration is delegated Codex, with recorded live discovery and earlier direct agent execution. Strict coordinated Codex dispatch remains denied. Native tool-free inference is verified with a test-only in-process transport. llama.cpp, Ollama, MLX, vLLM and OpenAI-compatible endpoints are potential integrations. Evaluate each candidate before advertising support. GPU acceleration runs in inference infrastructure. [Provider ecosystem](providers.md#provider-ecosystem)

## PostgreSQL deployment boundary

PostgreSQL is a portable dependency for persistence. Target placements are local PostgreSQL, containerised PostgreSQL, remote PostgreSQL and managed PostgreSQL. Preserve distinct production and test databases, owners, migrator and runtime roles, credentials and mutation authorisation. The Npgsql connection layer already supports `VerifyFull` and explicit `DisableOnLoopback`. Remote deployments require appropriate authentication and verified TLS including hostname checks. A container address outside loopback still requires TLS verification. The legacy migrator selects the loopback profile. The portable CLI accepts explicit target settings and can migrate fresh PostgreSQL 17 databases using the portable lineage. Remote acceptance is pending. The container definition packages the CLI and a static configuration probe. Production remains unmigrated. [Database security](database-security.md) · [Configuration](../configuration.md)

[Native lifecycle, container and CI evidence targets](../deployment/portable-hosting.md)


Windows management credential opens pin verified ancestor handles through the leaf open, then verify the leaf ACL and single-link regular-file identity from the opened object. The protection is scoped to credential reads. Native candidate and draft storage, Git isolation, containment and authenticated CMS recovery remain separate Windows gates. [Qualification runbook](../deployment/windows-native-qualification.md#database-backed-scm-follow-up)

Windows can select a dedicated Hyper-V Linux guest for executable checks from either native Worker architecture. Host repositories and service credentials remain in the trusted Windows service. The guest sees only the bounded candidate tree and fixed check policy, with private scratch and disabled workload egress. The ARM64 hypervisor/guest pairing and both installed lifecycle paths await native qualification. [Windows isolation ADR](../adr/0045-windows-executable-build-isolation.md)

The Windows platform predicate covers a native Windows service and the securely composed execution profile. The existing dedicated Linux guest is an optional supported execution boundary on a Windows host. Windows-native arbitrary executable workloads are outside the advertised profile. Qualify restricted SCM, secure credentials, authenticated engineering, guest containment and recovery on the exact ARM64 and x64 targets. [Canonical reconciliation](../verification/v06-residual-closure.md#requirement-reconciliation)
