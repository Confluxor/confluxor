# Architecture diagrams

For the current imported Build sequence, including policy-bound candidate checks, independent review, bounded revision, final verification and human-approved draft publication, use the [current Build lifecycle diagram](build-lifecycle-current.md#end-to-end-flow). Earlier milestone diagrams retain their original design and evidence scope.

The status tags carry the same meaning in each diagram.

| Tag | Meaning |
| --- | --- |
| I | Implemented in the repository |
| L | Implemented integration or control with live evidence in the stated scope |
| P | Planned |
| X | External dependency or operator |
| D | Private candidate with execution evidence pending |

Flowcharts use blue for implemented, green for scoped live evidence, amber for planned components and grey for external components. Neutral schema nodes depict stored objects or fields.

An integration marked **L** inherits the limits of its evidence. PostgreSQL acceptance covers test. Codex discovery and earlier direct adapter execution have separate evidence. The coordinated Codex smoke path remains denied. [Milestone A evidence](../verification/milestone-a-final.md) · [Codex capabilities](../providers/codex.md)

## Current implementation

### V08 source-bound Build and observation

The V08 remote-git candidate composes this path under the existing Worker and Core
boundaries. Source and verification receipts bind to the exact run, task
revision, project, profile and current authority. The AT11 observation
correction is implemented but its full native journey remains open.
[Evidence](../verification/v08-continuation-reconciliation.md)

```mermaid
flowchart LR
    CLI["CLI or portal"] --> API["Worker management API"]
    API --> INTENT["Exact project and profile intent"]
    INTENT --> SOURCE["Sealed source custody"]
    SOURCE --> QUEUE["Durable scheduler and accounting"]
    QUEUE --> EXEC["Selected isolated executor"]
    EXEC --> VERIFY["Protected verification"]
    VERIFY --> RECEIPT["Exact accepted candidate receipt"]
    RECEIPT --> OBS["Scoped trace and review"]
    EXEC -->|"Earlier effects settled"| FENCE["Exact prerequisite settlement check"]
    FENCE -->|"Qualified loopback Build"| CHILD["Child grant, request digest, token hold and local compute slot"]
    CHILD --> REVIEW
    FENCE -->|"Imported reviewed Build"| REVIEW["Separate settled reviewer"]
    REVIEW --> VERIFY
    REVIEW -->|"Revision requested"| REVISED["One revised author and reviewer round"]
    REVISED --> VERIFY
    REVIEW -->|"Accepted"| DECISION["Durable accept for the exact diff"]
    REVISED -->|"Accepted"| DECISION
    RECEIPT --> EXPORT_FENCE["Same-snapshot review and settlement check"]
    DECISION --> EXPORT_FENCE
    EXPORT_FENCE --> DELIVERY_FENCE["Recheck exact artifact and receipts at response handoff"]
    DELIVERY_FENCE --> EXPORT["Private imported export"]
    RECEIPT --> APPROVAL["Separate exact approval"]
    APPROVAL --> DELIVERY["Guarded local apply or draft publication"]
```


The static probe composes registrations. The C host draft adds a separate explicit inference command.
Solid arrows below describe implemented paths, with live scope confined to the
linked historical evidence. P/P.2 synthetic runs establish isolated behaviour.

```mermaid
flowchart LR
    CFG["I · Typed profiles"] --> HOST["I · Static composition probe"] --> REG["I · Lazy registry"]
    CALLER["X · Trusted caller grants and explicit provider"] --> CORE["I · Coordinator and policy/budget gates"]
    CALLER --> ROUTE["D · Offline advisory ranking"]
    REG --> ROUTE
    CALLER --> SYNTH["D · Synthetic author and review coordination"]
    CALLER --> MANAGED["D · Exact managed operation and target grants"]
    MANAGED --> PROJECTION["D · Snapshot lookup or synthetic result"]
    CALLER --> LOCALCTX["D · Scoped local reference retrieval"]
    CALLER --> SCHEDULER["I · B scheduling/accounting<br/>Accepted · local database and hosted evidence"]
    SCHEDULER --> CORE
    SCHEDULER --> STORE
    REG --> CORE
    CORE --> ADAPTER["I · Codex adapter or synthetic native fixture"]
    CORE --> CHAT["D · C loopback chat adapter"]
    CHAT -->|"HTTP · pinned literal loopback"| LISTENER["X · Trusted local inference listener"]
    CORE --> STORE["I · Optional persistence contracts"]
    STORE --> PG["L · Legacy and portable PostgreSQL<br/>Local test scope"]
    CREDS["I · Purpose-bound credential adapters"] --> PG
    WORKER["I · Separate worker"] --> BEAT["I · Default heartbeat"]
    WORKER --> API["D · Opt-in HTTPS loopback dashboard and API"]
    LOCALOP["X · Local operator with read or submit token"] --> API
    SUP["X · Supervisor with explicit credential backend"] --> API
    API --> CHECKS["D · Local queue checks and private restart state"]
    API -->|"Authorized task observations"| JOURNAL["D · I scoped in-memory journal"]
    API -->|"Exact task grant"| JOURNAL
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CFG,HOST,REG,CORE,ADAPTER,STORE,CREDS,WORKER,BEAT,SCHEDULER implemented
    class PG live
    class CALLER,LISTENER external
```

## CORE draft boundaries

```mermaid
flowchart LR
    WORK["X · Trusted workflow definition and scoped evidence"] --> GATE["D · Step prerequisite gate"]
    GATE -->|"Covered"| B["I · B admission and dispatch fencing"]
    GATE -->|"Gap or contradiction"| TX["D · Atomic pause, checkpoint and reservation release"]
    TX --> PG["D · PostgreSQL clarification history and outbox"]
    CALLER["X · Scoped API caller"] --> TLS["D · Existing management listener"]
    TLS --> AUTH["D · Pinned issuer verification and principal mapping"]
    AUTH -->|"Internal actor"| Q["D · Question read, answer and assignment"]
    AUTH -->|"Separate user or service scope"| SELF["I · Caller self-identity projection"]
    SELF -->|"Governed instance"| AUDIT["I · Existing decision journal"]
    AUDIT -->|"Acknowledged intent and exact pending receipt"| RECHECK["I · Current token and trust check"]
    SELF -->|"Standalone identity"| RECHECK
    RECHECK --> HANDOFF["I · Bounded local HTTP body handoff"]
    HANDOFF -->|"Observed local completion in governed instances"| AUDIT
    Q --> TX
    TX -->|"Sufficient current answer and capacity"| B
    PG -.-> DELIVERY["P · Notification delivery and telemetry projection"]
```

[CORE implementation and integration gates](../implementation/milestone-core.md)

## T01 draft boundaries

```mermaid
flowchart LR
    PORTAL["P · Optional portal session"] --> API
    CLI["D · Public CLI code flow with PKCE"] -->|"API access token"| API["D · Management API"]
    CLI -->|"Browser sign-in and pinned discovery"| ISSUER["X · Configured issuer"]
    OP["X · Authorised operator provisioning"] --> TX
    API --> CORE["I · CORE token policy and canonical principal"]
    CORE --> TX["D · Atomic workspace membership and audit"]
    TX --> Q["I · CORE owner and delegate check"]
    Q -->|"Resume with current requester membership"| TX
    TX -->|"Current revision required"| SCHED["I · B lease and dispatch"]
    SCHED -->|"Recheck before acquisition and invocation"| EXEC["D · T01 coordinator admission"]
    TX --> DB["D · Optional PostgreSQL append-only membership history"]
```

[T01 implementation and integration gates](../implementation/milestone-t01.md)

## T02 draft boundaries

```mermaid
flowchart LR
    CLIENT["Portal, CLI or API client"] --> API["Management backlog API"]
    API --> ID["T01 canonical principal and workspace role"]
    ID --> STORE["Atomic store · tasks, ownership history, page checkpoint"]
    API --> ADAPTER["Configured Jira, GitHub or synthetic adapter"]
    ADAPTER -->|"Read authorised container"| SOURCE["External issue data"]
    ADAPTER -->|"Commit page and cursor together"| STORE
    STORE -->|"Current task revision and ownership"| GATE["CORE prerequisite and B dispatch checks"]
```

[T02 implementation](../implementation/milestone-t02.md)

## Milestone I evidence boundary

```mermaid
flowchart LR
    B["B durable execution and ledger evidence"] -.->|"Future trusted runtime composition"| PROJECT["D · Typed projection"]
    F["F reviewed fixture facts"] -.->|"Future trusted runtime composition"| PROJECT
    PROJECT --> JOURNAL["D · In-memory journal and retention"]
    G["D · Authenticated G status and submission"] -->|"Observed task state"| JOURNAL
    JOURNAL -->|"Authorized slice"| EVAL["D · Accounting, quality, drift and alert evaluation"]
    JOURNAL -->|"G task scope"| VIEW["D · G loopback dashboard and JSON"]
    EVAL -.-> SINK["P · Durable history, external instruments and alert delivery"]
```

[Evidence and authorization contract](../implementation/milestone-i.md)

## Planned end state

[Rendered team-platform overview](../team-platform/assets/confluxor-target.png) ·
[Editable overview](../team-platform/assets/confluxor-target.md) ·
[Pilot integration PNG](../team-platform/assets/team-integration.png) ·
[Editable pilot integration](../team-platform/assets/team-integration.md)

The earlier [root concept image](../../IMG_0214.png) illustrates longer-term
review and enrichment ideas. For the Builvero pilot, the supplied target
and the exact-draft approval path below govern publication. The concept
image's fast lane confers no pilot merge or deploy authority.

**Planned target.** G supplies the initial management UI. Following independent
C–I integration, CORE extends the shared decision gate and T01–T08 add the
team workflow, pilot and optional reporting. Deterministic verification and
review remain independent of provider success, and telemetry grants no authority
to dispatch, upload context, change a baseline or spend.

```mermaid
flowchart TB
    OP["X · Direct caller, optional portal or CLI"] --> UI["P · Shared management API"]
    UI --> AUTH["P · Verified principal and workspace access"]
    AUTH --> GATE["P · CORE evidence and owner decision gate"]
    GATE -->|"Missing material evidence"| QUESTION["P · Durable checkpoint and question"]
    QUESTION -->|"Verified owner answer through API"| UI
    QUESTION --> DB
    GATE -->|"Requirements and authority validated"| SCHED["I · B scheduling<br/>Accepted in documented scope"]
    PROFILE["I · Typed deployment configuration"] --> ADAPT["I/P · Credential, provider and host adapters"]
    SCHED --> CTX["D · Local context library<br/>P · Orchestration integration"]
    CTX --> ROUTE["P · F eligible-route ranking"]
    ROUTE --> COORD["I/P · Policy-bound coordination"]
    ADAPT --> COORD
    COORD --> NATIVE["D/P · C loopback chat draft and planned adapters"]
    COORD --> AGENT["P · Integrated managed agents or verified delegated containment"]
    NATIVE --> VERIFY["P · F deterministic verification"]
    AGENT --> VERIFY
    VERIFY --> REVIEW["P · Independent review and escalation"]
    REVIEW -->|"Material input missing or changed"| GATE
    REVIEW -->|"Exact candidate approval"| PUB["P · Scoped draft PR publisher"]
    PUB --> DB
    REVIEW -->|"Verified and reviewed outcomes only"| KNOW["P · Trusted knowledge"]
    KNOW --> CTX
    COORD --> ACCOUNT["I · Usage evidence and B reconciliation"]
    SCHED --> DB["I/P · Persistence boundary and durable evidence"]
    ACCOUNT --> DB
    REVIEW --> DB
    DB --> REDACT["P · Redaction, access and retention"]
    REDACT --> OBS["P · I cost, quality, drift, metrics/logs/traces and alerts"]
    OBS -->|"Job/attempt/provider/model/version drill-down"| UI
    EVAL["P · Versioned fixed evaluation baselines"] --> OBS
    H["P · H security, benchmarks, crypto and release gates"] --> OBS
    REDACT --> REPORT["P · T08 rebuildable reporting projection"]
    REPORT -->|"Current scope checked on query"| UI
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class PROFILE implemented
    class UI,AUTH,GATE,QUESTION,PUB,REPORT,ADAPT,CTX,ROUTE,COORD,NATIVE,AGENT,VERIFY,REVIEW,KNOW,DB,REDACT,OBS,EVAL,H planned
    class SCHED,ACCOUNT implemented
    class OP external
```

The observability backend is undecided: Grafana, OpenObserve and Prometheus are
candidates, not mandatory services. [Measurable I acceptance](../../ROADMAP.md#milestone-i--observability-platform)
· [Current evidence and decisions](../project-context.md)

## Configuration and composition

The probe validates each configuration layer before static registration. Secret retrieval uses an explicitly configured backend at the point of use. Caller grants and mandatory policy govern dispatch. [Configuration precedence](../configuration.md#precedence-and-enforcement) · [Original default profile](../deployment/default-profile.md)

```mermaid
flowchart TB
    DEFAULT["I · Safe defaults and explicit profile"] --> OVERRIDE["I · Explicit configuration file"]
    OVERRIDE --> ENV["I · Documented environment overrides"]
    ENV --> EFFECTIVE["I · Validated effective configuration"]
    EFFECTIVE --> COMPOSE["I · Composition and startup validation"]
    COMPOSE --> REG["I · Provider registry"]
    COMPOSE --> HOST["I · Host path and credential configuration"]
    HOST --> SECRET["I · Purpose-bound secret backends"]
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
    class DEFAULT,OVERRIDE,ENV,EFFECTIVE,COMPOSE,REG,HOST,SECRET,CORE,POLICY,EXEC,STOP implemented
    class TASK external
```

## Overall system

**Current foundations with planned integrations**, labelled per node. Final I
adds integrated observability; the current evidence tables are not that platform.

```mermaid
flowchart LR
    CLI["I · Codex smoke CLI"]
    UI["P · Dashboard and management API"]
    SUB["P · General task submission"]
    SCHED["I · B scheduling<br/>Accepted in documented scope"]
    ROUTE["P · Evidence-driven routing"]
    CTX["P · Context orchestration"]
    COORD["I · Execution coordinator"]
    POLICY["I · Execution policy"]
    BUDGET["I · Budget preflight"]
    RESERVE["I · B atomic reservations"]
    REG["I · Provider registry"]
    CX["L · Codex adapter"]
    NATIVE["D/P · Loopback chat draft and planned native adapters"]
    SQL["L · PostgreSQL persistence on test"]
    OBS["I · Typed lifecycle and quota evidence"]
    SERVICES["X · Remote inference services"]
    CONTEXT["X · Optional context services and MCP"]
    UI --> SUB --> SCHED --> ROUTE --> CTX --> COORD
    CLI -->|"Smoke request via library"| COORD
    SCHED -->|"Atomic queue and accounting"| SQL
    ROUTE -.->|"Reviewed outcomes"| OBS
    CTX -.-> CONTEXT
    COORD --> POLICY
    COORD --> BUDGET
    BUDGET -.-> RESERVE
    COORD --> REG
    REG --> CX --> SERVICES
    REG -.-> NATIVE -.-> SERVICES
    COMPOSE["I · Static configuration-driven registration"] --> REG
    COMPOSE --> PLATFORM["I · Host settings and credential boundary"]
    PLATFORM -.->|"Capability evidence"| COORD
    COORD --> OBS --> SQL
    COORD -->|"Opt-in execution persistence"| SQL
    OBS -.-> FINALOBS["P · I integrated cost, quality and drift observability"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CLI,COORD,POLICY,BUDGET,REG,OBS,COMPOSE,PLATFORM implemented
    class CX,SQL live
    class UI,SUB,ROUTE,CTX,NATIVE,FINALOBS planned
    class SCHED,RESERVE implemented
    class SERVICES,CONTEXT external
```

## Execution lifecycle

The implemented sequence is a library call with an explicitly selected provider. General submission and routing remain planned; the B scheduler can precede the call with durable admission. The D library draft returns local reference data. The planned integrated stage applies recipient-specific disclosure before dispatch. Optional result acceptance is implemented. Independent engineering verification remains planned. B accounting has scoped acceptance; monetary invocation is disabled.

```mermaid
sequenceDiagram
    participant Caller as X · Caller
    participant Queue as P · Submission, scheduler and routing
    participant Ctx as P · Context orchestration
    participant Decision as P · Shared evidence and owner gate
    participant Coord as I · Coordinator
    participant Gates as I · Policy and budget engines
    participant Reg as I · Registry and provider
    participant Store as L · Test persistence
    alt Planned workflow
        Caller->>Queue: Submit and schedule work
        Queue->>Ctx: Retrieve and scope context for the proposed recipient
        Ctx-->>Queue: Approved input
        Queue->>Decision: Check required facts, scope, owner and revision
        break Material evidence unresolved
            Decision->>Store: Persist pause, checkpoint and question
            Decision-->>Caller: Ask verified owner or delegate through API
            Note over Queue,Decision: Dependent effects wait for validated answer and single requeue
        end
        Queue->>Coord: Propose a routed execution with current, authorised evidence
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
            Note over Gates,Store: B · Scheduled reservations and reconciliation. Monetary dispatch remains disabled.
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

Legacy migrations 1 and 2 and portable migrations 1001 and 1002 create the same application schemas and eight tables below. The migrator bootstraps `metadata.schema_migrations` separately. The restricted `public` schema holds no application tables. Edges between tables depict foreign-key references from child to parent. An execution has at most one attempt, completion record and consumption record. Quota observations can be independent or linked by execution and provider ID. [Migration 1](../../src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/1__initial_schemas.sql) · [Migration 2](../../src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/2__execution_persistence.sql) · [Migration history bootstrap](../../src/Confluxor.Persistence.PostgreSql/Migrations/MigrationHistorySql.cs)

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
    Profile["I · Explicit macOS reference profile"] --> Probe["I · Static configuration check"]
    Service["X · Native macOS service manager"] -.->|"P · Managed startup"| Worker
    subgraph Mini["X · Apple Silicon Mac mini reference host"]
        subgraph Mac["X · macOS host"]
            Worker["I · .NET worker heartbeat"]
            Management["D · Loopback HTTPS management"]
            Tools["I · Operator CLIs and scripts"]
            DB["L · PostgreSQL 17 test persistence"]
            Keychain["X · macOS Keychain"]
            Codex["X · Codex CLI and app-server"]
            Local["P · Optional local inference"]
            Tools -->|"L · Native retrieval in interactive session"| Keychain
            Tools -->|"L · Test verification"| DB
            Tools -->|"L · Codex discovery"| Codex
            Worker -->|"D · Explicit management mode"| Management
            Management --> Checks["D · Local queue-check state"]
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
    class Worker,Tools,Profile,Probe implemented
    class DB live
    class Local planned
    class Mini,Mac,Service,Keychain,Codex,Remote,Services external
```

## Cross-platform deployment architecture

The .NET composition probe uses the same Core on native hosts and in the container candidate. The native ARM64 macOS reference has fresh offline evidence. Linux ARM64/x64 containers have scoped evidence; x64 ran under emulation on the ARM64 host. Six native portable targets passed hosted checks. Both interactive test-purpose .NET Keychain reads passed. [Evidence](../verification/milestone-p-publication-readiness.md).

```mermaid
flowchart TB
    MAC["L · macOS ARM64 reference"] --> HOST["I · Static deployment composition"]
    MACX["P · Native macOS x64"] --> HOST
    LIN["P · Linux ARM64 and x64"] --> HOST
    WIN["P · Windows ARM64 and x64"] --> HOST
    DOCKER["L · Linux ARM64/x64 container probe and portable suites<br/>x64 emulated on ARM64 host"] --> HOST
    K8S["P · Kubernetes"] --> HOST
    BARE["P · Bare metal and virtual machines"] --> HOST
    OTHER["P · Other runtime-supported architectures"] --> HOST
    HOST --> CORE["I · Shared .NET orchestration core"]
    HOST --> ADAPT["I · Purpose-bound environment, Keychain or mounted secret"]
    ADAPT --> OS["X · OS and container capabilities"]
    ADAPT --> MIGRATOR["I · Explicit legacy or portable migration"]
    MIGRATOR --> DB["X · PostgreSQL 17<br/>Local portable execution verified · external targets pending"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CORE,HOST,ADAPT,MIGRATOR implemented
    class MACX,LIN,WIN,K8S,BARE,OTHER planned
    class MAC,DOCKER live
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
        REG -.-> FIXTURE["I · Tool-free transport in tests"]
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
    class CORE,REG,FIXTURE implemented
    class CODEX live
    class LOCAL,REMOTE planned
    class CPU,GPU,SERVER,CLOUD,SUB external
```

## Platform abstraction architecture

Milestone P defines host composition and selects adapters using explicit configuration and detected capabilities. The operation is denied if a required security control is unavailable or unverified. Milestone E covers managed tools and execution containment.

```mermaid
flowchart TB
    CONFIG["I · Effective deployment configuration"] --> ROOT["I · Static host composition"]
    ROOT --> GATE["I · OS detection and configured adapter selection"]
    GATE -->|"Evidence for required controls"| CORE["I · Core execution policy"]
    GATE --> CRED["I · Purpose-bound credential retrieval"]
    GATE --> PROC["I · Provider and Keychain subprocesses"]
    GATE --> ISO["P · Execution isolation"]
    GATE --> FS["I · Native data and recovery paths"]
    GATE --> SVC["P · Service management"]
    CRED --> STORES["X · Explicit environment, legacy macOS Keychain or supported mounted file"]
    CRED -.-> FUTURE["P · Additional credential stores"]
    PROC --> NATIVE["X · Native processes and container runtimes"]
    ISO --> SANDBOX["X · Platform sandbox and container controls"]
    ISO --> WEXEC["I · Opt-in Windows executable check"]
    WEXEC -->|"Pinned SSH and candidate bytes"| WGUEST["X · Dedicated Hyper-V Linux guest and rootless engine"]
    WGUEST --> WCHECK["I · Guest ownership receipt and network-disabled check"]
    FS --> WCUTOFF["I · Windows CMS cutoff and isolated NTFS restore"]
    FS --> PATHS["X · Host path, permissions and containment semantics"]
    SVC --> SERVICE["X · launchd, systemd, Windows Services<br/>Container lifecycle"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CORE,CONFIG,ROOT,GATE,CRED,PROC,FS,WEXEC,WCHECK,WCUTOFF implemented
    class ISO,SVC,FUTURE planned
    class STORES,NATIVE,SANDBOX,PATHS,SERVICE,WGUEST external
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
    Op --> Portable["I · Purpose-bound environment or mounted credentials"]
    Portable --> Conn
    Inject --> Conn
    Conn -->|"Test credentials"| Test
    Conn -->|"Production credentials for observational checks"| Prod
    Conn --> Fresh["L · Fresh portable lineage<br/>Local test scope"]
    Adapter -->|"Authorised inference input"| Inference
    Adapter -.->|"Separate task grants and preventive enforcement required"| Onward
    Reserve["P · Atomic monetary spending authorisation"]
    Gate -.-> Reserve
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class Gate,Adapter,Conn,Prod,Portable,Fresh implemented
    class Inject,Test live
    class Reserve planned
    class Op,Host,Key,External,Inference,Onward external
```

Dedicated roles enforce database purpose and peer/SCRAM scope. The provider boundary requires confirmed preventive enforcement for omitted access and for exact access limits. Codex sandbox settings and retrospective telemetry do not establish those controls. The coordinator blocks monetary dispatch while preventive monetary execution controls remain unverified. [PostgreSQL boundary](database-security.md) · [Execution policy](../adr/0008-explicit-tool-authorisation.md) · [Spending policy](../adr/0012-budget-policy.md)

## Detailed system and capability views

### System architecture

The target control plane connects general task submission to durable scheduling. Today, the smoke CLI calls the coordinator library directly with an explicit provider selection. Provider and infrastructure adapters sit outside Core.

```mermaid
flowchart TB
    CLI["I · Smoke CLI"] -->|"Explicit provider"| COORD["I · Execution coordinator"]
    CLI -.-> SUB["P · General task submission"]
    UI["P · Dashboard and API"] --> SUB
    SUB --> SCHED["I · B scheduling<br/>Accepted in documented scope"]
    SCHED --> ROUTE["P · Intelligent model router"]
    ROUTE --> CTX["P · Context orchestrator"]
    CTX --> COORD
    COORD --> POLICY["I · Execution policy engine"]
    COORD --> BUDGET["I · Budget preflight engine"]
    COORD --> REG["I · Provider registry"]
    COORD -.-> MANAGED["P · Managed agent runtime"]
    MANAGED --> NATIVE["D/P · Loopback chat draft and planned native adapters"]
    REG -.-> NATIVE
    COMPOSE["I · Static configuration-driven registration"] --> REG
    COMPOSE --> PLATFORM["I · Host settings and credential boundary"]
    PLATFORM -.->|"Host capability evidence"| COORD
    REG --> CODEX["L · Codex discovery and direct adapter"]
    CODEX --> BACKENDS["X · Provider runtimes and model services"]
    NATIVE --> BACKENDS
    COORD --> OBS["I · Typed lifecycle and resource evidence"]
    OBS --> PG["L · PostgreSQL persistence on test"]
    SCHED -->|"Durable fenced leases"| PG
    PG -.-> EVAL["P · Evaluation of reviewed outcomes"]
    EVAL -.-> ROUTE
    OBS -.-> FINALOBS["P · I integrated observability after H"]
    EVAL -.->|"Versioned baseline comparisons"| FINALOBS
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CLI,COORD,POLICY,BUDGET,REG,OBS,COMPOSE,PLATFORM implemented
    class CODEX,PG live
    class UI,SUB,ROUTE,CTX,MANAGED,NATIVE,EVAL,FINALOBS planned
    class SCHED implemented
    class BACKENDS external
```

### End-to-end execution sequence

The B scheduler now wraps the existing coordinator with durable admission and
settlement. Context retrieval, general task submission and routing remain planned.
Local tests exercise this entire path with a synthetic provider and real PostgreSQL;
B acceptance is recorded in the verification report.

```mermaid
sequenceDiagram
    participant C as Trusted caller
    participant S as B scheduler
    participant DB as Test PostgreSQL
    participant R as Trusted exact-version resolver
    participant O as Existing coordinator
    participant P as Explicit provider
    C->>S: Enqueue opaque work reference and resource bounds
    S->>DB: Atomically reserve accounts and acquire fenced lease
    S->>R: Resolve exact version and fresh grants
    R-->>S: Bound request or unavailable
    S->>DB: Record and acknowledge fresh dispatch intent
    S->>O: Hand off one explicitly selected proposal
    O->>DB: Create pending execution with dispatch identity
    O->>O: Evaluate static policy and initial budget
    O->>P: Acquire eligible provider and check runtime evidence
    P-->>O: Health and applicable model/quota evidence
    O->>O: Evaluate fresh budget and authority
    O->>DB: Acknowledge execution start intent
    O->>P: Invoke once if every gate passes
    P-->>O: Result and available numerical usage
    O->>DB: Persist execution outcome and consumption
    O-->>S: Result or explicit uncertainty
    S->>DB: Idempotent settlement; retain unknown holds
    S-->>C: Execution outcome and accounting status
```

[Coordinator contract and ordering](../adr/0013-execution-coordinator.md) · [Durable execution and settlement](../implementation/08-milestone-a.md#coordinator-integration)

### Intelligent model routing

**Advisory library draft with runtime integration planned.** Policy, required capabilities and authorised capacity are hard eligibility gates. Only eligible candidates are compared on reviewed quality, latency and resource evidence. A route still needs to pass coordinator preflight with fresh runtime evidence.

```mermaid
flowchart TB
    TASK["Task complexity, required capabilities<br/>and context requirements"] --> FIT["Filter by mechanism, model capability<br/>and context capacity"]
    SECURITY["Security, disclosure grants, operator restrictions<br/>and verified controls"] --> FIT
    FIT --> CAPACITY["Check snapshot availability, subscription<br/>quota or local capacity"]
    CAPACITY --> ELIGIBLE{"Any eligible provider and model?"}
    ELIGIBLE -->|"No"| DECIDE["Deny for mandatory constraints<br/>or defer for transient capacity"]
    PREF["Configured strategy and task preferences"] -.->|"Rank eligible routes only"| RANK
    ELIGIBLE -->|"Yes"| RANK["Rank against latency and quality<br/>requirements using reviewed evidence"]
    RANK --> SELECT["Propose route and record rationale"]
    classDef draft fill:#eaf2ff,stroke:#3563a1,color:#14263f
    class TASK,FIT,SECURITY,CAPACITY,ELIGIBLE,DECIDE,PREF,RANK,SELECT draft
```

[Evidence-based routing ADR](../adr/0007-evidence-based-routing.md)

### Context intelligence architecture

**D draft and target integration.** The opt-in library returns local reference data with provenance and limits. Recipient disclosure and external retrieval require separate authorisation and remain outside the draft runtime path.

```mermaid
flowchart TB
    REPO["X · Controlled local snapshot and explicit file grants"] --> RET["D · Scoped retrieval"]
    EXEC["X · Attributable execution and verification evidence"] --> REVIEW["X · Trusted review of exact summary"]
    REVIEW -->|"Explicit promotion"| HISTORY["D · Process-local reviewed knowledge"]
    HISTORY --> RET
    RET --> PROV["D · Provenance and freshness"]
    PROV --> RANK["D · Deterministic ranking and limits"]
    RANK --> DATA["D · Attributed reference data"]
    DATA -.-> DISC["P · Verify recipient disclosure and assemble input"]
    AWS["X · Optional AWS Context"] -.-> EXT["P · Separately authorised external retrieval"]
    MCP["X · Optional MCP connectors"] -.-> EXT
    EXT -.-> DISC
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class EXT,DISC planned
    class AWS,MCP,REPO,EXEC,REVIEW external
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
    POLICY -->|"Admitted scheduled work"| SCHED["I · B admission"]
    SCHED --> HOLD["I · Atomic reservations"]
    MEMBER["P · Member grants, ceilings and price revision"] --> HOLD
    HOLD -->|"Recheck policy before dispatch"| RUN
    RUN --> USED["I · Observed resource consumption"]
    USED --> FINAL["L · Atomic execution finalisation on test"]
    USED --> RECON["I · B reconciliation"]
    HOLD --> RECON
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    class QUOTA,MONEY,LIMITS,POLICY,RUN,STOP,USED,SCHED,HOLD,RECON implemented
    class FINAL live
    class STRATEGY,SELECT,MEMBER planned
```

[Independent quota and monetary accounting](../adr/0004-quota-and-cost-accounting.md) · [Deterministic budget preflight](../adr/0012-budget-policy.md)

### Multi-agent orchestration

**Synthetic library draft.**

```mermaid
flowchart LR
    A["Author artifact"] --> C["D · Bounded synthetic coordination"]
    R["Reviewer artifact"] --> C
    C -->|"Fixture metadata and artifacts"| V["D · Independent verifier contract"]
    V -->|"Typed check outcome"| C
    C -->|"Pass"| H["X · Human review pending"]
    C -->|"Failed or unavailable check"| E["X · Escalation"]
```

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

The B scheduler persists the accounting lifecycle below. `Completed` means
terminal numerical accounting, not successful task output. The separate execution
record supplies that outcome. Unknown dispatch is never automatically retried.

```mermaid
stateDiagram-v2
    state "B · Durable accounting job" as Scheduler {
        [*] --> Queued
        Queued --> Leased : eligible; atomically reserve
        Queued --> Deferred : known capacity exhaustion
        Deferred --> Leased : explicitly eligible; capacity available
        Leased --> Deferred : pre-dispatch policy/work deferral
        Leased --> Queued : expired before intent; claims remain
        Leased --> Rejected : expired; claim limit reached
        Leased --> Dispatching : fresh acknowledged intent
        Dispatching --> ReconciliationRequired : uncertainty or unknown usage
        Dispatching --> Completed : terminal known usage
        ReconciliationRequired --> Completed : attributable final evidence
        Queued --> Cancelled : cancel before intent
        Deferred --> Cancelled : cancel before intent
        Leased --> Cancelled : release undispatched holds
        Dispatching --> ReconciliationRequired : cancellation after intent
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

**Legacy lineage live verified on test.** Both lineages use the A application objects shown here; P verified both locally. B adds the separately illustrated accounting objects below with scoped local database and hosted acceptance. The migrator bootstraps `metadata.schema_migrations` separately to track immutable migration history. Policy and budget decisions are typed evidence within completion rows.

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

This view records the macOS ARM64 reference workflow and shows future integration paths. See the cross-platform deployment diagram below for the targets. The standalone worker defaults to heartbeat and has a separate management candidate. The smoke CLI and database tooling are separate entry points.

```mermaid
flowchart TB
    PROFILE["I · Explicit macOS reference profile"] --> PROBE["I · Static configuration check"]
    SERVICE["X · Native macOS service manager"] -.->|"P · Managed startup"| WORKER
    LOCALOP["X · Local authorised operator"] --> API["D · HTTPS loopback dashboard and API"]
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
    WORKER -->|"D · Explicit management mode"| API
    API --> CHECKS["D · Local queue-check state"]
    CODEX -->|"ChatGPT subscription"| SUB["X · Codex service"]
    LIB -.-> NATIVE["D/P · Optional loopback chat draft and planned native adapters"]
    NATIVE -.-> LOCAL["X · Local inference runtime"]
    NATIVE -.-> CLOUD["X · Cloud inference services"]
    DBTOOLS --> DBTARGET["X · Local, containerised, remote or managed PostgreSQL<br/>Local portable lineage verified · external target acceptance pending"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class WORKER,LIB,DBTOOLS,PROFILE,PROBE implemented
    class PG live
    class NATIVE planned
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
    OP --> PORTABLE["I · Purpose-bound environment or mounted credentials"]
    PORTABLE --> DBCONN["I · Connection policy<br/>Verified TLS remotely · plaintext only on loopback"]
    RETRIEVE --> DBCONN
    DBCONN --> FRESH["L · Local portable lineage and fixture environment isolation<br/>External target acceptance pending"]
    DBCONN --> TESTROLES["L · Test runtime and migrator roles"]
    DBCONN --> PRODROLES["L · Production runtime and migrator roles"]
    TESTROLES --> TEST["L · Test database<br/>Migrations 1 and 2 applied"]
    PRODROLES --> PROD["L · Production isolation checked<br/>Production remains unmigrated"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class DISC,TOOLS,SPEND,POLICY,CAPS,BUDGET,ADAPTER,DBCONN,PORTABLE implemented
    class RETRIEVE,TESTROLES,PRODROLES,TEST,PROD,FRESH live
    class CONTAIN planned
    class STORE external
```

> [!CAUTION]
> Codex sandbox settings and retrospective telemetry provide limited evidence. The strict coordinated profile denies dispatch because confirmed preventive tool and disclosure controls are required. Same-user process isolation remains outstanding. [Policy clarification](../implementation/07.7.2-policy-clarification.md) · [Database security](database-security.md)

[Detailed architecture diagrams](diagrams.md) · [Architecture decisions](overview.md#architecture-decisions)

### Cross-platform deployment architecture

The .NET composition probe uses the same Core on native hosts and in the container candidate. The native ARM64 macOS reference has fresh offline evidence. Six native portable targets and ARM64/x64 Linux containers have scoped evidence; container x64 used emulation. [P closure](../verification/milestone-p-closure.md).

```mermaid
flowchart TB
    MAC["L · macOS ARM64 reference"] --> HOST["I · Static deployment composition"]
    MACX["P · Native macOS x64"] --> HOST
    LIN["P · Linux ARM64 and x64"] --> HOST
    WIN["P · Windows ARM64 and x64"] --> HOST
    DOCKER["L · Docker probe and database CLI<br/>Local ARM64/x64 test scope"] --> HOST
    K8S["P · Kubernetes"] --> HOST
    BARE["P · Bare metal and virtual machines"] --> HOST
    OTHER["P · Other runtime-supported architectures"] --> HOST
    HOST --> CORE["I · Shared .NET orchestration core"]
    HOST --> ADAPT["I · Purpose-bound environment, Keychain or mounted secret"]
    ADAPT --> OS["X · OS and container capabilities"]
    ADAPT --> MIGRATOR["I · Explicit legacy or portable migration"]
    MIGRATOR --> DB["X · PostgreSQL 17<br/>Local portable test scope verified"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CORE,HOST,ADAPT,DOCKER,MIGRATOR implemented
    class MACX,LIN,WIN,K8S,BARE,OTHER planned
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
        REG -.-> FIXTURE["I · Tool-free transport in tests"]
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
    class CORE,REG,FIXTURE implemented
    class CODEX live
    class LOCAL,REMOTE planned
    class CPU,GPU,SERVER,CLOUD,SUB external
```

### Platform abstraction architecture

Milestone P defines host composition and selects adapters using explicit configuration and detected capabilities. The operation is denied if a required security control is unavailable or unverified. Milestone E covers managed tools and execution containment.

```mermaid
flowchart TB
    CONFIG["I · Effective deployment configuration"] --> ROOT["I · Static host composition"]
    ROOT --> GATE["I · OS detection and configured adapter selection"]
    GATE -->|"Evidence for required controls"| CORE["I · Core execution policy"]
    GATE --> CRED["I · Purpose-bound credential retrieval"]
    GATE --> PROC["I · Provider and Keychain subprocesses"]
    GATE --> ISO["P · Execution isolation"]
    GATE --> FS["I · Native data and recovery paths"]
    GATE --> SVC["P · Service management"]
    CRED --> STORES["X · Explicit environment, legacy macOS Keychain or supported mounted file"]
    CRED -.-> FUTURE["P · Additional credential stores"]
    PROC --> NATIVE["X · Native processes and container runtimes"]
    ISO --> SANDBOX["X · Platform sandbox and container controls"]
    ISO --> WEXEC["I · Opt-in Windows executable check"]
    WEXEC -->|"Pinned SSH and candidate bytes"| WGUEST["X · Dedicated Hyper-V Linux guest and rootless engine"]
    WGUEST --> WCHECK["I · Guest ownership receipt and network-disabled check"]
    FS --> WCUTOFF["I · Windows CMS cutoff and isolated NTFS restore"]
    FS --> PATHS["X · Host path, permissions and containment semantics"]
    SVC --> SERVICE["X · launchd, systemd, Windows Services<br/>Container lifecycle"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class CORE,CONFIG,ROOT,GATE,CRED,PROC,FS,WEXEC,WCHECK,WCUTOFF implemented
    class ISO,SVC,FUTURE planned
    class STORES,NATIVE,SANDBOX,PATHS,SERVICE,WGUEST external
```

## B durable scheduling and uncertainty

Accepted with full local regression, scoped database checks and six native hosted targets.
Provider calls remain outside database transactions. Accounting completion and
execution success are separate outcomes.

```mermaid
flowchart TD
    Reference["Trusted exact-version work reference"] --> Queue["Persist queue and eligibility"]
    Queue --> Reserve["Atomic all-account reservation + fenced lease"]
    Reserve --> Resolve["Resolve current request and grants"]
    Resolve --> Intent["Fresh acknowledged dispatch intent"]
    Intent --> Coordinator["Existing policy and durable coordinator"]
    Coordinator --> Provider["Explicit eligible provider"]
    Provider --> Evidence["Attributable numerical result evidence"]
    Evidence --> Settle["Atomic idempotent settlement"]
    Reserve -->|"Lease expires before intent"| Requeue["Release holds; bounded requeue"]
    Intent -->|"Crash, timeout or lost acknowledgement"| Hold["Hold uncertain resources; no redispatch"]
    Hold --> Reconcile["Trusted late evidence"] --> Settle
    Settle -->|"Unknown usage"| Hold
    Settle -->|"Terminal known usage"| Closed["Record actuals and release holds"]
```

## B relational storage

Both new migrations share this DDL. Runtime cannot delete these rows, update
capacity definitions, rewrite work identities or alter settlement events. The
scheduler singleton serializes transitions. Dispatch IDs correlate with execution
records but intentionally have no foreign key: intent can precede execution creation.

```mermaid
erDiagram
    TASKS ||--o{ SCHEDULED_JOBS : owns
    SCHEDULED_JOBS ||--o{ RESOURCE_RESERVATIONS : claims
    CAPACITY_ACCOUNTS ||--o{ RESOURCE_RESERVATIONS : constrains
    SCHEDULED_JOBS ||--o{ SETTLEMENT_EVENTS : records
    SCHEDULER_STATE {
        boolean singleton PK
        smallint format_version
        bigint version
        timestamptz last_transition_at
    }
```

## AI adoption and quality reporting

![Quality reporting architecture](../team-platform/assets/quality-reporting.png)

## H private release evidence

Draft offline tool and fixture. Runtime architecture and trusted release
authority follow their existing boundaries.

```mermaid
flowchart LR
    Scratch["Disposable local state"] <--> Fixture["Synthetic queue fixture"]
    Fixture --> Timing["Local timing and invariants"]
    Priv["Authorised check publishers"] --> Evidence["Operator-collected receipt"]
    Scope["Independent candidate and publisher inputs"] --> Guard["Offline consistency guard"]
    Evidence --> Guard
    Guard --> Review["Private operator review"]
    Timing --> Review
    Review --> Held["Activation and release gates held"]
```

## Private V1 development and release gate

Historical private-development tooling, separate from runtime authorization. Remote verification workflows were disabled under the original private directive. This diagram is not the current public contribution workflow; [public contribution guidance](../../CONTRIBUTING.md) requires protected PR review and effective checks.

```mermaid
flowchart LR
    Owner[Owner standing directive] --> Profile[Private V1 development profile]
    Profile --> Local[Local tests, security review and integrity inventory]
    Local --> Integrate[Verified private integration]
    Integrate --> Gate[V1 pre-release boundary]
    Gate --> Strict[Restore strict governance]
    Strict --> Independent[Independent enforcement verification]
    Independent --> Approval[Explicit operator public-release approval]
    Product[Product runtime governance] --> Required[Always mandatory; unaffected by profile]
```

## T05 approved draft publication

Implemented with synthetic HTTP, local Git and disposable PostgreSQL evidence.
Hosted publication and strict external-race prevention are not verified.

```mermaid
flowchart LR
    Engineer[Authenticated engineer] --> Review[Accepted candidate and exact Git pins]
    Review --> Seal[V1 manifest and report digest]
    Seal --> Approval[Explicit exact-digest approval]
    Approval --> Intent[Append-only durable intent]
    Intent --> Fence[Recheck scope, revisions and authority]
    Fence --> Git[Isolated Git metadata and read-only source objects]
    Git --> Claim[Unique durable create claim]
    Claim -->|Commit acknowledged| Fresh[Post-claim identity and authority fence]
    Fresh --> Branch[Create absent draft branch only]
    Branch --> Post[Recheck and create exact GitHub draft]
    Post --> Receipt[Validated append-only receipt]
    Claim -->|Commit acknowledgement uncertain| Uncertain[Exact identity reconciliation]
    Receipt -->|Commit acknowledgement uncertain| Uncertain
    Post -->|Recipient acknowledgement uncertain| Uncertain
    Uncertain --> Receipt
    Uncertain --> Hold[No matching PR: preserve claim and investigate]
```

## T06 optional client boundary (scoped local acceptance)

```mermaid
flowchart LR
    CLI["Standalone engineer CLI · ephemeral session"] --> API["Versioned shared management API"]
    PORTAL["Optional team portal · tab memory"] --> API
    DIRECT["Independent customer client"] --> API
    IDP["Pinned public issuer · PKCE"] --> CLI
    IDP --> PORTAL
    API --> AUTH["Current membership + owner/delegate + revision"]
    AUTH --> CORE["Existing workflow / ledger / questions"]
    AUTH --> DRAFT["Exact human approval → publication intent"]
    DRAFT --> PUBLISHER["Scoped publisher credential · server only"]
```

No client-side policy, provider credential or database connection is introduced.
The host can omit bundled assets. T06 has local API/CLI and synthetic browser verification; live
issuer CORS and target deployment remain unverified. [Decision](../adr/0032-optional-workspace-clients.md).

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

### V02 stock engineering runtime

```mermaid
flowchart LR
  Engineer[CLI / portal / API] --> Host[Management host]
  Host --> Auth[Current identity, backlog and revision]
  Auth --> Gate[Clarification and atomic admission]
  Gate --> PG[(Existing scheduling and accounting store)]
  PG --> Pump[Governed worker]
  Pump --> Context[Allowlisted Git blobs and scoped prior approvals]
  Context --> Strict[Subscription admission denied before acquisition]
  Context --> Rehearsal[In-process deterministic rehearsal]
  Rehearsal --> Stage[Separate author and reviewer dispatch receipts]
  Stage --> Verify[Server-defined data check]
  Verify --> Candidate[Private reviewed artifact and Git commit]
  Candidate --> Manifest[Exact review and explicit approval]
```

The configured local rehearsal has no hosted publisher. [Stage design](../adr/0035-governed-engineering-stages.md) · [Executable reference acceptance](../verification/v02-runtime-acceptance.md)

### V02.8 source Build and funding boundaries

```mermaid
flowchart LR
    Policy["Workspace grant • task, context, recipient, funding"] --> Admit["Admission and durable holds"]
    Proof["Independent deployment qualification"] --> Admit
    Git["Pinned regular Git blobs"] --> Author["Reserved author dispatch"]
    Admit --> Author
    Author --> Edits["Validated v2 source proposal"]
    Edits --> Verify["Trusted pure checks"]
    Verify --> Review["Separately reserved review"]
    Review -->|Bounded revision with findings| Author
    Review -->|Accept| Final["Leased recheck and immutable candidate"]
    Final --> Human["Exact human publication approval"]
    Author --> Ledger["Settlement or unresolved exposure"]
    Review --> Ledger
```

Provider authentication and funding belong to the selected registration. A qualified self-hosted or commercial recipient, a direct subscription adapter and a delegated agent have distinct enforcement and acceptance boundaries. The installed deterministic rehearsal supplies synthetic responses. [Acceptance](../verification/v02-8-runtime-acceptance.md)

## V03 engineering stages

```mermaid
flowchart TD
    API[Authorized API / CLI / portal] --> A[Task revision and granted role graph]
    A --> Q[Durable scheduler and atomic capacity reservation]
    Q --> AU[Author on pinned base]
    Q --> CO[Optional coauthor on same base]
    AU --> R[Reconcile disjoint authorized edits]
    CO --> R
    R --> V[Trusted static verification]
    V --> I[Scheduled independent review]
    I -->|At most one revision| RV[Scheduled revision and review]
    I --> F[Leased recheck and sealed candidate]
    RV --> F
    F --> H[Exact human publication approval]
    X[Scoped Git and reviewed context] --> Q
```

Each external effect has its own identity, policy, context, grant, hold and receipt. A rejected merge or unresolved effect prevents acceptance. [Graph and recovery evidence](../verification/v03-multi-agent-coordination.md)

## V04 telemetry and evidence flow

```mermaid
flowchart LR
    engineer[Engineer portal or CLI] -->|current resource authority| api[Management API]
    operator[Instance operator] -->|management read grant| ops[Operations view and metrics]
    api --> sched[Admission, leased scheduler and accounting]
    sched -->|same transaction| ledger[(Jobs, input receipts, reservations, settlements)]
    sched -->|same transaction| stream[(Workspace event stream)]
    catalog[Qualified provider catalog] -->|status evidence| ops
    worker[Engineering worker] -->|context, routing, dispatch, verification and review spans| sampler[Bounded instance telemetry]
    worker --> sched
    sampler --> ops
    stream -->|scoped read and replay| api
    ledger -->|financial and engineering projections| api
    stream -->|exact attributed dispatch| personal[Assigned-run provider evidence]
    ledger -->|immutable dispatch checkpoint| personal
    execution[(Persisted provider outcome)] -->|matching dispatch, task and provider| personal
    personal -->|bounded handoff after current assignment check| api
    ledger --> rules[Versioned cohort and rule evaluator]
    rules --> incidents[(Incidents, transitions and notification delivery)]
    incidents --> api
    stream -->|check scoped cursor for pending events| export[Read and offer retained batch]
    export --> otlp[Authorized OTLP receiver]
    otlp -->|successful acknowledgement advances cursor| stream
    sampler -->|workspace-filtered optional traces| otlp
    api --> t08[Separate T08 frozen and suppressed reporting]
```

## V04 deployment profiles

```mermaid
flowchart TB
    subgraph native[Native control plane]
        mac[Management and workers] --- localdb[(Existing PostgreSQL)]
        mac --- state[Private bounded history]
    end
    subgraph hosted[Hosted design subject to V09.2]
        cli[Remote engineer] --> ingress[Qualified authenticated ingress]
        ingress --> service[Management instances with private local state]
        service ---|verified TLS| shareddb[(Shared PostgreSQL)]
        service -->|configured workspace export| receiver[Restricted external backend]
    end
```

Authoritative decisions precede observability. Each deployment selects funding, providers and retention independently. The status of both live environments remains in the [acceptance register](../verification/v03-live-acceptance-register.md).

## V04.1 scheduler access

```mermaid
flowchart LR
  W[Worker] --> P[Indexed due and expiry probes]
  P --> E[Eligible work and current membership]
  E --> D[Core scheduling transition]
  D --> J[Job and lease]
  D --> A[Shared capacity and member allowance]
  D --> H[Durable evidence and operational events]
  W --> F[Bounded provider handoff lease]
  F --> S[Current policy, checkpoint, source, membership and hold]
  F --> T[Begin credential or transport operation]
  T --> U[Release lease before waiting for provider]
  R[Reporting and full integrity inspection] --> H
  R --> A
```

The PostgreSQL transaction commits job, accounting and event mutations together. A separate consistent snapshot supports monitoring and reporting. A delegated provider handoff uses a bounded transaction with the scheduler lock and database clock. Current authority is verified before starting the operation.

## Interrupted execution and publication

```mermaid
flowchart TD
  lease[Admitted lease and resource holds] --> intent[Durable dispatch and qualification binding]
  intent --> fence[Current authority under scheduler lease]
  fence --> provider[Begin provider effect and release lease]
  provider --> receipt[Coordinator completion or qualified late observation]
  intent --> unknown[Uncertain outcome and retained exposure]
  unknown -->|Qualified read-only lookup available| receipt
  receipt --> match[Match workspace, dispatch, lease and reservation]
  match --> settle[Settle known dimensions and retain unknowns]
  review[Verified exact Build and human approval] --> reads[Current policy and refs at repository reads]
  reads -->|Full proof| claim[Durable branch intent]
  claim -->|Full proof at branch handoff| branch[Exact remote branch independently confirmed]
  branch -->|Full proof| draftIntent[Single acknowledged draft intent]
  draftIntent -->|Full proof before POST| draft[Draft request]
  claim -->|Uncertain acknowledgement| lookup[Read-only exact publication lookup]
  draft -->|Uncertain result| lookup
  draft -->|Confirmed result| stored[Persist exact draft receipt]
  lookup -->|Exact draft confirmed| stored
  stored -->|Current disclosure authority| disclose[Canonical receipt]
  lookup -->|Unknown draft outcome| unresolved[Retain unresolved claim]
```

The scheduler records provider observations without giving the observer
execution or caller-disclosure authority. A previously claimed branch can
continue only under an approved remote namespace and a fresh durable draft
intent. [Recovery decision](../adr/0041-receipt-bound-reconciliation.md)

## Native acceptance and private integration

```mermaid
flowchart LR
    C[Clean candidate and mandatory inventory] --> R[Registered suite execution]
    R --> W[Private Git metadata witnesses]
    R --> D[Assertion logs and benchmark receipts]
    C --> E[Independent evaluator]
    W --> E
    D --> E
    E --> N[Native IPC, migration and governance gate]
    N --> G[Guarded private fast-forward and owned branch retirement]
```

For the installed runtime benchmark, both concurrent clients poll exact-run status. The workspace client API selects the requested job from its snapshot and checks its current source and membership before returning the projection. PostgreSQL still supplies the underlying snapshot.

## Planned governance boundary from V06

An ordinary approval authorizes a single action under the current policy. A separately authenticated owner exception changes the scoped policy for a bounded time. Sensitive action execution still requires a fresh decision and durable intent. Both paths retain their own audit evidence. [Qualification contracts](../audit/v1-qualification-contracts.md)

```mermaid
flowchart LR
    A["Agent, CLI or portal"] --> G["P · Trusted policy evaluation"]
    O["X · Reauthenticated owner"] --> E["P · Exact rule, scope and expiry"]
    E --> P["P · Versioned effective policy"]
    P --> G
    G -->|denial| J["P · Independent mandatory journal"]
    G -->|authorized intent| J
    J -->|durable authorization| X["P · Mediated external effect"]
    X -->|result or unresolved outcome| J
    J --> T["P · Scoped CLI and portal timeline"]
```

### Implemented scoped request rechecks

```mermaid
flowchart LR
    A["Authenticated API, CLI or portal request"] --> I["Current identity and resource scope"]
    I --> T["Cancellation, reporting or incident transaction"]
    T --> C["Current request identity at the effect boundary"]
    C -->|authorized| J["Committed transition and retained evidence"]
    C -->|withdrawn| R["Reject or roll back"]
    J --> D["Check identity separately before disclosure"]
```

The configured guardrail diagnostic rechecks its acknowledged grant
under the same lock as restoration. The stock eligibility registry is
empty. [Scope and open boundaries](../audit/v06-enforcement-map.md#overnight-effect-inventory)

### V06 verified development paths

```mermaid
flowchart LR
  API[API starts synthetic Build] --> W[Installed management worker]
  B[Chromium answers and approves] --> W
  CLI[CLI reads exact candidate] --> W
  W --> DB[(PostgreSQL workflow and decisions)]
  DB --> Dump[Private dump]
  Dump --> CMS[CMS encrypted archive]
  CMS --> Restored[(Isolated restored database)]
  Owner[Independent recovery authority] --> CMS
```

The three-client journey ran on Linux x64. The encrypted restore ran separately on Linux ARM64. A joined end-to-end acceptance run remains open. [Scoped evidence](../implementation/milestone-v06.md)

The Windows management path has separate native evidence on ARM64 and x64. SCM starts the Worker under a restricted identity, which reads its private NTFS grant, selects the pinned machine certificate and opens the loopback listener over the private queue. The qualified Windows profile disables the workspace and PostgreSQL paths shown above. [Windows ARM64 evidence](../verification/v06-windows-arm64.md) · [Windows x64 evidence](../verification/v06-windows-x64.md)

```mermaid
flowchart LR
  SCM[Restricted Windows SCM account] --> Worker[Management Worker]
  Worker --> Grants[Private NTFS management grants]
  Worker --> Cert[Pinned LocalMachine listener certificate]
  Worker --> Realm[Configured database realm]
  Realm --> Secret[Private NTFS runtime credential]
  Secret --> PostgreSQL[(Shared PostgreSQL connection boundary)]
```

The SCM grant and listener paths have native development evidence. The database credential branch has build evidence and awaits native installed qualification. [Database-backed SCM](../deployment/windows-native-qualification.md#database-backed-scm-follow-up)


### V06 diagnostic exception restoration

```mermaid
flowchart LR
    O[Reauthenticated owner] --> P[Exact preview and acknowledgement]
    P --> A[Durable activation]
    A --> U[Bound diagnostic decision]
    O --> R[Exact active grant revocation]
    A --> E[Database clock expiry]
    R --> J[Append-only restoration]
    E --> J
    J --> D[Deny grant reuse and prior previews]
    D --> P
```

The stock profile has no eligible production rule. The diagnostic has zero external exposure.


## V06 privileged diagnostic and candidate storage

```mermaid
flowchart LR
    OWNER["I · Separate reauthenticated owner request"] --> RULE["I · Exact diagnostic policy binding"]
    RULE --> SERIAL["I · PostgreSQL workspace transaction lock"]
    EXPIRY["I · Automatic expiry"] --> SERIAL
    SERIAL --> LIFE["I · Append-only lifecycle key"]
    LIFE -->|"Repeated denial"| ARCHIVE["I · Mandatory operational archive"]
    LIFE --> ACK["I · Commit acknowledgement before authority"]
    ARCHIVE --> ACK
    REVIEW["I · Content-addressed candidate and output"] --> POSIX["I · Private POSIX file store"]
    REVIEW --> NTFS["D · Private NTFS file handles and directory ancestry"]
    NTFS --> GATE["P · Native Git, containment and recovery qualification"]
```

## Native client transport and recovery admission

```mermaid
flowchart LR
    Worker["Worker, readiness probe and installed service"] --> Runtime[".NET startup configuration"]
    Cli["Standalone engineer CLI and legacy migrator"] --> Runtime
    Host["Portable host and database administration"] --> Runtime
    Runtime --> Mac["macOS client Network.framework"]
    Runtime --> Other["Linux and Windows native backends"]
    Mac --> Gateway["Qualified HTTPS · pending records stay available to TLS"]
    Mac --> SourceTls["Guarded work-source HTTPS · pinned TLS and fenced writes"]
    Gateway --> Validate["Complete HTTP framing or authenticated TLS close within request deadline"]
    SourceTls --> Validate
    Validate --> Peers["Configured HTTPS and PostgreSQL peer policies"]
    Mac --> Peers
    Other --> Peers
    Snapshot["Independent current withdrawal digest and document"] --> Identity["Recovered Worker verifies exact document before listener"]
    Identity --> Check["Identity authorization rechecks current withdrawals"]
    Access["Independent current membership and exact cutoff"] --> Scheduler["Scheduler checks and replays a complete workspace prefix"]
    Restore["Isolated restored database"] --> Scheduler
    Scheduler --> Ack["Committed membership revisions and exact decision evidence"]
    Ack --> Workspace["Current scoped membership and durable workflow"]
    Check --> Workspace
    Workspace --> Fence["Unknown effects remain fenced for reconciliation"]
```

[Transport decision](../adr/0044-macos-client-transport-initialization.md) · [Recovery procedure](../deployment/recovery.md#reconcile-authority-before-restored-access)

## Build activity and Windows recovery

```mermaid
flowchart LR
    A[Build admission and requester scope] --> V[Deterministic local verification]
    V --> S[Atomic terminal job and candidate settlement]
    S --> R[Core member activity projection]
    R --> C[API, CLI and browser chart]
    G[Windows private Git source and scratch] --> V
    S --> H[Separate reviewed acceptance and publication]
    P[Private archive and pinned key or certificate] --> W[POSIX or Windows CMS adapter]
    W --> Q[Verified isolated restore]
    W --> N[Private NTFS rotation intent and replacement]
    N --> K[Independent replacement-key confirmation]
    K --> Q
    Q --> M[Current withdrawals and cutoff-bound membership]
    M --> L[Fenced service access]
```

Git and CMS remain Worker or operator adapters. The candidate settlement is the common reporting input. General preventive Windows execution and native restore/restart acceptance remain separate. [Batch 2 evidence](../verification/v06-product-batch2.md)

## Owned execution and supervisor restart

```mermaid
flowchart TD
  Start[Supervisor starts Worker] --> Epoch[Bind the scheduler custody epoch]
  Epoch --> Reconcile[Reconcile configured engine and scheduler state]
  Reconcile -->|Unresolved ownership| Hold[Keep execution fenced]
  Reconcile -->|Acknowledged recovery| Ready[Open readiness and polling]
  Ready --> Lease[Current durable task and lease]
  Lease --> Intent[Private engine, run and attempt intent]
  Intent --> Create[Create a stopped labelled container]
  Create -->|Full ID and labels verified| Ack[Sync immutable ownership and start intent]
  Create -->|Acknowledgement lost| Reconcile
  Ack -->|Current authority| Run[Start by full engine ID]
  Run --> Observe[Persist terminal result or preserve uncertainty]
  Observe --> Cleanup[Validate exact ID and confirm absence]
  Stop[Supervisor stop or polling fault] --> Fence[Fence new admission, dispatch and publication]
  Fence --> Drain[Drain active effects for eight seconds]
  Drain --> Observe
  Drain --> Maintenance[Operator enters maintenance after active leases drain]
  Maintenance --> NewEpoch[Advance the scheduler epoch under the writer lock]
  NewEpoch --> Hold
```

Docker and the Windows-hosted guest each own their runtime boundary. An SSH helper exit leaves reconciliation to the guest. Known results can replay after ownership has been recovered. [Focused recovery evidence](../verification/v06-focused-recovery.md)

## Optional transport and custody boundaries

```mermaid
flowchart LR
  user["Management client"] -->|"Hybrid TLS policy"| envoy["Optional Envoy"]
  envoy -->|"Pinned mTLS and request evidence"| worker["Worker authentication and authority"]
  user -->|"Direct TLS if selected"| worker
  worker -->|"Exact scope and acknowledged intent"| journal["Mandatory governance journal"]
  worker -->|"Scoped HTTPS request"| curl["Optional libcurl and OpenSSL"]
  curl -->|"Verified peer and actual hybrid group"| peer["Qualified HTTPS recipient"]
  worker -->|"Exact supervised operation"| ssh["Pinned OpenSSH guest client"]
  ssh -->|"Host pin and singleton KEX"| guest["Isolated guest"]
  custody["Independent operator custody"] -->|"Approved epoch"| worker
  custody -->|"Writer fence and archive confirmations"| archive["POSIX archive set"]
```

Installed Envoy and Windows guest qualification remain separate from synthetic
checks. PostgreSQL keeps VerifyFull/SCRAM and refuses unavailable hybrid proof.
[Deployment options](../deployment/v06-approved-mechanisms.md)

## V06 continuation and credential activation boundaries

```mermaid
flowchart LR
    HTTP[Authenticated continuation] --> Admit[Exact requester, checkpoint and policy]
    Pump[Scheduled engineering pump] --> Admit
    Admit --> Journal[PostgreSQL scheduler lock and mandatory evidence]
    Journal --> Effect[Current lease and adapter authority]
    Effect --> Outcome[Correlated outcome]
    Outcome --> Disclosure[Separate current disclosure decision]
    Epoch[Operator epoch pin] --> Host[Worker composition]
    Host --> OIDC[Verified identity configuration bytes]
    OIDC --> Floor[Managed OIDC retained withdrawal floor]
    Fence --> Witness[Stock verifier compares exact OIDC profiles and signed witnesses]
    Witness --> Receipt
    Witness --> Floor
    Fence --> Principal[Same-profile target and control observation]
    Principal --> Receipt
    Principal --> Floor
    Host --> TLS[Verified listener certificate bytes]
    Host --> Root[VerifyFull CA bundle held by Npgsql]
    TLS --> Lease[Optional POSIX listener lifetime lease]
    Fence[Approved credential fence] --> Drain[Wait for listener lease and port]
    Lease --> Drain
    Drain --> Observe[Actual loopback TLS and former trust denial]
    Observe --> Receipt[Confirmed private observation]
    Receipt --> Epoch
```

## V07 installed clients and runtime

```mermaid
flowchart LR
  Source[Exact private source commit] --> Build[Per-platform packaging]
  Build --> CLI[Self-contained engineer CLI]
  Build --> Worker[Self-contained Worker and migration tools]
  Build --> Portal[Optional portal assets]
  Build --> Inventory[Checksums and resolved inventories]
  Service[Operator-configured supervisor] --> Worker
  Operator[Operator-owned credentials, configuration and state] --> Service
  CLI --> API[Management HTTPS API]
  Portal --> API
  Worker --> API
  API --> Journal[Existing authorized governance journal projection]
```

The Apple Silicon preparation helper owns its fresh local PostgreSQL cluster,
TLS and user LaunchAgent files. It uses the existing migration and readiness
boundary. The exact-grant governance path requires both fresh owner authority
and current membership, and emits a bounded redacted view from the existing
durable tables.

## V09 personal identity and privilege target

This diagram describes approved architecture pending installed verification. [ADR 0049](../adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md)

```mermaid
flowchart LR
  Account[Verified OS account] --> Local[Protected local session broker]
  Native[Personal CLI and portal] <-->|"Private proof and scoped session"| Local
  Local --> Principal[Durable canonical principal]
  Managed[Explicit shared or remote sign-in] --> Principal
  Principal --> Closed[Stopped named installation and closed selection]
  Closed --> Receiver[Authenticated catalogue and mounted personal receiver credential]
  Receiver --> Epoch[Personal first-enrollment journal and provider epoch]
  Principal --> Authority[Current project, source and exact effect authority]
  Epoch --> Authority
  Authority --> Pipeline[Shared scheduling, funding, execution and verification]
  Pipeline --> Delivery[Exact guarded delivery and audit]
  Approved[Exact independently approved OS operation] --> OS[Native OS authorization]
  OS --> Scoped[Separate narrowly scoped operation]
  Scoped --> Audit[Auditable result]
```

Loopback is the network boundary. The protected local proof supplies account authority. An unrestricted same-account process is inside the account boundary. The selected executor must prevent agent access to trusted session custody.

## V08 project metadata authority

```mermaid
flowchart LR
    Client[Engineer CLI or portal] --> Identity[Stock workspace identity]
    Identity --> Project[Opt-in project metadata API]
    Project --> Fence[PostgreSQL scheduler fence]
    Fence --> Membership[Current workspace and project visibility]
    Membership --> Write[Atomic project identity and audit for creation]
    Membership --> Read[Scoped page or creation receipt]
    Write --> Read
    Read --> Deliver[Revalidation under existing response-delivery fence]
    Deliver --> Client
```

The source and execution flow below has its own milestone gates.

## V08 source and execution target

This is the planned V1 composition. Live and installed acceptance have
separate gates. [V08 execution specification](../../milestones/milestone-v08-execution.md)

```mermaid
flowchart TD
    Client[Authenticated CLI or portal] --> Admission[Project, profile and exact run authority]
    Trigger[Configured signed GitHub label event] --> Issue[Current issue, actor and work-source sync]
    Issue --> Admission
    Admission --> Source{Deployment and source policy}
    Source -->|Local deployment| Snapshot[Authorized directory or Git snapshot]
    Source -->|Remote SCM| Remote[Independent repository acquisition]
    Snapshot --> Workspace[Sealed baseline and isolated task workspace]
    Remote --> Workspace
    Workspace --> Queue[Durable scheduling and financial controls]
    Queue --> Execution[Scoped operations and integration]
    Execution --> Verify[Independent protected checks on exact candidate]
    Execution -->|Remote author settles| Pending[Durable verification continuation]
    Pending -->|Existing pump on restart| Verify
    Verify --> Approval[Current authority and exact approval]
    Approval --> Export[Local reviewable delivery or guarded apply]
    Approval --> Draft[Remote draft publication and reconciliation]
```
