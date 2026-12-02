# Architecture diagrams

The status tags carry the same meaning in each diagram.

| Tag | Meaning |
| --- | --- |
| I | Implemented in the repository |
| L | Implemented integration or control with live evidence in the stated scope |
| P | Planned |
| X | External dependency or operator |

An integration marked **L** inherits the limits of its evidence. PostgreSQL acceptance covers test. Codex discovery and earlier direct adapter execution have separate evidence. The coordinated Codex smoke path remains denied. [Milestone A evidence](../verification/milestone-a-final.md) · [Codex capabilities](../providers/codex.md)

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
    COORD --> OBS --> SQL
    COORD -->|"Opt-in execution persistence"| SQL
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
            opt Planned context stage
                Coord->>Ctx: Retrieve authorised local and reviewed context
                Ctx-->>Coord: Approved input for selected recipient
            end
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
    R["L · PostgreSqlOrchestrationPersistence"]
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
```

## Reference deployment

```mermaid
flowchart LR
    subgraph Mini["X · Apple Silicon Mac mini"]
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
```

## Security and trust boundaries

```mermaid
flowchart LR
    Op["X · Trusted caller or operator"]
    subgraph Host["X · Local macOS service owner"]
        Key["X · Keychain credential store"]
        Inject["L · Purpose-bound credential retrieval"]
        Gate["I · Policy and spending decision"]
        Adapter["I · Delegated provider adapter"]
        Test["L · Test DB, owner, migrator and runtime"]
        Prod["I · Separate production DB and roles"]
        Key --> Inject
        Inject -->|"Test credentials"| Test
        Inject -->|"Production credentials for observational checks"| Prod
        Gate -->|"Eligible execution only"| Adapter
    end
    subgraph External["X · External trust domain"]
        Inference["X · Selected inference recipient"]
        Onward["X · Tools and other destinations"]
    end
    Op -->|"Distinct task and spending grants"| Gate
    Adapter -->|"Authorised inference input"| Inference
    Adapter -.->|"Separate task grants and preventive enforcement required"| Onward
    Reserve["P · Atomic monetary spending authorisation"]
    Gate -.-> Reserve
```

Dedicated roles enforce database purpose and peer/SCRAM scope. The provider boundary requires confirmed preventive enforcement for omitted access and for exact access limits. Codex sandbox settings and retrospective telemetry do not establish those controls. The coordinator blocks monetary dispatch while atomic reservations are pending. [PostgreSQL boundary](database-security.md) · [Execution policy](../adr/0008-explicit-tool-authorisation.md) · [Spending policy](../adr/0012-budget-policy.md)
