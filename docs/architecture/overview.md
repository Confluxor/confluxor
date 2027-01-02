# Architecture overview

> **Current status:** The [current Build lifecycle contract](build-lifecycle-current.md) summarizes the integrated stage, policy, verification, recovery and publication changes through the Issue #50 integration. Older architecture paragraphs retain their original scope; use [current status](../current-status.md) for acceptance, not historical milestone labels.

Disabled subscription-sender rotation checks the complete retained mixed
history before changing its qualification. An explicitly listed uncertain
reviewer requires a terminally settled same-run author; the original reviewer
hold and unknown use remain separate from the new typed successor. Unlisted
active siblings still block rotation.


Source, recovery material and accepted engineering evidence use a [persistent custody boundary](../operating-rules.md#durable-engineering-custody) independent of execution scratch and deployment state.

A local owner activation and database fence authorize initial personal-workspace provisioning. Lifecycle changes use the existing scheduler lock, operation receipts and per-operation installation grants. An enrolled engineering generation selects a preapproved stock catalog at restart. A managed ceiling can tighten an existing global USD capacity account while retaining reported spending and reservations. [Funding controls](../deployment/managed-global-funding.md) · [Credential and transport choices](../deployment/v06-approved-mechanisms.md)

The stopped named personal Host can enroll the first catalogue-qualified
subscription receiver with authenticated model evidence and an exact mounted
credential. A distinct generation-one journal binds the installation and
closed selection. The Worker accepts that journal only for the installation's
catalogue-backed route and still uses the shared epoch lease, scheduler
authority and dispatch permit. [Personal deployment](../deployment/personal-managed-engineering.md)

The provider-specific registration operation seals consent and uses the same generation transaction as catalog activation. Startup independently loads the selected signed catalogs and registry. [Provider registration authority](../frontend/v06.1/provider-registration.md)

The optional static console and the CLI use the same Worker identity boundary. Installation grants resolve a linked principal and token scope independently of workspace membership. Catalogue discovery also checks an explicit deployment enrollment. Its bounded adapter returns only public model identifiers and does not acquire an execution-capable provider from the registry. PostgreSQL records scoped disclosure decisions. Provider, authentication, funding, execution, hosting, hardware, OS and topology remain separately selected. [Integrated management](../frontend/v06.1/integrated-management.md)

The installation incident projection aggregates only enabled instance-metric rules from the configured operations workspace. The scheduler incident writers and bounded HTTP handoff share a workspace-keyed PostgreSQL lock. [Installation incident authority](../frontend/v06.1/installation-incidents.md)

Installation administrators with a separate queue grant can read the local Worker’s bounded diagnostic counts through the same durable disclosure boundary. The protected machine API retains exact diagnostic submissions and receipt lookups. [Queue authority and data flow](../frontend/v06.1/installation-queue.md)

The installation trust read uses the Worker’s configured identity policy and request-local transport evidence. It projects optional sampled 401/403 responses separately from durable audit decisions. [Trust authority and data flow](../frontend/v06.1/installation-trust.md)

The managed provider and model workflow selects a complete approved stock generation through the existing versioned engineering ledger. Independent signed evidence, recipient controls, credential custody and run/funding checks remain enforced. A new selection becomes the active registry only at Worker startup. [Provider configuration and restart flow](../frontend/v06.1/provider-configuration.md)

The PostgreSQL scheduler serializes workspace membership and allowance mutations and checks live request authority before committing the change and its audit evidence. [Commit authority flow](../verification/v06-workspace-mutation-commit.md)

The Workspace delivery fence covers clarification, backlog and source reads. The scheduler snapshot supplies the exact revision and time limit, and the delivery transaction binds the current recipient to the sealed response. After the bounded body handoff succeeds, the same transaction records completion and commits under the configured database operation timeout, independent of client closure. [Authority flow](../verification/v06-clarification-backlog-delivery.md)

Personal macOS receiver jobs belong to the pinned local engineering
selection. PostgreSQL starts first, the per-route senders run as separate
processes, and the management Worker starts last. The receiver retains the
signed permit, scoped dispatch authority and transport checks at the
account trust boundary. Managed sender operation requires OS identity
separation. Installed verification remains open.
[Sender lifecycle](../deployment/dedicated-provider-sender.md#personal-macos-receivers)

Catalogue-qualified personal Build stages have a finite coordination
window for source checks, scheduling fences and inference. The signed
sender permit separately bounds provider execution.
For an already admitted, adopted Build with no successor review child, a
compatible grant can append an administrator-authorized review renewal
checkpoint. The transition keeps the run and source seal, resets the review
and run deadline origin, and leaves historical uncertain exposure reserved.
It does not renew dispatch after a child exists or override revocation.

An accepted personal Build can retain an unresolved author job alongside
an explicitly authorized successor checkpoint. The same run and source
seal bind both checkpoints. The scheduler keeps original reservations in
its capacity calculations and projects the unresolved author separately
from the active stage. Installed recovery still requires native verification.

The private personal Qwen route meters the serialized tool-free Converse
body plus independently qualified provider framing. The Worker seals the
wire digest and conservative bound into the committed permit. The
receiver and sender recompute the bound and enforce the original hold
before contact. The sender's SQL authority keeps the same bounded
dispatch deadline.
[Qwen qualification](../deployment/metered-local-token-accounting.md#personal-qwen-request-envelope)

For a signed private pending-billing route, the metered journal binds
authenticated responses to the exact request, permit, usage and output
digest. The run graph joins that observation to the committed stage and
intact USD reservations. The financial terminal event still comes from
independently authenticated debit evidence.
[Pending debit evidence](../deployment/metered-local-token-accounting.md#pending-debit-evidence)

A serial imported Build can seal distinct qualified author and reviewer
routes in its persisted graph. Each child uses the exact role's provider,
model, funding, recipient and qualification at dispatch and settlement
readback. The parent commits the worst-case monetary exposure and retains
the local verification boundary.
[Mixed imported Build policy](../deployment/personal-managed-engineering.md#select-separate-author-and-reviewer-routes)

Assigned-run provider evidence links scoped dispatch transitions to immutable checkpoints and exact execution outcomes. The bounded disclosure service revalidates the current recipient and evidence snapshot at HTTP handoff. [Evidence flow](diagrams.md#v04-telemetry-and-evidence-flow) · [Provider evidence contract](../frontend/v06.1/personal-provider-evidence.md)

Delegated provider restrictions intersect current workspace authority with installation routing. A short PostgreSQL scheduler lease orders allowlist, membership and job state changes against provider acquisition and invocation. Gateway adapters use the same lease at later credential and transport handoffs. [Provider eligibility diagram and runtime contract](../frontend/v06.1/workspace-provider-policy.md#runtime-and-storage)

V06 continuation admission and incident administration use the PostgreSQL scheduler authority lock and mandatory governance evidence. A separate read-only checkpoint validates the Build lease and accounting before local verification. Credential epochs bind selected public artifacts to one Worker lifetime. The NTFS archive set keeps inventory and rotation in a private, exclusively held custody directory. [Implementation and gaps](../verification/v06-native-closure-progress.md)

An enrolled POSIX TLS listener holds an exclusive process lease through Kestrel disposal. While the Worker is fenced, the operator must obtain that lease and validate the exact selected loopback leaf before the coordinator can publish activation or rollback. [Credential activation diagram](diagrams.md#v06-continuation-and-credential-activation-boundaries)

An enrolled POSIX identity transition holds the operator epoch while the stock verifier checks the former and selected credentials, mixed evidence and current withdrawals. The active marker retains the observed revocation floor. A same-profile withdrawal observes the target and unaffected control and retains the selected floor after preimage restoration. [Managed OIDC boundary](../deployment/management-oidc-cutover.md)

An opt-in POSIX provider withdrawal uses the exclusive credential lease to fence local invocation before retiring the selected version. The new epoch retains that UUID while the independent upstream denial evidence gates activation. [Provider withdrawal](../verification/v06-provider-credential-withdrawal.md)

The optional POSIX dedicated subscription sender activates a refreshed private grant under a lock on the original permit ledger. The scheduler permit binds the exact active configuration digest. The credential remains in dedicated service custody. [Sender activation](../deployment/dedicated-provider-sender.md#subscription-credential-activation)

For strict typed work-source HTTPS, libcurl owns the selected TLS connection
and stock .NET provides HTTP/1.1 framing. The scheduler writer and shared
credential lease cover each nonblocking send. Response reads run outside the
writer. [Source transport boundary](../verification/v06-work-source-invocation.md)

The management cancellation, incident and reporting write paths pass
the current HTTP identity into their trusted effect boundary. Native
Windows single-archive recipient rotation reuses the existing private NTFS
and CMS interfaces. [Actual effect boundaries](../audit/v06-enforcement-map.md#overnight-effect-inventory)

Before accepting engineering work, the Worker reconciles the configured executor. Docker and the Windows-hosted guest retain exact ownership and per-operation outcomes. The Worker fences new effects and gives active work a bounded drain during host stop or polling failure. [Lifecycle diagram](diagrams.md#owned-execution-and-supervisor-restart)

Selected V06 controls now run at the management, persistence and worker boundaries. Shared domain contracts retain provider independence. [Enforcement map](../audit/v06-enforcement-map.md) · [Implemented paths and remaining acceptance](../implementation/milestone-v06.md). Diagnostic restoration and expiry share the PostgreSQL workspace lock. The mandatory archive retains replay denials if the existing lifecycle key is already occupied. Windows SCM credentials, identity inputs, candidate storage and the CMS recovery adapter use verified NTFS handles. Stock Windows Git has a private scratch and object boundary. The configured Windows-hosted Linux guest supplies preventive executable isolation. The advertised Windows profile still needs native containment, service and recovery evidence. The member report derives local Build outcomes from atomic candidate settlements. [Batch 2 flows](diagrams.md#build-activity-and-windows-recovery)

Future V06 trusted enforcement boundaries mediate every enabled effect and keep mandatory audit persistence independent of optional telemetry. Deployment policy selects provider, authentication, funding, hosting, execution, OS, hardware and topology. [Architecture and acceptance criteria](../audit/v1-qualification-contracts.md#v06-architecture-and-preventive-prerequisites) · [Planned governance boundary](diagrams.md#planned-governance-boundary-from-v06)

Engineering execution separates the inference recipient, authentication, funding contract, hosting boundary, trusted verification and human publication. A qualified deployment can operate local-only, commercial-only or mixed. Its task/run grants select eligible routes. Only the personal reference strategy prefers subscriptions. [Decision and status](../adr/0036-engineering-recipients-and-funding.md) · [Source Build diagram](diagrams.md#v028-source-build-and-funding-boundaries)

The opt-in V08 project boundary reuses the workspace directory and scheduler
transaction. A personal project is visible to its owner. Shared project access
uses active administration, ownership or a current explicit membership grant.
Each stored code-profile revision binds one operator-pinned source and
execution policy entry. A workspace membership change invalidates an earlier
grant. Profile configuration issues no repository credentials. Provisional intake
records the exact principal, task, mode and profile revision under the
scheduler writer fence. It creates no job or funding reservation. Stock
admission must seal the authorized source baseline and effect authority
before enqueueing the prepared request. Local directory capture stages
descriptor-checked, explicitly selected bytes in private artifact custody.
An append-only database reference binds the digest to the workspace, run,
repository and source policy. Captured bytes remain outside the source
directory and any future writable execution workspace. [Configuration and implementation status](../implementation/milestone-v08.md#project-administration-and-profile-configuration)

Confluxor is a general-purpose control plane for engineering tasks across providers, platforms, hardware and deployment models. Its governing principle is **Opinionated defaults. Configurable preferences. Independent abstractions. Mandatory security invariants.** The default profile expresses the original use case. Core contracts and enforcement apply across deployments. The sections below distinguish current implementation from target design. [Architecture diagrams](diagrams.md) · [Documentation index](../README.md) · [Product architecture decision](../adr/0016-opinionated-defaults-and-architectural-independence.md)

The [canonical context](../project-context.md) reconciles decisions and evidence.
Deterministic quality verification, review and escalation are product boundaries:
model success alone never establishes accepted engineering work. The scoped source workflow records the graph and exact review evidence. [Current graph](diagrams.md#v03-engineering-stages)

Imported candidate reads recheck the contributing author and reviewer
settlements along with the reviewer decision in one PostgreSQL snapshot.
The stages retain their original parent checkpoint when the local
verification step appends its own checkpoint.

The graph projects accounting resource rows in lease-epoch and account order. The trusted Git adapter classifies executable preflight failures before launch and keeps source-path and Git-object refusals independently attributed.

## Default profile and deployment model

The reference profile is an always-on Apple Silicon Mac mini running natively on macOS with local PostgreSQL and macOS Keychain. It prefers subscription-backed inference and Codex, and keeps commercial APIs explicitly budgeted and AWS, Ergo and local inference optional. The configuration probe loads these preferences explicitly. Native service management, integrated routing and unattended operation remain planned. The current worker is a heartbeat scaffold and the database operator tooling is macOS-specific. [Original default profile](../deployment/default-profile.md)

Target deployments include native macOS, Linux and Windows on ARM64 and x64, Docker on ARM64 and x64, Kubernetes, bare metal and virtual machines. Additional architectures depend on the runtime and dependencies. A CPU-only or GPU-equipped orchestration host can use a separately selected local or remote inference host. Acceleration belongs to the inference runtime. Platform support claims require evidence for each OS, architecture and deployment mode. The recorded reference evidence covers native macOS ARM64. [Platform portability](platform-portability.md)

## Components and composition

| Component | Current responsibility | Target direction |
| --- | --- | --- |
| [Core](../../src/Confluxor.Core/) | Registry, execution and capability contracts, static execution policy, deterministic budget preflight, explicit-provider coordination, optional persistence and B scheduling/accounting contracts | Provider-independent orchestration across verified mechanisms and routing |
| [Local context adapter](../../src/Confluxor.Context.LocalFiles/) | The engineering worker ranks pinned Git documents and explicitly promoted summaries using Core contracts. | Native installed acceptance, live quality comparisons and optional external services have separate gates. |
| [Provider adapters](providers.md) | Codex implements catalogue, health, quota and delegated execution. C drafts optional loopback chat. | Independent adapters for subscription-backed, API, cloud, local, remote self-hosted and custom backends |
| [PostgreSQL adapter](../../src/Confluxor.Persistence.PostgreSql/) | Purpose-bound Npgsql pools, legacy and portable migration catalogues, scoped persistence repositories and B atomic scheduling storage | External deployment and performance acceptance |
| [Worker](../../src/Confluxor.Worker/) and [operator tools](../../tools/) | Worker heartbeat, configuration probe, explicit database migrator and standalone Codex diagnostics and smoke CLI | General task submission, management and deployment lifecycle |
| [Host infrastructure](platform-portability.md#planned-infrastructure-boundaries) | OS and architecture detection, native path settings, purpose-bound environment, Keychain and mounted credential readers and provider-specific subprocess handling | Verified portable isolation, other credential stores and service management |

The [composition probe](../../tools/ConfluxorHost/ConfluxorHost.cs) resolves defaults, profile, file and environment overrides. It registers configured adapters without acquiring them. Database credential retrieval is separate and bound to an explicitly requested purpose. Core consumes contracts, capabilities and trusted caller grants. The registry owns lazily acquired providers. The heartbeat worker still consumes host logging configuration. [Configuration precedence](../configuration.md#precedence-and-enforcement) · [Provider lifecycle](providers.md#registration-and-lifecycle)

Native macOS products opt into Network.framework at the outbound client boundary before network initialization. The Worker, CLI and migrator use published runtime settings. The portable host and database commands share startup composition. The backend remains outside Core. The qualified macOS gateway lets TLS finish processing pending records after raw socket closure. HTTP framing or authenticated TLS closure establishes response completion within the original request deadline. [ADR 0044](../adr/0044-macos-client-transport-initialization.md) · [Updated flows](diagrams.md#native-client-transport-and-recovery-admission)

The guarded V08 work-source HTTPS adapter applies the same bounded receive
rule after its pinned handshake. Its per-record source-authority checks and
one-connection boundary remain separate from receive completion.

## Workspace identity draft

CORE verifies the API access token and resolves a canonical actor. The T01
workspace gate checks active membership in the same scheduling state that
controls queued and resumed work. Membership administration and task-owner
question authority have distinct rules. PostgreSQL is an optional adapter
for the atomic store. See the [T01 boundary](diagrams.md#t01-draft-boundaries).

The Worker keeps explicit self-identity disclosure separate from workspace
membership. User and service routes verify their own grants and recheck the
same bearer before accepting response bytes. When the deployment composes a
scheduler store or declares a governance deployment ID, the existing journal
must acknowledge intent and a pending exact-payload receipt first. Standalone
identity keeps its original scope. The shared installation read boundary
checks the process credential epoch after journal acknowledgement and before
accepting response bytes. That check applies when the selected epoch covers
the listener TLS material alone. [CORE handoff flow](diagrams.md#core-draft-boundaries) · [Installation trust flow](../frontend/v06.1/installation-trust.md)

T02 drafts a server-side backlog over the same atomic store. Configured
adapters read only approved Jira projects or GitHub repositories. Clients use
the scoped management API. Task revision, ownership and freshness participate
in the scheduler's existing authority checks.
[T02 boundaries](diagrams.md#t02-draft-boundaries)

Installation-authorized team creation records its founder in the canonical
workspace membership events. The same transaction stores the initial name,
actor-scoped replay receipt and retained decision. The existing directory
checks membership before displaying the name, and receipt delivery repeats
current installation, token and Administrator authority. [Team creation flow](../frontend/v06.1/team-workspace-creation.md)

Workspace delegation exposes a narrower provider-policy read under an
installed workspace provider management grant. The scheduler serializes
membership and delegation changes with effective provider projection
handoff. The Worker applies the current installation activation, token and
expiry. [Authority flow](../frontend/v06.1/workspace-provider-delegations.md)

## V08 project metadata checkpoint

The stock management host can opt in to project metadata after it verifies
the project migration and runtime privileges. The Worker uses existing
workspace identity, PostgreSQL membership and bounded response delivery.
Project creation updates the execution project identity and the workspace
project row in the same scheduler-fenced transaction. Ordinary members can
see their own personal projects. Shared visibility requires current workspace
administration or an explicit current project grant. This checkpoint
provided project metadata. Later V08 work added versioned code profiles and
exact source-bound admission; the remaining native cases are tracked in the
[V08 reconciliation](../verification/v08-continuation-reconciliation.md).
[Implementation and configuration](../implementation/milestone-v08.md#project-administration-and-profile-configuration)

## V08 local source and Build

The direct loopback Build path admits a sealed local directory or
authorized ordinary Git checkout through the existing scheduler.
Local Git snapshots pin HEAD, the index and the current ordinary
file bytes for tracked paths in deployment policy. Additional untracked
paths require explicit selection and must pass repository ignore rules.
A private Git metadata copy supplies provenance. Guarded delivery checks the original selection
and Git metadata before writing approved working-tree paths. Multi-file
delivery journals individual effects for recovery. The directory and
dirty Git journeys passed owner-native AT01 and AT02 at their exact
tested revisions. A completed remote author leaves a verification
record in the same PostgreSQL transaction as settlement. The existing
engineering pump can resume checks using the sealed output and the
current source and project authority. The protected candidate reference
then anchors draft preparation and separate exact publication approval.
An opt-in signed GitHub label event enters through authorized work-source
synchronization. The Worker verifies the current collaborator and issue
before resolving the mapped principal and submitting the same exact
source-bound intent used by the CLI and portal.

A pinned Build policy can partition editable paths between two authors.
Both work from the same sealed source and produce separately settled
proposals. The scheduler gates review on both exact author receipts.
The Worker refuses changes outside each partition and verifies the
integrated bytes in the configured protected executor. The final
candidate binds those author dispatches and the reviewer dispatch. A
source-custody reserve can stop new captures under disk pressure while
allowing reads and reconciliation for existing snapshots.
Scoped run observation reads a remote-git source-bound Build candidate from its exact
accepted reference and locally verified receipt, after current grant and
required check gates. This read path makes no SCM request. The correction has
focused build evidence; AT11's complete native restore and observation case
remains open. [V08 flow](diagrams.md#v08-source-bound-build-and-observation)
[Configuration and evidence](../implementation/milestone-v08.md#local-git-capture)

An imported Build owns its task through a durable PostgreSQL head keyed independently of task revision. Admission commits the head, predecessor link, job and accounting together. Execution consults the fence, while the graph uses current read authorization to present historical checkpoints.

## V08 execution architecture target

Private direct loopback can export the exact accepted remote Build diff
through the existing intent review and durable disclosure boundary. The
response binds the diff digest to the pinned Git base and ordinary file mode.
Publication authorization remains a separate operation. Remote path grants
can include individually selected CLI and onboarding files and previously
absent independent regression files.

A pinned offline imported Build can dispatch one author and one reviewer
in sequence. The parent records the candidate only after both dispatches
settle and the configured checks pass. The staged parent uses the existing
local verification lease.

Qualified imported Builds use the same topology with a separate grant per
child. The graph binds the funding mode, all stage ceilings and the grant
expiry. Metered admission commits the full four-call bound in the scheduler
transaction. Confirmed spend and unresolved holds remain attached to the
original child in the ledger. The dispatch record binds the exact source,
child policy and request digest to that child's reservation. The Worker
validates funding-specific holds and prerequisite settlements before
handoff. Dedicated funded senders use their existing committed-dispatch
contracts. The configured verifier runs in a separate local lease.

A pinned excerpt grant binds a UTF-8 byte range to the sealed remote
snapshot. Author and reviewer receive bounded excerpts. Verification and
export use the complete reconstructed files under the same source and
review authority.

For imported staged Builds, readback pairs the terminal parent candidate
reference with the reviewer's durable decision for the exact diff. Bounded
run observations and private export share this evidence check. A revised
Build seals the revised dispatches in the candidate and requires settlements
for both rounds, the original revision request and final acceptance.
The imported workspace review binds its findings and disposition to the
proposal policy and exact candidate diff before it can start that round.

Generated Build dependencies are checked at scheduler admission, dispatch,
Worker handoff and verification completion. Each dependent stage requires
the correct terminal settlement for every prior role on its path. A
conflicting reference fences further work without releasing an uncertain
hold or changing a settled debit.

The [V08 execution specification](../../milestones/milestone-v08-execution.md)
extends the bounded assigned-ticket production path. It plans one authenticated
admission lifecycle for direct requests and supported work-item triggers.
Admission resolves a versioned project and code profile, a sealed source
baseline and exact run authority. The same durable scheduler and accounting
controls govern both local and hosted execution. [Target flow](diagrams.md#v08-source-and-execution-target)

Local deployment can use explicitly authorized local directories or Git
sources, including selected working changes. Hosted execution acquires an
authorized remote repository independently, starting with GitHub. Task
workspaces, execution tools and verification are scoped to that baseline.
Independent checks and exact approval gate candidate delivery. Provider,
hosting, platform, authentication and funding choices remain independently
configured. Distributed access to a developer's workstation is planned for
public V2.

## Stable end-state boundaries

These responsibilities are architectural boundaries, not claims that new classes
or services already exist. Keep their concrete implementations replaceable.

| Boundary | Current evidence and intended responsibility |
| --- | --- |
| Persistence | Existing Core storage contracts and PostgreSQL repositories persist invocation and attempt evidence. Keep legacy and portable identities/lineages, immutable migrations and production/test separation. |
| Scheduling and accounting | Budget preflight and observed consumption exist. B adds durable eligibility, leases, resource/financial reservations and reconciliation without treating uncertain dispatch as safe to retry. |
| Credentials and deployment | Typed profiles compose purpose-bound backends outside Core. Host capability and permission checks must fail closed. Credential rotation and service access need deployment evidence. |
| Providers | Registry and adapters own capability, authentication, transport and usage translation. Native inference needs no agent fields; managed and delegated agent mechanisms keep separate containment obligations. |
| Context intelligence | D retrieves permitted repository content and reviewed history, validates provenance/freshness and budgets context before authorised disclosure. |
| Agent execution and containment | The E draft mediates exact snapshot reads and fixed synthetic execution. Delegated runtime admission requires preventive evidence across filesystem, processes, network, disclosure and external effects. [E scope](../implementation/milestone-e.md) |
| Deterministic verification | Existing policy and result checks are a foundation. F drafts independent deterministic checks over synthetic artifacts. Build/test integration remains planned. |
| Routing | F drafts advisory filtering by mandatory eligibility gates before ranking by reviewed quality, latency and token evidence. Monetary ranking remains planned. |
| Review and escalation | F drafts typed escalation and a review hold. Recording durable human decisions remains planned. G exposes operational status without granting new permissions. |
| Observability | Existing typed lifecycle/quota/consumption records are evidence foundations. Final I correlates metrics, logs and traces with jobs, quality, costs and drift, under redaction, access and retention controls. |

[Current and planned diagrams](diagrams.md#planned-end-state) ·
[Milestone deliverables](../../ROADMAP.md#milestones-bh-delivery-boundaries)

## Execution lifecycle

The current coordinator accepts an explicitly selected provider and one execution proposal. It verifies static policy and initial budget before acquisition. It checks health and applicable catalogue and quota evidence and evaluates fresh budget before a single eligible dispatch. The caller can opt into persistence by registering a task and supplying a stable invocation UUID. Dispatch then requires fresh acknowledged intent. Result acceptance and observed consumption remain distinct from provider status. Lost acknowledgements or unconfirmed outcomes require reconciliation by invocation identity. [Lifecycle diagrams](diagrams.md#execution-lifecycle) · [Coordinator record](../implementation/07.5-execution-coordinator.md)

P verifies a tool-free native fixture. The C candidate composes a separate loopback chat adapter for explicitly selected pure inference. Orchestrator-managed agents remain planned. The current delegated adapter has earlier direct-execution live evidence. Strict coordinated Codex dispatch stops before provider acquisition because required preventive controls are unconfirmed. [Provider architecture](providers.md) · [Codex evidence and controls](../providers/codex.md)

### Shared workflow draft and planned composition

The [CORE draft](../implementation/milestone-core.md) binds step inputs to
the B scheduler, with append-only clarification events in its transaction.
The existing Worker host verifies scoped API callers and routes question
operations into the same store. The following workflow describes further
composition planned for pilot stages.

One management API serves direct callers, the optional portal and the
standalone engineer CLI. Server authentication resolves verified issuer and
subject to a canonical principal, then checks current workspace membership.
Source sync maps assignees with stable external identifiers, independently
of inference and publication. Jira and GitHub issue text supplies task
evidence under disclosure policy.

Before a dependent action in Analyze, Assist or Build, check requirements,
scope, acceptance criteria and the input revision. Missing material evidence
durably pauses the workflow in `AwaitingClarification`. Core owns the
checkpoint and authorised answer validation. Resume rechecks permission,
scope, budget and revision and queues once. Isolated jobs use scoped service
identity. Approval, the branch push and the draft request each first compare an
imported GitHub issue with its synced copy and stop when it changed or cannot be
read. The draft then refers to the issue that this last check confirmed. The publisher receives an exact candidate approval and reconciles
uncertain publication before retry. Humans retain merge and release authority.
[Planned trust and lifecycle diagrams](diagrams.md#planned-end-state)

## Context, routing and resource governance

Personal remote project policies can bind executable Build authority to one
imported task revision. Intent creation and subsequent source and scheduling
authority checks compare the task and revision against the enrolled policy.
The pinned policy digest also binds the work source and the Build policy
containing the writable paths and verifier.

The personal provider-managed Build graph records that the local verifier
uses no inference. The scheduler commits output capacity for author, review
and both possible revision calls. Verification leases still require local
compute and concurrency. The graph binds this policy to the exact Build
and preserves the accounting of earlier graphs.

The dedicated metered sender can verify an independently qualified local input
maximum against the exact request, all-in tariff and original ledger reservation
before its one-use provider effect. The provider usage and independently verified
debit feed the existing settlement path. [Route contract](../deployment/metered-local-token-accounting.md)

The installed management listener attributes protected route refusals using the registered route template and a verified principal when available. The scheduling transaction and scoped journal retain committed policy decisions separately from optional telemetry. A provider route that requires a committed dispatch supplies an exact qualification digest. The scheduler persists its reservation binding, and the subscription launch transaction compares that binding against the current authorized dispatch before starting transport. The application archive and enterprise custody have separate authorities. A custodian can independently pin an encrypted archive version, retention deadline and digest through the portable custody contract. [Event coverage](../audit/v06-governance-event-coverage.md) · [Custody architecture](../deployment/governance-custody.md)

The stock engineering worker uses the local context retriever on authorized, revision-bound Git blobs and explicitly promoted historical evidence. It ranks and budgets optional references within each stage and persists content-free provenance with dispatch. Current principal, source task, reviewed receipt and recipient grants constrain reuse. AWS Context and MCP remain optional external integrations. [Context implementation and boundaries](../verification/v03-context-intelligence.md)

Integrated routing will apply required capabilities, provider availability, security, disclosure grants, budget, quota and operator restrictions as eligibility gates before ranking. Subscription-first remains the macOS reference preference. Operators can choose local-first, cost, quality, latency, privacy, cloud-only, offline-only, explicit selection or custom weighting. Evaluate eligible routes on reviewed outcomes and record the reason. Missing credentials confer no fallback or spending authority. [Routing](../adr/0007-evidence-based-routing.md) · [Configuration](../configuration.md)

Budget preflight exists today. Quota windows, usage credits and currency-denominated spend remain distinct. B supplies atomic reservations and reconciliation within its accepted scope. Monetary dispatch remains disabled. The unverified [T03 draft](../implementation/milestone-t03.md) uses that same boundary for fixed-point member grants and requester-attributed settlement. A versioned quote bounds allowance admission, and provider billing remains independent. Scoped reports combine ledger balances with durable execution evidence. [Accounting](../adr/0004-quota-and-cost-accounting.md) · [Budget preflight](../adr/0012-budget-policy.md)

## Persistence and security boundaries

Personal subscription Build dispatch rechecks the sealed workflow input budget against current deployment and workspace policy at the PostgreSQL handoff.


Windows SCM selects a private NTFS PostgreSQL runtime credential directory when database-backed management is enabled. The Worker selects the exact realm file and validates the handle before reading. PostgreSQL TLS, roles and lineage checks continue through the shared persistence adapter. Native installed evidence is pending. [Windows service boundary](../deployment/windows-native-qualification.md#database-backed-scm-follow-up)

PostgreSQL owns durable execution state and evidence. Production and test have separate databases, roles and credentials. The legacy map remains active. An explicitly selected portable lineage supports default Confluxor and custom identities on fresh PostgreSQL 17 databases. The target placements are local, remote, managed and containerised PostgreSQL. Remote connections require verified TLS and SCRAM. Plaintext is restricted to loopback profiles. The original migrator retains the loopback profile. The portable command consumes explicit connection and credential settings. Default/custom local portable PostgreSQL, TLS/SCRAM and failure-recovery acceptance is recorded; external target-network execution remains unverified. [Database security](database-security.md) · [Connection configuration](../configuration.md#postgresql)

Milestone A accepted migrations 1 and 2 on test, scoped repositories, idempotent writes, versioned transitions and atomic finalisation of local execution evidence and observed consumption. Provider dispatch lies outside the transaction. Quota observations append independently. Production remains unmigrated. [Milestone A implementation](../implementation/08-milestone-a.md) · [Acceptance evidence](../verification/milestone-a-final.md)

Trusted callers authorise input and recipient, task access and funding separately. Treat supplier responses and retrieved context as untrusted. Require confirmed preventive controls for the exact scope, validate paths under host semantics and apply equivalent fail-closed defaults across native and containerised deployments. Protect credentials, raw data and identifiers from exported evidence. [Tool authorisation](../adr/0008-explicit-tool-authorisation.md) · [Security and spending](../adr/0005-security-and-spending.md)

During V06 recovery, the host loads current withdrawal evidence separately from workspace authority. The PostgreSQL scheduler checks and replays exact post-cutoff membership before opening workspace access. Effect authorization, durable intent and outcome reconciliation retain their existing provider-independent boundaries. [Recovery and effects](diagrams.md#native-client-transport-and-recovery-admission)

## Implementation status and target gates

The provider registry, coordinator, execution and budget policy have offline fixture evidence. Codex discovery and earlier direct delegated execution have scoped live evidence. PostgreSQL test persistence and interactive native Keychain retrieval have scoped live evidence. External target-network PostgreSQL, unattended credentials and same-user process isolation remain unverified. Six native portable target suites have scoped hosted evidence. [Foundation history](../implementation/) · [Coordinator checkpoint](../verification/phase-07-final.md) · [Verification history](../verification/)

Milestone P verifies configurable composition and contract independence on ARM64 macOS. P.2 implements the fresh portable database lineage, mounted secrets and a separate database tool alongside the container probe. Local PostgreSQL and ARM64/x64 container acceptance is recorded, as are both interactive test-purpose .NET Keychain reads. Exact protected admission is reconciled and six native hosted targets passed. [P acceptance](../verification/milestone-p-closure.md). B subsequently accepted durable scheduling and accounting in its documented scope. C, D and E landed on main within their documented scopes: opt-in loopback inference, scoped local context and managed operation grants. F landed with advisory routing and synthetic coordination. G proposes opt-in HTTPS loopback management for a fixed queue check. Managed context beyond that scope, managed agents, routing, management and unattended operation follow their roadmap gates. [Roadmap and acceptance criteria](../../ROADMAP.md)

## Planned T08 adoption and outcome reporting

Versioned facts from task intake, attempts, metering and review feed a
rebuildable projection. The shared reporting API applies present-day scope
and disclosure checks to views, exports and links. Adoption counts eligible
humans who initiate admitted work. Outcomes count distinct admitted items
through a declared cutoff and require reviewed acceptance. Retries remain
attempts and missing usage stays explicitly incomplete. Coaching uses
deterministic rules and comparable cohorts with disclosed coverage. Admin
named review requires a separate grant. Small cells and subtractable
aggregates are suppressed when disclosure would expose another member.

The projection has no authority over execution, clarification, entitlements
or accounting. External outcome sources and exports use optional adapters
outside Core. T08 starts with a fixture sink and synthetic chart data.
[Reporting PNG](../team-platform/assets/quality-reporting.png) ·
[Editable Mermaid](../team-platform/assets/quality-reporting.md) ·
[Synthetic chart examples](../team-platform/assets/quality-dashboards.png)

## Architecture decisions

The [T04 draft](../implementation/milestone-t04.md) composes the existing
management API, CORE, B and the coordinator. The engine owns the trusted
Docker launcher and Bedrock transport. The paths below require deployment
composition and verification before activation.

```mermaid
flowchart LR
    Client[Scoped API client] --> API[T01 identity and T02 task revision]
    API --> Gate[CORE evidence and owner decisions]
    Gate --> Lease[B scheduler and T03 requester allowance]
    Lease --> Route[F route and execution coordinator]
    Route --> Inference[Engine inference adapter]
    Lease --> Launcher[Trusted Docker launcher]
    Launcher -->|Pinned tree and check| Sandbox[Disposable workload with egress denied]
    Sandbox -->|Exit evidence| Launcher
    Launcher --> Review[Fenced candidate metadata]
```

[Server-owned workflow decision](../adr/0029-engineering-workflow-execution.md)


1. [.NET 10 and PostgreSQL 17](../adr/0001-dotnet-and-postgresql.md)
2. [Subscription-first providers](../adr/0002-subscription-first-providers.md)
3. [App-server discovery and CLI execution](../adr/0003-codex-discovery-and-execution.md)
4. [Quota and monetary accounting](../adr/0004-quota-and-cost-accounting.md)
5. [Security and spending boundaries](../adr/0005-security-and-spending.md)
6. [Provider-independent context](../adr/0006-provider-independent-context.md)
7. [Evidence-based routing](../adr/0007-evidence-based-routing.md)
8. [Explicit tool authorisation](../adr/0008-explicit-tool-authorisation.md)
9. [Context orchestration](../adr/0009-context-orchestration.md)
10. [Execution modes](../adr/0010-execution-modes.md)
11. [Provider registry and ownership](../adr/0011-provider-registry.md)
12. [Deterministic budget preflight](../adr/0012-budget-policy.md)
13. [Provider-independent execution coordination](../adr/0013-execution-coordinator.md)
14. [PostgreSQL persistence](../adr/0014-postgresql-persistence.md)
15. [Hardware and platform independence](../adr/0015-hardware-and-platform-independence.md)
16. [Opinionated defaults and architectural independence](../adr/0016-opinionated-defaults-and-architectural-independence.md)
17. [Protected test integrity](../adr/0017-protected-test-integrity.md)
18. [Portable composition and database identity lineage](../adr/0018-portable-composition-and-database-lineage.md)
19. [Fresh portable PostgreSQL lineage](../adr/0019-fresh-portable-postgresql-lineage.md)
20. [Cryptographic agility and post-quantum readiness](../adr/0020-cryptographic-agility-and-post-quantum-readiness.md)
21. [Atomic accounting and durable scheduling](../adr/0021-atomic-accounting-and-durable-scheduling.md)
22. [Loopback chat inference](../adr/0022-loopback-chat-inference.md)
23. [Local management host](../adr/0023-local-management-host.md)
24. [Observability instruments and reference overhead](../adr/0024-observability-instruments.md)

## Capability overview

Generated Builds can bind a supplemental executable check. The Windows Worker selects a local Hyper-V guest with rootless container isolation and adds the check outcome to the candidate report after existing declarative verification and review. Core uses only the shared check contract. Recovery preserves accounting, approvals and candidate state under their existing authority. [Windows execution ADR](../adr/0045-windows-executable-build-isolation.md)

| Capability | Status | Scope |
| --- | --- | --- |
| Provider abstraction and registry | **Implemented · offline verified** | Separate health, model, quota and execution contracts. Explicit enablement and lazy acquisition. |
| Codex subscription integration | **Implemented · limited live evidence** | App-server discovery and earlier direct delegated execution have live evidence. Strict coordinated execution currently stops before acquisition. |
| Native inference | **C draft · P synthetic evidence** | Native requests can omit agent fields. Explicit loopback chat awaits verification. |
| Local inference | **Planned · optional** | A local CPU or accelerator runtime may be integrated behind the same provider contracts. |
| Cross-platform deployment | **Six native targets verified in portable scope** | Portable probe/policy suites passed on macOS, Linux and Windows ARM64/x64. Both Windows architectures have separate scoped SCM management evidence. Container and full target deployment retain their own gates. [Windows ARM64 evidence](../verification/v06-windows-arm64.md) · [Windows x64 evidence](../verification/v06-windows-x64.md) |
| Profile-driven composition | **Offline verified on six native targets** | A standalone probe validates settings and composes the registry. The heartbeat worker remains separate. |
| Execution coordination | **Implemented · offline verified** | Evaluates one explicitly selected provider and can dispatch once after the gates pass. |
| Execution policies | **Implemented · offline verified** | Checks caller grants, access scope and confirmed preventive capabilities. |
| Budget and quota evaluation | **Implemented · offline verified** | Deterministic preflight checks explicit grants, estimates, quota freshness and reserve, and configured ceilings. |
| Provider and platform independence | **Accepted · P scope** | Dependency enforcement, retrospective audit and contract verification across two substantially different execution mechanisms. |
| Durable persistence | **Implemented · live verified on test** | PostgreSQL store for execution, lifecycle, policy, consumption and quota evidence. Coordinator persistence is opt-in. |
| Idempotency | **Implemented · live verified on test** | Stable invocation identity, exact write replay detection and conflicting-write rejection. |
| Optimistic concurrency | **Implemented · live verified on test** | Expected-version checks on execution transitions. |
| Atomic execution finalisation | **Implemented · live verified on test** | Terminal state, completion evidence and observed consumption commit together. Quota append is independent. |
| Atomic financial reservations | **Accepted · B scope** | Atomic cross-account reservation and idempotent actual-use reconciliation. Six native hosted targets passed; qualified monetary dispatch has V02.8 synthetic coverage; live funded deployment remains open. |
| Durable scheduling | **Accepted · B scope** | Durable eligibility, fenced leases, pre-dispatch deferral and uncertainty recovery. Local database and six native hosted targets passed. |
| Context intelligence | **V03 stock implementation** | Scoped local sources and reviewed history with durable dispatch provenance, relevance ranking and complete stage byte/estimated-token ceilings. |
| Managed agent tools | **Planned · E** | Orchestrator-mediated tool calls with explicit authorisation. |
| Intelligent routing | **Draft · F** | Propose an eligible provider and model using reviewed comparative evidence. |
| Multi-agent orchestration | **Draft · F** | Coordinate staged synthetic author and reviewer submissions with independent verification and a review hold. Durable integration remains planned. |
| Evaluation and benchmarking | **H draft · synthetic queue fixture** | Durable admission, reopen and drain timing plus reliability assertions. Representative model quality and deployed performance remain open. |
| Management dashboard and API | **G draft** | Loopback HTTPS, explicit bearer grants, fixed queue checks and status. |
| Unattended operation | **G draft** | Foreground supervisor contract, readiness and restart recovery for the local queue. Runtime and service credential evidence pending. |
| Integrated observability | **Private V04 candidate** | Transactional workspace evidence, measured spans, scoped dashboards, ledger projections, drift policies and incident delivery. [Reference topology](../adr/0039-integrated-operational-observability.md) · [Acceptance status](../verification/v04-runtime-acceptance.md) |
| Cryptographic agility | **Accepted direction · verification pending** | ADR 0020 preserves immutable hashes and requires capability-aware policy, migration and H readiness evidence; no post-quantum security claim. |

[Architecture overview and ADR index](overview.md) · [Provider architecture](providers.md) · [Milestone A implementation](../implementation/08-milestone-a.md)

## Engineering principles

| Principle | Enforcement and direction |
| --- | --- |
| Hardware and OS independence | Keep portable business logic, configuration and filesystem handling in the core design. Select host adapters by capability and require equivalent security guarantees on every platform. |
| Provider independence | Core defines execution, discovery and persistence contracts. Codex and PostgreSQL details live in separate projects. |
| Explicit authorisation and default deny | Trusted callers grant modes, resource access and funding explicitly. Incompatible or unconfirmed required capabilities stop execution before acquisition. |
| Conservative capability claims | Declaration, runtime observations and retrospective telemetry have different evidentiary weight. Preventive enforcement requires confirmation. |
| Durable execution intent | With persistence configured, the coordinator records an invocation and acknowledges a fresh attempt before dispatch. |
| No automatic redispatch after uncertainty | The coordinator stops on an unconfirmed write or replay and allows investigation by invocation UUID. B adds fenced pre-dispatch recovery and idempotent reconciliation; uncertain dispatch remains held. |
| Exact resource accounting | Preserve observed token counts, duration and consumption in their native units. Unknown observations stay unknown. |
| Separate quota, credits and currency | Subscription windows, usage credits, prepaid currency and metered currency remain distinct. B has accepted atomic admission/settlement in its recorded scope; paid provider dispatch remains disabled. |
| Context provenance | Planned retrieval preserves source identity, permissions and freshness before context assembly. |
| Verification before knowledge promotion | Planned shared knowledge accepts verified, reviewed outcomes with provenance. |
| Test and production isolation | The reference local deployment uses distinct databases, owners, runtime logins and migrator logins. Peer and SCRAM authentication and default-deny access are documented and checked. |

[Security and spending ADR](../adr/0005-security-and-spending.md) · [Provider-independent context ADR](../adr/0006-provider-independent-context.md) · [Security policy](../../SECURITY.md)

## Technology stack

| Technology | Repository baseline | Requirement |
| --- | --- | --- |
| .NET and C# | Projects target `net10.0`. SDK floor `10.0.100`, with later stable .NET 10.0 feature bands allowed. | Required to build and run the .NET tools. |
| Microsoft.Extensions | Hosting and Logging.Abstractions `10.0.15`. | Restored packages for the worker and Codex adapter. |
| PostgreSQL | Major version 17, with 17.12 recorded on the reference host. | Required for live database integration. |
| Npgsql | Pinned to `10.0.4`. | Restored by the persistence project. |
| Python | 3.9 or later. | Required for full offline verification and PostgreSQL operator tooling. |
| Bash and Git | Existing shell tooling and Git checkout, with no project version pins. | Required for repository workflows and script verification. |
| Homebrew | The bootstrap uses formulas for missing dependencies. | Used for automated setup on native Apple Silicon macOS and the reference PostgreSQL deployment. Existing compatible tools can satisfy the offline profile. |
| macOS Keychain and Swift | Keychain for local PostgreSQL credentials, with a Swift helper for provisioning. | Required by the current macOS database operator workflows. Apple's Swift compiler is needed when building the helper. |
| Codex CLI | `0.173.0` is a recorded reference version. | Required for live Codex discovery and delegated execution only. |
| AWS CLI and local runtimes | Optional future integrations. | Outside the offline baseline. |

[Installation prerequisites and reference versions](../installation.md#prerequisites) · [SDK selection](../../global.json)

## Repository structure

```text
.
├── Confluxor.slnx                 # Nine projects in the .NET solution
├── global.json                                  # Stable .NET 10 SDK selection
├── config/
│   └── providers.json                           # Native macOS reference configuration example
├── src/
│   ├── Confluxor.Core/                       # Provider contracts, coordination and policy
│   ├── Confluxor.Persistence.PostgreSql/     # Npgsql repositories and immutable migrations
│   ├── Confluxor.Providers.Codex/            # Codex discovery and delegated execution
│   └── Confluxor.Worker/                     # Hosted heartbeat scaffold
├── tools/
│   ├── ConfluxorHost/                          # Typed configuration and startup probe
│   ├── CodexProbe/                              # Developer protocol diagnostics
│   ├── CodexSmokeTest/                          # Standalone provider smoke CLI
│   └── DatabaseMigrator/                        # Versioned database migration CLI
├── tests/
│   ├── Confluxor.Providers.Codex.Tests/      # Application and provider fixture harness
│   └── Confluxor.Persistence.Tests/          # Offline and authorised live persistence checks
├── scripts/
│   └── postgresql/                              # Database runbooks, setup and acceptance tooling
└── docs/
    ├── adr/                                     # Architecture decisions
    ├── architecture/                            # Diagrams and trust boundaries
    ├── implementation/                          # Milestone and phase records
    ├── providers/                               # Provider integration reference
    └── verification/                            # Recorded acceptance and test evidence
```

[Documentation index](../README.md) · [Changelog](../../CHANGELOG.md)

## Known limitations

- **Platform acceptance is scoped.** Six native portable suites and ARM64/x64 Linux container probes passed. External target-network PostgreSQL and unattended operation need deployment-specific acceptance. Both interactive test-purpose .NET Keychain reads have scoped evidence.
- **Production remains unmigrated.** Production composition, rollout and writes require explicit operator authorisation.
- **Unattended credential access is unverified.** The live evidence covers interactive native Keychain retrieval. Same-user process isolation remains outstanding.
- **Waiting does not extend an imported Build's start window.** An imported Build that waits for the checks of another Build longer than the start window of its verification stage still stops with `ExecutionDeadlineExceeded`.
- **Clean-install database provisioning is unverified end to end.** The accepted live run used an existing secured environment.
- **Codex preventive containment remains outstanding.** Strict coordinated execution is denied. Hard prevention of usage-credit consumption remains unverified, and subscription quota checks are non-atomic.
- **Execution and storage have separate failure boundaries.** Provider inference lies outside database transactions. B has local evidence for lost application acknowledgement after a real commit; this does not establish provider completion or new PostgreSQL wire-level fault acceptance.
- **The worker is a scaffold.** B scheduling/accounting is an accepted library path. The C host draft composes loopback chat. Context assembly, managed agents and real-task management integration remain planned. The separate G draft manages fixed local queue checks.

## B scheduling boundary

Core now supplies provider-independent atomic accounting and durable scheduling
contracts/transitions, plus an explicit handoff to the existing coordinator.
PostgreSQL implements the optional storage contract. Full local offline regression, disposable
database checks and six native hosted targets passed.
No worker service or management API is enabled. [Implementation](../implementation/milestone-b.md)
· [Evidence](../verification/milestone-b.md) · [ADR 0021](../adr/0021-atomic-accounting-and-durable-scheduling.md)

## T05 serialization compatibility repair (4 December 2026)

The bounded repair uses explicit source-generated JSON metadata for v1 review
seals/reports, the T04 policy binding, candidate metadata, GitHub publisher HTTP
messages and scheduling persistence. It retains existing bytes, SHA-256 formats,
strict persistence options and publication controls. No migration, dependency,
default or provider/platform requirement changed.

[Verification and current limitations](../verification/t05-serialization.md).

## Repository-development governance

The [temporary private V1 profile](../development/private-v1.md) controls repository
engineering approvals only. Runtime policy and product publication approvals never
read that profile. Strict tools are preserved for independent restoration before
release. [ADR 0030](../adr/0030-private-v1-autonomous-development.md).

## T05 publication boundary

The optional publisher consumes exact reviewed manifests and durable create claims.
Git transport uses isolated metadata; source configuration never controls credential
or destination behavior. Both PostgreSQL lineages preserve intent, claim and receipt
across restart. Uncertain claims remain unresolved without another POST. See
[ADR 0031](../adr/0031-isolated-git-publication-metadata.md) and
[acceptance scope](../verification/t05-acceptance.md).

## T06 optional clients (scoped local acceptance)

The management API remains the only authority boundary for the optional engineer
CLI and team portal. Scoped read projections reuse current membership, backlog and
question policies; versioned credit receipts wrap the existing ledger transaction.
Public client tokens stay in process/tab memory. Web assets can be omitted without
removing any API route. CLI packaging has no Worker/Core/database/provider or web
asset dependency. [Decision](../adr/0032-optional-workspace-clients.md) ·
[Client evidence](../verification/t06-clients.md).

## T07 operational stop boundary

```mermaid
flowchart LR
    Config[Trusted startup configuration] --> Stops[Stop-only operational controls]
    Stops --> Admission[Admission transaction]
    Stops --> Dispatch[Final acquisition and invocation fences]
    Stops --> Build[Build checkpoints]
    Stops --> Publish[Still-approved publication callback]
    Authority[Existing product authorization and ledger] --> Admission
    Authority --> Dispatch
    Authority --> Publish
    Publish --> Claims[Durable claim and receipt reconciliation]
    Plan[Read-only pilot planner] --> Gates[Open deployment evidence gates]
```

Controls remove permission only. They preserve holds, exact human approvals and
uncertain claims; they do not undo an in-flight effect. The planner has no execution
or credential-loading path. [ADR 0033](../adr/0033-pilot-operational-stops-and-rehearsal.md).

## T08 optional reporting boundary

```mermaid
flowchart LR
    Runtime[Immutable scheduling and execution receipts] --> Projection[Rebuildable versioned projection]
    Reviewed[Authorized human outcomes and structured metadata] --> Journal[Retained reporting evidence journal]
    Journal --> Projection
    Rights[Current workspace and resource rights] --> API[Scoped reporting API]
    Rights --> Handoff[Current mutation receipt authority]
    Journal -->|Exact committed mutation| Handoff
    Handoff -->|Bounded and journaled| Clients
    Projection --> API
    API --> Self[Self or explicitly granted named views]
    API --> Disclosure[Small-group suppression and frozen weekly releases]
    Disclosure --> Clients[Optional CLI and portal tables/charts]
    Self --> Clients
    Disclosure --> Export[Versioned aggregate-only sink contract]
```

There is no reporting-to-execution authority path. Human acceptance is distinct from
job completion and PR publication. The optional journal never rewrites accounting.
A sink is explicitly supplied by trusted integration; no vendor connector or background
transmission is registered. [ADR 0034](../adr/0034-rebuildable-outcome-reporting.md).

## Scheduling persistence in V04.1

The worker probes due work and expired leases before opening a transition. It reads a job checkpoint or current authority at a consistent instant. Admission and settlement include the job, replay identities, applicable active jobs and independently aggregated reservation totals. Reporting can still inspect the full ledger. Native qualification and the historical-growth experiment have separate gates. [Consistency and locking](../adr/0040-operation-specific-scheduling.md)

V05 binds uncertain financial and publication effects to their original durable identities. Current workspace authority gates recovery. A lost response cannot establish unused funds or a missing draft. [Recovery and publication diagram](diagrams.md#interrupted-execution-and-publication) · [Decision and alternatives](../adr/0041-receipt-bound-reconciliation.md)

Reference-host acceptance derives a complete inventory from the candidate. Checkout-local verifier state binds suite outcomes and the final native decision. This adds no product execution or provider dependency. [ADR 0042](../adr/0042-revision-bound-native-verification.md)

PostgreSQL reads an exact status from the job, its first checkpoint, settlement flags, current source task and relevant current memberships in one read-only repeatable-read transaction. The questions endpoint selects addressed open jobs after the cursor and applies current source and membership authority before filling the page. Run history, other listings and storage adapters without the projection retain the snapshot implementation. [Scheduling read contracts](../adr/0040-operation-specific-scheduling.md)


## V06 durable execution recovery

```mermaid
flowchart LR
    Job[Authorised dispatch and lease] --> Binding[Exact provider and reservation binding]
    Binding --> Invoke[Provider adapter]
    Invoke --> Observe[Qualified terminal observation]
    Observe --> Ledger[Existing scheduler and settlement]
    Approval[Exact publication approval] --> Current[Current authority at repository reads]
    Current -->|Full proof| Branch[Durable branch intent]
    Branch -->|Full proof for branch handoff| Confirm[Exact remote branch reconciliation]
    Confirm -->|Full proof| Draft[Single acknowledged draft intent]
    Draft -->|Full proof before POST| Receipt[Canonical receipt]
    Receipt --> Rights[Current disclosure authority]
    Work[Trusted Git or artifact stage] --> Ticket[Durable scratch ownership]
    Ticket --> Lifetime[POSIX descriptor or Windows Job Object]
    Lifetime --> Retire[Exact inactivity before cleanup]
```

Provider and OS primitives stay behind trusted composition. Unavailable
evidence leaves the matching dispatch, reservation or publication claim
unresolved. [Recovery and native gates](../verification/v06-execution-recovery-completion.md)

## Optional strict transports and custody epochs

The Worker owns HTTPS selection and authenticates a separately trusted ingress.
The supervised guest path can select its own hybrid KEX requirement. The same
application controls continue after the transport checks. The operator owns
archive and credential epochs, with durable acknowledgement before the active
writer or credential generation can change. [Deployment topology and boundaries](diagrams.md#optional-transport-and-custody-boundaries)

## Installed model evidence

The optional gateway model-review profile binds launch to an independently approved exact installed model. Its qualification artifact and the model catalogue keep separate revisions and enforcement boundaries. Local gateway credential custody can be independently verified through a dedicated management grant. [Qualification and boundary diagram](../frontend/v06.1/provider-model-qualification.md)

## Private V07 distribution

This section records the V07 packaging boundary. For V09 the approved personal setup derives identity from the verified OS account, serves personal clients locally by default, and uses transparent protected sessions. Shared and remote access retain explicit authentication. Both compose the same engineering pipeline. On-demand OS privilege authorization is a separate exact-operation boundary. The corrected personal behavior awaits implementation and independent installed qualification. [ADR 0049](../adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md) · [Trust diagram](diagrams.md#v09-personal-identity-and-privilege-target)

The self-contained CLI and Worker are published independently per runtime
identifier. Archive, native installer and package-manager metadata are outer
delivery concerns. The configuration probe and separate migrator ship with
the Worker. The optional portal uses the same management API as the CLI.
A package installer writes the program files. The operator and existing host
service own configuration, credentials, readiness and runtime state.
[Artifact and host boundaries](diagrams.md#v07-installed-clients-and-runtime)

The guided Apple Silicon setup composes stock PostgreSQL and Worker binaries,
uses a private desktop-user LaunchAgent and pins a loopback listener trust
anchor at the client. Identity enrollment remains independently governed.
Privileged exception history reuses the lifecycle and durable security
decision tables with fresh owner authentication and current membership at
delivery. It does not give the runtime new archive access.

The opted-in personal ChatGPT imported Build route binds its installed budget
to the existing catalogue qualification and signed sender permit. Workspace
input policy can tighten the installation ceiling before the effective input
limits are sealed with the Build policy. The scheduler derives output demand
from the four stage grants and evaluates existing account commitments at
admission. The receiver enforces the original permit deadline after handoff.
See [Personal imported Build budgets](../deployment/dedicated-provider-sender.md#personal-imported-build-budgets).

## V1 Build lifecycle foundation

For the later integrated Build options and actual issue-to-draft evidence, see [Current governed Build lifecycle](build-lifecycle-current.md).

The Build lifecycle policy and transition contracts separate workflow progress
from provider attempts and local verification. Migration 1052 adds the durable
records in the existing orchestration and accounting schemas. The private
candidate exercises the policy-bound path offline. The installed pilot
awaits cumulative lifecycle qualification. The [Phase 0 contract](../verification/build-lifecycle-phase0.md)
records the schema and historical accounting invariants.

Migration 1053 extends the existing restricted sender function to check the
durable attempt and current task head, the checkpoint's subscription flag,
and the exact credential generation and stable route. It retains the same
sender role and uses the existing scheduler lock for revocation and
maintenance checks.

Migration 1054 adds an immutable adoption link from a typed successor to a
legacy predecessor's completed author and uncertain reviewer. The authorized
adoption action verifies each sealed source artifact by its own SHA-256 and
compares their execution-relevant content. The capture run ID and timestamp
may differ; file bytes, Git identity, source instruction, policy and repository
must match. It also checks the original stage
receipts, records the author artifact hash and moves only the successor to
Review. Core re-evaluates the original proposal against the successor policy
after validating its strict structure and source preimages. The original
response bytes, review dispatch and reservations remain untouched. The
scheduler refuses author dispatch for a legacy successor until this link
exists, and its existing reservation accounting includes the predecessor.

Intake and new inference handoffs require current source evidence. An
authorized requester receives `AuthorityRenewalPending` for an expired
observation and `SourceChanged` when the pinned issue content has moved.
Committed invocations still use their admitted authority, which genuine
membership, source or credential withdrawal can revoke.

For a policy-bound Build, the engine records the input digest and attempt
number on the existing scheduler job. It binds an accepted output digest to
the exact settled dispatch before advancing the run. A subsequent poll
validates the stored bytes against that digest before reusing the result.
The stage output record normalizes digest text to lowercase. Prior request
references and wire diff digests retain their established formats.
Admission subtracts active holds and conservatively committed token exposure
from the effective limit. Only confirmed provider usage advances consumption.
The [Phase 1A verification record](../verification/build-lifecycle-phase1a.md)
describes the offline coverage and the remaining lifecycle boundaries.

Local verification saves the accepted candidate and the next Build position
in one transaction. The remote commit step reads the accepted candidate and
diff by digest and reacquires the exact sealed Git base in private custody.
Within the pinned commit deadline it recreates and checks the deterministic
commit and tree, then writes an immutable private commit marker. The scheduler
records the sealed manifest in the existing stage outputs and advances to
draft approval in the same transaction. Exact replay must match the marker
and that seal. A missing or corrupt reviewed artifact or commit marker blocks
approval and new publication effects. Draft receipt reconciliation can still
observe an effect already accepted by GitHub.

Publication checks the exact approved manifest, requester identity and SCM
authority. Explicit approval, branch reconciliation and draft receipt each
advance the run within the corresponding existing scheduler transaction.
Git and GitHub API operations share the pinned per-stage execution budget.
Lookup can reconcile an existing exact draft after an interrupted response
without creating a second draft or a second branch.
The publisher compares the live target commit with the approved base before a
branch push and again before draft creation. A verified move records
`BaseAdvanced` and exposes the observed commit to the authorized caller. If the
branch was already pushed, its existing claim stays available for reconciliation.

The existing run graph reads the durable position and the original and
successor attempt identities from the same database snapshot. It rechecks
requester, project and task access at disclosure. A stale source observation
can still close new admission and dispatch. An authorized requester can read
retained progress after that observation expires through the portal's Stage
graph tab.

The scheduler singleton owns the installation's durable maintenance mode and
epoch. An authorized maintenance change uses the same writer lock as new
admission and dispatch. Entering maintenance requires a closed installation
and no leased or dispatching work. Historical unresolved dispatches and their
reservations are retained. The Worker binds the epoch at startup, so a Worker
from an earlier epoch cannot acquire authority or write a later checkpoint.

Policy-bound verification uses the configured Verify stage duration for the
contained job and the scheduler's absolute finish time for verification,
artifact staging and completion. The contained job supports 2 through 600
seconds. The lower bound allows bounded process setup. The upper bound limits
the lifetime of a verifier that loses its caller. Docker records the exact
scheduler lease and reconciles owned containers before attempting a new lease.
Headless macOS recovery requires profile custody outside the user's interactive
file-consent directories.

Source freshness controls new inference handoff. After independent review,
local verification and draft publication use the admitted source identity and
current workspace, task and project authority. They continue after a projection
expiry while the source remains authorized and the sealed revision still
matches. Publication separately checks current SCM credentials and the exact
target commit at its effect boundaries.

Newly admitted Builds also seal the effective input limits, response and
excerpt boundaries, and provider egress identifiers into the existing stage
graph. Local verification and draft preparation can reconstruct that exact
plan without a current provider connection. A new inference dispatch still
requires current sender authority.

Policy-bound Builds use a local compute slot for contained verification
independently of the author and reviewer funding routes. The verifier still
requires sealed source and review evidence, current workspace authority and
the installation's global execution permission.

A policy-bound Worker may reopen expired, authenticated static gateway
metadata with the route disabled. This lets completed stages continue through
local verification and SCM publication. An expired gateway cannot admit,
dispatch or recover a sender operation through that registration.

For a historical Build classified by migration, authorized graph reads show
the retained stage evidence and `LegacyStateUnclassified` when the original
progress was ambiguous. The graph read renews no authority or deadline.

The policy-bound personal route can also reopen when its catalogue observation
has expired and the selected grant and receiver pins still validate. Startup
does not read the catalogue. The registry exposes the route as disabled until
the existing authenticated, bounded renewal obtains a current observation for
the same enrolled route. Grant or enrollment changes still fence dispatch.
If a stage cannot obtain a current launch window, continuation reports
`AuthorityRenewalPending` with the settled contributions intact. A failed
renewal does not register an attempt or reserve inference capacity.
The same pinned stage policy bounds the remote permission checks before
capture or inference. Typed Git reacquisition uses the caller's publication
deadline. Standalone and compatibility reads retain their existing short
transport limits.

The draft publisher may resume a branch intent whose ref is absent when it
has no branch acknowledgement. The native Git writer uses an atomic
create-only lease and rechecks the approved candidate and target at launch.

The existing workspace receipt-recovery operation uses the authenticated
sender's exact original dispatch binding to settle personal subscription
usage. A missing sender observation leaves the reservations held. The
coordinator's local execution record cannot establish that a personal
subscription handoff incurred zero usage.

An invalid author proposal or unchanged revision ends the Build at that
stage. The scheduler rejection and lifecycle failure commit together against
the exact settled attempt. A valid review can still reject a candidate or
request a revision beyond the allowed round. All observed usage remains in
the original settlement.

Historical personal output manifests share an 8 KiB read limit at host,
Worker and sender startup. It accommodates ten indented original attempt
bindings with the longest supported provider identifier. The exact file pin,
individual identities and all capacity ceilings are still checked.

The owner capacity endpoint and the installation finance panel show confirmed
consumption, assumed ceiling exposure, effective commitment and the number of
attempts with unknown usage. Held reservations and the configured output
overlay remain separate. The existing personal-capacity CLI emits the same
read-only response.
### Pinned historical review occupancy

For a personal subscription pilot with a version 2 mixed-history policy, a
historical uncertain Build review can be isolated from local qualification
occupancy only if its original author is completed and terminally settled.
The review dispatch identity and every unknown-usage reservation remain in
the durable ledger. This affects local capacity admission only; it does not
settle, replay, or revoke the original review.
An expired source-free qualification with no claim, dispatch, reservation or
settlement remains durable but does not require an uncertain-dispatch manifest
entry during stopped sender rebinding.
