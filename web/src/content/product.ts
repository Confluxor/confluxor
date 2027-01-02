export const features = [
  {
    id: "providers",
    title: "Route across providers and models",
    summary:
      "Apply workspace policy before sending a request to a provider. Choose eligible models independently of credentials and funding.",
    points: [
      "Routing ranks eligible provider and model combinations using capabilities, workspace policy, execution limits and available funding.",
      "Choose tool-free inference, managed agents or delegated runtimes. Agent execution requires appropriate filesystem, network, tool and disclosure controls.",
      "A fallback needs its own eligible route, authority and funding. An uncertain provider effect enters reconciliation before redispatch.",
    ],
    claims: ["routing", "providers", "recovery"],
  },
  {
    id: "workflows",
    title: "Coordinate engineering work",
    summary: "Analyze, Assist and Build make the scope of automation explicit.",
    points: [
      "Analyze returns evidence, options and open decisions. Assist supports agreed steps with the engineer. Build can prepare an isolated, reviewable candidate.",
      "Dependency graphs coordinate author, reviewer, revision and verification stages. The workflow can pause when an authorised decision is missing and resume after authority is rechecked.",
    ],
    claims: ["workflow", "clarification"],
  },
  {
    id: "verification",
    title: "Verify independently",
    summary:
      "Bind deterministic checks and review to the candidate engineers actually see.",
    points: [
      "Protected checks and independent review capture separate evidence. A candidate binds the repository and base, exact revision, diff and verification report.",
      "An authorised engineer approves the exact publication manifest. Material changes require another review. Permitted publication can create a candidate branch and draft pull request.",
    ],
    claims: ["checks", "publication"],
  },
  {
    id: "governance",
    title: "Keep engineers in control",
    summary:
      "Workspace access, tools, disclosure and publication follow explicit policy.",
    points: [
      "Identity, membership, task ownership and operation permissions determine which inputs, effects and evidence are in scope.",
      "Security decisions have durable evidence. Privileged exceptions require explicit authority, bounded scope, expiry and an attributable history.",
    ],
    claims: ["identity", "security", "crypto"],
  },
  {
    id: "accounting",
    title: "Control cost and capacity",
    summary:
      "Reserve before dispatch, settle against evidence and keep unknown exposure visible.",
    points: [
      "Subscription entitlement, metered API use, prepaid funds and local capacity have distinct accounting semantics. Eligible work reserves applicable capacity or a preventive upper bound within workspace and member limits.",
      "Provider-attributed settlement uses evidence from the original attempt. Unknown exposure remains open for reconciliation. Personal and workspace reports follow current access rights.",
    ],
    claims: ["accounting", "recovery"],
  },
  {
    id: "quality",
    title: "See quality, cost and drift",
    summary:
      "Investigate execution, provider behavior, costs and reviewed outcomes together.",
    points: [
      "Operational views cover run transitions, provider results, scheduling and financial evidence. Review and outcome reporting add evidence about accepted work and team adoption.",
      "Comparisons use identified model revisions, matched inputs and explicit denominators. Drift rules track versioned baselines and surface incidents when comparable evidence meets the rule.",
    ],
    claims: ["observability", "drift", "outcomes"],
  },
  {
    id: "portability",
    title: "Deploy on your terms",
    summary:
      "Use the CLI headlessly or add the optional portal where a browser helps.",
    points: [
      "The same Core and management boundary serve individual and workspace use. Choose a local or hosted topology and compose platform-specific infrastructure at the edges.",
      "The .NET 10 runtime and PostgreSQL 17 reference store are independent of cloud identity, GPU acceleration and specific inference providers.",
    ],
    claims: ["architecture", "platform", "portal"],
  },
  {
    id: "recovery",
    title: "Reconcile uncertain effects",
    summary:
      "Resume durable work from recorded evidence and current authority.",
    points: [
      "Leases and checkpoints track admitted work. There are separate reconciliation paths for uncertain provider charges and draft publication.",
      "Recovery checks identifiers, receipts and current authority before retrying an operation.",
    ],
    claims: ["recovery"],
  },
] as const;

export const providers = [
  [
    "Subscription-backed execution",
    "Use an eligible subscription within its authorised entitlement. A paid fallback requires separate approval and limits.",
  ],
  [
    "Metered API and prepaid execution",
    "Use a separately configured API account or approved prepaid route. Set workspace and member limits and reserve the applicable budget before dispatch.",
  ],
  [
    "Local and self-hosted inference",
    "Use a compatible runtime within local capacity and deployment limits. Commercial-only and local-only configurations can operate without a subscription login.",
  ],
] as const;

export const dimensions = [
  ["Provider", "Which service or runtime supplies the selected model."],
  [
    "Authentication mechanism",
    "How the adapter proves its identity to that provider. Workspace sign-in is configured independently.",
  ],
  [
    "Funding mechanism",
    "Which authorised subscription entitlement, metered account, prepaid capacity or local resource is used.",
  ],
  [
    "Host location",
    "Where orchestration and inference run. They can occupy different machines and trust domains.",
  ],
  [
    "Execution mechanism",
    "Whether the request is tool-free inference, a managed agent or a delegated runtime.",
  ],
  [
    "Operating system",
    "Which platform supplies service lifecycle, credential storage and containment capabilities.",
  ],
  [
    "Hardware",
    "Which CPU architecture and optional inference accelerators the selected deployment uses.",
  ],
  [
    "Deployment topology",
    "How clients, workers, persistence and optional exports are arranged for one person or a team.",
  ],
] as const;

