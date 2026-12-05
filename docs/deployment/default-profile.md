# Original default deployment profile

The original reference profile passed hosted checks on macOS ARM64 and x64.
Its defaults remain configurable and Core remains independent. [P acceptance](../verification/milestone-p-closure.md).

The intended profile is an always-on Apple Silicon Mac mini with native macOS hosting, local PostgreSQL and macOS Keychain. It prefers subscription-backed inference with Codex as the initial provider. The profile defines operational preferences and preserves the reference workflow. Use `config/providers.json` with the configuration probe to select and validate this profile. Codex remains disabled until explicitly enabled. [Product architecture decision](../adr/0016-opinionated-defaults-and-architectural-independence.md)

| Area | Intended preference | Current implementation and evidence |
| --- | --- | --- |
| Host and service | Native macOS on an always-on Apple Silicon Mac mini, using native service management when implemented | Native ARM64 macOS is the development and scoped verification reference. The worker defaults to heartbeat. The separate [management draft](portable-hosting.md#management-candidate) has a foreground supervisor contract. Unattended acceptance and launchd integration are pending. |
| Persistence and secrets | Local PostgreSQL and macOS Keychain | PostgreSQL persistence and interactive native Keychain retrieval through operator tooling have scoped live evidence. Test has migrations 1 and 2 applied. Production remains unmigrated. The probe validates the legacy purpose-bound Keychain configuration; the .NET reader also passed both existing test-purpose reads interactively. Interactive operations keep their existing command paths. Unattended retrieval remains unverified. |
| Inference | Subscription-first with Codex preferred initially. Optional AWS Bedrock, Ergo and local inference. Commercial API access only within explicit budgets and grants. | Codex is the first implemented adapter. Discovery and earlier direct delegated execution have live evidence. Strict coordinated dispatch is denied. The native in-process test mechanism has offline evidence. C drafts optional loopback chat outside the default settings. F drafts advisory routing. The qualified engineering profile supports scheduled monetary dispatch with synthetic verification. A separately qualified paid service and live acceptance remain outstanding. |
| Context | Local repository context, architecture documentation and reviewed historical execution evidence. Optional AWS Context and MCP retrieval. | D drafts an opt-in local retrieval library with provenance and reviewed promotion. Integrated context assembly, external connectors and deployment acceptance remain planned. |
| Optimisation | Compare quality, latency and resource use within authorised options | Typed consumption and policy evidence exist. F drafts comparative ranking against reviewed synthetic fixtures. Operational benchmarking remains planned. |
| Governance | Conservative default deny with explicit grants and no automatic unauthorised spending | Policy and budget preflight exist. B implements atomic reservation and reconciliation. Monetary dispatch remains disabled pending preventive enforcement. |

An alternative profile may choose a Linux, Windows or container host, an approved secret backend, verified TLS to a remote PostgreSQL instance, local-first inference or no inference provider. The portable profile and probe can express these choices. A production adapter is available only where explicitly implemented. Each deployment must demonstrate the capabilities and security controls it requires. A selected profile grants no task permissions, disclosure authority or spending approval.

The [planned EC2 release pilot](portable-hosting.md#planned-ec2-release-pilot) uses server-side Bedrock and workspace identity. The native Mac mini reference profile keeps its subscription-first Codex configuration.

[Configuration and precedence](../configuration.md) · [Provider architecture](../architecture/providers.md) · [Platform targets](../architecture/platform-portability.md) · [Reference installation](../installation.md) · [Milestone A evidence](../verification/milestone-a-final.md)

Final Milestone I will measure observability CPU, memory, storage growth and query
overhead on this reference Mac mini against explicit workload and retention
budgets. Grafana, OpenObserve and Prometheus remain candidates; this profile
selects none. [Planned acceptance](../../ROADMAP.md#milestone-i--observability-platform)
· [Current context](../project-context.md)

The E managed-tool draft is available through explicit trusted library
composition. The reference profile has no managed-tool registration.
[Milestone E](../implementation/milestone-e.md)

## V02.8 routing scope

Subscription-first is a personal deployment preference. The general ranking policy is funding-neutral. The portable profile starts offline; production can explicitly select local-only, metered/prepaid-only or mixed qualified services, without a Codex executable or subscription account. [Configuration](../configuration.md#execution-and-spending)

## Real-world reference acceptance

V08.1 runs the control plane on the 24 GB native Apple Silicon Mac mini. The operator intends to use ChatGPT subscription and Amazon Bedrock remote inference. Routing between them requires separate eligible funding and disclosure grants. Local model serving remains optional. V08.2 exercises the same control plane as a full AWS EC2 deployment with secure remote CLI access. Neither environment has V03 live acceptance. [Target evidence register](../verification/v03-live-acceptance-register.md)
