# Orchestrix roadmap

<!-- BEGIN ORCHESTRIX PLATFORM ACCEPTANCE -->
Platform acceptance: [current evidence](docs/verification/platform-acceptance.md). Verified targets and outstanding native/hosted coverage are listed explicitly; the raw historical audit is retained separately from reconciled exact approvals.
<!-- END ORCHESTRIX PLATFORM ACCEPTANCE -->

<!-- BEGIN ORCHESTRIX P LOCAL READINESS -->

## Milestone P local integration review

The local database, TLS, environment-isolation, mounted-secret, and migration fault-recovery checks have recorded acceptance evidence. The milestone integration batch consolidates those receipts and reruns the existing offline regression. See [Milestone P readiness](docs/verification/milestone-p-readiness.md) for current counts, integrity status and the documented acceptance review. Earlier pending lists below must be read with this newer evidence. This does not declare every platform or external deployment verified.

<!-- END ORCHESTRIX P LOCAL READINESS -->


Test-integrity protection precedes the coordinated internal rebrand and README
onboarding, then Milestone P and its acceptance gates precede B–H. The local
gate, approved mechanical rebrand and onboarding are already present; do not
restart them. The approved recovery, runner correction and final local P.2
governance patches are also applied. Remote merge enforcement remains an H
gate. [Current decisions and evidence](docs/project-context.md) ·
[Historical foundation evidence](docs/verification/orchestrix-foundation.md)

