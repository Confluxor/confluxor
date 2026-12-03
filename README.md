<h1 align="center">Engineering Orchestrator</h1>
<p align="center"><strong>Provider-independent execution, policy and evidence for engineering workflows.</strong></p>
<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="C Sharp" src="https://img.shields.io/badge/C%23-net10.0-512BD4">
  <img alt="PostgreSQL 17" src="https://img.shields.io/badge/PostgreSQL-17-4169E1">
  <img alt="Npgsql 10.0.4" src="https://img.shields.io/badge/Npgsql-10.0.4-4169E1">
  <a href="LICENSE"><img alt="Licence Apache 2.0" src="https://img.shields.io/badge/Licence-Apache%202.0-2D6A4F"></a>
  <img alt="Reference host Apple Silicon macOS" src="https://img.shields.io/badge/Reference%20host-Apple%20Silicon%20macOS-343B46">
</p>

<p align="center">
  <a href="#quick-start">Quick start</a> ·
  <a href="#capability-overview">Capabilities</a> ·
  <a href="#architecture">Architecture</a> ·
  <a href="#provider-ecosystem">Providers</a> ·
  <a href="#configuration">Configuration</a> ·
  <a href="#verification-evidence">Verification</a> ·
  <a href="#roadmap">Roadmap</a>
</p>

> [!IMPORTANT]
> **Milestone A is accepted within test scope.** PostgreSQL persistence and migrations 1 and 2 have live acceptance evidence in the reference test environment. Production remains unmigrated. [Acceptance record](docs/verification/milestone-a-final.md)

## Project identity

Engineering Orchestrator is a general-purpose, open-source .NET orchestration platform designed for independence from providers, hardware, operating systems and deployment models. The repository is private pending operator approval for public release. It gives engineering teams a control plane for model-backed work across subscriptions, commercial APIs and agent runtimes. Developers integrate against common execution contracts, operators govern access and budget, and contributors can add backends without embedding provider rules throughout the application.

The same engineering task may need a different model, context window or tool boundary depending on its inputs and risk. A provider-independent contract lets callers express those requirements before dispatch. The intended default prefers eligible subscription capacity and Codex, with explicitly budgeted commercial API access. The original profile uses an always-on Apple Silicon Mac mini, native macOS, local PostgreSQL and macOS Keychain, with native service management planned. AWS Bedrock, Ergo and local inference are optional. Alternative profiles can select different preferences as configuration-driven composition becomes available. [Original default profile](docs/deployment/default-profile.md)

Relevant context determines what the model can reason about. Security policy determines what data can be disclosed and which actions the runtime may take. Budget policy determines which resources are authorised. Verification and durable execution evidence let operators distinguish a provider response, a locally accepted result and an outcome that still needs investigation.

**Opinionated defaults. Configurable preferences. Independent abstractions. Mandatory security invariants.**

## Capability overview

| Capability | Status | Scope |
| --- | --- | --- |
| Provider abstraction and registry | **Implemented · offline verified** | Separate health, model, quota and execution contracts. Explicit enablement and lazy acquisition. |
| Codex subscription integration | **Implemented · limited live evidence** | App-server discovery and earlier direct delegated execution have live evidence. Strict coordinated execution currently stops before acquisition. |
| Native inference | **Contract implemented · adapters planned** | `PureInference` represents native tool-free calls. OpenAI API and AWS Bedrock adapters are planned. |
| Local inference | **Planned · optional** | A local CPU or accelerator runtime may be integrated behind the same provider contracts. |
| Cross-platform deployment | **Reference macOS ARM64 · other targets planned** | Shared .NET orchestration logic. Portable credential and host adapters, native installation automation, images and cross-platform acceptance are Milestone P scope. |
| Profile-driven composition | **Planned · P** | The current worker has no provider or database wiring. Library callers compose registrations explicitly. |
| Execution coordination | **Implemented · offline verified** | Evaluates one explicitly selected provider and can dispatch once after the gates pass. |
| Execution policies | **Implemented · offline verified** | Checks caller grants, access scope and confirmed preventive capabilities. |
| Budget and quota evaluation | **Implemented · offline verified** | Deterministic preflight checks explicit grants, estimates, quota freshness and reserve, and configured ceilings. |
| Provider and platform independence | **Acceptance planned · P** | Dependency enforcement, retrospective audit and contract verification across two substantially different execution mechanisms. |
| Durable persistence | **Implemented · live verified on test** | PostgreSQL store for execution, lifecycle, policy, consumption and quota evidence. Coordinator persistence is opt-in. |
| Idempotency | **Implemented · live verified on test** | Stable invocation identity, exact write replay detection and conflicting-write rejection. |
| Optimistic concurrency | **Implemented · live verified on test** | Expected-version checks on execution transitions. |
| Atomic execution finalisation | **Implemented · live verified on test** | Terminal state, completion evidence and observed consumption commit together. Quota append is independent. |
| Atomic financial reservations | **Planned · B** | Reserve and reconcile spend across concurrent executions. Monetary dispatch is currently blocked. |
| Durable scheduling | **Planned · B** | Eligibility, leases, deferral and recovery. |
| Context intelligence | **Planned · D** | Local sources and reviewed history first, with provenance, ranking and token allocation. |
| Managed agent tools | **Planned · E** | Orchestrator-mediated tool calls with explicit authorisation. |
| Intelligent routing | **Planned · F** | Select eligible provider and model using reviewed outcome evidence. |
| Multi-agent orchestration | **Planned · F** | Coordinate specialised work and independent verification through durable evidence. |
| Evaluation and benchmarking | **Planned · F/H** | Compare quality, latency and resource consumption on representative workloads. |
| Management dashboard and API | **Planned · G** | Submit and inspect tasks through management interfaces. |
| Unattended operation | **Planned · G** | Operational hosting and credential access. The current worker is a heartbeat scaffold. |

[Architecture overview and ADR index](docs/architecture/overview.md) · [Provider architecture](docs/architecture/providers.md) · [Milestone A implementation](docs/implementation/08-milestone-a.md)

