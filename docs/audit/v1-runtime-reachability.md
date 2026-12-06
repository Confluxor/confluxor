# Runtime reachability at 31a1983

An engineer can validate configuration, import an issue with configured adapters and use local management operations. The installed reference workflow cannot take that issue through a subscription-funded agent to a verified draft. Three independent breaks are visible in source: no engineering composition in the executable, no eligible strict Codex dispatch, and no model-to-Build authoring path.

```mermaid
flowchart TD
  Config[Static configuration] --> Registry[HostComposition registry]
  Registry --> Local[Explicit loopback one-shot inference]
  Registry --> Codex[Codex discovery]
  Codex --> Deny[Strict agent denied before acquisition]
  Worker[Worker executable] --> Heart[Heartbeat]
  Worker --> Manage[manage on loopback TLS]
  Manage --> Queue[Operational queue checks]
  Manage --> Workspace[Configured identity, backlog and reporting]
  Inject[Injected workflowComposition] -.-> Api[EngineeringWorkflowApi]
  Api --> Plans[Trusted plans and estimates]
  Plans --> Schedule[DurableScheduling and input gate]
  Schedule --> Analyze[Analyze or Assist scheduled inference]
  Schedule --> Build[Build using supplied files and container checks]
  Build --> Approval[Exact review and human approval]
  Approval --> Draft[Claim, draft publication or reconciliation]
```

The source checkout starts with `python3 -I -B scripts/check-portable.py check`. `dotnet run --project src/Orchestrix.Worker -- manage` calls `ManagementHost.RunAsync()` without arguments. Other arguments enter the heartbeat host. The management host maps the engineering API only when its optional factory returns a service. Identity, durable scheduling and workspace flags do not supply this factory. It accepts only its explicit HTTPS loopback authority, requires a private PEM key on Unix and rejects Windows at key validation. Its local queue pump is independent of the B scheduler. T06 portal and CLI are optional HTTP clients and have no separate admission authority. [Worker entry](../../src/Orchestrix.Worker/Program.cs) · [Management composition](../../src/Orchestrix.Worker/Management/ManagementHost.cs) · [Heartbeat](../../src/Orchestrix.Worker/Worker.cs)

`OrchestrixHost check [configuration-file]` constructs enabled/disabled registrations without network access. `infer <configuration-file> <provider-id> <model> --approve-one-local-slot` can submit a bounded stdin prompt to a configured loopback chat endpoint. The separate host exposes scheduled execution as a composition method requiring storage and a resolver. CodexSmokeTest health/discover and prior directly authorized agent smoke execution exercise different authority from product job dispatch. Using Codex to build this repository supplies no Orchestrix production evidence. [Static and single-invocation host](../../tools/OrchestrixHost/OrchestrixHost.cs) · [Factory](../../tools/OrchestrixHost/HostComposition.cs)

For strict Codex, filesystem reads/writes, network, MCP, web search, browser automation, onward disclosure and external effects lack confirmed preventive guarantees. Shell blocking is explicitly unsupported. Workspace-scoped policy binding, exact allowlists and hard no-additional-credit enforcement also lack required support. ChatGPT login, disabling features, process cleanup and recorded tool events are separate facts. Subscription discovery observes quota windows and additional-credit balances; it cannot reserve the entire external account against concurrent consumers. No API-funded fallback follows. [Strict audit](../verification/phase-07.7.1-security-audit.md) · [Production adapter](../../src/Orchestrix.Providers.Codex/CodexExecutionAdapter.cs)

`EngineeringWorkflowComposition.Create` accepts caller-owned plans, estimates, registry and optional Build/Git dependencies. `ContinueAsync` rechecks authority, resolves governed inputs and reevaluates evidence-based routing for inference. Thus F is integrated in a service method even though it has no stock dispatch path. Build runs named checks on pre-materialized file bytes pinned to a run and base revisions. A check exit code establishes the result of that check; it does not establish who generated those bytes. [Composition](../../src/Orchestrix.Worker/Workflows/EngineeringWorkflowComposition.cs) · [Continuation](../../src/Orchestrix.Core/EngineeringWorkflowService.cs) · [Scheduled Build](../../src/Orchestrix.Core/ScheduledEngineeringBuild.cs)

## Transition and capability evidence

