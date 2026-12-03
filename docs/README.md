# Orchestrix technical documentation

<!-- BEGIN ORCHESTRIX PLATFORM ACCEPTANCE -->
Platform acceptance: [current evidence](verification/platform-acceptance.md). Verified targets and outstanding native/hosted coverage are listed explicitly; the raw historical audit is retained separately from reconciled exact approvals.
<!-- END ORCHESTRIX PLATFORM ACCEPTANCE -->

<!-- BEGIN ORCHESTRIX P LOCAL READINESS -->

## Milestone P local integration review

The local database, TLS, environment-isolation, mounted-secret, and migration fault-recovery checks have recorded acceptance evidence. The milestone integration batch consolidates those receipts and reruns the existing offline regression. See [Milestone P readiness](verification/milestone-p-readiness.md) for current counts, integrity status and the documented acceptance review. Earlier pending lists below must be read with this newer evidence. This does not declare every platform or external deployment verified.

<!-- END ORCHESTRIX P LOCAL READINESS -->


<!-- BEGIN ORCHESTRIX LOCAL ACCEPTANCE 20261203 -->

## Local acceptance update - 3 December 2026

Default/custom portable PostgreSQL checks, Linux ARM64 application-container checks, and real mounted-secret connection/rotation checks now have scoped acceptance evidence. See [local portable acceptance](verification/local-portable-acceptance.md) for results, preserved failures and remaining gates. This updates earlier pending statements only for those verified scopes; full Milestone P acceptance remains incomplete.

<!-- END ORCHESTRIX LOCAL ACCEPTANCE 20261203 -->


[Start with the offline configuration probe](../README.md#start-here).
This index covers library integration, operations, current evidence and
planned deployment options. Start with the [canonical project context](project-context.md)
for decisions, current status, recovery evidence, remaining gates and complete
coverage. No separate PLAN file exists; [ROADMAP.md](../ROADMAP.md) is the plan.
Historical implementation and verification records retain their original names,
commands and counts. Use current installation guides to run commands.

| Topic | Reference |
| --- | --- |
| Development and operation | [Installation](installation.md), [developer verification](installation.md#developer-verification), [configuration](configuration.md), [troubleshooting](troubleshooting.md) |
| Architecture and capabilities | [System overview](architecture/overview.md), [capability matrix](architecture/overview.md#capability-overview), [diagram catalogue](architecture/diagrams.md), [decisions](architecture/overview.md#architecture-decisions) |
| Execution and context | [Execution lifecycle](architecture/overview.md#execution-lifecycle), [context, routing and budgets](architecture/overview.md#context-routing-and-resource-governance), [managed and delegated agents](architecture/providers.md#capabilities-and-execution-modes), [multi-agent target](architecture/diagrams.md#multi-agent-orchestration) |
| Providers | [Provider architecture](architecture/providers.md), [Codex](providers/codex.md), [execution modes](adr/0010-execution-modes.md), [provider registry](adr/0011-provider-registry.md) |
| Deployment and hardware | [Original default profile](deployment/default-profile.md), [portability](architecture/platform-portability.md), [installation targets](installation.md#installation-targets), [portable hosting](deployment/portable-hosting.md) |
| Persistence and security | [Database security](architecture/database-security.md), [PostgreSQL runbook](../scripts/postgresql/README.md), [Milestone A persistence](implementation/08-milestone-a.md), [identifier transition plan](deployment/orchestrix-identifier-transition.md) |
| Governance | [Protected tests and GitHub activation](governance.md), [agent instructions](../AGENTS.md), [contribution guide](../CONTRIBUTING.md), [private security reporting](../SECURITY.md#reporting-a-vulnerability) |
| Implementation and evidence | [Roadmap](../ROADMAP.md), [implementation history](implementation/), [Milestone P](implementation/milestone-p.md), [Milestone P.2 evidence](verification/milestone-p2.md), [Milestone A acceptance](verification/milestone-a-final.md), [Orchestrix foundation verification](verification/orchestrix-foundation.md), [verification history](verification/) |
| Final observability | [Milestone I acceptance](../ROADMAP.md#milestone-i--observability-platform), [planned architecture](architecture/diagrams.md#planned-end-state) |
| Licensing | [Apache-2.0 licence](../LICENSE), [notices](../NOTICE), [copyright](../COPYRIGHT), [third-party attributions](../THIRD-PARTY-NOTICES.md) |
