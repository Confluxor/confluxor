# Confluxor V1 Contributor Onboarding Handbook

## 1. Start here - shared foundation
All contributors read chapters 1-14, then their assigned workstream. This handbook is public pre-release guidance, not an assignment, employment agreement, provider grant or release approval. The founder/maintainer confirms individual scope and accepts work. Standby contributors prepare and read; do not start assigned delivery until activated.

Confluxor is a governed AI engineering orchestration control plane. Its value is the combination of source authority, independent review, financial constraints and verifiable evidence, not just the ability to call a model. V1 is local and managed engineering. Distributed/hybrid execution, AI PR gates and continuous intelligence are later roadmap items.

First hour: read this handbook, the current source status, CONTRIBUTING and the canonical operating rules; confirm role, issue, capacity, target branch, environment and applicable contribution rights. Never use private-development standing permissions as a public contributor.

@refs README.md CONTRIBUTING.md docs/current-status.md docs/operating-rules.md

## 2. System at a glance
@diagram architecture

| Layer | Why it matters |
| --- | --- |
| Client | CLI and optional portal present the same authorized workflow |
| Management/Worker | Authoritative API admission, dispatch, transport and recovery |
| Core | Contracts, scheduling, source/Build lifecycle, authorization, accounting |
| Persistence | Durable PostgreSQL state, migrations, leases, evidence and settlement |
| Providers and source adapters | Replaceable external dependencies; explicit eligibility and scope |

A client does not hold authority by displaying a button. A provider does not receive arbitrary repository access. A candidate is not a release.

@refs docs/architecture/overview.md docs/architecture/diagrams.md

## 3. Repository navigation
| Need | Start |
| --- | --- |
| Product behavior | src/Confluxor.Core; src/Confluxor.Worker |
| Durable state | src/Confluxor.Persistence.PostgreSql |
| Provider adapters | src/Confluxor.Providers.Codex; src/Confluxor.Providers.OpenAICompatible |
| CLI and native host | tools/ConfluxorCli; tools/ConfluxorHost |
| Portal | frontend |
| Tests and qualification | tests; scripts; docs/verification |
| Decisions and plans | docs/adr; milestones; ROADMAP.md |
| Public contribution rules | CONTRIBUTING.md; docs/legal |
| Acceptance baseline | docs/current-status.md; live issues; exact commit and tree |

Locate existing contracts before proposing new abstractions. Check the live branch heads instead of relying on the historical PDF. Do not change unrelated code or protected tests to get a green report.

## 4. From issue to reviewed candidate
@diagram build

An issue revision and assigned identity enter an admitted intent; source capture seals the base and policy. The author edits only permitted files, review reads the exact candidate, final checks verify that digest, and human approval allows a separate draft publication operation. A failed check, rejected review or missing evidence is a durable block. If an authorized revision remains, repair under the sealed limits. Otherwise stop.

Current policy supports up to eight sealed revision rounds. Optional compact revisions, prior findings, per-candidate checks, excerpt context and explicit bounded warning/error handling must satisfy the sealed dependencies. They do not waive final checks. Ask for clarification rather than guessing a requirement.

@refs docs/architecture/build-lifecycle-current.md docs/deployment/stock-draft-publication.md

## 5. Identity, authority and durable state
@diagram authority

Personal operation uses the verified ordinary OS account; managed access requires explicit identity and scoped membership. Installation-level providers and funding are not supplied by a caller. The approval sequence is bound to revisions and the actual candidate. Do not use other people's credentials, an administrator account for routine work, or an unsanctioned shared database.

Record an operation ID, run ID, current revision, stage and exact outcome. For uncertain effects inspect durable and external evidence before retrying. A never-sent stage and a sent-but-unresolved stage have different recovery contracts.

@refs docs/adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md docs/deployment/recovery.md docs/architecture/database-security.md

## 6. Providers, funding and routing
@diagram funding

Use only approved services, accounts and data boundaries. Local compute, subscription access and metered inference have separate evidence and limits. Eligibility is not permission to spend. The approved grant, stage budget, lease and provider guarantee constrain a run.

Never send credentials, private context or source to a provider outside its approved scope. The proposed License 1.1 and AI-use 1.1 package permits compliant ordinary tool use, including Claude Code, ChatGPT, Codex, Gemini, Copilot and local models, without individual permission when all exact conditions are met. Verify the actual account terms and data handling, disable training/improvement use, disclose tools, and stop if terms or scope are uncertain. No excluded-provider independent exploitation is permitted. Activities outside that standing permission require specific authority. Record AI-Use and third-party materials in every PR.