|Requirement|Capability|Source symbol|Entry availability|Implemented behavior|Boundary|
|---|---|---|---|---|---|
| R-RUN-001 | Install and start | Program.Main / ManagementHost.RunAsync | Yes, source checkout | Portable config check; heartbeat worker and optional local HTTPS management | No installed unattended engineering worker |
| R-RUN-002 | Register eligible provider | HostComposition / ProviderRegistry | Yes, separate host | Static capability listing and lazy acquisition by ID | Management has no registry configuration path |
| R-RUN-003 | Authenticate provider | CodexExecutionAdapter | Yes, direct diagnostic | Checks CLI subscription login before invoking exec | Does not establish scoped coordinated authority |
| R-RUN-004 | Submit or import work | WorkSourceBacklog / BacklogApi | Yes, configured work sources | Jira and GitHub adapters page and import attributable canonical issue revisions | Tenant mappings and live source acceptance outstanding |
| R-RUN-005 | Verify owner and delegate | ResolveBacklogAuthority | Yes, workspace store | Membership and current backlog owner checked transactionally | Identity deployment and revocation evidence target-specific |
| R-RUN-006 | Admit Analyze Assist Build | EngineeringWorkflowService.SubmitAsync | Injected only | Server derives requester and binds mode, step and estimate | Stock manage never constructs service |
| R-RUN-007 | Check prerequisites and conflicting evidence | StepInputGate | Injected engineering plans | Blocks missing or conflicting facts and preserves decisions | No stock fact resolver |
| R-RUN-008 | Retrieve repository and historical context | IEngineeringWorkflowPlans | Injected only | Plan supplies evidence to governed step | No automatic scoped retrieval from checkout and approved history |
| R-RUN-009 | Choose provider and model | InferenceResolver / EvidenceRouter | Injected only | Reevaluates trusted comparisons before dispatch | No production plan or benchmark source |
| R-RUN-010 | Check quota and funding | BudgetPolicyEngine / ExecutionCoordinator | Yes, narrow local infer | Checks eligibility and fresh budget before dispatch | No proof of hard external subscription credit stop |
| R-RUN-011 | Reserve and schedule | DurableScheduling / ScheduledExecution | Injected engineering plans | Store serializes lease and allowance admission | Heartbeat worker never resolves engineering jobs |
| R-RUN-012 | Execute Analyze | EngineeringModeOutput | Injected only | Scheduled provider result parsed into findings and criteria | No stock plans, quotes or eligible subscription path |
| R-RUN-013 | Execute Assist | EngineeringModeOutput | Injected only | Requires supplied answer and returns scoped suggestions | No installed continuation loop |
| R-RUN-014 | Mediate tools | ManagedToolSession | Explicit library only | Snapshot reads and fixed synthetic operation | No general mediated agent tool loop |
| R-RUN-015 | Isolate Build | DockerBuildBackend | Injected Build plans | Digest-pinned container runs named checks on bounded input bytes | Linux containment and partial step recovery remain unverified |
| R-RUN-016 | Clarify and resume | SchedulingClarification / ClarificationApi | Yes, question API; injected resume | Durable bounded question and authorized answer persisted | Live notification delivery and stock workflow resumption missing |
| R-RUN-017 | Generate engineering changes | ScheduledEngineeringBuild | Injected only | Consumes engine-materialized files from IEngineeringBuildPlans | No provider authoring step constructs the proposed edit |
| R-RUN-018 | Verify deterministic checks | EngineeringCheckEvidence / DockerBuildBackend | Injected only | Exit codes from named checks feed candidate evidence | No installed end-to-end check plan |
| R-RUN-019 | Independently review engineering result | SyntheticEngineeringCoordinator / EngineeringReview | Synthetic coordination or injected review | Distinct staged reviewer and Git review bindings | No independent production agent reviewing generated change |
| R-RUN-020 | Persist exact candidate | FileEngineeringCandidateStore | Injected only | Buffers bounded file metadata and immutable references | No normal host construction |
| R-RUN-021 | Explicit publication approval | EngineeringWorkflowService / DraftReviewManifest | Injected only | Binds review, identity, run, repository and exact digest to human approval | Requires trusted current checkout and server wiring |
| R-RUN-022 | Deliver draft PR | GitHubDraftPublisher | Injected only | Claims and validates draft-only remote effect; local Git/API fixtures exercise transfer | No hosted product acceptance or stock credentials path |
| R-RUN-023 | Settle actual use | ScheduledExecution / SchedulingTransaction | Injected engineering plans | Durable settlement distinguishes incomplete observations and repeated outcomes | No real subscription run through reservation and settlement |
| R-RUN-024 | Observe operation | ManagementPump / OutcomeReportingService | Yes, configured management | Queue observations and optional scoped reports | Queue check lifecycle does not observe a real stock engineering job |
| R-RUN-025 | Recover interrupted work | DurableScheduling / ScheduledEngineeringBuild | Injected only | Queued recovery and durable claim reconciliation have local evidence | Partial internal Build recovery and live external claim resolution open |
| R-RUN-026 | Subscription-backed OpenAI Codex | CodexProvider / CodexExecutionAdapter | Direct diagnostics only | Catalog, quota and direct execution observed historically; strict coordination denies | No policy-bound execution or verified prevention across nine independent controls |
| R-RUN-027 | OpenAI-compatible loopback | LoopbackChatProvider | Yes, local infer | Config-selected non-streaming tool-free single request | No specific server/version or external authentication acceptance |
| R-RUN-028 | Amazon Bedrock | BedrockConverseProvider | Injected transport only | Converse text and usage parsing, deadline and bounded output | No stock signed transport, credential binding, model availability or paid execution |
| R-RUN-029 | OpenAI commercial API | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-030 | Anthropic | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-031 | Google Gemini | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-032 | Amazon Ergo | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-033 | Azure AI | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-034 | Google Vertex AI | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-035 | Ollama | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-036 | llama.cpp | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-037 | vLLM | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-038 | MLX | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-039 | Remote self-hosted inference | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-040 | Custom plugin providers | HostComposition / ProviderContracts | No dedicated registration | Category identified in ecosystem requirements | No verified dedicated registration, authentication, capability discovery, invocation or usage contract; product decision on first-release scope |
| R-RUN-041 | Revision-bound repository, design and architecture documents | RepositorySnapshot | Library only | Exact granted paths from supplied snapshot | No race-safe import or caller-independent revision verification |
| R-RUN-042 | Reviewed history and knowledge promotion | LocalReviewCatalog | Library only | Exact scoped summary, reviewer evidence, idempotent promotion | Durable verified review intake, revocation and reuse across sessions missing |
| R-RUN-043 | Source provenance, freshness and ranking | LocalContext / ContextProvenance | Library only | Timestamp and source hash; keyword matches ranked with recency | Lexical ranking only; caller vouches for timestamp and identity |
| R-RUN-044 | Context windows and progressive retrieval | ContextQuery / ContextResult | Library only | Bounded excerpts and UTF-8 byte estimate | No full request/provider tokenizer or adaptive retrieval loop |
| R-RUN-045 | Deduplication and contradictions | LocalReviewCatalog / StepInputGate | Library only | Duplicate history replay and conflicting replacements rejected; prerequisite gate separate | No integrated conflict-resolution and assembly policy across all source types |
| R-RUN-046 | Workspace permissions and provider-neutral disclosure | ContextScope / ILocalContextRetriever | Library only | Project/repository/revision/task scope and exact grants | No host composing authorized current context into real provider dispatch |
| R-RUN-047 | AWS Context | IExternalContextSource | Library only | Optional connector contract | No registered connector, disclosure or live evidence |
| R-RUN-048 | MCP retrieval | IExternalContextSource | Library only | Optional connector contract | No registered connector, disclosure or live evidence |
| R-RUN-049 | Mandatory eligibility and context fit | EvidenceRouter | Injected comparison or fixture | Enablement, capability, disclosure, budget and observation gates | Provider-specific context capacity for full prompt needs runtime measurements |
| R-RUN-050 | Subscription-first preference | RoutingPreferences.SubscriptionFirst | Injected comparison or fixture | Prefers eligible subscription group | No strict coordinated subscription execution |
| R-RUN-051 | Quality-first and latency-first/custom weights | RoutingPreferences | Injected comparison or fixture | Quality, latency and token weighting from comparable observations | No configured stock route evaluator or trustworthy real cohort feed |
| R-RUN-052 | Local-first, cost-first and privacy-first | RoutingPreferences | Injected comparison or fixture | Disclosure eligibility plus funding and token proxy | No first-class local/privacy ordering or monetary cost comparator |
| R-RUN-053 | Version attribution, benchmarking and outcomes | RouteSnapshot / RouteComparison | Injected comparison or fixture | Versioned evidence and fixture/review identity | No provider-version drift pipeline or actual approved outcome feedback |
| R-RUN-054 | Quota-aware dispatch and fallback | ExecutionCoordinator / ScheduledExecution | Injected comparison or fixture | Recheck budget before single dispatch | No authorized automatic real fallback route; cannot silently spend |
| R-RUN-055 | Task decomposition, specialists and handoffs | SyntheticEngineeringCoordinator | Injected comparison or fixture | Staged author followed by different reviewer | No actual agents, subtask dependencies, parallel execution or live handoffs |
| R-RUN-056 | Independent review, conflict and escalation | SyntheticEngineeringCoordinator | Injected comparison or fixture | Independent verifier checks staged outputs and escalates failed checks | No independently authenticated production reviewer and recovery flow |

