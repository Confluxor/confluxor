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

Migration 1 creates the three application schemas. Migration 2 creates the eight application tables below. The migrator bootstraps `metadata.schema_migrations` separately. The restricted `public` schema holds no application tables. Edges between tables depict foreign-key references from child to parent. An execution has at most one attempt, completion record and consumption record. Quota observations can be independent or linked by execution and provider ID. [Migration 1](../../src/Orchestrator.Persistence.PostgreSql/Migrations/Sql/1__initial_schemas.sql) · [Migration 2](../../src/Orchestrator.Persistence.PostgreSql/Migrations/Sql/2__execution_persistence.sql) · [Migration history bootstrap](../../src/Orchestrator.Persistence.PostgreSql/Migrations/MigrationHistorySql.cs)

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
