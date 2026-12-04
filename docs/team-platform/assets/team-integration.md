# Builvero release pilot - Step 2

One Orchestrix backend, optional clients. This is the target architecture, not a statement of current implementation or release readiness.

```mermaid
flowchart TB
    Portal["Bundled portal (optional)<br/>Admin and engineer dashboards"]
    Custom["Customer portal<br/>or management system"]
    CLI["Standalone engineer CLI (optional)<br/>Tasks, runs, review and draft PRs"]
    Direct["Direct API clients<br/>Scripts and automation"]

    subgraph Engine["Orchestrix · standalone service on EC2 for the pilot"]
        API["Shared management API<br/>One API access token per signed-in client"]
        Auth["Shared authentication and identity<br/>Validate token · resolve canonical user<br/>Workspace roles and crypto policy"]
        API -->|Validate and resolve| Auth
        Tasks["Work items and integrations<br/>Backlog, identity mapping and source adapters"]
        Ops["Workflow and execution<br/>Analyze, Build, Assist<br/>Policy, routing, queue and isolated execution"]
        Budget["Accounting and reporting<br/>Shared ledger, per-member quota, usage and audit"]
        Models["Existing inference boundary<br/>Shared model configuration and provider adapters"]
        Publish["Repository publishing<br/>Engineer approval for the exact draft"]
        API --> Tasks
        API --> Ops
        Ops --> Gate["Clarification checkpoint<br/>Pause, ask owner and validate answer"]
        Gate -->|Question and answer through API| API
        API --> Budget
        Ops -->|Reserve and settle| Budget
        Ops --> Models
        Ops --> Publish
    end

    IdP["Identity providers<br/>Cognito default · Auth0<br/>Custom or in-house via the same interface"]
    Auth -.->|Trusted issuer or provider adapter| IdP
    Jira["Jira and GitHub Issues"]
    Bedrock["Amazon Bedrock<br/>OpenAI model"]
    GitHub["GitHub<br/>Branch and draft PR"]

    Portal --> API
    CLI --> API
    Custom --> API
    Direct --> API
    Tasks -->|Read tasks and assignees| Jira
    Models -->|Inference and metered usage| Bedrock
    Publish -->|Publish approved draft| GitHub
```

The portal owns presentation and user interaction. It uses the same API as customer clients. It does not create a second policy engine, ledger, task store, worker, integration backend, or model config. Where a shared capability already exists, reuse it. Where it is missing, add it to Orchestrix or to an optional Orchestrix integration. The pilot's one-off $50 grants and manual top-ups use the existing accounting boundary, extended for membership only where necessary. The diagram does not imply that all target API routes, connectors or paid execution are already enabled.


## Engineer CLI

The CLI is a separately installable client. It runs without the bundled
portal, authenticates the engineer against Orchestrix, and inherits their
workspace permissions. It stores local client preferences such as the
Orchestrix endpoint and workspace selection. Workflow rules, task state,
quotas, model configuration and provider access stay in Orchestrix.

Engineer parity covers listing and inspecting assigned work, running Analyze,
Build and Assist, checking run status and history, viewing credit and usage,
reviewing the exact draft and verification evidence, and explicitly approving
draft PR publication. For graph-only portal views, the CLI exposes the
underlying authorised metrics as tables or JSON. Admin dashboard parity is
outside the engineer CLI scope.


## Shared authentication and identity

Orchestrix owns the authentication boundary. Cognito is the default and Auth0
ships as a supported alternative. Start with a common standards-based adapter
contract for issuer and endpoint discovery, token validation and verified
identity claims. Both built-in integrations use that contract. Other providers
and in-house identity systems can implement it; providers using a different
credential format can exchange at the trusted boundary for an Orchestrix API
access token. Never accept arbitrary credentials through the public API.

The portal, CLI and third-party clients sign in through a configured provider
and use one short-lived, scoped access token per signed-in client session for
the Orchestrix API. No second portal identity or separate portal bearer token
is required. Browser and CLI sign-ins may use separate sessions and tokens for
the same user. Validate signature, trusted issuer, expiry, token type and the
required audience, client binding and scopes as applicable to the provider.
ID tokens are for sign-in, not API authorisation.

Orchestrix maps each verified issuer and subject pair to one stable internal
Principal ID. Link multiple providers for a single user only through a verified
process. Never link by email alone. Orchestrix authorises workspace operations,
including credits and draft publication, from its membership and policy
records. Background runs keep the canonical Principal ID and audit references;
workers and vendor integrations use scoped service credentials without
receiving the user's bearer token.

## Post-quantum security

Make cryptographic policy configurable independently of the identity provider.
Track TLS key establishment and token signatures separately. Use standardised
post-quantum or hybrid mechanisms where the actual stack supports them;
verify the negotiated and signing algorithms for each supported identity
path. NIST FIPS 203 (ML-KEM) covers key establishment and FIPS 204 (ML-DSA)
covers signatures. If a deployment requires post-quantum protection and its
identity provider or transport path cannot prove it, reject that configuration
rather than silently falling back. Built-in provider support is not evidence
of post-quantum protection. Cognito and Auth0 compatibility must be verified
before either is marked compliant with a strict policy.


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
