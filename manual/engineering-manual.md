# Confluxor V1 Engineering Manual

## 1. Architecture and scope
This full reference edition restores the 15 December manual at page-level fidelity. Each chapter opens with current contract updates, then its complete original detailed pages with source-delta warnings and specific corrections. Historical body text is retained intentionally; the correction banner and current chapter take precedence for changed behavior. Source comparison identifies changed linked files, not exhaustive semantic recertification.
Confluxor is a provider-agnostic AI engineering orchestration control plane, not a model host or an unrestricted automation robot. Its job is to translate authorized work into durable, governed execution, evidence and separately approved delivery. V1 is simplified local and managed engineering; V2 distributed/hybrid, V3 AI PR gates and V4 continuous AI engineering remain roadmap work.

@diagram architecture

The control plane owns identity, policy, source capture, durable scheduling and accounting. The CLI and optional portal are clients, not independent authorities. The Worker implements the management API and execution composition; Core owns platform-neutral contracts; PostgreSQL stores authoritative state and evidence; adapters supply provider or work-source operations. The host assembles approved dependencies. Frontend state does not grant execution, spend or publication authority.

| Repository area | Responsibility |
| --- | --- |
| src/Confluxor.Core | Contracts, policy, scheduling, engineering lifecycle, review and financial semantics |
| src/Confluxor.Worker | Management API, hosted workflows, execution and provider transport |
| src/Confluxor.Persistence.PostgreSql | Transactional authority, migration lineage, recovery and evidence |
| src/Confluxor.Providers.* | Provider adapters and provider-specific boundaries |
| tools/ConfluxorHost and tools/ConfluxorCli | Native composition, installation, command-line client |
| frontend and tests | Optional console and verification suites |
| docs, milestones, governance | Decisions, requirements, receipts and gates |

@include docs/current-status.md

## 2. Installation and operations
Use a disposable or approved development environment, not a running production pilot. Check the target OS and platform before changing dependencies. The Apple Silicon bootstrap is not the Windows/Linux install path. A portable configuration probe is not a server health or live provider test.

```
git clone https://github.com/Confluxor/confluxor.git
cd confluxor
python3 -I -B scripts/check-portable.py check
```

On the supported native macOS development path, use the non-installing check first. Install or start services only if the owner or administrator has authorized the environment. Existing compatible dependencies should be reused; no production DB or user profile should be replaced for a fixture test.

@include docs/installation.md#Prerequisites
@include docs/installation.md#Reference tool requirements
@include docs/installation.md#Install or check dependencies
@include docs/installation.md#Native startup
@include docs/installation.md#Database integration
@include docs/installation.md#Developer verification

For service setup, upgrades, signing, notarization, rollback and different OS targets consult the distribution and recovery chapters. Never assume a built artifact is an approved installer.

@refs docs/deployment/distribution.md docs/deployment/portable-hosting.md docs/deployment/portable-postgresql.md docs/deployment/recovery.md docs/architecture/platform-portability.md

## 3. Authority and governance
Identity is established by protected local OS-account sessions or explicitly authenticated managed sessions. Authorization is scoped to the operation, current principal and workspace/project/task revisions; a GitHub display name cannot authorize a local user. A caller cannot manufacture a grant, spend cap, review or publication approval. Ordinary personal use does not require continuous administrative access.

@diagram authority

| Boundary | Verification |
| --- | --- |
| Session and membership | Authenticate principal; check eligible workspace, project and current revisions |
| Provider and funding | Approved recipient, model, account, credential scope and bounded grant |
| Source and change | Capture exact authorized revision, isolated writable scope and candidate digest |
| Evidence and review | Independent review bound to candidate; retain checks and findings |
| Delivery | Exact interactive approval, separate draft publication, reconciliation, independent merge |

