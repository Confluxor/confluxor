export const evidence = {
  implemented: "Implemented · scoped evidence",
  verification: "Implemented · qualification pending",
  target: "Intended for V1",
  future: "Future direction",
} as const;

export const features = [
  {
    id: "providers",
    title: "Choose your execution route",
    summary:
      "Provider adapters keep model choice, credentials and funding separate from orchestration.",
    points: [
      "The Core evaluates registered capabilities before ranking eligible destinations. A route is bound to the qualified recipient, model, execution limits and applicable funding.",
      "The design accommodates tool-free native inference, managed agents and delegated runtimes. Agent execution requires appropriate filesystem, network, tool and disclosure controls.",
      "A fallback needs its own eligible route, authority and funding. An uncertain provider effect enters reconciliation before redispatch.",
    ],
    status: "verification",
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
    status: "implemented",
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
    status: "implemented",
    claims: ["checks", "publication"],
  },
  {
    id: "governance",
    title: "Enforce authority at the boundary",
    summary:
      "Workspace access, tools, disclosure and publication follow explicit policy.",
    points: [
      "Identity, membership, task ownership and operation permissions determine which inputs, effects and evidence are in scope.",
      "Security decisions have durable evidence. Privileged exceptions require explicit authority, bounded scope, expiry and an attributable history.",
    ],
    status: "verification",
    claims: ["identity", "security", "crypto"],
  },
  {
    id: "accounting",
    title: "Account for consumption",
    summary:
      "Reserve before dispatch, settle against evidence and keep unknown exposure visible.",
    points: [
      "Subscription entitlement, metered API use, prepaid funds and local capacity have distinct accounting semantics. Eligible work reserves applicable capacity or a preventive upper bound within workspace and member limits.",
      "Provider-attributed settlement uses evidence from the original attempt. Unknown exposure remains open for reconciliation. Personal and workspace reports follow current access rights.",
    ],
    status: "implemented",
    claims: ["accounting", "recovery"],
  },
  {
    id: "quality",
    title: "Measure engineering outcomes",
    summary:
      "Investigate execution, provider behavior, costs and reviewed outcomes together.",
    points: [
      "Operational views cover run transitions, provider results, scheduling and financial evidence. Review and outcome reporting add evidence about accepted work and team adoption.",
      "Comparisons use qualified model identities, matched inputs and explicit denominators. Drift rules track versioned baselines and surface incidents when comparable evidence meets the rule.",
    ],
    status: "verification",
    claims: ["observability", "drift", "outcomes"],
  },
  {
    id: "portability",
    title: "Deploy on your terms",
    summary:
      "Use the CLI headlessly or add the optional portal where a browser helps.",
    points: [
      "The same Core and management boundary serve individual and workspace use. Choose a local or hosted topology and compose platform-specific infrastructure at the edges.",
      "The .NET Core runtime and PostgreSQL persistence design are independent of cloud identity, GPU acceleration and specific inference providers.",
    ],
    status: "verification",
    claims: ["architecture", "platform", "portal"],
  },
  {
    id: "recovery",
    title: "Reconcile uncertain effects",
    summary:
      "Resume durable work from recorded evidence and current authority.",
    points: [
      "Leases and checkpoints track admitted work. There are separate reconciliation paths for uncertain provider charges and draft publication.",
      "Recovery evaluates exact identifiers and receipts before another effect is authorised. Native recovery and complete candidate qualification remain open.",
    ],
    status: "verification",
    claims: ["recovery"],
  },
] as const;

export const providers = [
  [
    "Codex delegated runtime",
    "CLI adapter and discovery exist. Strict coordinated acquisition remains gated on preventive controls.",
    "verification",
  ],
  [
    "Direct ChatGPT subscription",
    "A distinct adapter and credential flow exist. Stock dispatch remains disabled pending independent upstream limits and live qualification.",
    "verification",
  ],
  [
    "OpenAI commercial and Amazon Bedrock",
    "Native protocols exist. Metered or prepaid dispatch depends on eligible upstream funding controls and exact deployment evidence.",
    "verification",
  ],
  [
    "Compatible Chat Completions",
    "Explicit loopback and qualified native HTTPS paths are documented. Each local or self-hosted runtime and model needs its own evidence.",
    "verification",
  ],
  [
    "Qualified inference gateway",
    "Transport and synthetic admission and settlement evidence cover local, metered and prepaid contracts. External deployment qualification remains open.",
    "verification",
  ],
  [
    "Additional direct integrations",
    "Dedicated Anthropic, Gemini, Azure AI, Vertex AI and runtime-specific local integrations are future options.",
    "future",
  ],
] as const;

export const platforms = [
  [
    "macOS",
    "ARM64 and x64",
    "Portable host checks on both. Source bootstrap is ARM64 only. Full qualification is environment-specific.",
  ],
  [
    "Linux",
    "ARM64 and x64",
    "Scoped native portable checks and separate container evidence. Historical x64 container evidence includes emulation.",
  ],
  [
    "Windows",
    "ARM64 and x64",
    "Scoped native management and portable checks. Full service, containment and recovery acceptance remain separate.",
  ],
  [
    "Containers and hosted",
    "Selected Linux hosts",
    "Reference Docker configurations have scoped checks. Production and Kubernetes qualification are separate.",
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
    "Intake",
    "Take an authorised work item and establish the relevant inputs and candidate mode.",
  ],
  [
    "Scope",
    "Resolve workspace authority, repository boundaries, allowed tools and disclosure.",
  ],
  [
    "Route and reserve",
    "Choose an eligible execution route and reserve applicable resources.",
  ],
  [
    "Execute",
    "Run authorised stages and respect their dependencies, limits and checkpoints.",
  ],
  [
    "Verify and review",
    "Capture independent checks and review evidence tied to the candidate.",
  ],
  [
    "Clarify or approve",
    "Pause when a required fact is missing. Request exact approval for publication when applicable.",
  ],
  [
    "Apply and record",
    "Apply authorised effects, record operational and financial evidence, and reconcile uncertainty.",
  ],
] as const;

export const milestones = [
  [
    "V06",
    "Core implementation",
    "Development covers durable recovery, scoped governance receipts and selectable transport profiles. Effect-time enforcement, credential cutover and native qualification remain open.",
  ],
  [
    "V06.1",
    "Optional portal",
    "The unified Admin/User frontend is implemented. Native and integrated acceptance, identity qualification and additional management contracts remain open.",
  ],
  [
    "V07",
    "Packaging and distribution",
    "Release artifacts, onboarding and standalone CLI distribution.",
  ],
  [
    "V08",
    "Deployment verification",
    "Integrated local verification, authorised native and hosted exercises, followed by remediation and retest.",
  ],
  [
    "V09",
    "Documentation and inventory",
    "Documentation reconciliation and software and cryptographic bill of materials review.",
  ],
  [
    "V10",
    "Release candidate",
    "Freeze the exact candidate and independently verify deterministic release governance.",
  ],
  [
    "V11",
    "Cybersecurity assurance",
    "Independent review of the complete candidate before explicit owner authorisation for public V1.",
  ],
] as const;
