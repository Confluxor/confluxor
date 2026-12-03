# ADR 0015: Hardware and platform independence

**Status** Accepted architectural direction. Implementation and platform acceptance belong to [Milestone P](../../ROADMAP.md#milestone-p--platform-and-provider-independence).

Milestone P adds a platform-neutral configuration entry point with offline ARM64 macOS evidence. Six native portable targets and both Linux container architectures now have scoped [P acceptance](../verification/milestone-p-closure.md). [ADR 0018](0018-portable-composition-and-database-lineage.md)

## Context

The Apple Silicon Mac mini is the reference development and test environment. The current bootstrap checks for native Apple Silicon macOS and can use Homebrew. The local PostgreSQL runbook uses macOS Keychain and separately acquired credentials. Those choices describe the existing tooling and verification scope. [Installation](../installation.md) · [Milestone A evidence](../verification/milestone-a-final.md)

## Decision

- Keep the .NET application core operating-system independent and business logic CPU-architecture independent. Keep hardware, operating-system and deployment details in infrastructure adapters and deployment composition.
- Use portable configuration and runtime path APIs. Resolve data and configuration roots explicitly, validate paths using host filesystem semantics, and enforce equivalent access and secret-handling requirements across platforms.
- Select adapters by detected capabilities and explicit configuration. Require positive evidence for the security controls a task needs. An unavailable or unconfirmed control must deny the operation or limit it to a separately authorised workflow whose requirements can be met.
- Support native and containerised deployment as targets. macOS, Linux and Windows on ARM64 and x64, Docker on ARM64 and x64, Kubernetes, bare metal, virtual machines, and CPU-only and GPU-equipped hosts are targets. Additional architectures depend on the runtime and dependency support.
- Keep Homebrew, macOS Keychain, Codex, local runtimes and each cloud provider optional at the product level. The core requires neither a GPU nor Apple Silicon. Service and credential adapters are selected by deployment.
- Use portable provider interfaces for local and remote inference. The inference host owns hardware acceleration and can have a different operating system and CPU or GPU architecture from the orchestration host.
- Preserve separate production and test databases, roles and credentials across local, containerised, remote and managed PostgreSQL deployments. Remote connections require appropriate authentication and certificate and hostname verification. The existing plaintext exception is limited to loopback.

## Consequences

Milestone P audits platform dependencies, defines capability checks and the host adapter boundaries, builds installation and deployment tooling, and gathers cross-platform verification without regressing the macOS reference workflow. Provider adapters and managed execution containment retain their separate roadmap gates. Verified platform support requires evidence for specific operating systems, architectures and deployment modes. [Platform architecture](../architecture/platform-portability.md) · [Roadmap](../../ROADMAP.md)

## Product direction clarification

[ADR 0016](0016-opinionated-defaults-and-architectural-independence.md) preserves this portability decision and establishes the Mac mini workflow as an overridable default profile. It expands Milestone P to cover provider independence and the retrospective foundation and Milestone A audit. Equivalent security controls and evidence for each supported target remain mandatory.