Governance records are durable. The older private V1 autonomous profile is not a public contributor permission; check current maintainer instructions and active rules. Stop rather than bypass an unresolved custody, permission, approval or CI failure. Preserve protected tests and migration checksums. No contributor self-approves spending, production deployment, signing, merge or release. Follow the proposed Confluxor Public License 1.1 and ICLA/CCLA 1.1 package, AI-use policy and third-party attribution. The approved package permits compliant customer-directed inference, including Claude, when account terms and data settings meet the exact licence conditions; it does not allow independent reuse, training or improvement by excluded providers. No external contribution may merge before owner verification of applicable rights, identity and exact PR head. Signature collection begins only after the owner tests private receipt, identity challenge and storage. The owner chose internal review, not external legal certification. See the exact legal documents; this is workflow guidance, not a legal opinion.

@refs CONTRIBUTING.md AGENTS.md docs/operating-rules.md docs/governance.md docs/development/session-initialization.md docs/legal/README.md docs/legal/cla/AI-USE.md docs/legal/cla/SIGNING-PROCEDURE.md docs/adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md

## 4. Engineering workflows
### Migration from the original Build description
The earlier manual described one revision and an offline-only stock profile. The current generated Build path supports up to eight explicitly sealed rounds, governed compact replacements, bounded review history, per-candidate checks, predecessor continuation and excerpt context. Imported task profiles may select qualified personal subscription/metered execution and an authorized draft target. These are not blanket entitlements. Compare the original pages 37-43 with the current policy below; older diagrams are retained with superseded labels.
Imported work has an authorized issue revision and assignment. Analyze, Assist and Build differ in side effects: analysis and guided help do not silently become source writes; Build requires explicit policy, source capture and capacity. An incomplete requirement must stop for clarification. Retain the event, answer and revision; a changed issue cannot inherit an approval for a different intent.

@diagram build

@include docs/architecture/build-lifecycle-current.md

Two disjoint author partitions are a bounded supported decomposition, not universal arbitrary-agent orchestration. Final candidate approval is not GitHub merge authority. When a pre-review check is unavailable or a required check fails, record the outcome and resume only through a permitted transition.

@refs docs/verification/build-lifecycle-phase0.md docs/verification/build-lifecycle-phase1a.md docs/deployment/stock-draft-publication.md docs/deployment/personal-managed-engineering.md

## 5. Scheduling and inference
### Reference-envelope changes
The old 30-second, 16,384-byte subscription example and CountTokens-only metered example were specific historical envelopes. The selected personal Build route can permit up to 786,432 serialized input bytes and a qualified subscription transport up to 900 seconds. Stage and route limits, lease, grant and provider qualification impose the effective lower bound. The dedicated metered receiver has separate local-accounting and remote-count paths: the latter fences CountTokens and Converse; the former validates the qualified local bound and fences only Converse. Never interpret a configured maximum as a grant. The original reservation stays held when usage or debit is unresolved.

@refs docs/deployment/metered-local-token-accounting.md docs/deployment/dedicated-provider-sender.md docs/verification/v03-provider-contracts.md
Select execution routes through the sealed policy and effective provider, model, funding and capacity constraints. Local compute and subscription or metered inference are separate resources. A capability listing is not a valid grant. Bound inputs before dispatch, settle durable use from the evidence of actual effects, and do not blindly retry an ambiguous transmission.

@diagram funding

@include docs/architecture/providers.md#Registration and lifecycle
@include docs/architecture/providers.md#Capabilities and execution modes
@include docs/architecture/providers.md#Selection and accounting
@include docs/deployment/dedicated-provider-sender.md#Permit custody and settlement
@include docs/deployment/dedicated-provider-sender.md#Personal qualification recovery
@include docs/configuration.md#Execution and spending

Use a qualified provider-specific route and keep provider credentials outside prompt content and source. A denied or uncertain stage can have different recovery requirements from a never-sent stage. Preserve original reservation and settlement evidence. AWS Context is a separate post-V1 item, not Bedrock inference or hosted Team deployment.

@refs docs/deployment/dedicated-provider-sender.md docs/deployment/qualified-inference-gateway.md docs/deployment/metered-local-token-accounting.md docs/deployment/managed-global-funding.md docs/deployment/managed-stop-policy.md docs/adr/0050-provider-control-boundary-for-bounded-live-inference.md