## Architecture

**Diagram legend:** `I` implemented, `L` implemented with live evidence for the stated scope, `P` planned, `X` external dependency. Flowcharts pair these labels with blue, green, amber and grey respectively. Sequence, state and entity diagrams use explicit labels and captions. An arrow in a target view describes the intended flow within its labelled scope.

### 1. System architecture

The target control plane connects general task submission to durable scheduling. Today, the smoke CLI calls the coordinator library directly with an explicit provider selection. Provider and infrastructure adapters sit outside Core.

```mermaid
flowchart TB
    CLI["I · Smoke CLI"] -->|"Explicit provider"| COORD["I · Execution coordinator"]
    CLI -.-> SUB["P · General task submission"]
    UI["P · Dashboard and API"] --> SUB
    SUB --> SCHED["P · Durable scheduler"]
    SCHED --> ROUTE["P · Intelligent model router"]
    ROUTE --> CTX["P · Context orchestrator"]
    CTX --> COORD
    COORD --> POLICY["I · Execution policy engine"]
    COORD --> BUDGET["I · Budget preflight engine"]
    COORD --> REG["I · Provider registry"]
    COORD -.-> MANAGED["P · Managed agent runtime"]
    MANAGED --> NATIVE["P · Native provider adapters"]
    REG -.-> NATIVE
    COMPOSE["P · Configuration-driven composition"] -.-> REG
    COMPOSE -.-> PLATFORM["P · Platform adapters"]
    PLATFORM -.->|"Host capability evidence"| COORD
    REG --> CODEX["L · Codex discovery and direct adapter"]
    CODEX --> BACKENDS["X · Provider runtimes and model services"]
    NATIVE --> BACKENDS
    COORD --> OBS["I · Typed lifecycle and resource evidence"]
    OBS --> PG["L · PostgreSQL persistence on test"]
    SCHED -.->|"Future task leases"| PG
    PG -.-> EVAL["P · Evaluation of reviewed outcomes"]
    EVAL -.-> ROUTE
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CLI,COORD,POLICY,BUDGET,REG,OBS implemented
    class CODEX,PG live
    class UI,SUB,SCHED,ROUTE,CTX,MANAGED,NATIVE,EVAL,COMPOSE,PLATFORM planned
    class BACKENDS external
```

### 2. End-to-end execution sequence

This sequence layers planned scheduling, context and financial governance around the existing coordinator. The implemented path takes a caller-selected provider. With persistence enabled, the caller supplies a registered task and a stable invocation UUID, and dispatch requires a freshly acknowledged start intent.

```mermaid
sequenceDiagram
    participant C as Caller
    participant S as P · Scheduler
    participant DB as L · Test PostgreSQL
    participant O as I · Coordinator
    participant P as Provider adapter
    C->>S: P · Submit task
    S->>DB: P · Persist scheduler intent and lease eligible task
    S->>S: P · Retrieve approved context and identify candidate
    S->>O: P · Hand off task and candidate
    Note over C,O: I · Current entry takes an explicit provider from the caller
    Note over O,P: I · Static registry metadata is available before acquisition
    O->>DB: I · With persistence, create pending execution
    O->>O: I · Evaluate execution policy and initial budget
    O->>P: I · Acquire selected provider and check runtime evidence
    P-->>O: I · Health and applicable model or quota evidence
    O->>O: I · Evaluate fresh budget and funding authorisation
    O->>DB: P · Reserve resources atomically when required
    O->>DB: I · With persistence, record and acknowledge dispatch intent
    O->>P: I · Dispatch once if eligible
    P-->>O: Provider result and available telemetry
    O->>O: I · Check result requirements and account for observed resources
    Note over O: P · Independent verification
    O->>DB: I · Atomically settle execution evidence and consumption
    O->>DB: P · Reconcile financial reservation
    O-->>C: I · Deliver coordinated result or explicit uncertainty
```