## Interpreting provider availability

Codex supplies CLI login, discovery, model/effort and quota reporting, bounded cancellation, JSONL final response/usage and retrospective tool events. Monetary costs are unavailable. Loopback chat supports a bounded non-streaming tool-free exchange, models endpoint, cancellation and protocol/status handling. The caller owns the listener trust boundary. Costs, external quota/credit enforcement and arbitrary compatible endpoint implementations cannot be inferred. Bedrock Converse implements text and usage normalization, cancellation/deadline and HTTP/response error handling behind an injected transport. No configured signed transport, account funding or live delivery is established. Its request uses anonymous JsonContent.Create, which merits verification in reflection-disabled applications. For each other named ecosystem row, authentication, discovery, model metadata, streaming, tools, cancellation, timeouts, errors, usage, cost, quota, credit prevention, credential isolation, disclosure and preventive containment are all unestablished for that provider/runtime. A common protocol does not confer those capabilities. [Loopback adapter](../../src/Orchestrix.Providers.OpenAICompatible/LoopbackChatProvider.cs) · [Bedrock adapter](../../src/Orchestrix.Worker/Inference/BedrockConverseProvider.cs)

Core contracts separate provider, policy, usage and persistence from concrete processes and vendor SDKs. Registry acquisition is deferred. The original Mac mini subscription-first preference and portable disabled defaults are compatible with this separation. The production bindings depend on adapter-specific prerequisites such as a Codex CLI, Docker or PostgreSQL. Managed snapshot tools, D context and F synthetic coordination cannot replace them. [Architecture](../architecture/providers.md) · [Reference profile](../deployment/default-profile.md)