@refs docs/architecture/providers.md docs/deployment/dedicated-provider-sender.md docs/legal/cla/AI-USE.md docs/legal/cla/SIGNING-PROCEDURE.md docs/deployment/managed-global-funding.md

## 7. Deployment models and trust
| Model | Current qualification boundary |
| --- | --- |
| Personal | Historical reference-Mac installed acceptance; current end-to-end pilot remains separately qualified |
| Remote/managed | Hosted engineering and fixtures exist; actual AWS Team multi-user live qualification remains open |
| Linux/Windows | Historical portable checks, not universal native installer acceptance |
| Distribution | Package preparation exists; signing, notarization, install/upgrade/rollback and final published artifacts require distinct evidence |

Do not open a public management listener or deploy infrastructure as a default contributor action. Separate issuer trust, management TLS, database custody and provider authorization. AWS Context (#58) is post-V1 and not Bedrock or the Team deployment.

@refs docs/deployment/portable-hosting.md docs/deployment/distribution.md docs/team-platform/spec.md

## 8. Observability and recovery
Observe the run, stage, lease, dispatch, review and candidate without changing them. Correlate a durable event with its actual side effect. Check old reservations and provider outcomes before reissuing requests. Preserve evidence of failure; do not delete the only fixture or overspend to retry.

| Failure class | Next safe action |
| --- | --- |
| Missing membership | Check principal and scope; request administrator clarification |
| Missing route or capacity | Check sealed profile, grant and funding; do not widen policy |
| Review or verification failure | Record exact finding and act only within eligible revisions |
| Ambiguous provider or publication effect | Reconcile durable observation and remote outcome before retry |
| Migration or restore issue | Preserve state and obtain scoped recovery authority |

@refs docs/troubleshooting.md docs/deployment/recovery.md docs/verification/v04-observability-contracts.md

## 9. First-day setup and safe commands
Check the current branch and issue assignment before making a branch. Use the stable SDK selected by global.json and the platform-specific instructions. The automated native bootstrap targets Apple Silicon macOS; use manual prerequisites for other native systems. Do not run production setup merely to check configuration.

```
git clone https://github.com/Confluxor/confluxor.git
cd confluxor
python3 -I -B scripts/check-portable.py check
```

On the supported Mac, the offline bootstrap check is non-installing: bash scripts/bootstrap.sh --offline --check. Use a disposable fixture and run repository-required focused checks then applicable full verification. Live providers, account enrollment, privileged installs, expenditure and deployment need their own authority.

@refs docs/installation.md docs/getting-started.md docs/development/session-initialization.md

## 10. First engineering journey
Use a controlled fixture before a live issue. Explore the correct workspace, select the project and execution profile, and inspect a task and current revision. Build is not available unless the selected profile contains its execution policy. Use the admitted intent operation ID for source capture and execution. Review candidate and manifest before interactive approval.

@include docs/getting-started.md#Review the first task

Treat the example as a contract sequence, not a command to spend or publish. Report a missing capability as a blocker; do not choose a different account or provider without approval.

## 11. Working agreements and verification
| Required | Completion evidence |
| --- | --- |
| Scope | One issue, assigned owner, agreed branch target, acceptance predicates |
| Reproduce | Exact base and minimal observable reproduction; classify the failure |
| Implement | Small coherent change, preserved boundaries, no unapproved test modifications |
| Verify | Focused checks, affected suites, count/exit results and exact revision |
| Document | Update the relevant current guides and preserve historical receipts |
| PR | AI-Use declaration, rights and applicable CLA owner verification, independent review, all enforced checks |
| Handoff | Open risks, next step, dependencies and unverified claims clearly separated |

The nine required CI checks were active for main and dev at inspection on 27 December. Current CI had failures; wait for restoration and require green checks. No direct push or bypass. Do not sign or publish any private contributor agreement or record in the public repo. Follow the revised ICLA-1.1/CCLA-1.1 signing procedure. Contributors may work and open PRs while acceptance is pending, but no external contribution may merge until the owner confirms exact agreement, applicable rights, GitHub identity, and PR head. Collection starts only after the owner confirms the private receipt, challenge and storage test. Use private channels only; do not upload signed records to GitHub or Slack. The owner chose internal review, not external legal certification.

@refs CONTRIBUTING.md docs/legal/README.md docs/legal/cla/SIGNING-PROCEDURE.md docs/legal/SHA256SUMS

## 12. V1 status and release sequence
@diagram release

Issue #50 closed with PR #60 merged on 25 December. The one real issue-to-draft journey is valuable evidence, not general acceptance. #55 and #56 remain open at this snapshot. V09-V09.3 historical accepted scopes require applicable requalification on new candidates. V11 strict governance, V12 independent assessment, V12.1 live/reference and hosted acceptance, and V13 release remain distinct. Public source access is not a product launch.

@refs docs/current-status.md milestones/00-index.md milestones/milestone-v12.1-execution.md milestones/milestone-v13-execution.md

## 13. Release blocker ownership map
The following is a proposed technical allocation from the onboarding plan. Confirm actual live assignments and split with the maintainer before work. An issue ID is not authority to spend, merge, deploy or change shared interfaces.

| Issue / gate | Lead; required partners |
| --- | --- |
| #56 imported issue to draft; #55 provider acceptance; #48 Bedrock bound | Core; Cloud, Quality, Release |
| #46 OAuth TLS; #49 Bedrock setup | Cloud; Distribution, DX, Core |
| #43 native launcher; #52 local status; #54 signing | Distribution; DX, Quality, Release |
| #42 portal-first; #44 parity; #45 portal auth; #47 readiness; #51 docs | DX; Core, Cloud, Distribution |
| #50 CLI help | Closed at snapshot; retain regression coverage |
| #59 rights and CLA; #40 governance; #20-22 pre-V1 | Release coordination; owner, Quality, domain owners |
| V12/V12.1/V13 | Quality independently evaluates; Release coordinates; owner decides |

#57 and #58 are post-V1. Check the live register rather than promoting them to V1 blockers.

## 14. Timeline and communication
Coordinate against the actual release gate sequence, not a guaranteed calendar date. Prior onboarding targeted 1 January 2027 conditionally; do not promise that date. Daily updates report completed work, exact revision and evidence, remaining work and estimate, dependencies, risks and decisions needed. Report a blocker immediately. A standby contributor does not take ownership until activated. If availability changes, preserve an independently actionable handoff.

A complete deliverable is a reviewable scope-limited PR with a traceable requirement, verified behavior, no unauthorized effects, documentation, and open risks. Merge and release remain separately authorized.

## 15. Core platform - role playbook
### Mission and boundaries
Own Core domain invariants and deterministic engineering execution from admitted intent through final checks and exact candidate approval. Coordinate across Worker, persistence, provider and source adapters without coupling contracts to a specific model, UI or deployment. Preserve authorization, funding, immutable migrations and independent review.

### Work packages
| Package | Deliverable and dependencies |
| --- | --- |
| #56 Build journey | Reproduce imported current issue to verified candidate and draft in controlled fixture; jointly qualify real journey with Cloud, Quality and Release |
| #55 sender qualification | Preserve dispatch evidence, limits, renewal and recovery; coordinate live authorization and qualification with Cloud |
| #48 Bedrock bound | Prove policy and provider limits; Cloud owns deployed identity and actual recipient qualification |
| Revision lifecycle | Verify sealed round limits, incomplete replacements, candidate checks, retained findings and exact digest |
| Persistence and failure | Transactional admission, leases, idempotent operations, conservative settlement and explicit recovery |

### Measures of success and completion
- Every assigned acceptance predicate has reproducible evidence on the exact PR revision, including positive and denial paths.
- No author or provider can escape the granted source, stage, recipient or budget; every input and completion bound is enforced by the relevant layer.
- Failed required checks, invalid review and exhausted revisions lead to a governed block; no unverified candidate reaches approval.
- Retry tests distinguish never-sent from uncertain sends and preserve original accounting.
- Applicable Core, persistence, Worker and integration suites pass. Independent Quality review and owner-authorized live evidence are recorded separately.
### Acceptance scenario matrix
| Scenario | Pass threshold and receipt |
| --- | --- |
| Real imported local Build | One owner-authorized eligible issue retains exact issue revision, actor, repository base, run and candidate through author, independent review and final checks. Record each stage receipt, manifest and outcome. |
| Draft delivery | Exactly one linked draft to the approved repository/target with read-back head, base and draft status; no target-branch mutation. Repeated publication reconciles instead of duplicating. |
| Stale and uncertain states | Exercise changed issue/base/approval, cancelled or expired lease, incomplete revision, failed check and ambiguous provider response. All tested denials have zero unauthorized effects; uncertain reservations remain attributable. |
| Bedrock route | Verify the selected exact model/token-bound route avoids unsupported token-count operations. Record preventive bound, actual use and settlement; do not broaden provider access to make the test pass. |
| Independent review | Author cannot change protected verification; reviewer sees exact candidate and retained checks; an explicitly rejected review remains blocked. |

### Execution and handoff
Start with the existing Build policy and workflow contracts. Map failure to source and relevant fixture, confirm shared interfaces with DX/Cloud, then implement. Deliver issue-scoped diff, reproducer, exact check receipt, migration compatibility statement if relevant and documentation. Handoff unresolved provider or native effects to the responsible owner; do not broaden policy.

@refs src/Confluxor.Core/BuildLifecycle/BuildExecutionPolicy.cs docs/architecture/build-lifecycle-current.md docs/deployment/dedicated-provider-sender.md docs/verification/build-lifecycle-phase1a.md

## 16. Platform and distribution - role playbook
### Mission and boundaries
Own the installation, service supervision, platform launcher, portable tooling and package lifecycle. Protect the reference Mac, existing data, user identity and recoverable installs. Different platforms have different evidence; do not promise a universal package or administrator-less privileged installation.

### Work packages
| Package | Deliverable and dependencies |
| --- | --- |
| #43 launcher | Reproducible ordinary-account launcher setup, status and safe failure on native Mac |
| #52 local status | Verify actual service status with CLI and portal running; coordinate DX |
| #54 final signing | Exact candidate identity, provenance, signing/notarization and verification only after owner authorization |
| Install/upgrade/rollback | Recoverable same-platform version transition, retained state and validated configuration |
| Platform verification | Applicable native/portable runners, explicit exclusions, scoped database and TLS custody |

### Measures of success and completion
- Approved native target can install/start/inspect/stop and recover without hidden ongoing administrator privileges.
- Status reflects actual service state; failures return actionable diagnostics and do not overwrite a running profile.
- Upgrade and rollback preserve durable state, credentials and recovery boundaries in a disposable or approved target.
- Package manifests, architecture, runtime dependencies, signatures and digests are traceable to the exact accepted source where applicable.
- All relevant portable and native predicates have evidence; unknown OS targets are explicitly unqualified. No distribution before independent release approval.
### Acceptance scenario matrix
| Scenario | Pass threshold and receipt |
| --- | --- |
| Clean native reference install | One approved clean Apple Silicon environment completes the applicable install, ordinary-account start, readiness and status path. Record source/artifact hashes, commands and service state. |
| Existing local profile | Upgrade or repair an approved fixture without losing membership, DB or credential references. Verify restart and clean shutdown; prove old state is recoverable. |
| Portal and CLI status | Both report the actual service state during idle, running and stopped cases, including when the portal is open. Missing service has a meaningful diagnostic. |
| Cross-platform evidence | Every applicable host matrix result is recorded at its tested architecture/revision. Distinguish native fixture, portable probe and actual end-user installer. |
| Distribution | Final exact candidate and authorized package are independently identified; signing/notarization, install and rollback evidence exists when applicable. Never sign a disposable intermediate. |

### Execution and handoff
Confirm environment and existing service ownership. Use non-installing checks first; seek scope for system changes. Exercise clean and existing installation scenarios on approved fixtures. Deliver platform matrix, commands/exit codes, logs without secrets, artifact hashes, rollback plan and outcome. Escalate signing and native acceptance to Release rather than signing an intermediate build.

@refs docs/installation.md docs/deployment/distribution.md docs/deployment/portable-hosting.md docs/architecture/platform-portability.md docs/deployment/recovery.md

## 17. Cloud and enterprise - role playbook
### Mission and boundaries
Own managed deployment engineering, external service credentials, identity/TLS trust, AWS/Bedrock qualification, hosted source access, multi-user isolation and operational recovery. Never use broad administrative credentials for an application or engineer workflow. A tested offline adapter is not a qualified cloud deployment.

### Work packages
| Package | Deliverable and dependencies |
| --- | --- |
| #46 OAuth TLS | Validate issuer and management trust separately; reproduce and diagnose failed token exchange; Distribution handles native trust |
| #49 Bedrock setup | Document approved role/profile, receiver, endpoint, route and required preconditions; coordinate DX enrollment |
| #48 and #55 | Prove exact route, financial and dispatch bounds with Core; only scoped authorized live calls |
| Team on EC2 | Authorized deployment rehearsal: scoped membership, real source, concurrent runs, recovery and approved draft path |
| Operational data | Least-privilege access, audit, credential epochs, DB retention/backup and stop controls |

### Measures of success and completion
- Positive authorized and negative unauthorized identity/provider/source boundaries are demonstrated on the selected target.
- No broad credentials, tokens or private source enter logs, PRs or the public handbook.
- Funding/reservation and actual settlement reconcile to the authorized recipient and run; uncertain effects are safely reconciled.
- Hosted Team qualification records real target configuration, participant isolation, concurrent work, restart/recovery and exact approved draft evidence; fixtures alone do not count.
- All changed deployment and transport contracts pass applicable checks and independently reviewed rollback evidence.
### Acceptance scenario matrix
| Scenario | Pass threshold and receipt |
| --- | --- |
| TLS and identity | Approved issuer/management trust succeeds; wrong issuer, untrusted peer, stale epoch or revoked membership denies. Capture redacted request/result and trust identity. |
| Bedrock | Exact approved deployed route proves supported bound and correct actual-use settlement. No unsupported call, over-limit send or broad credentials in the tested path. |
| Managed source and participant | At least the representative approved V12.1 Team pilot participants complete assigned real issue journeys with separate identity, scoped project authority and independent evidence. Cross-member denial is demonstrated. |
| Concurrent work | Approved simultaneous jobs remain isolated; capacity and reservations respected, no duplicate effects or cross-tenant access. Preserve recovery observations. |
| Restart and stop | Reconcile durable state with external provider/publication outcomes, enforce stop boundaries, document backup/restore and rejected replays. Actual spending/deployment only with separate owner authorization. |

### Execution and handoff
Write the narrow deployment plan and prerequisite inventory first. Request approval for live spending, IAM or infrastructure changes. Reuse existing approved resources where possible. Hand off deployment topology, sanitized configuration references, test receipt, cost/usage reconciliation and rollback procedure. Do not add AWS Context work to V1.

@refs docs/deployment/portable-hosting.md docs/deployment/management-oidc-cutover.md docs/deployment/management-tls-cutover.md docs/deployment/qualified-inference-gateway.md docs/team-platform/spec.md

## 18. Developer experience - role playbook
### Mission and boundaries
Own the contributor and user journey through portal and CLI: setup, authentication, readiness, task selection and submission, visible outcomes and help. The clients consume the same server contract and must never invent authority, bypass blockers or log credentials.

### Work packages
| Package | Deliverable and dependencies |
| --- | --- |
| #42 portal-first setup | Clear readiness/onboarding with controlled practice path and accurate blockers |
| #44 parity | Compare CLI and portal on common authority, input contract, run and candidate state |
| #45 auth | Session and trust errors, expiry and recovery consistent with server authorization |
| #47 readiness | Surface applicable provider/funding/profile readiness before submission |
| #51 guides | Tested setup and first-run instructions; update command/help and user-facing errors |
| #50 help | Closed; preserve current offline help and regression behavior |

### Measures of success and completion
- User can identify correct workspace/project/profile and task, understand missing prerequisites, and navigate an approved fixture without hidden steps.
- CLI and portal produce consistent effective outcomes for authorized and denied cases; do not hide missing or blocked state.
- Error text is actionable, accurate and free of secrets. Offline help does not need live inference.
- Relevant client and API fixtures pass, including applicable Chromium and WebKit targets. Native user journey evidence is separately recorded.
- Documentation gives reproducible instructions, success criteria and recovery guidance matching implementation.
### Acceptance scenario matrix
| Scenario | Pass threshold and receipt |
| --- | --- |
| First user onboarding | New approved fixture user can discover readiness, sign in, choose correct workspace/project and see next safe action without hidden operator commands. |
| Auth and missing prerequisites | Expired/wrong session, no membership, missing provider, funding or policy produce precise actionable messages and prevent unauthorized submission. |
| Build parity | CLI and portal show the same admitted task revision, clarification, blocked progress, candidate and publication approval states. Both enforce server denial. |
| Offline practice/help | Existing help forms remain visible and accurate without provider calls; practice mode is labeled synthetic and cannot create real external effects. |
| Verification | Relevant CLI/API and applicable browser tests pass at exact candidate; walkthrough documented using sanitized screenshots/commands and known limitations. |

### Execution and handoff
Start with the actual user path and request/response contracts. Reproduce at both client surfaces, then change one shared behavior at a time. Include precise steps, screenshots stripped of sensitive information where appropriate, API/CLI parity evidence, accessibility and error checks, and updated guides. Partner with Core/Cloud on backend defects rather than masking them.

@refs docs/getting-started.md tools/ConfluxorCli/README.md tools/ConfluxorCli/CommandHelp.cs docs/verification/t06-clients.md docs/verification/browser-dependencies.md

## 19. Quality and reliability - role playbook
### Mission and boundaries
Own independent evidence assessment, regression quality, failure diagnostics, recovery scenarios and candidate acceptance recommendations. Do not accept a green summary without proving its scope. Preserve protected verification and independence; do not weaken a failing assertion or claim a fixture is live acceptance.

### Work packages
| Package | Deliverable and dependencies |
| --- | --- |
| CI regression | Reproduce and diagnose failed mandatory checks; coordinate with CI owner, not bypass |
| Native and portability | Map platform predicates to actual retained and new receipts |
| Build lifecycle | Positive and denial verification, exact-review identity, revisions, recovery and accounting |
| V12 independent assurance | Reconcile security and supply-chain evidence against exact candidate |
| V12.1 acceptance | Real reference and hosted/provider tests with correct authorization and evidence |

### Measures of success and completion
- Every mandatory applicable predicate has a traceable result at the exact candidate: pass, fail, blocked or not run with reason.
- All required status checks are green before merge; tests preserve meaningful coverage and protected assertions.
- At least the positive journey and relevant denial/recovery paths for each assigned behavior are exercised; test counts, command and exit status retained.
- Historical receipts, current deterministic results, current native evidence and real provider/deployment results are explicitly separate.
- Independent reviewer can reproduce the evidence or identify precisely why a predicate remains blocked; no release recommendation with unresolved mandatory failures.
### Acceptance scenario matrix
| Scenario | Pass threshold and receipt |
| --- | --- |
| Coverage | 100% of applicable mandatory predicates mapped to exact candidate and environment receipt or explicit non-passing disposition; zero unreviewed blockers. |
| Fault injection | Cover applicable restart, lease expiry, duplicate dispatch, failed check, stale candidate, missing provider and uncertain publication. Expected denial/recovery for each, no unauthorized tested effect or duplicate charge. |
| Security and privacy | Test applicable tenant and role boundaries, revocation, untrusted input, path and recipient denial, credential custody, funding controls. Confirmed critical/high findings and other mandatory issues must be resolved or receive an applicable authorized disposition. |
| Independence | Record exact test registration, real test counts, output, exit, protected-asset and migration checks; distinguish fixtures from actual target. No author self-certification. |
| Go/no-go | GO only if all applicable mandatory predicates pass at the candidate. Otherwise NO-GO with deficiency, severity, dependency, responsible owner and next safe action. |

### Execution and handoff
Establish baseline and target; preserve failed logs, root-cause classification and minimal reproduction. Review changes and exact evidence independently. Deliver acceptance matrix, platform coverage, residual risks, test commands, digest and recommendation. Escalate missing authority, resources or acceptance without expanding scope.

@refs docs/audit/v1-qualification-contracts.md docs/verification/v03-live-acceptance-register.md docs/verification/platform-acceptance.md milestones/milestone-v12-execution.md milestones/milestone-v12.1-execution.md

## 20. Release and integration - role playbook
### Mission and boundaries
Coordinate one blocker register, issue ownership, protected branches, integration order, dependency handoffs, evidence freeze and final release recommendation. The founder/authorized owner controls licensing, exceptional authority, expenditure, signing, merge and product release. Public source availability is not a release.

### Work packages
| Package | Deliverable and dependencies |
| --- | --- |
| #40 governance | Coordinate strict-profile and mandatory CI enforcement, reviewer independence and branch policy with owner |
| #59 rights/CLA | Coordinate owner-confirmed current licence, verified applicable agreement, third-party notices and private signed records; no legal claims beyond approved text |
| Parallel PR integration | Resolve overlapping changes, verify exact new base/merge candidate and require all gates |
| V11/V12 freeze | Reconcile candidate identity and independent governance/security evidence |
| V12.1/V13 | Assemble domain/Quality acceptance and approved distribution, provide explicit go/no-go recommendation |

### Measures of success and completion
- Every assigned blocker has owner, scope, dependency, acceptance predicates and current status; no duplicate parallel changes.
- Each contribution has applicable rights/CLA owner verification, AI-Use declaration, independent review and all enforced checks; no bypass or unauthorized merge.
- Candidate manifest, source/tree, test evidence, artifacts and distribution approval refer to compatible exact revisions.
- All mandatory applicable V12.1 and V13 predicates are independently evidenced before release authorization; unverified work remains open.
- Release notes, current status, manual sources and publication materials match the integrated state; historical evidence remains intact.
### Acceptance scenario matrix
| Scenario | Pass threshold and receipt |
| --- | --- |
| Register and dependencies | 100% of active release blockers have an explicit accountable owner or unassigned/escalated state, acceptance requirements, dependency and next action; no unsupported closure. |
| Candidate integration | Every merged PR has verified applicable rights/CLA, approved target, independent reviewer and all enforced required gates. No direct push, exception or history rewrite to evade protection. |
| Governance | Reconcile effective CI status checks and review protection against exact refs; verify positive and denial paths under the separate governance workstream. |
| Freeze and assurance | Identify exact source/tree and relevant artifacts; V11/V12 evidence remains compatible or is rerun. Domain receipts are independently assessed rather than copied as current passes. |
| Distribution and release | All mandatory applicable V12.1/V13 gates pass and authorized maintainer explicitly approves final publication. Record go/no-go, limitations, rollback and exact artifact identity. No date-driven waiver. |

### Execution and handoff
Maintain a dependency-aware sequence, confirm actual gate configuration, review PR conflicts, require updated evidence and track decisions. If the date is unrealistic, escalate scope or schedule rather than waive checks. Deliver a consolidated issue/PR register, candidate identity, gate matrix, outstanding risks, rollback and owner decision request.

@refs CONTRIBUTING.md docs/legal/README.md docs/governance.md milestones/milestone-v11-execution.md milestones/milestone-v12.1-execution.md milestones/milestone-v13-execution.md

## 21. Reusable engineering report
| Field | Required content |
| --- | --- |
| Issue / scope / role | Exact assigned issue and acceptance behavior; non-goals |
| Base and candidate | Full source commit/tree, branch, PR and changed paths |
| Reproduction | Environment, safe fixture, exact command and observed baseline |
| Implementation | Behavior and invariants preserved; architecture or migration impact |
| Checks | Commands, counts, exit status, failures, pass/blocked/not-run evidence |
| Effects and cost | Authorized recipient, operation, evidence, settlement and recovery |
| Rights and AI-Use | Truthful tool use, third-party provenance, applicable owner verification |
| Open dependencies | Next independently actionable work, owner, decision needed |
| Completion | Reviewable PR, independent review and gate result; no implication of merge |

## 22. Glossary and invariant checklist
| Term | Meaning |
| --- | --- |
| Intent | Revision-bound authorized requested behavior |
| Seal | Exact captured source, policy, limits and operation context |
| Candidate | Materialized reviewed source change and identified digest |
| Grant / reservation | Authorized capacity or funding and durable committed amount |
| Independent review | Scoped evidence and findings for the exact candidate |
| Draft PR | Separately authorized remote proposal, not a merge or deployment |
| Requalification | Applicable evidence repeated/reconciled after change |
| Unknown effect | Reconcile before a new irreversible dispatch or publication |

Before handoff: correct identity, current issue, exact source, controlled write scope, bounded recipient and spend, durable accounting, independent review, required checks, exact approval, rights verification and no secrets disclosed.

## 23. Canonical reading and source index
The living Markdown documentation and the real GitHub issue register take precedence over this snapshot. Read the source links for precise contracts, configuration, authorization and verification. Check release status and repository rules immediately before work. Read the detailed [engineering manual](engineering-manual.md) for the endpoint, CLI, settings, requirements and ADR directories.

@refs docs/README.md docs/current-status.md docs/architecture/overview.md docs/architecture/build-lifecycle-current.md docs/installation.md docs/configuration.md docs/troubleshooting.md docs/operating-rules.md CONTRIBUTING.md docs/legal/README.md docs/team-platform/spec.md docs/verification/v03-live-acceptance-register.md ROADMAP.md
