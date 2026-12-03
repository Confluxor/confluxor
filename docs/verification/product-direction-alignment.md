# Product direction alignment verification

Historical coverage audit. Its counts and then-pending work describe that
checkpoint. The [canonical context and full current coverage](../project-context.md#documentation-coverage)
supersede its status inventory without changing the recorded evidence.

This documentation-only audit starts from the tracked Markdown inventory returned by `git ls-files -- '*.md'`. Review covered root policy and attribution documents, every existing ADR, current architecture, provider, configuration and installation guides, each implementation and verification checkpoint, and the nested PostgreSQL runbook. The source cross-check covered Core contracts and project references, the smoke CLI composition, the worker entry point, the provider scaffold, PostgreSQL connection and migration boundaries, reference scripts and fixture project placement. It informs the planned retrospective code audit without closing any Milestone P acceptance criteria.

## Coverage totals

| Measure | Result |
| --- | --- |
| Tracked Markdown discovered and reviewed | 75 of 75 |
| Existing tracked Markdown modified | 26 |
| Existing tracked Markdown retained unchanged | 49 |
| New Markdown delivered | 4 |
| Total Markdown files added or modified | 30 |
| Existing ADRs reviewed | 15 |
| Existing ADRs updated | 0001, 0002, 0003, 0007, 0012, 0014, 0015 |
| Superseding decision | ADR 0016 clarifies ADR 0002 and extends ADR 0015. It scopes reference assumptions in ADRs 0001 and 0003. |
| Existing Mermaid diagrams discovered, reviewed and updated | 22 of 22 |
| New Mermaid diagrams | 2 |
| Final Mermaid inventory | 24 total, including 15 inline in README |
| Standalone architectural assets inventoried | 0 tracked SVG, SVGZ, PNG, JPEG, Draw.io, PlantUML, Graphviz, Mermaid or other common diagram/image files |
| Standalone assets requiring subsequent updates | None |

## Validation

| Check | Result |
| --- | --- |
| `git diff --check`, Markdown fences and changed-file whitespace | Exit 0. |
| Relative file and section links, documentation references, ADR numbering and roadmap order | Exit 0. Checked 528 relative file and section references across 79 Markdown files, including the new documents. |
| Mermaid structure and grammar | Exit 0. The existing local Mermaid parser accepted all 24 blocks. Syntax-only Node parsing adapts DOM label sanitation and leaves the grammar intact. Visual rendering was outside this check. |
| Scope | Exit 0. Only Markdown changed, outside the protected licensing Markdown. No staged changes. |
| Migration 1 SHA-256 | `da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8` matched. |
| Migration 2 SHA-256 | `6561a864038f48d92bdb6470eb148b5fc0a48e58314c33e44f4500ab1ca24021` matched. |

No application build or regression run was required. No PostgreSQL or Keychain access, dependency installation, live inference, provisioning, external spending or repository visibility change occurred.

## Remaining scope

No unresolved inconsistency between the reviewed current architecture documents and roadmap was identified. Historical records retain their checkpoint scope and can report then-pending work. Current gaps include profile resolution, independent contract acceptance across two mechanisms, cross-platform and remote database verification, unattended credentials, same-user isolation, clean-install database acceptance and strict coordinated Codex containment. [Milestone P acceptance criteria](../../ROADMAP.md#milestone-p-acceptance-criteria) · [Milestone A evidence](milestone-a-final.md) · [Current provider boundary](../providers/codex.md#coordinated-smoke-execution)

## Tracked Markdown coverage

| File | Result | Scope reviewed |
| --- | --- | --- |
| `AGENTS.md` | Updated | Authoritative default and independence requirements, reporting and protected rules. |
| `CHANGELOG.md` | Updated | Unreleased alignment entry and historical change sequence. |
| `CONTRIBUTING.md` | Updated | Contributor boundaries and existing fixture workflow. |
| `README.md` | Updated | Landing page, capability matrix, original profile and 14 existing diagrams plus one new. |
| `ROADMAP.md` | Updated | Milestone order, retrospective audit and future acceptance criteria. |
| `SECURITY.md` | Updated | Provider-neutral authorisation and portable security invariants. |
| `THIRD-PARTY-NOTICES.md` | Retained | Protected licence inventory and attribution scope. |
| `docs/README.md` | Updated | Documentation navigation for profiles, provider architecture and evidence. |
| `docs/adr/0001-dotnet-and-postgresql.md` | Updated | Reference tooling scope and subsequent PostgreSQL acceptance. |
| `docs/adr/0002-subscription-first-providers.md` | Updated | Explicit superseding clarification on subscription-first and optional Codex. |
| `docs/adr/0003-codex-discovery-and-execution.md` | Updated | Codex-specific decision and narrower product scope. |
| `docs/adr/0004-quota-and-cost-accounting.md` | Retained | Distinct quota, reset grants, usage credits and monetary accounting. |
| `docs/adr/0005-security-and-spending.md` | Retained | Security, sandbox and spending invariants. |
| `docs/adr/0006-provider-independent-context.md` | Retained | Provider-independent optional context and external transfer authorisation. |
| `docs/adr/0007-evidence-based-routing.md` | Updated | Mandatory eligibility before configurable route ranking. |
| `docs/adr/0008-explicit-tool-authorisation.md` | Retained | Tool authorisation and verified preventive controls. |
| `docs/adr/0009-context-orchestration.md` | Retained | Planned provider-independent context and reviewed knowledge. |
| `docs/adr/0010-execution-modes.md` | Retained | Two mode values and three execution mechanisms. |
| `docs/adr/0011-provider-registry.md` | Retained | Explicit registrations, runtime observations and registry ownership. |
| `docs/adr/0012-budget-policy.md` | Updated | Deterministic preflight, monetary dispatch prohibition and current milestone mapping. |
| `docs/adr/0013-execution-coordinator.md` | Retained | Coordinator ordering, exact scope, one attempt and opt-in durable intent. |
| `docs/adr/0014-postgresql-persistence.md` | Updated | PostgreSQL security scope, immutable migrations and portable deployment intent. |
| `docs/adr/0015-hardware-and-platform-independence.md` | Updated | Portability decision and expanded Milestone P. |
| `docs/architecture/database-security.md` | Updated | Reference security controls and current test acceptance. |
| `docs/architecture/diagrams.md` | Updated | Eight existing diagrams updated and configuration diagram added. |
| `docs/architecture/overview.md` | Updated | Component-oriented architecture, scoped evidence and ADR navigation. |
| `docs/architecture/platform-portability.md` | Updated | Platform targets, abstraction and deployment evidence. |
| `docs/configuration.md` | Updated | Current configuration and target preference resolution. |
| `docs/getting-started.md` | Retained | Reference onboarding and planned other paths. |
| `docs/implementation/01-environment.md` | Retained | Historical initial environment and bootstrap. |
| `docs/implementation/02-authentication.md` | Retained | Historical subscription authentication and evidence scope. |
| `docs/implementation/03-discovery.md` | Retained | Codex discovery and sensitive output handling. |
| `docs/implementation/04-codex-adapter.md` | Retained | Initial Core contracts and adapter implementation. |
| `docs/implementation/05-documentation.md` | Retained | Initial documentation and subsequent independent checks. |
| `docs/implementation/06-live-verification.md` | Retained | Historical direct adapter execution and current CLI denial. |
| `docs/implementation/07.1-execution-contracts.md` | Retained | Execution-mode and descriptor implementation checkpoint. |
| `docs/implementation/07.2-provider-registry.md` | Retained | Static metadata, lazy activation and registry ownership. |
| `docs/implementation/07.3-execution-policy.md` | Retained | Static grants, preventive controls and policy profiles. |
| `docs/implementation/07.4-budget-policy.md` | Retained | Funding categories and deterministic budget decisions. |
| `docs/implementation/07.5-execution-coordinator.md` | Retained | Coordinator ordering, deadlines, acceptance and funding boundary. |
| `docs/implementation/07.6-codex-coordinator.md` | Retained | Explicit Codex smoke composition and current live eligibility. |
| `docs/implementation/07.7.2-policy-clarification.md` | Retained | Execution mechanism and policy-binding distinctions. |
| `docs/implementation/08-milestone-a.md` | Updated | Accepted persistence baseline and link to retrospective audit. |
| `docs/implementation/08.1-persistence-contracts.md` | Retained | Historical persistence contract, transaction and accounting boundaries. |
| `docs/implementation/08.2-database-security.md` | Retained | Historical dedicated local database setup. |
| `docs/implementation/08.3.1-npgsql-infrastructure.md` | Retained | Purpose-bound driver pools, secret injection and transport. |
| `docs/implementation/08.3.2-migration-infrastructure.md` | Retained | Embedded migration catalog, runner and explicit CLI boundary. |
| `docs/implementation/08.3.3-initial-schemas.md` | Retained | Historical initial schema scope and live test plan. |
| `docs/implementation/08.3.4-live-verification.md` | Retained | Historical populated-database verification implementation. |
| `docs/installation.md` | Updated | Reference installation limitations and alternate target evidence. |
| `docs/providers/codex.md` | Updated | Adapter protocol, controls and evidence linked to shared architecture. |
| `docs/troubleshooting.md` | Updated | Worker and provider scaffold troubleshooting. |
| `docs/verification/foundation-update.md` | Updated | Foundation evidence retained with current roadmap link. |
| `docs/verification/milestone-a-final.md` | Updated | Final test acceptance preserved with roadmap sequence clarification. |
| `docs/verification/milestone-a.md` | Updated | Earlier acceptance status dated by checkpoint and linked to final result. |
| `docs/verification/phase-04.md` | Retained | Historical synthetic adapter verification. |
| `docs/verification/phase-06-discovery.md` | Retained | Historical live discovery and direct delegated execution evidence. |
| `docs/verification/phase-07-final.md` | Retained | Final coordinated rejection and offline regression evidence. |
| `docs/verification/phase-07.1.md` | Retained | Offline capability contracts and mode rejection. |
| `docs/verification/phase-07.2.md` | Retained | Offline static registry and lifecycle evidence. |
| `docs/verification/phase-07.3.md` | Retained | Offline authorisation and runtime-independent policy evidence. |
| `docs/verification/phase-07.4.md` | Retained | Offline accounting, funding and quota rules. |
| `docs/verification/phase-07.5.md` | Retained | Offline coordinator gates, deadlines and single dispatch. |
| `docs/verification/phase-07.6.md` | Retained | Offline smoke wiring and scoped live status. |
| `docs/verification/phase-07.7.1-security-audit.md` | Retained | Codex-specific preventive control and policy-binding gaps. |
| `docs/verification/phase-07.7.2.md` | Retained | Offline policy compatibility and fail-closed cases. |
| `docs/verification/phase-08.1.md` | Retained | Offline Core persistence contract and historical integration scope. |
| `docs/verification/phase-08.2.md` | Retained | Historical PostgreSQL security evidence and offline fixtures. |
| `docs/verification/phase-08.3-live.md` | Retained | Historical operator migration checkpoints and credential verifier failures. |
| `docs/verification/phase-08.3.1.md` | Retained | Offline Npgsql connection scope and subsequent operator evidence. |
| `docs/verification/phase-08.3.2.md` | Retained | Offline migration planning, locking and replay evidence. |
| `docs/verification/phase-08.3.3.md` | Retained | Offline initial schema verification. |
| `docs/verification/phase-08.3.4.1.1.md` | Retained | Historical preflight fix and then-pending live checks. |
| `docs/verification/readme-onboarding.md` | Retained | Recorded reference onboarding and offline scope. |
| `scripts/postgresql/README.md` | Retained | Operator-only macOS PostgreSQL workflow and test acceptance. |

## New Markdown coverage

| File | Scope reviewed |
| --- | --- |
| `docs/adr/0016-opinionated-defaults-and-architectural-independence.md` | New governing decision and earlier ADR relationships. |
| `docs/architecture/providers.md` | Provider lifecycle, composition, accounting, capabilities and contract tests. |
| `docs/deployment/default-profile.md` | Original preferences, current evidence and alternate profile examples. |
| `docs/verification/product-direction-alignment.md` | Audit scope, inventory and validation evidence. |
