# Platform portability

Engineering Orchestrator is an open-source, hardware-independent .NET orchestration platform. The design keeps OS-specific infrastructure at the edges and uses common Core contracts for execution policy, provider selection and orchestration. The Apple Silicon Mac mini provides the reference development and verification environment. The design below is accepted direction for Milestone P and subsequent milestones. [Original default profile](../deployment/default-profile.md) · [ADR 0015](../adr/0015-hardware-and-platform-independence.md) · [ADR 0016](../adr/0016-opinionated-defaults-and-architectural-independence.md) · [Roadmap](../../ROADMAP.md#milestone-p--platform-and-provider-independence)

## Target support and evidence

| Deployment target | Scope and evidence |
| --- | --- |
| Native macOS ARM64 and x64 | ARM64 is the reference environment with offline and scoped live evidence. Native x64 installation and operation await verification. |
| Native Linux ARM64 and x64 | Target. Installation, credentials, service adapters and end-to-end verification are planned. |
| Native Windows ARM64 and x64 | Target. Installation, credentials, service adapters and end-to-end verification are planned. |
| Docker ARM64 and x64 and Kubernetes | Targets. Images, Compose deployment and Kubernetes deployment guidance and verification are planned. |
| Bare-metal servers and virtual machines | Targets subject to the supported guest OS, architecture and required runtime capabilities. No separate deployment acceptance is recorded. |
| CPU-only and GPU-equipped machines | Both are targets. Orchestration needs no GPU. Inference acceleration belongs to the selected runtime and hardware. |

Other architectures may be supported where .NET and the required dependencies support them. Each target remains subject to capability and security verification. [Installation](../installation.md) · [Recorded verification](../verification/milestone-a-final.md)

## Planned infrastructure boundaries

| Boundary | Intended responsibility and implementations |
| --- | --- |
| Credential retrieval | Retrieve an explicitly configured, purpose-scoped secret. Target backends include macOS Keychain, Windows Credential Manager, Linux Secret Service, mounted secret files, explicitly configured environment variables and external secret managers. Vault, AWS Secrets Manager, Azure Key Vault and Google Secret Manager are optional candidates. Today's interactive native and Swift Keychain operator paths are macOS tooling. The Npgsql adapter already accepts a separately supplied password and the migrator reads a credential through redirected stdin. |
| Process execution | Resolve an explicitly selected executable. Pass arguments without shell interpolation and control working directory, environment and standard streams. Supply the appropriate host adapter when process differences require one. The Codex adapter already manages its own subprocesses. |
| Process lifecycle | Enforce timeouts, cancellation, exit and cleanup, including descendants where confirmed by the host. Report uncertainty or limitations when a process can outlive its parent. |
| Execution isolation | Require verified filesystem, process, network and tool controls for the requested scope. Platform sandboxes, managed agents and container isolation are candidates. Container deployment alone gives no assurance that task-level controls are enforced. Milestone E owns managed tools and execution containment. |
| Filesystem conventions | Use platform path APIs and explicit or platform-standard roots for configuration, data, logs and temporary files. Validate permissions, case behaviour, symbolic links or reparse points and path containment under actual host semantics. |
| Service management | Target launchd on macOS, systemd where available on Linux, Windows Services and container lifecycle management. Keep startup identity, shutdown, health and restart policies in deployment composition. |
| Platform capability detection | Inspect OS and architecture, executable versions, credential access and effective isolation and service capabilities. Treat OS identity as one input. Gate operations on the specific required capability, with explicit diagnostics when it is unavailable or unverified. |

None of these planned capabilities permits an automatic downgrade in secret handling, access enforcement or other security controls. Keep sensitive inputs out of command arguments, logs, provider prompts and committed configuration. Environment-based injection requires explicit operator configuration and appropriate protection against inheritance and disclosure. [Security and spending boundaries](../adr/0005-security-and-spending.md) · [Execution modes](../adr/0010-execution-modes.md)

## Inference host boundary

The orchestrator sends approved requests through provider interfaces and observes results and resource use. Inference may run locally on CPU, Apple Silicon, NVIDIA, AMD or Intel GPUs, on remote GPU servers, through cloud APIs, or through subscription-backed agents. Runtime and accelerator availability depend on the provider, OS, drivers and hardware. The orchestration host can use a different OS and architecture from a remote inference host.

The existing provider integration is delegated Codex, with recorded live discovery and earlier direct agent execution. Strict coordinated Codex dispatch remains denied. Native inference contracts exist. llama.cpp, Ollama, MLX, vLLM and OpenAI-compatible endpoints are potential integrations. Evaluate each candidate before advertising support. GPU acceleration runs in inference infrastructure. [Provider ecosystem](../../README.md#provider-ecosystem)

## PostgreSQL deployment boundary

PostgreSQL is a portable dependency for persistence. Target placements are local PostgreSQL, containerised PostgreSQL, remote PostgreSQL and managed PostgreSQL. Preserve distinct production and test databases, owners, migrator and runtime roles, credentials and mutation authorisation. The Npgsql connection layer already supports `VerifyFull` and explicit `DisableOnLoopback`. Remote deployments require appropriate authentication and verified TLS including hostname checks. A container address outside loopback still requires TLS verification. The current migrator selects the loopback profile. Remote provisioning, remote live acceptance and container deployment are planned. Production remains unmigrated. [Database security](database-security.md) · [Configuration](../configuration.md)