|Capability|Codex subscription|Loopback chat|Bedrock Converse|
|---|---|---|---|
|Registration and acquisition|Explicit enabled Codex factory. Static checks never log in.|Explicit enabled address and affirmative local-isolation configuration.|Worker class accepts HTTP handler. No stock host registration.|
|Authentication and discovery|ChatGPT CLI login. App-server model pages, effort and quota events.|Loopback listener, health GET. Requested model supplied explicitly.|Authentication belongs to injected transport. Region and model are supplied, with no discovery.|
|Execution and streaming|Agent execution only. Adapter reads JSONL events, returns a final result.|One text request, streaming disabled.|One JSON Converse response, streaming absent.|
|Tools and containment|Sandbox flags and feature disabling; strict preventive descriptor insufficient.|Adapter rejects tool-call responses. Endpoint isolation is a trusted deployment prerequisite.|Pure-inference text and bounded request. Transport must bind destination and enforce one attempt.|
|Cancellation, timeout and errors|Linked deadline, bounded process-tree shutdown and typed outcomes.|Linked deadline and typed cancellation, timeout, transport, auth and invalid response outcomes.|Linked deadline with bounded request, cancellation and typed response translation.|
|Usage, cost and quota|Input/output usage and optional subcounts. No monetary cost. Quota snapshot freshness matters.|Optional validated token counts. Missing usage remains unknown. Local slot declared by caller.|Usage and cache counters come from response. No tariff, quota observation or direct cost settlement in adapter.|
|Credits, credentials and disclosure|Subscription does not establish hard credit enforcement. Filtered child environment and separate data-disclosure policy.|No external credentials or remote model destination in loopback profile. Underlying listener's own egress is outside adapter.|No production signed transport or independently verified no-redispatch/no-spend boundary.|
|Acceptance|Historical direct adapter run on CLI 0.173.0. No eligible strict engineering run.|Scoped synthetic HTTP tests. No inference against a named runtime/version established.|T04 synthetic transport only. Model, entitlement, funding, region, pricing and real use still open.|

