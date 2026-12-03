# Orchestrix technical documentation

[Start the worker](../README.md#start-here) on the reference host.
This index covers library integration, operations, current evidence and
planned deployment options.

| Topic | Reference |
| --- | --- |
| Development and operation | [Installation](installation.md), [developer verification](installation.md#developer-verification), [configuration](configuration.md), [troubleshooting](troubleshooting.md) |
| Architecture and capabilities | [System overview](architecture/overview.md), [capability matrix](architecture/overview.md#capability-overview), [diagram catalogue](architecture/diagrams.md), [decisions](architecture/overview.md#architecture-decisions) |
| Execution and context | [Execution lifecycle](architecture/overview.md#execution-lifecycle), [context, routing and budgets](architecture/overview.md#context-routing-and-resource-governance), [managed and delegated agents](architecture/providers.md#capabilities-and-execution-modes), [multi-agent target](architecture/diagrams.md#multi-agent-orchestration) |
| Providers | [Provider architecture](architecture/providers.md), [Codex](providers/codex.md), [execution modes](adr/0010-execution-modes.md), [provider registry](adr/0011-provider-registry.md) |
| Deployment and hardware | [Original default profile](deployment/default-profile.md), [portability](architecture/platform-portability.md), [installation targets](installation.md#installation-targets) |
| Persistence and security | [Database security](architecture/database-security.md), [PostgreSQL runbook](../scripts/postgresql/README.md), [Milestone A persistence](implementation/08-milestone-a.md), [identifier transition plan](deployment/orchestrix-identifier-transition.md) |
| Governance | [Protected tests and GitHub activation](governance.md), [agent instructions](../AGENTS.md), [contribution guide](../CONTRIBUTING.md), [private security reporting](../SECURITY.md#reporting-a-vulnerability) |
| Implementation and evidence | [Roadmap](../ROADMAP.md), [implementation history](implementation/), [Milestone A acceptance](verification/milestone-a-final.md), [Orchestrix foundation verification](verification/orchestrix-foundation.md), [verification history](verification/) |
| Licensing | [Apache-2.0 licence](../LICENSE), [notices](../NOTICE), [copyright](../COPYRIGHT), [third-party attributions](../THIRD-PARTY-NOTICES.md) |
