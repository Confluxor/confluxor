# Orchestrix engineering orchestration platform

Final intended state, not a release-readiness statement.

```mermaid
flowchart TB
    Portal["Optional web portal<br/>Admin and engineer dashboards"]
    CLI["Standalone engineer CLI<br/>Tasks, runs, review and draft PRs"]
    Other["Customer portal or direct API<br/>Custom clients, scripts and automation"]

    subgraph Server["Standalone Orchestrix"]
        API["Shared management API<br/>Canonical user identity and workspace permissions"]
        Core["Provider-independent orchestration<br/>Analyze, Build, Assist · Context and backlog"]
        Policy["Policy and accounting<br/>Member credits, reservations and settlement"]
        State["Persistence, audit and observability<br/>Run state, usage, quality and operations"]
        API --> Core
        Core --> Policy
        Core --> State
        Core --> Gate["Clarification checkpoint<br/>Persist pause, question and owner answer"]
    end

    Auth["Identity adapters<br/>Cognito default · Auth0 built in · Custom or in-house"]
    Providers["Inference and agent adapters<br/>Codex reference · Bedrock · Ergo · Local inference"]
    Repos["Work sources and publishing<br/>Jira and GitHub Issues · Approved GitHub draft PRs"]
    Runtime["Platform services<br/>Isolated execution, files and credentials"]
    DB["PostgreSQL<br/>Tasks, runs, credits and audit"]

    Portal --> API
    CLI --> API
    Other --> API
    API -->|Validate API token and resolve user| Auth
    Core --> Providers
    Core --> Repos
    Core --> Runtime
    State --> DB
    Gate -->|Notify and receive answer through API| API
```

- Portal, CLI and custom clients share one server configuration and authorization model. Each client session uses a scoped Orchestrix API token. The same user resolves to the same canonical identity across clients. Workers use scoped service credentials.
- Post-quantum policy treats transport key establishment and token signatures separately. Strict configurations reject unsupported paths rather than falling back.
- Deployment targets: native macOS, Linux and Windows; containers; cloud or on-premises. Mac mini + Codex remains the reference profile.
- Builvero pilot: standalone Orchestrix on EC2, targeting OpenAI models through Bedrock. Each engineer starts with a one-off $50 allowance, with admin top-ups and no automatic renewal. Publishing a draft PR requires the engineer's approval for the exact draft.


## Mandatory execution rule: no guessing

Orchestrix owns this rule for Analyze, Build and Assist, regardless of client.
Use authorised sources to resolve gaps first. Before starting any dependent step,
and whenever new information appears, check that the requirements, acceptance
criteria, scope, constraints and evidence needed for that specific step are
available, unambiguous and consistent. A model's confidence is not evidence.
Do not invent missing facts, pick an unstated interpretation, silently broaden
scope, or execute on an unanswered question. Automation is permission to carry
out agreed work; it is not permission to decide unspecified work.

When a required fact or decision remains unclear, durably transition the run
to `AwaitingClarification`. Stop dependent edits, commands and publishing.
Record the checkpoint, what is missing or contradictory, the sources checked
and why it blocks progress. Ask a focused question through the shared API.
The portal, CLI and custom clients expose the same questions and answers.

Only the task's verified owner or an explicitly authorised delegate can
answer. The requester may differ from the owner. If no eligible owner is
mapped, remain paused until an authorised operator assigns one. Timeouts,
restarts and retries do not imply consent or create a default answer.
An owner can supply a fact, choose an interpretation or explicitly narrow
scope. Record who answered, when, and which task and run revision it applies
to. Recheck context and authorisation before resuming. If the answer is
incomplete, it stays paused. Clarification never substitutes for the
separate exact-draft approval required to publish a PR.

Example: Jira says a CSV export is wrong but does not say whether it should
include archived records. If no authorised source resolves it, Build asks
the task owner to specify the expected behaviour and does not implement either
interpretation. It resumes from the checkpoint once the answer is validated.

This is a new requirement for the intended end state, not a claim about
the behaviour already implemented by previous milestones.