## 6. Persistence and data model
### Added lifecycle persistence
The original schema diagrams intentionally remain available at their original migration baseline. Read current MigrationCatalog and PostGreSQL implementation for the actual integrated schema. Migrations 1057 and 1058 account for the execution-time and serialized input-limit changes; 1061/61 records per-candidate verification. Newer admitted-stage/review renewals, continuation and candidate checks add durable records rather than treating previous evidence as mutable. Never apply a historical schema diagram as an instruction to downgrade or rewrite migration history.

@refs src/Confluxor.Persistence.PostgreSql/Migrations/MigrationCatalog.cs src/Confluxor.Persistence.PostgreSql/PostgreSqlAdmittedBuildReviewRenewal.cs src/Confluxor.Persistence.PostgreSql/PostgreSqlAdmittedBuildStageRenewal.cs src/Confluxor.Persistence.PostgreSql/PostgreSqlBuildCandidateChecks.cs
PostgreSQL persists identities, grants, projects, tasks, intents, runs, leases, stage dispatch and settlement, approvals, manifests and publication observations. Treat application state and external effect records as one recovery problem: transactions make local mutations durable, not remote effects magically atomic. Preserve immutable migration lineage and check schema compatibility before upgrade or restore.

@include docs/architecture/database-security.md#Application connection boundary
@include docs/architecture/database-security.md#Migration execution boundary
@include docs/architecture/database-security.md#Application schema privileges
@include docs/deployment/recovery.md#PostgreSQL and uncertain work

| Record group | Key questions for debugging |
| --- | --- |
| Task and intent | Which workspace, assignment, revision, operation and source seal? |
| Execution | Which run, stage, lease, dispatch, candidate and review digest? |
| Funding | Which grant, reservation, actual use, settlement and remaining allowance? |
| Delivery | Which candidate, approved base, approval digest, remote repository and observed PR? |
| Recovery | Which durable state was restored, what external effects were confirmed, what is still uncertain? |

@refs src/Confluxor.Persistence.PostgreSql docs/deployment/recovery.md docs/deployment/portable-postgresql.md docs/architecture/database-security.md

## 7. Worked engineering and HTTP journey
Use the CLI for the normal user journey; the same management service serves the portal. The route directory later in this manual is a source-registration index, not an OpenAPI contract. Check handler DTOs, authorization, operation IDs, revisions, status codes and errors before calling an endpoint. Never construct a request based solely on a route path.

@include docs/getting-started.md#Review the first task

### HTTP request sequence (source-derived navigation)
The following routes are registered by the engineering API at the baseline. Use the linked handlers for exact payloads and validation; the table is not a complete protocol spec. Each state transition must bind the authorized workspace, current task, operation and revision.

| Request / route | Input and result boundary |
| --- | --- |
| POST /api/v1/workspaces/{workspace:guid}/engineering/intents | Admit exact authorized intent. Use current project/profile revision, task revision or approved prompt; record returned identifiers. |
| POST /api/v1/workspaces/{workspace:guid}/engineering/intents/{operation:guid}/source | Capture source for the admitted operation. Validate expected run and pinned source. |
| POST /api/v1/workspaces/{workspace:guid}/engineering/intents/{operation:guid}/execute | Execute only the admitted intent with eligible authority and capacity. |
| GET engineering run route + /graph or /output | Read durable graph and result under scoped run authority. Inspect blocks and clarification. |
| GET run route + /candidate or /candidate/review | Inspect exact candidate and its retained review. |
| GET run route + /candidate/publication | Inspect publication status and evidence. |
| POST run route + /candidate/publication/{digest}/approve | Bind explicit approval to exact manifest and digest. |
| POST run route + /candidate/publication/{digest}/publish or /reconcile | Separate delivery effect or reconciliation, never automatic merge. |

@refs src/Confluxor.Worker/Management/EngineeringWorkflowApi.Intents.cs src/Confluxor.Worker/Management/EngineeringWorkflowApi.LocalExecution.cs src/Confluxor.Worker/Management/EngineeringWorkflowApi.cs

Illustrative request sequence: authenticate and select workspace; list projects and profiles; list tasks or import and authorize current revision; admit the intent; capture source; execute; read durable run and clarification state; inspect candidate and manifest; approve the exact revision; publish a draft only under separate authority. Read current state before retries. Use the operation ID from the admitted intent, not a reused arbitrary ID. Keep metered and live recipient operations disabled unless separately authorized.