Both native HTTP adapters construct an anonymous request with `JsonContent.Create`. Exercise serialization under each advertised packaging profile before claiming trimming or Native AOT support. The ordinary portable entry point explicitly disables AOT. Static inspection alone does not demonstrate a defect in that profile.

## Optional clients and upstream data

|Operations|Implementation and reachability|Evidence boundary|
|---|---|---|
|Workspace membership, invitation, roles, credits, activity|WorkspaceApi and WorkspaceClientApi map server-owned operations under configured workspace identity/storage. UI actions cannot bypass server checks.|Local HTTP evidence includes role denial, version conflict, workspace change and revocation.|
|Sources and backlog|BacklogApi exposes sync, source history, mapping and assignment. WorkSourceBacklog initializes configured Jira/GitHub adapters. Sync needs trusted mappings and container permissions.|HTTP/issue fixture pagination and reconciliation; tenant permission loss and restart in live installations still require evidence.|
|Operations dashboard, admin and engineer views|ManagementHost chooses operations, team or disabled portal. The team portal shares server APIs with the standalone CLI. Workflow routes are conditional even when the portal is enabled.|CLI ran against Kestrel and installed from a local package. Browser used synthetic issuer/API interception.|
|Continue, cancel, questions and review|EngineeringWorkflowApi checks identity then delegates server-side action. ClarificationApi can be present whenever durable scheduling and identity are configured. Approval and publication are separate requests.|A question endpoint can operate without a running workflow producer. T06's full Build journey used injected workflow composition.|
|Operational stops|ManagementOperationalConfiguration applies stop controls to an existing workflow instance. It cannot create a plan or executor. Queue health/liveness is available separately.|T07 local operational/recovery rehearsals. Production worker/service recovery remains deployment-specific.|

[Backlog API](../../src/Orchestrix.Worker/Management/BacklogApi.cs) · [Workspace client API](../../src/Orchestrix.Worker/Management/WorkspaceClientApi.cs) · [Optional client evidence](../verification/t06-clients.md)

## V03 candidate

The management host composes the same workflow service for CLI and portal. A Build can persist role grants, enqueue parallel authors, verify their combined candidate, dispatch an independent reviewer, and expose a graph at the authorized run endpoint. Historical source inspection above retains its V01 meaning. [Implementation and external boundaries](../implementation/milestone-v03.md)

## V04 candidate routes

The management worker connects scheduling commits to ordered PostgreSQL events, scoped investigation and financial, quality and provider comparisons. Operator configuration enables resource sampling, OTLP signals, durable delivery and incident evaluation. Engineers use the portal or `orchestrix observe` CLI against the authenticated workspace API. [Route and authorization inventory](../verification/v04-dashboard-queries.md) · [Installed acceptance status](../verification/v04-runtime-acceptance.md)

## Scheduling scalability baseline

At the integrated V04 baseline, the installed worker calls DurableScheduling and IAtomicSchedulingStorage. PostgreSqlSchedulingStorage reconstructs the durable snapshot and serializes mutations on the singleton state row. Dispatch authority, lease operations and empty worker polls can pay for unrelated completed history. The accepted reservation indexes optimize validation inside one transaction. Reporting, reconciliation and exact publication still need durable history. The nine V04.1 requirements track bounded active reads, correct write scopes and independent receipt-based verification. [Current milestone](../implementation/milestone-v04-1.md)

V04.1 connects the installed engineering pump and scheduled execution facade to PostgreSQL due-work, current-authority and checkpoint reads. Renewal/wake lock the target job. Explicit lifecycle commands resolve acquisition, dispatch, settlement, reconciliation, cancellation and recovery dependencies. The approval and claim path selects the exact publication digest. Full-ledger reads remain available to reporting and unconverted callbacks. [ADR 0040](../adr/0040-operation-specific-scheduling.md)

### V05 supported entry points

The management worker checks issuer and workspace policy at the route. Workspace membership reads bind the principal and tenant. Financial reconciliation is reachable through the management API, recovery CLI commands and portal controls. Draft reconciliation can inspect a claimed publication through the same authenticated interfaces. The worker invokes scoped dispatch and settlement through the scheduler. Support for a synthetic Docker launcher supplies no proof of daemon containment. [Per-requirement runtime paths](v05-requirement-dispositions.md) · [Operator recovery](../deployment/recovery.md)