| Milestone | Deliverable | Status |
| --- | --- | --- |
| A | PostgreSQL persistence, immutable migrations, scoped repositories, opt-in coordinator persistence and acceptance harness | **Accepted within test scope.** [Implementation](docs/implementation/08-milestone-a.md) · [Final evidence](docs/verification/milestone-a-final.md) |
| P | Platform and Provider Independence | **Local acceptance and protected admission recorded · hosted platform gates open** · [Scope](#milestone-p--platform-and-provider-independence) |
| B | Atomic budget accounting, reservations and reconciliation, durable scheduling and recovery | Planned |
| C | Native inference providers, with commercial APIs evaluated under explicit spending controls and optional AWS and local adapters | Planned |
| D | Context intelligence over repository and reviewed history, with optional AWS Context and MCP | Planned |
| E | Managed agents, explicitly authorised tools and verified execution containment, including Codex compatibility | Planned |
| F | Intelligent provider and model routing, multi-agent execution and independent verification | Planned |
| G | Dashboard, management API and unattended operation | Planned |
| H | Hardening, benchmarking and operator-approved public release | Planned |
| I | Integrated observability platform for cost, quality, drift and operations | Planned · final milestone after H |

## Milestone P – Platform and Provider Independence

Milestone P establishes explicit deployment configuration and demonstrates
two execution mechanisms through the shared coordinator. P.2 adds an
explicit fresh PostgreSQL lineage, a mounted secret backend and additive
verification. Local database and ARM64/x64 container acceptance is recorded. Both test-purpose
.NET Keychain reads passed. Protected initial-file admission is approved and reconciled. Hosted platform
acceptance remains open. [Publication readiness](docs/verification/milestone-p-publication-readiness.md). [P.2 implementation](docs/implementation/milestone-p.md#p2-portability-completion) ·
[P.2 verification](docs/verification/milestone-p2.md)

### Milestone P acceptance criteria

| Area | Evidence and remaining gate |
| --- | --- |
| Core and provider independence | Recorded P Core dependency and protected-baseline checks passed at that checkpoint; current final integrity evidence is tracked in the context. The test-only native transport needs no delegated runtime, model catalogue or subscription. |
| Typed configuration and policy | Static composition, purpose-bound credential configuration, explicit routing data and default-deny behaviour verified offline on ARM64 macOS. Ranking and task-level preferences remain planned. |
| Credentials and PostgreSQL | Legacy and portable selection, schema parity and migration transactions verified offline. Mounted secrets exercised on ARM64 macOS with synthetic files. Default/custom local PostgreSQL, local TLS/SCRAM, environment isolation, Linux mounted secrets and both interactive test-purpose .NET Keychain reads have scoped acceptance. External target-network and unattended credential access remain unverified. |
| Native and container deployment | ARM64 macOS offline and Linux ARM64/x64 application containers verified; x64 used emulation on the ARM64 reference host. Other native targets await hosted execution. Unattended services remain G work. |
| Test extensibility and CI | The approved six-platform matrix, portable Git protection and additional P.2 CI invocation are present. Saved local recovery-acceptance logs report the offline suites passing; the four initial protected additions are now exactly approved and reconciled. Hosted execution requires verified remaining plan capacity. Remote enforcement remains a mandatory Milestone H gate. |

Production native inference adapters remain in C. Managed tools and execution containment remain in E. [Provider architecture](docs/architecture/providers.md) · [Platform architecture](docs/architecture/platform-portability.md)

### Retrospective foundation and Milestone A audit

The [recorded audit](docs/implementation/milestone-p.md#retrospective-audit)
classifies Core contracts, provider adapters, credentials, database identities,
operator tools, tests, configuration and deployment assumptions. It removed
mandatory agent fields from native inference and centralised the legacy
identity map while preserving legitimate adapter behaviour and immutable SQL.
P closes only with evidence for its remaining platform and live gates; a static
dependency check or synthetic native transport does not establish them.

## Historical foundation

The initial implementation established the Apple Silicon development environment, ChatGPT authentication, Codex discovery and a direct agent adapter. The provider-independent foundation added execution modes, capability contracts, registry, static policy, budget preflight and a coordinator for one explicitly selected provider. These foundations support later milestones. They do not establish native inference, durable scheduling or successful policy-bound Codex execution. [Implementation history](docs/implementation/) · [Phase 7 checkpoint](docs/verification/phase-07-final.md) · [Codex evidence](docs/verification/phase-06-discovery.md)

## Accepted scope and remaining gates

Milestone A records 392 offline tests across nine solution projects, 48 live operational security assertions and 11 live persistence groups. No required checks failed or were skipped. The test database has migrations 1 and 2. Production remains unmigrated. Interactive native Keychain retrieval passed. Clean-install provisioning, unattended Keychain retrieval and same-user process isolation remain open. [Final acceptance](docs/verification/milestone-a-final.md)

Before monetary dispatch, the platform needs atomic reservations and reconciliation. Coordinated Codex dispatch remains gated on confirmed preventive controls. Routing must treat policy compatibility as mandatory and use trusted evidence for provider and model selection. Repository context and reviewed execution evidence come first. Transfers to external context services require authorisation.

The project is licensed under Apache-2.0. The repository remains private and public release requires explicit operator approval. [Licence](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md) · [Architecture and decisions](docs/architecture/overview.md) · [Security guidance](SECURITY.md)

## Implementation roadmap diagram

The diagram shows milestone order. Milestone A is accepted within test scope. Milestone P has offline evidence and open platform gates. Milestones B through I remain planned. Completed foundation work is not reset.

```mermaid
flowchart TB
    A["A · Persistence<br/>Accepted within test scope"] --> INTEGRITY["Test integrity · local gate present"]
    INTEGRITY --> BRAND["Approved internal rebrand and README onboarding · present"]
    BRAND --> PORT["P · Platform and Provider Independence<br/>Local native/container evidence · exact admission reconciled · hosted gate open"]
    PORT --> B["B · Atomic budget and scheduling"]
    B --> C["C · Native inference adapters"]
    C --> D["D · Context intelligence"]
    D --> E["E · Managed tools and containment"]
    E --> F["F · Routing and multi-agent execution"]
    F --> G["G · Management and unattended operation"]
    G --> H["H · Hardening, benchmarks and release"]
    H --> OBS["I · Integrated observability platform"]
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef partial fill:#eaf2ff,stroke:#3563a1,color:#14263f
    class A live
    class PORT,INTEGRITY,BRAND partial
    class B,C,D,E,F,G,H,OBS planned
```

## Milestones B–H delivery boundaries

The existing ADRs and detailed implementation contracts remain authoritative.
These planned deliverables extend them without replacing the typed profile,
execution, persistence or database-lineage designs.

| Milestone | Required deliverables and acceptance direction |
| --- | --- |
| B | Atomic budget and resource reservations, actual-use reconciliation, durable queues, leases, eligibility, deferral and crash recovery. Verify concurrent limits, idempotent settlement and uncertain dispatch recovery before enabling monetary execution. Keep subscription quota, usage credits and currency distinct. |
| C | Capability-dependent inference adapters for OpenAI, Anthropic, Gemini, Bedrock, Ergo, Azure, Vertex, Ollama, llama.cpp, vLLM and OpenAI-compatible endpoints. Verify each selected integration's authentication, model/capability contract, cancellation, redaction and accounting with synthetic tests and separately authorised live acceptance. No universal subscription or billing assumption. |
| D | Repository and reviewed-history retrieval first; provenance, freshness, permissions, ranking, context budgets and verified knowledge promotion. Evaluate quality and resource effects against equivalent tasks. AWS Context and MCP remain optional and external transfer requires authorisation. |
| E | Managed agent tools and delegated-runtime containment; verify filesystem, process, network, disclosure and external-effect limits across direct and indirect tool paths. Unsupported controls fail closed, including Codex's current gaps. |
| F | Evidence-driven routing, specialised multi-agent execution, independent deterministic verification, review and escalation. Compare eligible routes on versioned representative tasks; preserve rationale, uncertainty and human intervention evidence. No automatic paid fallback. |
| G | Basic operational dashboard, management API, task submission/status and unattended lifecycle. Verify authentication, shutdown, restart, health and the selected service credential backend. This is distinct from I's integrated cost, quality and drift platform. |
| H | Security hardening, representative benchmarks, release artifacts and licensing, recovery procedures, the remote governance gate and cryptographic readiness criteria below. Public release and visibility changes require explicit operator approval. |

## Milestone I – Observability platform

**Planned final milestone after H.** Earlier milestones may design and emit
portable telemetry. G retains its initial operational UI; H retains all release
and security obligations. No observability service is implemented by this plan.
Grafana, OpenObserve, Prometheus or a justified combination are candidates.
Select technology only through an explicit ADR comparing licensing, cost,
storage, retention, portability and operational burden; none is mandatory now.

| Deliverable | Measurable acceptance evidence required |
| --- | --- |
| Correlation and drill-down | Correlate job/task, invocation/attempt, provider, model and reported version across metrics, logs and traces. Every synthetic event with a known identity resolves from dashboard to the correct job and evidence; missing versions remain explicitly unknown. |
| Cost and capacity | Display estimates, reservations, actual charges, reconciliation differences, budgets, quota consumption, retries and cost per accepted task with explicit currencies, units, periods and denominators. Inject exact known charges, duplicates, late observations and unknown values; verify no double counting, exact reconciliation and visible unresolved accounting. Never infer currency from subscription percentages or credits. |
| Quality | Version quality gates and review policies; partition acceptance, success/failure, regressions and human intervention by task class and provider/model version. Inject known successes, gate failures and review reversals and verify all numerators, denominators and drill-down results. Provider success remains separate from accepted work. |
| Drift | Use versioned fixed evaluation baselines, recorded datasets/task mix and sample sizes. Define thresholds and minimum samples before evaluation; report insufficient data. Inject a known regression and intentional drift, verify detection, and exercise false-positive triage, investigation and authorised rollback procedures. Baseline changes require review and preserve prior comparisons. |
| Operations and alerts | Track latency distributions, queue depth/age, retries, CPU/memory/storage, service health and telemetry loss. Configure thresholds, evaluation windows and delivery targets. Inject faults and verify alert delivery, deduplication, recovery and acknowledgement against recorded expected outcomes and delivery deadlines. |
| Evidence protection | Redact at ingestion and export; enforce scoped access and configurable retention with durable, queryable historical evidence. Synthetic secret markers must be absent from telemetry, dashboards and alerts; verify denied access, expiry and approved evidence retrieval. Do not upload repository content or traces automatically. |
| Deployment and resource impact | Measure idle and representative-load CPU, memory, disk growth, ingestion/query latency and retention/storage cost on the reference Mac mini. Record workload, versions and before/after overhead; compare against explicit deployment budgets and document tuning and tradeoffs. Verify supported target deployments separately. |

All thresholds, sample minima, delivery deadlines, retention periods and resource
budgets must be explicitly set and recorded before their acceptance runs; values
are unresolved, not invented defaults. Use synthetic/injected known events for
deterministic checks. Live integrations and external spend retain their existing
authorisation boundaries. See [planned architecture](docs/architecture/diagrams.md#planned-end-state)
and [durable context](docs/project-context.md).

## Mandatory public release governance gate

GitHub repository-level enforcement is deferred until public release
because the current private repository plan does not support the
required branch protection and ruleset features.

During private development, deterministic local verification and
explicit operator approval remain mandatory. Local verification
must not be represented as equivalent to remote merge enforcement.

Public release is not complete until:

- [ ] The operator explicitly authorises public visibility.
- [ ] Repository rulesets and branch protection are activated.
- [ ] Direct implementation-agent pushes to main are prohibited.
- [ ] Trusted integrity and regression checks are mandatory.
- [ ] Required check publishers are independently verified.
- [ ] Agent and operator approval identities are separated.
- [ ] Exact-change human approval is verified end to end.
- [ ] Approval withdrawal and stale approval handling are verified.
- [ ] Unauthorised protected test changes demonstrably cannot merge.
- [ ] Legitimate additive tests can be introduced without weakening
      existing behavioural contracts.
- [ ] Governance self-modification and bypass attempts are tested.
- [ ] Third-party licensing and security audits are complete.

These are mandatory Milestone H acceptance criteria.

## Cryptographic agility and post-quantum readiness

Cryptographic agility is a permanent architectural requirement.
Implementation must use maintained standards-compliant libraries
rather than custom cryptographic algorithms.

### Requirements by milestone

- [ ] **Milestone B:** Preserve algorithm-independent and versioned
  persistent security formats where applicable.
- [ ] **Milestone C:** Assess provider transport cryptographic
  capabilities and limitations.
- [ ] **Milestone D:** Classify sensitive context and its required
  confidentiality lifetime.
- [ ] **Milestone E:** Establish cryptographic policy, capability
  discovery and downgrade prevention where applicable.
- [ ] **Milestone F:** Support upgradeable authentication and
  secure communication between distributed agents.
- [ ] **Milestone G:** Support upgradeable API transport security,
  authentication and signing mechanisms.
- [ ] **Milestone H:** Complete the cryptographic inventory,
  post-quantum readiness assessment and migration strategy.

### Milestone H acceptance criteria

- [ ] Produce a Cryptographic Bill of Materials (CBOM).
- [ ] Identify RSA, elliptic-curve and other quantum-vulnerable
  public-key cryptographic dependencies.
- [ ] Assess harvest-now, decrypt-later exposure.
- [ ] Assess ML-KEM, ML-DSA and SLH-DSA support.
- [ ] Assess standardised hybrid post-quantum TLS support.
- [ ] Verify platform and cryptographic backend capabilities.
- [ ] Verify mandatory cryptographic policy enforcement.
- [ ] Verify resistance to unauthorised algorithm downgrades.
- [ ] Document key rotation and cryptographic migration procedures.
- [ ] Document external provider and infrastructure limitations.
- [ ] Publish accurate cryptographic support and compatibility claims.

Post-quantum readiness must not introduce mandatory platform-specific
dependencies or prevent operation in compatible classical environments
unless explicitly required by deployment security policy.

See [architectural decision](docs/adr/0020-cryptographic-agility-and-post-quantum-readiness.md).
