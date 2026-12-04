# Orchestrix technical documentation

[Milestone P acceptance and exact hosted evidence](verification/milestone-p-closure.md)
is the accepted platform checkpoint. [B implementation](implementation/milestone-b.md)
and [B acceptance evidence](verification/milestone-b.md) describe accounting and scheduling.
The [Milestone C draft](implementation/milestone-c.md) adds optional loopback chat. The [Milestone D draft](implementation/milestone-d.md) adds opt-in local context.
The [Milestone G draft](implementation/milestone-g.md) adds opt-in local management and queue checks.
The [Milestone H draft](implementation/milestone-h.md) covers offline release evidence,
queue benchmarking, [recovery](deployment/recovery.md) and the
[cryptographic inventory](architecture/cryptographic-inventory.md).
Earlier verification records retain their
original scope and results.


[Team-platform target and acceptance contracts](team-platform/spec.md) ·
[Delivery sequence](../ROADMAP.md#team-platform-delivery) ·
[Editorial coverage](team-platform/document-coverage.json)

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
| Final observability | [I draft](implementation/milestone-i.md), [acceptance criteria](../ROADMAP.md#milestone-i--observability-platform), [instrument decision](adr/0024-observability-instruments.md) |
| Licensing | [Apache-2.0 licence](../LICENSE), [notices](../NOTICE), [copyright](../COPYRIGHT), [third-party attributions](../THIRD-PARTY-NOTICES.md) |

<!-- orchestrix-team:operating-rules-index -->
[Operating rules and decision ownership](operating-rules.md)
<!-- /orchestrix-team:operating-rules-index -->