@refs tools/ConfluxorCli/CommandHelp.cs src/Confluxor.Worker/Management/EngineeringWorkflowApi.Source.cs src/Confluxor.Worker/Management/WorkspaceApi.cs docs/deployment/stock-draft-publication.md

## 8. Installation API contracts
Installation authority is distinct from an engineer's workspace authority. The operator owns installation-level policy, provider registration, credential references, TLS and identity trust, funding allocation, stop policy and recovery. Workspace-level policy may narrow an installation contract but may not manufacture new provider eligibility or funding. Read current revision before any mutation; use operation-bound receipts for retries.

| Surface | Contract to verify |
| --- | --- |
| Provider configuration | Eligibility, model capabilities, quota, route and reference identity |
| Credential references | Scoped reference and epoch; do not expose credential content |
| Funding and stop policy | Allocation, member allowance, reservation, actual settlement, conservative stop |
| Trust cutover | Approved configuration and verified trust chain, recovery and rollback |
| Install readiness | Environment-specific checks and explicit operator evidence |

@refs src/Confluxor.Worker/Management docs/deployment/management-oidc-cutover.md docs/deployment/management-tls-cutover.md docs/deployment/provider-credential-references.md docs/deployment/managed-global-funding.md docs/deployment/managed-stop-policy.md

## 9. Observability API contracts
Report scoped, attributable state rather than implying successful outcomes from a completed job. Distinguish engineering attempts, accepted candidates, rejected reviews, blocked runs, incident signals, token or monetary usage and publication results. Run cursors and time windows are not identity; access controls and retention apply to diagnostic queries. Use structured diagnostics without secrets or unauthorized source.

| Signal | Action |
| --- | --- |
| Run and stage state | Identify blocked transition or ambiguous effect; inspect recorded IDs and timestamps |
| Funding | Compare reservation, attested debit, settlement and allowance; investigate discrepancies |
| Quality | Review check results and findings at the exact candidate; do not equate warning with pass |
| Delivery | Reconcile uncertain remote observation; preserve exact approved manifest |
| Recovery | Verify restored durable state, authority and pending effect before reopening execution |

@include docs/verification/v04-observability-contracts.md#Event catalog
@include docs/verification/v04-observability-contracts.md#Clocks and causality
@refs docs/verification/v04-observability-contracts.md docs/verification/v04-dashboard-queries.md docs/verification/v04-financial-observability.md docs/verification/v04-alerting.md docs/verification/v04-security-and-retention.md

## 10. HTTP endpoint directory
The following inventory is generated from current C# MapGet/MapPost/MapPut/MapDelete/MapPatch registrations in Worker management. Constant or concatenated route expressions are preserved when not trivially resolvable. This is a navigation catalogue, not proof that all routes are enabled in every profile; handler source and configuration determine the effective contract. Source links identify registration files.

@routes

## 11. Command-line reference
This directory is generated from the current CLI help catalogue. Parameters are placeholders, not live credentials. R = read; W = write; E = encoder-backed write; I = interactive confirmation; X = execution; S = session control; T = prompt-only; L = launcher. The catalogue includes forms but does not authorize effects. Run offline help for exact option placement and supported syntax. Do not paste tokens into arguments or logs.

@cli

@refs tools/ConfluxorCli/README.md tools/ConfluxorCli/CommandHelp.cs

## 12. Worker settings
The original eight-page dictionary includes dependency rules, default behavior, pair semantics and parser conditions that the brief name inventory alone cannot express. It is retained below in full. For settings whose linked files changed, resolve the current parser with the source links in the reconciliation register; no historical value authorizes an external effect.
Configuration composes approved settings, policy and credentials. Example values or draft profile settings are not guaranteed supported deployment values. Do not treat a workstation config as authority for remote execution. Inspect the effective configuration without disclosing tokens, database credentials or private source.

@include docs/configuration.md#Precedence and enforcement
@include docs/configuration.md#Worker and provider enablement
@include docs/configuration.md#PostgreSQL
@include docs/configuration.md#T04 Build backend configuration
@include docs/configuration.md#T05 publisher isolation
@include docs/configuration.md#Optional T06 clients (scoped local acceptance)