export const boundaries = [
  [
    "Core runtime",
    "Owns workflow contracts, routing policy, governance decisions and accounting semantics.",
  ],
  [
    "Management APIs and identity",
    "Validate caller identity and current workspace authority before accepting work or returning evidence.",
  ],
  [
    "Scheduling and execution",
    "Admit eligible work, reserve resources, track dependency stages and dispatch through scoped adapters.",
  ],
  [
    "Provider adapters",
    "Own provider-specific authentication, request translation, capability checks and usage interpretation.",
  ],
  [
    "PostgreSQL persistence",
    "Reference durable store for authorised intent, leases, accounting, outcomes and recovery evidence.",
  ],
  [
    "CLI and optional portal",
    "Use the management boundary for identity and authority. Headless deployments can omit frontend assets.",
  ],
  [
    "Optional exports",
    "Scoped compatible receivers can consume selected operational signals when configured.",
  ],
] as const;

export const deployments = [
  {
    id: "local",
    title: "Individual · local and headless",
    text: "An individual can use the CLI and configuration with a local control plane, a dedicated PostgreSQL store for durable workflows and any eligible inference route.",
    items: ["CLI + config", "Local Core", "PostgreSQL", "Eligible provider"],
  },
  {
    id: "optional-portal",
    title: "Individual · with the portal",
    text: "Add the optional portal for administration and engineering work. Admin and User mode share the same server authority and identity boundary.",
    items: [
      "Admin / User",
      "Management API",
      "Core + store",
      "Identity provider",
    ],
  },
  {
    id: "team",
    title: "Team · self-hosted or hosted",
    text: "A team can share a management endpoint and workspace controls across clients. A hosted topology adds network, identity, persistence and recovery obligations.",
    items: [
      "Team clients",
      "Management API",
      "Core + workers",
      "Store + adapters",
    ],
  },
] as const;

export const workflow = [
  [
    "Seal the inputs",
    "Bind the task revision, source snapshot, execution policy and funding. Reserve capacity before work starts.",
  ],
  [
    "Create a candidate",
    "An author works in isolation. Record the exact candidate and any required pre-review checks.",
  ],
  [
    "Review independently",
    "A reviewer examines that candidate. A permitted revision returns to the author for another round.",
  ],
  [
    "Verify the result",
    "Run final checks in containment. Stop on failure unless the policy allows a further revision.",
  ],
  [
    "Approve the exact change",
    "Inspect the commit, diff, findings and verification report. Approval applies only to that manifest.",
  ],
  [
    "Open a draft PR",
    "Publish only with separate authority. GitHub review and merge still follow repository rules.",
  ],
] as const;

export const releaseScope = [
  [
    "Routing and capacity",
    "Select models across eligible local and cloud providers. Govern subscription, metered API, prepaid and local routes separately.",
  ],
  [
    "Engineering control",
    "Use Analyze, Assist and Build with workspace permissions, protected independent verification and explicit human approval.",
  ],
  [
    "Operations and deployment",
    "Track cost, quality and drift. Recover from interrupted work and deploy for one engineer or an organisation through the CLI, API or optional portal.",
  ],
] as const;

export const distributedExecution = [
  [
    "Device authority and availability",
    "Register and authenticate multiple devices per user, record scoped capabilities and availability, revoke access, and reconnect safely. Device trust does not grant access to a repository, project or task.",
  ],
  [
    "Profiles, sessions and source",
    "Bind authorised code profiles to active sessions and track task, run and attempt state across projects. Record source provenance and immutable snapshots or checkpoints so work remains consistent when files change outside Confluxor.",
  ],
  [
    "Scoped requests and receipts",
    "Authenticate requests and responses in both directions. A client can supply approved files, diffs or context, or delegate execution to a local isolated worker. It applies local policy and obtains consent where required. Outstanding requests have deadlines, safe retry and recovery, idempotency and cancellation.",
  ],
  [
    "Execution and delivery",
    "Coordinate isolated local and remote workers and source-control adapters. Integrate candidates, run protected independent checks and gate local delivery or remote branch and pull-request delivery on the relevant approval.",
  ],
  [
    "Containment and recovery",
    "Enforce authorisation on both sides, isolate user-delegated credentials, contain untrusted prompts, tools and source content, and retain scoped audit and recovery evidence. Clients expose bounded capabilities, with no unrestricted remote shell.",
  ],
] as const;

export const futureDirections = [
  [
    "V3 · AI change governance",
    "When a pull request is ready for review, a planned AI-assisted gate will assess its scope, the affected services and the available test evidence against company policy. A routine change could follow standard review, while a change to access controls could require security review and additional checks. The decision and its rationale will travel with the candidate through approval and deployment.",
  ],
  [
    "V4 · AI augmentation and continuous improvement",
    "After deployment, Confluxor will use review findings and operational outcomes to identify gaps. A recurring incident, for example, could prompt a proposal for a regression test, a monitor with an alert, or a runbook update. Each proposal will return through the V3 change gate for verification and approval before adoption.",
  ],
] as const;
