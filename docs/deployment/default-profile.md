# Original default deployment profile

The intended profile is an always-on Apple Silicon Mac mini with native macOS hosting, local PostgreSQL and macOS Keychain. It prefers subscription-backed inference with Codex as the initial provider. The profile defines operational preferences and preserves the reference workflow. Other profiles can select different components through configuration as those composition paths become available. [Product architecture decision](../adr/0016-opinionated-defaults-and-architectural-independence.md)

| Area | Intended preference | Current implementation and evidence |
| --- | --- | --- |
| Host and service | Native macOS on an always-on Apple Silicon Mac mini, using native service management when implemented | Native ARM64 macOS is the development and scoped verification reference. The worker is a heartbeat scaffold. Unattended operation and launchd integration are planned. |
| Persistence and secrets | Local PostgreSQL and macOS Keychain | PostgreSQL persistence and interactive native Keychain retrieval through operator tooling have scoped live evidence. Test has migrations 1 and 2 applied. Production remains unmigrated. Unattended secret retrieval and a general worker credential backend are planned. |
| Inference | Subscription-first with Codex preferred initially. Optional AWS Bedrock, Ergo and local inference. Commercial API access only within explicit budgets and grants. | Codex is the first implemented adapter. Discovery and earlier direct delegated execution have live evidence. Strict coordinated dispatch is denied. Runtime profile-based routing, secondary adapters and monetary dispatch are pending. |
| Context | Local repository context, architecture documentation and reviewed historical execution evidence. Optional AWS Context and MCP retrieval. | Architecture documentation and durable execution evidence exist. Retrieval, provenance checks, context assembly and reviewed knowledge promotion are planned. |
| Optimisation | Compare quality, latency and resource use within authorised options | Typed consumption and policy evidence exist. Evidence-based ranking and comparative benchmarking are planned. |
| Governance | Conservative default deny with explicit grants and no automatic unauthorised spending | Policy and budget preflight exist. Monetary dispatch is disabled pending atomic reservation and reconciliation. |

An alternative profile may choose a Linux, Windows or container host, an approved secret backend, verified TLS to a remote PostgreSQL instance, local-first inference or no inference provider. These are target composition examples. Each deployment must demonstrate the capabilities and security controls it requires. A selected profile grants no task permissions, disclosure authority or spending approval.

[Configuration and precedence](../configuration.md) · [Provider architecture](../architecture/providers.md) · [Platform targets](../architecture/platform-portability.md) · [Reference installation](../installation.md) · [Milestone A evidence](../verification/milestone-a-final.md)
