# Architecture diagrams

The status tags carry the same meaning in each diagram.

| Tag | Meaning |
| --- | --- |
| I | Implemented in the repository |
| L | Implemented integration or control with live evidence in the stated scope |
| P | Planned |
| X | External dependency or operator |

Flowcharts use blue for implemented, green for scoped live evidence, amber for planned components and grey for external components. Neutral schema nodes depict stored objects or fields.

An integration marked **L** inherits the limits of its evidence. PostgreSQL acceptance covers test. Codex discovery and earlier direct adapter execution have separate evidence. The coordinated Codex smoke path remains denied. [Milestone A evidence](../verification/milestone-a-final.md) · [Codex capabilities](../providers/codex.md)

## Configuration and composition

The target precedence and composition model builds on the existing registry and Core policy. Secret retrieval uses an explicitly configured backend. Task preferences are request inputs, and mandatory policy governs dispatch. [Configuration precedence](../configuration.md#target-precedence-and-enforcement) · [Original default profile](../deployment/default-profile.md)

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

## Overall system

```mermaid
flowchart LR
    CLI["I · Codex smoke CLI"]
    UI["P · Dashboard and management API"]
    SUB["P · General task submission"]
    SCHED["P · Durable scheduler"]
    ROUTE["P · Evidence-driven routing"]
    CTX["P · Context orchestration"]
    COORD["I · Execution coordinator"]
    POLICY["I · Execution policy"]
    BUDGET["I · Budget preflight"]
    RESERVE["P · Atomic budget reservations"]
    REG["I · Provider registry"]
    CX["L · Codex adapter"]
    NATIVE["P · Native provider adapters"]
    SQL["L · PostgreSQL persistence on test"]
    OBS["I · Typed lifecycle and quota evidence"]
    SERVICES["X · Remote inference services"]
    CONTEXT["X · Optional context services and MCP"]
    UI --> SUB --> SCHED --> ROUTE --> CTX --> COORD
    CLI -->|"Smoke request via library"| COORD
    SCHED -.->|"Future scheduler state"| SQL
    ROUTE -.->|"Reviewed outcomes"| OBS
    CTX -.-> CONTEXT
    COORD --> POLICY
    COORD --> BUDGET
    BUDGET -.-> RESERVE
    COORD --> REG
    REG --> CX --> SERVICES
    REG -.-> NATIVE -.-> SERVICES
    COMPOSE["P · Configuration-driven composition"] -.-> REG
    COMPOSE -.-> PLATFORM["P · Platform adapters"]
    PLATFORM -.->|"Capability evidence"| COORD
    COORD --> OBS --> SQL
    COORD -->|"Opt-in execution persistence"| SQL
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CLI,COORD,POLICY,BUDGET,REG,OBS implemented
    class CX,SQL live
    class UI,SUB,SCHED,ROUTE,CTX,RESERVE,NATIVE,COMPOSE,PLATFORM planned
    class SERVICES,CONTEXT external
```

## Execution lifecycle

The implemented sequence is a library call with an explicitly selected provider. Planned submission, scheduling and routing precede the call. The planned context stage applies its own data-access rules and prepares approved input before dispatch. Optional result acceptance is implemented. Independent verification and atomic monetary accounting are planned.

```mermaid
sequenceDiagram
    participant Caller as X · Caller
    participant Queue as P · Submission, scheduler and routing
    participant Ctx as P · Context orchestration
    participant Coord as I · Coordinator
    participant Gates as I · Policy and budget engines
    participant Reg as I · Registry and provider
    participant Store as L · Test persistence
    alt Planned workflow
        Caller->>Queue: Submit and schedule work
        Queue->>Ctx: Retrieve and scope context for the proposed recipient
        Ctx-->>Queue: Approved input
        Queue->>Coord: Propose a routed execution
    else Current library entry point
        Caller->>Coord: Submit an explicitly selected proposal
    end
    opt Persistence configured with stable invocation UUID
        Coord->>Store: Persist pending execution for a registered task
    end
    Coord->>Reg: Read static capability and enablement
    Coord->>Gates: Evaluate execution policy and initial budget
    alt Static denial or approval missing
        Coord->>Store: Record no-dispatch outcome when enabled
        Coord-->>Caller: Denial or approval required
    else Eligible for runtime checks
        Coord->>Reg: Acquire provider, check health and applicable quota
        Coord->>Gates: Re-evaluate budget with fresh evidence
        alt Runtime evidence unavailable or budget denied
            Coord->>Store: Record no-dispatch outcome when enabled
            Coord-->>Caller: Runtime denial
        else Runtime gates pass
            Note over Gates,Store: P · Reserve monetary budget and reconcile after execution
            opt Persistence enabled
                Coord->>Store: Record dispatch intent
                Store-->>Coord: Acknowledge intent or block dispatch
            end
            opt Dispatch is eligible
                Coord->>Reg: Dispatch one attempt
                Reg-->>Coord: Provider outcome and observed usage
                Coord->>Coord: Evaluate requested acceptance and observed resources
                Coord->>Store: Atomically finalise outcome and consumption when enabled
                Coord->>Store: Append available quota observations separately
                Coord-->>Caller: Outcome and typed evidence
            end
        end
    end
```

## PostgreSQL persistence

Migration 1 creates the three application schemas. Migration 2 creates the eight application tables below. The migrator bootstraps `metadata.schema_migrations` separately. The restricted `public` schema holds no application tables. Edges between tables depict foreign-key references from child to parent. An execution has at most one attempt, completion record and consumption record. Quota observations can be independent or linked by execution and provider ID. [Migration 1](../../src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/1__initial_schemas.sql) · [Migration 2](../../src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/2__execution_persistence.sql) · [Migration history bootstrap](../../src/Orchestrix.Persistence.PostgreSql/Migrations/MigrationHistorySql.cs)

```mermaid
flowchart TB
    R["L · PostgreSQL persistence on test"]
    Core["I · Optional Core persistence contract"] --> R
    M["L · DatabaseMigrator and migration runner"]
    subgraph O["orchestration"]
        Project["projects"]
        Task["tasks"]
        Exec["executions"]
        Attempt["execution_attempts"]
    end
    subgraph A["accounting"]
        Usage["execution_consumption"]
    end
    subgraph V["observability"]
        Stage["execution_stages"]
        Completion["execution_completions"]
        Quota["quota_observations"]
    end
    subgraph Meta["metadata"]
        History["schema_migrations"]
    end
    R --> O
    R --> A
    R --> V
    M -->|"History and checksums"| History
    M -->|"Migrations 1 and 2"| O
    M --> A
    M --> V
    Task -->|"Optional project"| Project
    Exec --> Task
    Attempt -->|"Unique execution"| Exec
    Usage -->|"Execution key"| Exec
    Stage -->|"Execution and sequence"| Exec
    Completion -->|"Execution key"| Exec
    Quota -->|"Optional execution and provider pair"| Exec
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class Core implemented
    class R,M live
```

## Reference deployment

This is the Apple Silicon macOS reference workflow. The target deployment diagram below shows the wider platform direction.

```mermaid
flowchart LR
    Profile["P · Configurable reference profile"] -.-> Worker
    Service["X · Native macOS service manager"] -.->|"P · Managed startup"| Worker
    subgraph Mini["X · Apple Silicon Mac mini reference host"]
        subgraph Mac["X · macOS host"]
            Worker["I · .NET worker heartbeat"]
            Management["P · Management interface"]
            Tools["I · Operator CLIs and scripts"]
            DB["L · PostgreSQL 17 test persistence"]
            Keychain["X · macOS Keychain"]
            Codex["X · Codex CLI and app-server"]
            Local["P · Optional local inference"]
            Tools -->|"L · Native retrieval in interactive session"| Keychain
            Tools -->|"L · Test verification"| DB
            Tools -->|"L · Codex discovery"| Codex
            Management -.->|"Future service wiring"| Worker
            Worker -.->|"Future runtime wiring"| DB
            Worker -.->|"Future provider wiring"| Local
        end
    end
    Codex --> Remote["X · Subscription inference service"]
    Services["X · Other external inference services"]
    Worker -.->|"P · Future native provider wiring"| Services
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class Worker,Tools implemented
    class DB live
    class Profile,Management,Local planned
    class Mini,Mac,Service,Keychain,Codex,Remote,Services external
```

## Cross-platform deployment architecture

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

## Hardware-independent inference architecture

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

## Platform abstraction architecture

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

## Security and trust boundaries

```mermaid
flowchart LR
    Op["X · Trusted caller or operator"]
    Conn["I · Verified TLS remotely<br/>Plaintext only on loopback"]
    subgraph Host["X · Local macOS service owner"]
        Key["X · Keychain credential store"]
        Inject["L · Purpose-bound credential retrieval"]
        Gate["I · Policy and spending decision"]
        Adapter["I · Delegated provider adapter"]
        Test["L · Test DB, owner, migrator and runtime"]
        Prod["I · Separate production DB and roles"]
        Key --> Inject
        Gate -->|"Eligible execution only"| Adapter
    end
    subgraph External["X · External trust domain"]
        Inference["X · Selected inference recipient"]
        Onward["X · Tools and other destinations"]
    end
    Op -->|"Distinct task and spending grants"| Gate
    Op -.-> Portable["P · Portable purpose-bound credential adapters"]
    Portable -.-> Conn
    Inject --> Conn
    Conn -->|"Test credentials"| Test
    Conn -->|"Production credentials for observational checks"| Prod
    Adapter -->|"Authorised inference input"| Inference
    Adapter -.->|"Separate task grants and preventive enforcement required"| Onward
    Reserve["P · Atomic monetary spending authorisation"]
    Gate -.-> Reserve
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class Gate,Adapter,Conn,Prod implemented
    class Inject,Test live
    class Portable,Reserve planned
    class Op,Host,Key,External,Inference,Onward external
```

Dedicated roles enforce database purpose and peer/SCRAM scope. The provider boundary requires confirmed preventive enforcement for omitted access and for exact access limits. Codex sandbox settings and retrospective telemetry do not establish those controls. The coordinator blocks monetary dispatch while atomic reservations are pending. [PostgreSQL boundary](database-security.md) · [Execution policy](../adr/0008-explicit-tool-authorisation.md) · [Spending policy](../adr/0012-budget-policy.md)

## Detailed system and capability views

### System architecture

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

### End-to-end execution sequence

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

[Coordinator contract and ordering](../adr/0013-execution-coordinator.md) · [Durable execution and settlement](../implementation/08-milestone-a.md#coordinator-integration)

### Intelligent model routing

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

[Evidence-based routing ADR](../adr/0007-evidence-based-routing.md)

### Context intelligence architecture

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

[Context orchestration and knowledge governance ADR](../adr/0009-context-orchestration.md)

### Budget and financial governance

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

[Independent quota and monetary accounting](../adr/0004-quota-and-cost-accounting.md) · [Deterministic budget preflight](../adr/0012-budget-policy.md)

### Multi-agent orchestration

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

### Durable task lifecycle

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

A durable `Started` record is acknowledged intent. An `Interrupted` outcome can record that a provider call may have occurred. Neither provides grounds for automatic redispatch. [Persistence lifecycle contracts](../implementation/08.1-persistence-contracts.md#identity-and-lifecycle)

### PostgreSQL persistence architecture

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

Tasks may be project-scoped or unscoped. Quota rows can stand alone, or reference an execution through both `execution_id` and `provider_id`. The one-attempt limit follows the unique execution foreign key. [Migration SQL](../../src/Orchestrix.Persistence.PostgreSql/Migrations/Sql) · [Schema and privilege design](../implementation/08.3.3-initial-schemas.md)

### Deployment architecture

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

### Security and trust boundaries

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
> Codex sandbox settings and retrospective telemetry provide limited evidence. The strict coordinated profile denies dispatch because confirmed preventive tool and disclosure controls are required. Same-user process isolation remains outstanding. [Policy clarification](../implementation/07.7.2-policy-clarification.md) · [Database security](database-security.md)

[Detailed architecture diagrams](diagrams.md) · [Architecture decisions](overview.md#architecture-decisions)

### Cross-platform deployment architecture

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

### Hardware-independent inference architecture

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

### Platform abstraction architecture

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
