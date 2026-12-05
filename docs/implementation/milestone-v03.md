# V03 · Provider integrations, context intelligence and multi-agent coordination

**Corrective candidate.** Independent native acceptance passed 54/55 suites at `d13717b`. Two funded installed subtests exposed a graph error for authorized revision roles that never ran. The worker now distinguishes planned funding from a scheduled job’s funding. Each executed synthetic metered stage retained USD 1 reserved, USD 0 held and USD 0.25 settled. Direct PostgreSQL, API and CLI checks await the complete native rerun. [Corrective receipt](../verification/v03-runtime-acceptance.md#workspace-funding-graph-correction)

The stock engineering worker now builds versioned requests from approved task inputs and immutable Git evidence, selects among individually authorized recipients and schedules role-specific effects. A Build can split two disjoint path grants across authors, verify the combined change and dispatch an independent review. The same scheduler, authorization gates, usage ledger and publication controls govern every stage. The implementation remains a private candidate pending the [local acceptance gate](../verification/v03-runtime-acceptance.md).

| Capability | Implementation and verification |
|---|---|
| Provider portfolio and funding | Signed runtime qualification and separate operator grants. Native commercial Responses and regional Bedrock Converse can execute under a qualified per-dispatch funding instrument. Native ChatGPT and delegated Codex retain separate capability denials. Compatible local inference and the signed gateway remain configurable. [Wire contracts and portfolio dispositions](../verification/v03-provider-contracts.md) |
| Context | Read granted Git objects at the pinned base revision. Rank and budget optional source material without truncating required evidence. Bind the final digest and provenance to dispatch and restrict promoted summaries to the approved reader, task revision and recipient. [Context](../verification/v03-context-intelligence.md) |
| Routing and capacity | Mandatory grants, funding, disclosure, context and capacity checks precede deployment preferences. Model registrations may share a capacity pool. An unresolved dispatch retains its exposure. [Routing](../verification/v03-routing-and-scheduling.md) |
| Coordination | Two optional disjoint author partitions converge at an exact candidate. Separate scheduled review and bounded revision preserve identities, verification receipts and settlement. The authenticated graph is available in the management API, standalone CLI and portal. [Coordination](../verification/v03-multi-agent-coordination.md) |
| Work sources | Tenant- and connection-bound Jira/GitHub clients, explicit membership mapping, monotonic replay and revocation govern backlog visibility and admission. [Work sources](../verification/v03-work-sources.md) |
| Audit | All 36 original rows have separate V03 dispositions. Relevant V02/V02.8 rows retain their historical fields. [Requirements matrix](../audit/v1-requirements-matrix.csv) · [Gap register](../audit/v1-gap-register.md#v03-disposition-update) |

## Architectural decisions

The bounded Build graph reuses existing role dispatches and candidate verification. Two disjoint authors give the product a testable concurrency and reconciliation contract. More partitions, arbitrary DAG definitions and semantic resolution of overlapping proposals are outside the current engine. Both authors may use the same model. Independent dispatch, fixed input bytes and deterministic verification define the measured independence. [ADR 0038](../adr/0038-bounded-engineering-stage-graph.md)

Signed per-deployment qualification keeps upstream guarantees separate from local funding reservations. A protocol adapter cannot establish a hard financial cap through optimistic retries or price estimates. Context budgets conservatively charge UTF-8 bytes and framing overhead. Exact model tokenizers and provider-enforced limits require per-deployment evidence. [ADR 0037](../adr/0037-qualified-route-selection.md) · [Context architecture](../adr/0009-context-orchestration.md)

Provider HTTP, AWS signing, identity acquisition and protocol schemas live outside Core. This change adds project references to existing repository and compatible-inference adapters at the worker composition boundary. The default native subscription-first deployment, deployments without Codex, and deployments without local model hosting remain configurable. PostgreSQL, .NET runtime, management identity, Git, TLS and the selected adapter's services remain deployment dependencies. No new third-party production package or migration was introduced. [Architecture](../architecture/overview.md) · [Diagrams](../architecture/diagrams.md)

## Acceptance boundary

The native Mac mini will run the control plane and predominantly remote ChatGPT subscription and Bedrock inference. The full EC2 environment will also serve the standalone CLI on a remote engineer's machine. V08.1 and V08.2 qualify these deployments. V08.3 addresses defects and repeats their acceptance. V09 requires strict governance restoration and independent pre-release verification. The private candidate has no live acceptance or public release approval. V04 has not started. [Completion plan](../audit/v1-completion-plan.md) · [External gates](../verification/v03-live-acceptance-register.md)

## V03 requirement dispositions

Of the 36 assessed rows, eight are locally verified, ten have scoped local verification and seven have implemented protocols that require target qualification. Two portfolio entries are partial (Ergo and custom plugins). Five optional direct implementations are missing (Anthropic, Gemini, Azure, Vertex and MLX). Three external-context decisions remain explicitly deferred. Delegated Codex remains blocked on mandatory preventive capabilities. These mutually exclusive primary dispositions do not count live acceptance. The native installed and rendered-client gates apply independently.

## Changed files

The following inventory covers the changes from the trusted baseline.

<details>
<summary>Repository-relative paths</summary>

```text
AGENTS.md
CHANGELOG.md
README.md
ROADMAP.md
deploy/engineering/README.md
docs/adr/0007-evidence-based-routing.md
docs/adr/0009-context-orchestration.md
docs/adr/0037-qualified-route-selection.md
docs/adr/0038-bounded-engineering-stage-graph.md
docs/architecture/cryptographic-inventory.md
docs/architecture/diagrams.md
docs/architecture/overview.md
docs/architecture/providers.md
docs/audit/v1-completion-plan.md
docs/audit/v1-gap-register.md
docs/audit/v1-requirements-matrix.csv
docs/audit/v1-runtime-reachability.md
docs/audit/v1-test-inventory.md
docs/configuration.md
docs/deployment/default-profile.md
docs/deployment/qualified-inference-gateway.md
docs/implementation/milestone-d.md
docs/implementation/milestone-t02.md
docs/implementation/milestone-v03.md
docs/operating-rules.md
docs/project-context.md
docs/providers/codex.md
docs/team-platform/spec.md
docs/troubleshooting.md
docs/verification/v03-context-intelligence.md
docs/verification/v03-live-acceptance-register.md
docs/verification/v03-multi-agent-coordination.md
docs/verification/v03-provider-contracts.md
docs/verification/v03-routing-and-scheduling.md
docs/verification/v03-runtime-acceptance.md
docs/verification/v03-work-sources.md
scripts/verify-v02.py
src/Orchestrix.Context.LocalFiles/LocalContext.cs
src/Orchestrix.Core/EngineeringConcurrency.cs
src/Orchestrix.Core/EngineeringExecutionContext.cs
src/Orchestrix.Core/EngineeringFallback.cs
src/Orchestrix.Core/EngineeringStageGraph.cs
src/Orchestrix.Core/EngineeringWorkflow.cs
src/Orchestrix.Core/EngineeringWorkflowOutputs.cs
src/Orchestrix.Core/EngineeringWorkflowService.GeneratedBuild.cs
src/Orchestrix.Core/EngineeringWorkflowService.Graph.cs
src/Orchestrix.Core/EngineeringWorkflowService.cs
src/Orchestrix.Core/EvidenceRouting.cs
src/Orchestrix.Core/ExecutionContextBudget.cs
src/Orchestrix.Core/ExecutionContracts.cs
src/Orchestrix.Core/ExecutionCoordinator.cs
src/Orchestrix.Core/ExecutionCoordinatorContracts.cs
src/Orchestrix.Core/GeneratedBuildPolicy.cs
src/Orchestrix.Core/ScheduledExecution.cs
src/Orchestrix.Core/SchedulingClarification.cs
src/Orchestrix.Core/SchedulingContracts.cs
src/Orchestrix.Core/SchedulingGeneratedBuild.cs
src/Orchestrix.Core/SchedulingTransaction.cs
src/Orchestrix.Core/WorkBacklog.cs
src/Orchestrix.Providers.OpenAICompatible/LoopbackChatProvider.cs
src/Orchestrix.Providers.OpenAICompatible/Orchestrix.Providers.OpenAICompatible.csproj
src/Orchestrix.Worker/Inference/BedrockConverseProvider.cs
src/Orchestrix.Worker/Inference/BedrockSignedTransport.cs
src/Orchestrix.Worker/Inference/ChatGptCredentialStore.cs
src/Orchestrix.Worker/Inference/ChatGptRegistration.cs
src/Orchestrix.Worker/Inference/GatewayInferenceProvider.cs
src/Orchestrix.Worker/Inference/NativeInferenceRoute.cs
src/Orchestrix.Worker/Inference/NativeInstrumentExecution.cs
src/Orchestrix.Worker/Inference/NativeOutputSchema.cs
src/Orchestrix.Worker/Inference/OpenAiResponsesProvider.cs
src/Orchestrix.Worker/Inference/QualifiedGateway.cs
src/Orchestrix.Worker/Management/EngineeringWorkflowApi.cs
src/Orchestrix.Worker/Management/ManagementHost.cs
src/Orchestrix.Worker/Management/TeamPortal.cs
src/Orchestrix.Worker/Management/WorkspaceApi.cs
src/Orchestrix.Worker/Orchestrix.Worker.csproj
src/Orchestrix.Worker/Program.cs
src/Orchestrix.Worker/WorkSources/IssueSources.cs
src/Orchestrix.Worker/WorkSources/WorkSourceBacklog.cs
src/Orchestrix.Worker/Workflows/EngineeringContextAssembly.cs
src/Orchestrix.Worker/Workflows/EngineeringGatewaySettings.cs
src/Orchestrix.Worker/Workflows/OfflineEngineeringProvider.cs
src/Orchestrix.Worker/Workflows/ReviewedAuthorRouting.cs
src/Orchestrix.Worker/Workflows/StockEngineeringCatalog.cs
tests/Orchestrix.MemberCredits.Tests/Program.cs
tests/Orchestrix.WorkSources.Tests/Program.cs
tests/Orchestrix.WorkSources.Tests/WorkSourceIsolationChecks.cs
tests/Orchestrix.Workflows.Tests/ChatGptRegistrationChecks.cs
tests/Orchestrix.Workflows.Tests/EngineeringCapacityChecks.cs
tests/Orchestrix.Workflows.Tests/EngineeringContextChecks.cs
tests/Orchestrix.Workflows.Tests/EngineeringFallbackChecks.cs
tests/Orchestrix.Workflows.Tests/GeneratedBuildChecks.cs
tests/Orchestrix.Workflows.Tests/MonetaryInvocationChecks.cs
tests/Orchestrix.Workflows.Tests/NativeFinancialJourney.cs
tests/Orchestrix.Workflows.Tests/NativeProviderChecks.cs
tests/Orchestrix.Workflows.Tests/ParallelAuthorJourney.cs
tests/Orchestrix.Workflows.Tests/Program.cs
tests/Orchestrix.Workflows.Tests/QualifiedCatalogJourney.cs
tests/Orchestrix.Workflows.Tests/QualifiedGatewayChecks.cs
tests/Orchestrix.Workflows.Tests/QualifiedRoutingChecks.cs
tests/Orchestrix.Workflows.Tests/QualifiedTlsJourney.cs
tests/Orchestrix.Workflows.Tests/ReviewedAuthorRoutingChecks.cs
tests/Orchestrix.Workflows.Tests/SourceWorkflowJourney.cs
tests/Orchestrix.Workflows.Tests/StockCatalogChecks.cs
tests/Orchestrix.Workflows.Tests/WorkflowFixtures.cs
tests/Orchestrix.Workflows.Tests/WorkspaceFundingChecks.cs
tests/independent/clients/CliChecks.cs
tests/independent/clients/PortalBrowserChecks.mjs
tests/independent/clients/T06ServerChecks.cs
tests/independent/clients/test_cli.py
tests/independent/clients/test_t06_server.py
tests/independent/engineering/Program.cs
tests/independent/engineering/qualified_runtime.py
tests/independent/engineering/test_installed_runtime.py
tests/independent/engineering/test_qualified_tls.py
tools/OrchestrixCli/EngineerClient.cs
tools/OrchestrixCli/Program.cs
tools/OrchestrixCli/README.md
```

</details>

## Corrected native acceptance update

The independent operator successfully executed all 55 applicable
mandatory suites on the corrected candidate
`ab48126e27d7691941908f7250aa56c42f073c5a`.

The workspace funding graph correction passed installed-runtime
verification, including independent persisted accounting checks.

The local integration gate is satisfied. V03 is eligible for
private main integration. Remaining implementation limitations,
provider qualification and live acceptance requirements retain
their separate dispositions.

See [the native acceptance receipt](../verification/v03-runtime-acceptance.md#independent-corrected-native-acceptance).