The next inventory lists literal CONFLUXOR_ names in Worker source. It intentionally omits raw configuration values and does not claim every key is required. Consult the parser and validation paths.

@settings

@refs config/providers.json src/Confluxor.Worker/appsettings.json docs/configuration.md docs/deployment/default-profile.md

## 13. Verification and regression testing
Test the exact claimed behavior with independent evidence. Test source changes with focused checks, then affected suites and the mandatory CI. Existing tests and governance assets are protected: a failing assertion is not permission to weaken it. Keep live inference and external effects out of default tests; use controlled fixtures. Record full commit, tree, environment, command, exit status, test counts, limitation and failing evidence.

```
python3 -I -B scripts/check-portable.py check
bash scripts/verify-milestone-offline.sh
```

On 27 December the mandatory ruleset was active on main and dev, with nine required status checks and no bypass actors in that ruleset. Offline verification jobs reported compilation failure (missing Confluxor.Cli reference) and independent test failure (missing CONFLUXOR_CLI environment variable). Other jobs were pending at inspection. CI restoration is a separate workstream; this manual does not certify green CI or effective PR review protections. Check the live rules and PR runs before merge.

@refs CONTRIBUTING.md docs/verification/local-portable-acceptance.md docs/verification/build-lifecycle-phase1a.md docs/audit/v1-qualification-contracts.md docs/verification/platform-acceptance.md

## 14. Release plan and GitHub scope
Public source visibility has occurred, but V1 is not released. V09 and V09.1-V09.3 are accepted historical scopes, not blanket claims for the current tree. V10 documents and inventories; V11 verifies strict governance and freeze; V12 independently assesses the exact candidate; V12.1 completes practical external acceptance; V13 covers final distribution and explicit release. Any changed candidate must reconcile applicable evidence. The target release date is conditional; no calendar date authorizes publication.

Issue #50 closed after the real fix in PR #60 was merged on 25 December. The journey included a verified candidate, independent review and exact approval; three review warnings remained. It is not closure of #55 or #56. The live issue register owns current assignment and state. At the snapshot, remaining blockers included #42-49, #51-52, #55-56. Pre-V1 #20-22, #40, #54 and #59 were open. #57 automatic draft publication and #58 AWS Context are post-V1.

@diagram release

@refs ROADMAP.md CHANGELOG.md docs/release-notes-v1.md milestones/00-index.md milestones/milestone-v11-execution.md milestones/milestone-v12-execution.md milestones/milestone-v12.1-execution.md milestones/milestone-v13-execution.md

## 15. Acceptance register
The original individual milestone acceptance predicates, not only their IDs, appear in the detailed reference below. The V12.1 transfer matrix and current status provide the current gate boundary; a linked historical predicate is not an accepted result. The original pages remain searchable and their original row links are preserved to the pinned revision.
Track implementation, deterministic verification, local infrastructure, native verification, provider qualification, live provider acceptance, live deployment acceptance and public release eligibility separately. A scoped historical pass is evidence at its recorded revision only. The latest integrated source does not establish the entire real Mac and EC2 Team pilot, credential/provider qualification, shared concurrent operation, distribution or release.

The register and V12.1 transfer matrix preserve individual predicates and evidence. The following source-derived directory lists exact acceptance IDs and original requirements from the matrix; historical dispositions are not re-certified here.

@acceptance

@refs docs/verification/v03-live-acceptance-register.md docs/audit/v12.1-acceptance-transfers.csv docs/audit/v1-qualification-contracts.md milestones/milestone-v12.1-execution.md

## 16. Requirements and decisions
Use the requirement ID to locate the full row, dependencies, revision, verification results and evidence in the canonical matrix. The index below preserves original intent and current recorded disposition fields; old names or references in the matrix are historical, not today's source paths. Do not infer compliance from a requirement being listed. Review the relevant ADR before changing an invariant and record decisions in the repository.

@requirements

@adrs

@refs docs/audit/v1-requirements-matrix.csv docs/adr docs/project-context.md docs/README.md