[Coordinator contract and ordering](docs/adr/0013-execution-coordinator.md) · [Durable execution and settlement](docs/implementation/08-milestone-a.md#coordinator-integration)

### 3. Intelligent model routing

**Planned.** Policy, required capabilities and authorised capacity are hard eligibility gates. Only eligible candidates are compared on reviewed quality, latency and resource evidence. A route still needs to pass coordinator preflight with fresh runtime evidence.

```mermaid
flowchart TB
    TASK["Task complexity, required capabilities<br/>and context requirements"] --> FIT["Filter by mechanism, model capability<br/>and context capacity"]
    SECURITY["Security, disclosure grants, operator restrictions<br/>and verified controls"] --> FIT
    FIT --> CAPACITY["Check provider availability, subscription<br/>quota and authorised monetary budget"]
    CAPACITY --> ELIGIBLE{"Any eligible provider and model?"}
    ELIGIBLE -->|"No"| DECIDE["Deny for mandatory constraints<br/>or defer for transient capacity"]
    PREF["Configured strategy and task preferences"] -.->|"Rank eligible routes only"| RANK
    ELIGIBLE -->|"Yes"| RANK["Rank against latency and quality<br/>requirements using reviewed evidence"]
    RANK --> SELECT["Propose route and record rationale"]
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    class TASK,FIT,SECURITY,CAPACITY,ELIGIBLE,DECIDE,PREF,RANK,SELECT planned
```

[Evidence-based routing ADR](docs/adr/0007-evidence-based-routing.md)

### 4. Context intelligence architecture

**Planned.** Repository content, architecture decisions and reviewed history are the first sources. External retrieval and disclosure require separate authorisation. Execution feedback enters shared knowledge after provenance checks, verification and review.

```mermaid
flowchart TB
    REPO["Local repository context"] --> RET["P · Retrieve permitted context"]
    ARCH["Architecture docs and ADRs"] --> RET
    HISTORY["Reviewed historical execution knowledge"] --> RET
    AWS["X · Optional AWS Context"] -.-> EXT["P · Verify external retrieval authorisation"]
    MCP["X · Optional MCP context providers"] -.-> EXT
    EXT -.-> RET
    RET --> PROV["Validate provenance, freshness and access"]
    PROV --> RANK["Rank relevance"]
    RANK --> TOK["Allocate token budget"]
    TOK --> DISC["Check disclosure grants for selected recipient"]
    DISC --> ASM["Assemble approved context"]
    ASM --> EXEC["Execution feedback"]
    EXEC --> REVIEW["Verify and review before knowledge promotion"]
    REVIEW --> HISTORY
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class REPO,ARCH,HISTORY,EXT,RET,PROV,RANK,TOK,DISC,ASM,EXEC,REVIEW planned
    class AWS,MCP external
```

[Context orchestration and knowledge governance ADR](docs/adr/0009-context-orchestration.md)

### 5. Budget and financial governance

Current budget evaluation uses snapshots and caller-supplied limits. It can deny even an authorised request when evidence is stale, a ceiling would be exceeded or the provider cannot confirm a required control. Subscription quota, usage credits and currency-denominated cost have separate units. The platform assumes no monetary conversion for subscription credits.

```mermaid
flowchart TB
    QUOTA["Subscription quota and usage credits"] --> POLICY["I · Budget policy evaluation"]
    MONEY["Monetary budgets and spending grants"] --> POLICY
    LIMITS["Token budgets, execution time<br/>and attempt limits"] --> POLICY
    STRATEGY["P · Routing preferences"] -.->|"Rank eligible routes only"| SELECT["P · Proposed provider and model"]
    SELECT -.->|"Recheck budget before dispatch"| POLICY
    POLICY -->|"Eligible supported funding and fresh evidence"| RUN["I · Gated execution"]
    POLICY -->|"Denied or approval required"| STOP["I · Hold dispatch"]
    POLICY -.->|"Future monetary path"| HOLD["P · Atomic reservations"]
    HOLD -.-> RUN
    RUN --> USED["I · Observed resource consumption"]
    USED --> FINAL["L · Atomic execution finalisation on test"]
    USED -.-> RECON["P · Financial reconciliation"]
    HOLD -.-> RECON
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    class QUOTA,MONEY,LIMITS,POLICY,RUN,STOP,USED implemented
    class FINAL live
    class HOLD,RECON,STRATEGY,SELECT planned
```

[Independent quota and monetary accounting](docs/adr/0004-quota-and-cost-accounting.md) · [Deterministic budget preflight](docs/adr/0012-budget-policy.md)

### 6. Multi-agent orchestration

**Target architecture.** Agent roles describe separate responsibilities. The coordinator assigns work within approved scopes and records outputs for downstream review and testing. Human approval applies when the requested disclosure, tool access or spend exceeds existing authority.

```mermaid
flowchart TB
    HUMAN["Human approval boundary"] -->|"Grant task scope"| COORD["I · Execution coordinator<br/>P · Multi-agent coordination"]
    COORD -.->|"Escalate when approval is required"| HUMAN
    CTX["P · Context orchestration"] -->|"Approved context"| COORD
    COORD -->|"Evaluate scope and provider for each role"| GATES["I · Execution and budget checks"]
    GATES -->|"Eligible"| PLAN["P · Planning agent"]
    PLAN -->|"Plan and acceptance criteria"| COORD
    GATES -->|"Eligible"| BUILD["P · Implementation agent"]
    GATES -->|"Eligible"| SPEC["P · Specialist agents"]
    BUILD --> EVIDENCE["Shared durable evidence<br/>L · Execution records · P · Agent handoffs"]
    SPEC --> EVIDENCE
    GATES -->|"Eligible"| REVIEW["P · Review agent"]
    GATES -->|"Eligible"| TEST["P · Testing agent"]
    EVIDENCE -->|"Change and prior results"| REVIEW
    EVIDENCE -->|"Acceptance criteria and change"| TEST
    REVIEW -->|"Review findings"| EVIDENCE
    TEST -->|"Verification results"| EVIDENCE
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    class COORD,GATES implemented
    class EVIDENCE live
    class HUMAN,CTX,PLAN,BUILD,SPEC,REVIEW,TEST planned
```

### 7. Durable task lifecycle

The planned scheduler states represent a task over time. Existing persistence states represent one execution invocation. A lost dispatch or commit acknowledgement can also require inspection of the original invocation even when its final stored state is unknown.

```mermaid
stateDiagram-v2
    state "P · Scheduler task lifecycle" as Scheduler {
        [*] --> Submitted
        Submitted --> Eligible : prerequisites met
        Submitted --> Deferred : wait for capacity or approval
        Deferred --> Eligible : prerequisites now met
        Eligible --> Leased : acquire lease for eligible work
        Leased --> Executing : start invocation after policy checks
        Executing --> TaskCompleted : accepted result
        Executing --> TaskFailed : known failure
        Executing --> Uncertain : dispatch or settlement unknown
        Submitted --> TaskCancelled : cancel before dispatch
        Deferred --> TaskCancelled : cancel while waiting
        Eligible --> TaskCancelled : cancel before leasing
        Executing --> TaskCancelled : confirmed cancellation
        Uncertain --> TaskCompleted : reconcile confirmed success
        Uncertain --> TaskFailed : reconcile confirmed failure
    }
    state "I · Persisted execution lifecycle" as Execution {
        [*] --> Pending
        Pending --> Started : record dispatch intent
        Pending --> Failed
        Pending --> Cancelled
        Pending --> TimedOut
        Started --> Completed
        Started --> Failed
        Started --> Cancelled
        Started --> TimedOut
        Started --> Interrupted : provider outcome uncertain
    }
```

A durable `Started` record is acknowledged intent. An `Interrupted` outcome can record that a provider call may have occurred. Neither provides grounds for automatic redispatch. [Persistence lifecycle contracts](docs/implementation/08.1-persistence-contracts.md#identity-and-lifecycle)

### 8. PostgreSQL persistence architecture

**Live verified on test.** Migration 1 declares the application schemas and access boundaries. Migration 2 creates the application tables and foreign keys shown here. The migrator bootstraps `metadata.schema_migrations` separately to track immutable migration history. Policy and budget decisions are typed evidence within completion rows.

```mermaid
erDiagram
    direction TB
    PROJECTS |o..o{ TASKS : scopes
    TASKS ||..o{ EXECUTIONS : owns
    EXECUTIONS ||..o| EXECUTION_ATTEMPTS : records
    EXECUTIONS ||--o{ EXECUTION_STAGES : sequences
    EXECUTIONS ||--o| EXECUTION_COMPLETIONS : records
    EXECUTIONS ||--o| EXECUTION_CONSUMPTION : accounts
    EXECUTIONS |o..o{ QUOTA_OBSERVATIONS : references

    PROJECTS["orchestration.projects"] {
        text project_id PK
    }
    TASKS["orchestration.tasks"] {
        uuid task_key PK
        text project_id FK "nullable"
        text task_id
    }
    EXECUTIONS["orchestration.executions"] {
        uuid execution_id PK
        uuid task_key FK
        text provider_id
        smallint state
        bigint version
    }
    EXECUTION_ATTEMPTS["orchestration.execution_attempts"] {
        uuid attempt_id PK
        uuid execution_id FK, UK
    }
    EXECUTION_STAGES["observability.execution_stages"] {
        uuid execution_id PK, FK
        bigint sequence PK
    }
    EXECUTION_COMPLETIONS["observability.execution_completions"] {
        uuid execution_id PK, FK
        jsonb evidence "includes policy and budget decisions"
    }
    EXECUTION_CONSUMPTION["accounting.execution_consumption"] {
        uuid execution_id PK, FK
        bigint input_tokens
        numeric additional_usage_credits
        numeric metered_amount
        text metered_currency
    }
    QUOTA_OBSERVATIONS["observability.quota_observations"] {
        uuid observation_id PK
        uuid execution_id FK "nullable composite reference"
        text provider_id FK "same composite reference"
        jsonb evidence
    }
    SCHEMA_MIGRATIONS["metadata.schema_migrations"] {
        bigint migration_id PK
        text checksum
    }
```

Tasks may be project-scoped or unscoped. Quota rows can stand alone, or reference an execution through both `execution_id` and `provider_id`. The one-attempt limit follows the unique execution foreign key. [Migration SQL](src/Orchestrator.Persistence.PostgreSql/Migrations/Sql/) · [Schema and privilege design](docs/implementation/08.3.3-initial-schemas.md)

### 9. Deployment architecture

This view records the macOS ARM64 reference workflow and shows future integration paths. See the cross-platform deployment diagram below for the targets. The standalone worker is a heartbeat. The smoke CLI and database tooling are separate entry points.

```mermaid
flowchart TB
    PROFILE["P · Configurable reference profile"] -.-> WORKER
    SERVICE["X · Native macOS service manager"] -.->|"P · Managed startup"| WORKER
    REMOTE["P · Remote operator access"] -.-> API["P · Management dashboard and API"]
    subgraph HOST["X · Apple Silicon macOS reference host"]
        WORKER["I · .NET worker heartbeat"]
        LIB["I · Coordinator and operator CLIs"]
        KEYCHAIN["X · macOS Keychain"]
        PG["X · PostgreSQL 17<br/>L · Test persistence"]
        CODEX["X · Codex CLI and app-server"]
        DBTOOLS["I · Migrator and database tooling"]
        DBTOOLS -->|"L · Interactive operator credential retrieval"| KEYCHAIN
        DBTOOLS -->|"Npgsql and operator tooling"| PG
        LIB -->|"Discovery and delegated adapter"| CODEX
    end
    API -.->|"Future runtime wiring"| WORKER
    CODEX -->|"ChatGPT subscription"| SUB["X · Codex service"]
    LIB -.-> NATIVE["P · Optional native provider adapters"]
    NATIVE -.-> LOCAL["X · Local inference runtime"]
    NATIVE -.-> CLOUD["X · Cloud inference services"]
    DBTOOLS -.-> DBTARGET["X · Local, containerised, remote or managed PostgreSQL<br/>P · Portable deployment paths"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class WORKER,LIB,DBTOOLS implemented
    class PG live
    class PROFILE,REMOTE,API,NATIVE planned
    class KEYCHAIN,CODEX,SUB,LOCAL,CLOUD,DBTARGET,SERVICE external
```

### 10. Security and trust boundaries

Trusted callers grant task access and funding separately. Policy evaluates confirmed preventive capabilities before provider acquisition. The local PostgreSQL deployment scopes database roles to their environment, with distinct non-login owners. Interactive native Keychain retrieval and database boundary checks have live evidence in the reference environment.

```mermaid
flowchart TB
    OP["Operator authorisation"] --> DISC["I · Approved input and recipient"]
    OP --> TOOLS["I · Tool and task access grants"]
    OP --> SPEND["I · Spending authorisation"]
    DISC --> POLICY["I · Execution policy evaluation"]
    TOOLS --> POLICY
    CAPS["I · Provider capability verification gate"] --> POLICY
    POLICY -->|"Compatible"| BUDGET["I · Budget and quota evaluation"]
    SPEND --> BUDGET
    BUDGET -->|"Authorised supported funding"| ADAPTER["I · Provider dispatch boundary"]
    ADAPTER -.-> CONTAIN["P · Verified runtime containment"]
    OP --> STORE["X · Reference macOS Keychain"]
    STORE --> RETRIEVE["L · Scoped interactive credential retrieval"]
    OP -.-> PORTABLE["P · Purpose-bound portable credential adapters"]
    PORTABLE -.-> DBCONN["I · Connection policy<br/>Verified TLS remotely · plaintext only on loopback"]
    RETRIEVE --> DBCONN
    DBCONN --> TESTROLES["L · Test runtime and migrator roles"]
    DBCONN --> PRODROLES["L · Production runtime and migrator roles"]
    TESTROLES --> TEST["L · Test database<br/>Migrations 1 and 2 applied"]
    PRODROLES --> PROD["L · Production isolation checked<br/>Production remains unmigrated"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class DISC,TOOLS,SPEND,POLICY,CAPS,BUDGET,ADAPTER,DBCONN implemented
    class RETRIEVE,TESTROLES,PRODROLES,TEST,PROD live
    class CONTAIN,PORTABLE planned
    class STORE external
```

> [!CAUTION]
> Codex sandbox settings and retrospective telemetry provide limited evidence. The strict coordinated profile denies dispatch because confirmed preventive tool and disclosure controls are required. Same-user process isolation remains outstanding. [Policy clarification](docs/implementation/07.7.2-policy-clarification.md) · [Database security](docs/architecture/database-security.md)

[Detailed architecture diagrams](docs/architecture/diagrams.md) · [Architecture decisions](docs/architecture/overview.md#architecture-decisions)

### 11. Cross-platform deployment architecture

Milestone P targets the same .NET core for native and containerised deployments. The native ARM64 macOS reference workflow has offline and scoped live evidence.

```mermaid
flowchart TB
    MAC["L · macOS ARM64 reference"] --> HOST["P · Deployment composition"]
    MACX["P · Native macOS x64"] --> HOST
    LIN["P · Linux ARM64 and x64"] --> HOST
    WIN["P · Windows ARM64 and x64"] --> HOST
    DOCKER["P · Docker ARM64 and x64"] --> HOST
    K8S["P · Kubernetes"] --> HOST
    BARE["P · Bare metal and virtual machines"] --> HOST
    OTHER["P · Other runtime-supported architectures"] --> HOST
    HOST --> CORE["I · Shared .NET orchestration core"]
    HOST --> ADAPT["P · Platform-specific infrastructure adapters"]
    ADAPT --> OS["X · OS and container capabilities"]
    HOST -.-> DB["X · PostgreSQL<br/>P · Portable deployment paths"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CORE implemented
    class MACX,LIN,WIN,DOCKER,K8S,BARE,OTHER,HOST,ADAPT planned
    class MAC live
    class OS,DB external
```

### 12. Hardware-independent inference architecture

Core policy and provider contracts run on the orchestration host. Inference hardware belongs to the selected runtime. In the target design, a CPU-only orchestration host can send an authorised request to a remote GPU server. Current strict coordinated Codex dispatch is denied.

```mermaid
flowchart LR
    subgraph HOST["Orchestration host · no GPU required"]
        CORE["I · Policy and provider interfaces"]
        CODEX["L · Codex discovery and earlier direct execution"]
        LOCAL["P · Local inference adapter"]
        REMOTE["P · Remote inference adapters"]
        CORE --> REG["I · Registry and capability contracts"]
        REG --> CODEX
        REG -.-> LOCAL
        REG -.-> REMOTE
    end
    LOCAL -.-> CPU["X · Local CPU inference"]
    LOCAL -.-> GPU["X · Local accelerator<br/>Apple Silicon or NVIDIA, AMD or Intel GPU"]
    REMOTE -.-> SERVER["X · Remote inference server<br/>CPU or GPU"]
    REMOTE -.-> CLOUD["X · Cloud inference API"]
    CODEX --> SUB["X · Subscription-backed agent provider"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CORE,REG implemented
    class CODEX live
    class LOCAL,REMOTE planned
    class CPU,GPU,SERVER,CLOUD,SUB external
```

### 13. Platform abstraction architecture

Milestone P defines host composition and selects adapters using explicit configuration and detected capabilities. The operation is denied if a required security control is unavailable or unverified. Milestone E covers managed tools and execution containment.

```mermaid
flowchart TB
    CONFIG["P · Effective deployment configuration"] --> ROOT["P · Host composition"]
    ROOT --> GATE["P · Host capability detection and adapter selection"]
    GATE -->|"Evidence for required controls"| CORE["I · Core execution policy"]
    GATE --> CRED["P · Credential retrieval"]
    GATE --> PROC["P · Process execution and lifecycle"]
    GATE --> ISO["P · Execution isolation"]
    GATE --> FS["P · Filesystem conventions"]
    GATE --> SVC["P · Service management"]
    CRED --> STORES["X · Keychain, Credential Manager, Secret Service<br/>Mounted files, explicit environment, external secret managers"]
    PROC --> NATIVE["X · Native processes and container runtimes"]
    ISO --> SANDBOX["X · Platform sandbox and container controls"]
    FS --> PATHS["X · Host path, permissions and containment semantics"]
    SVC --> SERVICE["X · launchd, systemd, Windows Services<br/>Container lifecycle"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CORE implemented
    class CONFIG,ROOT,GATE,CRED,PROC,ISO,FS,SVC planned
    class STORES,NATIVE,SANDBOX,PATHS,SERVICE external
```

### Deployment target matrix

| Target | Verification scope |
| --- | --- |
| Native macOS ARM64 and x64 | ARM64 reference setup has offline and scoped live evidence. Native x64 is planned. |
| Native Linux ARM64 and x64 | Planned. |
| Native Windows ARM64 and x64 | Planned. |
| Docker ARM64 and x64, Docker Compose and Kubernetes | Planned. |
| Bare-metal servers and virtual machines | Targets subject to OS, architecture and capability verification. |
| CPU-only and GPU-equipped hosts | Both are targets. GPUs are optional and used by inference runtimes. |

Additional architectures depend on runtime and dependency support. [Detailed platform design](docs/architecture/platform-portability.md) · [Installation targets](docs/installation.md#installation-targets)

## Provider ecosystem

| Integration | Mechanism | Availability |
| --- | --- | --- |
| Codex subscription | Delegated agent execution via Codex CLI. App-server JSON-RPC over stdio handles discovery, and a separate CLI subprocess returns execution events as JSONL. | **Implemented.** Live health, model and quota discovery and earlier direct adapter execution are recorded. Current strict coordinated dispatch is denied. |
| OpenAI API | Native, tool-free inference through an API adapter. | **Planned.** A ChatGPT subscription and API funding are independent. |
| AWS Bedrock | Optional native inference via AWS. | **Planned.** No AWS dependency for offline development. |
| Ergo | Future integration candidate. | **Potential.** Adapter and execution contract remain to be established. |
| Other commercial and managed services | Anthropic, Gemini, Azure AI and Vertex AI. | **Potential integrations.** Contracts and compatibility await evaluation. |
| Local inference | Optional native provider backed by CPU or accelerator runtimes such as llama.cpp, Ollama or MLX. | **Potential integrations.** Runtime selection and verification remain open. |
| Remote inference servers | A native adapter may connect to runtimes such as vLLM or OpenAI-compatible endpoints running on independently provisioned hardware. | **Potential integrations.** Endpoint and runtime compatibility remain unverified. |

**Native inference** uses `PureInference` for model requests without task tools. **Managed agent execution** uses `AgentExecution` with the orchestrator mediating proposed tool calls. **Delegated external agent execution** also uses `AgentExecution`, with a separate runtime responsible for enforcement. The Codex adapter follows the delegated path. Its observed tool telemetry supports retrospective checks. Policy requires confirmed preventive guarantees for the requested scope. [Execution modes](docs/adr/0010-execution-modes.md) · [Provider architecture](docs/architecture/providers.md) · [Codex provider](docs/providers/codex.md)

## Engineering principles

| Principle | Enforcement and direction |
| --- | --- |
| Hardware and OS independence | Keep portable business logic, configuration and filesystem handling in the core design. Select host adapters by capability and require equivalent security guarantees on every platform. |
| Provider independence | Core defines execution, discovery and persistence contracts. Codex and PostgreSQL details live in separate projects. |
| Explicit authorisation and default deny | Trusted callers grant modes, resource access and funding explicitly. Incompatible or unconfirmed required capabilities stop execution before acquisition. |
| Conservative capability claims | Declaration, runtime observations and retrospective telemetry have different evidentiary weight. Preventive enforcement requires confirmation. |
| Durable execution intent | With persistence configured, the coordinator records an invocation and acknowledges a fresh attempt before dispatch. |
| No automatic redispatch after uncertainty | The coordinator stops on an unconfirmed write or replay and allows investigation by invocation UUID. Scheduler recovery and reconciliation are planned. |
| Exact resource accounting | Preserve observed token counts, duration and consumption in their native units. Unknown observations stay unknown. |
| Separate quota, credits and currency | Subscription windows, usage credits, prepaid currency and metered currency remain distinct. Atomic financial enforcement is planned. |
| Context provenance | Planned retrieval preserves source identity, permissions and freshness before context assembly. |
| Verification before knowledge promotion | Planned shared knowledge accepts verified, reviewed outcomes with provenance. |
| Test and production isolation | The reference local deployment uses distinct databases, owners, runtime logins and migrator logins. Peer and SCRAM authentication and default-deny access are documented and checked. |

[Security and spending ADR](docs/adr/0005-security-and-spending.md) · [Provider-independent context ADR](docs/adr/0006-provider-independent-context.md) · [Security policy](SECURITY.md)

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

[Installation prerequisites and reference versions](docs/installation.md#prerequisites) · [SDK selection](global.json)

## Quick start

### Fast offline developer setup

On native Apple Silicon macOS, replace the placeholder with the authorised repository URL. Bootstrap reuses compatible tools and can install missing dependencies. Add `--check` to inspect availability without installing packages.

```bash
git clone '<repository-url>' EngineeringOrchestrator
cd EngineeringOrchestrator
bash scripts/bootstrap.sh --offline
```

If your shell cannot find tools after bootstrap, follow the [PATH setup](docs/installation.md#path-setup). Then run diagnostics, the full offline regression and the smoke CLI help.

```bash
bash scripts/doctor.sh --offline
bash scripts/verify-milestone-offline.sh
dotnet run --project tools/CodexSmokeTest --no-build --
```

The verifier builds all solution projects with NuGet auditing enabled, runs two .NET test harnesses and the Python script suite, and checks both migration hashes and Git whitespace. Tests use synthetic fixtures and require no provider login, PostgreSQL server or inference. Package restore and advisory checks can contact configured NuGet feeds.

### Other installation targets

Native macOS x64, Linux and Windows installation automation, Docker Compose, Kubernetes and a cross-platform manual .NET deployment path are planned. The commands here describe the ARM64 macOS reference workflow. [Installation targets and prerequisites](docs/installation.md#installation-targets)

### Full database integration setup

PostgreSQL is a portable persistence dependency. Local, containerised, remote and managed deployments are targets. Keep test and production databases, roles and credentials separate. Remote connections require appropriate authentication and verified TLS. The plaintext exception remains loopback-only. The current migrator and live runbook use the local profile. [Database portability](docs/architecture/platform-portability.md#postgresql-deployment-boundary)

Use the [installation guide](docs/installation.md#database-integration) and [PostgreSQL runbook](scripts/postgresql/README.md) for a dedicated PostgreSQL 17 cluster. On the reference host, `bash scripts/bootstrap.sh --check` checks full-profile dependencies without installing packages. The full profile checks Codex as well as PostgreSQL tools. Database acceptance itself requires no Codex login.

1. Pass the offline verification and confirm that the dedicated PostgreSQL 17 service and client tools are available.
2. For a clean cluster, follow the guide in order. Inspect the cluster, prepare recovery material, harden authentication, configure isolated roles and databases, provision credentials, and verify the baseline. Obtain operator authorisation before making changes.
3. Apply the pending catalog to a fresh **test** database through an explicitly authorised migrator run as documented in the installation guide. For an existing secured cluster, use the existing-environment path and verify its migration state first.

> [!WARNING]
> The following command retrieves existing credentials, can apply pending migration 2 **to test**, and creates and cleans up test fixtures. Production checks observe authentication and selected metadata. Run it only after offline verification passes, migration 1 is confirmed on test, and the operator explicitly authorises the test migration and fixtures.

```bash
bash scripts/postgresql/verify-milestone.sh --environment test --authorize CONFIRM_TEST_MIGRATION_AND_FIXTURES --credential-backend native
```

Run from the interactive service-owner session. The reference acceptance workflow uses the native credential backend. Production migration requires separate operator authorisation. [Live acceptance runbook](scripts/postgresql/README.md#milestone-a-live-acceptance)

### Diagnostics and current CLI tools

| Command or tool | Behaviour |
| --- | --- |
| `bash scripts/bootstrap.sh --offline --check` | Check dependencies without package installation. |
| `bash scripts/doctor.sh --offline` | Inspect the caller's environment, SDK and checkout without database readiness or Codex login probes. |
| `bash scripts/doctor.sh` | Full diagnostics, including a PostgreSQL readiness probe and Codex login status. |
| `bash scripts/verify.sh` | Build and run both offline .NET harnesses. |
| `bash scripts/verify-milestone-offline.sh` | Add offline Python fixtures, migration checksums and Git whitespace validation. |
| `dotnet run --project tools/CodexSmokeTest --no-build --` | List `health`, `discover` and `execute`. Health and discovery use a live Codex session. Execution has explicit CLI guards and the strict coordinated profile currently denies dispatch. |
| [DatabaseMigrator](docs/implementation/08.3.2-migration-infrastructure.md#cli-authorisation-and-credential-input) | Run `status`, `plan`, `validate` or explicitly authorised `apply` for a selected environment using credential input on redirected stdin. |
| [CodexProbe](tools/CodexProbe/Program.cs) | Developer protocol diagnostic. Keep raw output private because it can include account data. |

Start the worker after building and stop it with Ctrl+C. It logs a heartbeat about once a second and has no task ingestion, database, scheduling or provider wiring.

```bash
dotnet run --project src/Orchestrator.Worker --no-build --no-launch-profile
```

[Worker startup troubleshooting](docs/troubleshooting.md#worker-startup) · [Full troubleshooting guide](docs/troubleshooting.md)

## Configuration

### Configuration and default profile

**Target composition.** The original defaults are replaceable preferences. Effective configuration determines which implementations are available to Core. Task preferences refine eligible options. Mandatory security, capability, disclosure, quota, budget and operator gates govern execution. Missing credentials confer no fallback or spending authority. [Precedence and routing strategies](docs/configuration.md#target-precedence-and-enforcement) · [Original default profile](docs/deployment/default-profile.md)

```mermaid
flowchart TB
    DEFAULT["P · Product defaults and original reference profile"] --> OVERRIDE["P · Selected deployment profile and user overrides"]
    OVERRIDE --> ENV["P · Explicit environment overrides"]
    ENV --> EFFECTIVE["P · Validated effective configuration"]
    EFFECTIVE --> COMPOSE["P · Trusted composition root"]
    COMPOSE --> REG["I · Provider registry"]
    COMPOSE --> HOST["P · Platform adapters"]
    HOST --> SECRET["X · Explicit purpose-bound secret backend"]
    REG --> CORE["I · Provider-independent orchestration core"]
    HOST -->|"Capabilities and infrastructure contracts"| CORE
    TASK["X · Task preferences and caller grants"] --> CORE
    CORE --> POLICY["I · Mandatory security and budget gates"]
    POLICY -->|"Eligible and authorised"| EXEC["I · Single eligible dispatch"]
    POLICY -->|"Evidence or authority missing"| STOP["I · Hold dispatch"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class REG,CORE,POLICY,EXEC,STOP implemented
    class DEFAULT,OVERRIDE,ENV,EFFECTIVE,COMPOSE,HOST planned
    class SECRET,TASK external
```

The current [provider configuration scaffold](config/providers.json) contains disabled entries, unset models and zero paid caps. This is an excerpt. The worker does not read this file. Trusted library composition supplies actual registry enablement, policy and budget settings.

```json
{
  "maxConcurrentJobs": 2,
  "paidDailyCapUsd": 0,
  "paidMonthlyCapUsd": 0,
  "providers": {
    "codex": { "enabled": false, "authentication": "chatgpt", "model": null }
  }
}
```

[Worker settings](src/Orchestrator.Worker/appsettings.json) configure host logging. The default file contains the following values.

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.Hosting.Lifetime": "Information"
    }
  }
}
```

| Runtime contract | Conservative defaults |
| --- | --- |
| Execution authorisation | No allowed modes or task access by default. Exact path and tool grants require matching runtime guarantees when applicable. |
| Spending authorisation | Subscription inference, usage credit use, API spending, paid fallback and elevated tiers require explicit grants. Coordinated monetary dispatch is blocked and quota-reset redemption is disabled. |
| Budget policy | 5% subscription reserve, 60-second maximum age for quota evidence, spend-control status required and one attempt. Callers can set token, duration and credit ceilings. |
| Codex options | Use `codex` on PATH, with 30 seconds for discovery requests, 10 minutes for execution and 3 seconds for shutdown by default. The adapter requests the default tier with fast modes disabled. |
| PostgreSQL connections | Explicit purpose and TLS mode, SCRAM authentication, and separate credential input. Pool limits default to 10 and 5 for production and test runtime, and 1 per migrator. |

Paid inference and production database mutations are never enabled automatically. The worker does not compose a production connection or run migrations. [Configuration reference](docs/configuration.md) · [Codex execution limits](docs/providers/codex.md#agent-execution)

## Verification evidence

The numbers below are the **recorded Milestone A acceptance checkpoint**. They describe a specific offline run and an operator-authorised live run in the reference environment.

| Scope | Check | Recorded result |
| --- | --- | --- |
| Offline | Solution build | **9 projects**, exit 0, zero compiler warnings and errors |
| Offline | Application tests | **231 passed** |
| Offline | Persistence tests | **87 passed** |
| Offline | PostgreSQL script tests | **74 passed** |
| Offline | Total tests | **392 passed** |
| Live | Operational security assertions | **48 passed** |
| Live | Persistence verification groups | **11 passed** |
| Live | Production catalog and migration metadata | **Preserved** within the selected fingerprint scope |
| Required acceptance checks | Failures and skips | **0 failed · 0 skipped** |

Live groups covered migration preflight and checksums, runtime privileges, fixture isolation and cleanup, repository roundtrips, idempotency and concurrency, atomic finalisation, quota history and transaction rollback. Interactive native Keychain retrieval passed. Test has migrations 1 and 2 applied. Production remains unmigrated. [Final acceptance evidence](docs/verification/milestone-a-final.md) · [Earlier Codex verification scope](docs/verification/phase-07-final.md)

[Foundation update offline verification](docs/verification/foundation-update.md) · [Product direction alignment and coverage](docs/verification/product-direction-alignment.md)

## Repository structure

```text
.
├── EngineeringOrchestrator.slnx                 # Nine projects in the .NET solution
├── global.json                                  # Stable .NET 10 SDK selection
├── config/
│   └── providers.json                           # Inactive provider configuration scaffold
├── src/
│   ├── Orchestrator.Core/                       # Provider contracts, coordination and policy
│   ├── Orchestrator.Persistence.PostgreSql/     # Npgsql repositories and immutable migrations
│   ├── Orchestrator.Providers.Codex/            # Codex discovery and delegated execution
│   └── Orchestrator.Worker/                     # Hosted heartbeat scaffold
├── tools/
│   ├── CodexProbe/                              # Developer protocol diagnostics
│   ├── CodexSmokeTest/                          # Standalone provider smoke CLI
│   └── DatabaseMigrator/                        # Versioned database migration CLI
├── tests/
│   ├── Orchestrator.Providers.Codex.Tests/      # Application and provider fixture harness
│   └── Orchestrator.Persistence.Tests/          # Offline and authorised live persistence checks
├── scripts/
│   └── postgresql/                              # Database runbooks, setup and acceptance tooling
└── docs/
    ├── adr/                                     # Architecture decisions
    ├── architecture/                            # Diagrams and trust boundaries
    ├── implementation/                          # Milestone and phase records
    ├── providers/                               # Provider integration reference
    └── verification/                            # Recorded acceptance and test evidence
```

[Documentation index](docs/README.md) · [Changelog](CHANGELOG.md)

## Roadmap

### 14. Implementation roadmap

The diagram shows milestone order. Milestone A is accepted within the test scope. P is the next planned milestone, followed by B through H.

```mermaid
flowchart TB
    A["A · Persistence<br/>Accepted within test scope"] --> PORT["P · Platform and Provider Independence<br/>Retrospective audit and portability"]
    PORT --> B["B · Atomic budget and scheduling"]
    B --> C["C · Native inference adapters"]
    C --> D["D · Context intelligence"]
    D --> E["E · Managed tools and containment"]
    E --> F["F · Routing and multi-agent execution"]
    F --> G["G · Management and unattended operation"]
    G --> H["H · Hardening, benchmarks and release"]
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    class A live
    class PORT,B,C,D,E,F,G,H planned
```

| Milestone | Deliverable | Status |
| --- | --- | --- |
| A | Versioned PostgreSQL storage, scoped repositories, opt-in durable execution and acceptance harness. | **Accepted within test scope** |
| P | Platform and Provider Independence, including a retrospective foundation and Milestone A audit, coupling corrections, configurable composition, independent provider contract checks and portable deployment verification. | **Planned · next** |
| B | Atomic budget reservations and reconciliation, durable scheduling, leases and recovery. | **Planned** |
| C | Native inference for authorised commercial APIs, with optional AWS and local adapters. | **Planned** |
| D | Repository and reviewed-history retrieval, context assembly and optional AWS Context or MCP integrations. | **Planned** |
| E | Explicitly authorised managed tools and verification of preventive containment, including Codex compatibility. | **Planned** |
| F | Evidence-driven provider and model routing, multi-agent execution and independent verification. | **Planned** |
| G | Dashboard, management API and unattended operation. | **Planned** |
| H | Hardening, comparative benchmarks and operator-approved public release. | **Planned** |

[Project roadmap](ROADMAP.md)

## Known limitations

- **Cross-platform verification is pending.** The project has ARM64 macOS reference evidence. Native Linux and Windows, macOS x64, containers and remote PostgreSQL await their respective verification.
- **Production remains unmigrated.** Production composition, rollout and writes require explicit operator authorisation.
- **Unattended credential access is unverified.** The live evidence covers interactive native Keychain retrieval. Same-user process isolation remains outstanding.
- **Clean-install database provisioning is unverified end to end.** The accepted live run used an existing secured environment.
- **Codex preventive containment remains outstanding.** Strict coordinated execution is denied. Hard prevention of usage-credit consumption remains unverified, and subscription quota checks are non-atomic.
- **Execution and storage have separate failure boundaries.** Provider inference lies outside database transactions. Ambiguous commit recovery has offline evidence only.
- **The worker is a scaffold.** Native and local adapters, durable scheduling, atomic financial reservations, context assembly, managed agents and management interfaces remain planned.

## Contribution and licensing

Follow the [contribution guide](CONTRIBUTING.md) and [repository agent instructions](AGENTS.md). Use synthetic fixtures, keep provider-specific behaviour behind Core contracts and document what your change actually verifies. Report security issues via the [private reporting process](SECURITY.md#reporting-a-vulnerability).

The project uses the Apache License, Version 2.0 (`Apache-2.0`). Under Section 5, contributions intentionally submitted for inclusion come under Apache-2.0 unless the submitter explicitly states otherwise. Separate agreements with the licensor retain their terms. The repository remains private and public release requires explicit operator approval. [LICENSE](LICENSE) · [NOTICE](NOTICE) · [COPYRIGHT](COPYRIGHT) · [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
