export const articles = {
  "getting-started": [
    {
      title: "Choose your deployment",
      paragraphs: [
        "For individual use, start with CLI and configuration. For browser access, the intended V1 portal adds Admin and User modes. Team deployments use the same runtime with workspace membership, role grants and shared management APIs.",
      ],
      links: [
        ["Compare deployment topologies", "architecture/#deployments"],
        ["Explore the optional portal", "portal/"],
      ],
      claims: ["architecture", "portal"],
    },
    {
      title: "Prepare a provider route",
      paragraphs: [
        "Identify the model, provider recipient, provider credential, execution mechanism and available funding. Qualify the exact combination under your deployment policy before permitting dispatch.",
      ],
      links: [
        ["Configure providers and identity", "configuration/"],
        ["Review provider scope", "features/#providers"],
      ],
      claims: ["routing", "providers", "accounting"],
    },
    {
      title: "Start with the documented checkout workflow",
      paragraphs: [
        "If you already have a checkout, validate your configuration and run the reference heartbeat worker offline. For an authorised workspace workflow, configure the management host and durable store, then use an approved client registration.",
      ],
      links: [
        ["Installation and availability", "installation/"],
        ["Engineer CLI", "cli/"],
      ],
      claims: ["source", "cli", "distribution"],
    },
  ],
  configuration: [
    {
      title: "Compose the runtime",
      paragraphs: [
        "Select a typed configuration profile and enable the provider registrations you intend to use. Reference portable profiles start with inference disabled. Configure PostgreSQL separately for durable workspace workflows, with purpose-scoped roles and verified TLS for remote connections.",
      ],
      links: [
        ["Core and persistence", "architecture/"],
        ["Run the configuration probe", "installation/#channels"],
      ],
      claims: ["architecture", "source", "security"],
    },
    {
      title: "Configure provider and model",
      paragraphs: [
        "Choose the adapter, exact recipient and model identity. Record allowed capabilities and request limits, independently qualify the route, and enable only the applicable disclosure and execution permissions.",
        "Supply provider credentials through the selected trusted host credential mechanism. Store secrets outside client configuration and source control. Model selection, provider sign-in and funding each have separate requirements.",
      ],
      links: [["Provider paths", "features/#providers"]],
      claims: ["providers", "routing", "security"],
    },
    {
      title: "Configure funding",
      paragraphs: [
        "Specify whether the route consumes local resources, subscription capacity, prepaid funds or metered spend. For paid work, use trusted pricing and usage evidence, preventive limits and appropriate requester/workspace allowances. Authorise any paid fallback separately.",
      ],
      links: [["Financial controls", "features/#accounting"]],
      claims: ["accounting"],
    },
    {
      title: "Configure workspace sign-in",
      paragraphs: [
        "Deployments configure their organisation-facing identity integration separately from model access. The intended reference identity provider is Amazon Cognito. Auth0, organisation-managed and in-house identity systems are candidates when their contracts meet deployment requirements.",
      ],
      links: [
        ["Admin and User modes", "portal/"],
        ["CLI registration", "cli/"],
      ],
      claims: ["identity", "portal", "cli"],
    },
  ],
  security: [
    {
      title: "One authority boundary",
      paragraphs: [
        "The server validates current workspace membership and resource permission for reads, dispatch, clarification, review and recovery. Connected work sources and generated output cannot confer authority.",
        "Configure identity and provider credentials independently. Use purpose-scoped secret storage and verified containment and transport controls. When a required control is unavailable, deny the operation.",
      ],
      claims: ["identity", "security"],
    },
    {
      title: "Independent verification and exact publication",
      paragraphs: [
        "Build prepares an isolated candidate. Protected checks and independent review establish evidence for the inspected revision. The publication manifest binds the repository and base, candidate revision, diff and report.",
        "A human with publication authority approves that exact manifest. The publisher rechecks eligibility and may create the authorised branch and draft pull request. Merge, deployment and public release have separate authority.",
      ],
      links: [
        ["Governance and verification diagram", "architecture/#governance"],
      ],
      claims: ["workflow", "checks", "publication"],
    },
    {
      title: "Durable records and cryptographic policy",
      paragraphs: [
        "Retain security decisions and runtime exceptions as attributable records. Exceptions are explicit, scoped and time-bounded. The cryptographic design uses configurable, versioned profiles and rejects unsupported required controls.",
        "Cryptographic agility leaves room for key rotation and standards-based migration. Exact deployment assurance and any post-quantum claims require their own verification.",
      ],
      claims: ["security", "crypto"],
    },
    {
      title: "Recovery and assurance",
      paragraphs: [
        "After an uncertain external effect, reconcile the original provider settlement or publication intent against attributable evidence. Recover only under current authority. Deployment-level controls, recovery, performance and independent cybersecurity assurance are tracked as release work.",
      ],
      links: [
        ["Release gates", "roadmap/"],
        ["Investigating run evidence", "observability/"],
      ],
      claims: ["recovery", "distribution"],
    },
  ],
  observability: [
    {
      title: "Follow the run",
      paragraphs: [
        "Trace queueing, stage dependencies, provider responses and incidents through scoped management views. The scheduler stores durable transition evidence, including authorised intent and recorded outcomes.",
      ],
      claims: ["observability", "workflow"],
    },
    {
      title: "See who consumed what",
      paragraphs: [
        "Separate subscription capacity, paid or prepaid usage, and local resource consumption. Inspect settled charges and unresolved exposure with authorisation for personal or workspace reports.",
        "Recovery uses the original receipt or attributable evidence to resolve interrupted settlement. An absent measurement remains unknown.",
      ],
      links: [["CLI investigation commands", "cli/#investigation"]],
      claims: ["accounting", "recovery"],
    },
    {
      title: "Measure quality and drift",
      paragraphs: [
        "Report check outcomes, independent review and publication evidence separately. Reviewed outcomes can add human acceptance, rework, confirmed regressions and adoption signals.",
        "Compare qualified model revisions only across compatible inputs and limits. Show sample counts, missing evidence and known costs alongside outcome rates. A drift policy evaluates a defined baseline and threshold for its cohort. Rule breaches support investigation and incident handling.",
      ],
      claims: ["observability", "drift", "outcomes"],
    },
    {
      title: "Keep exports optional",
      paragraphs: [
        "Deployment operators can configure scoped OTLP or Prometheus-compatible outputs for selected signals. Operational projections have scoped evidence. Full installation, load, native recovery and live acceptance remain separate qualification gates.",
      ],
      links: [["Observability data flow", "architecture/#signals"]],
      claims: ["observability", "recovery"],
    },
  ],
  contributing: [
    {
      title: "Licence and attribution",
      paragraphs: [
        "Orchestrix uses the Apache License, Version 2.0. The project contribution policy asks contributors to submit material they have authority to contribute and preserve applicable notices and third-party attribution.",
      ],
      claims: ["license"],
    },
    {
      title: "Engineering contributions",
      paragraphs: [
        "Keep provider and platform specifics behind adapters. Use synthetic fixtures for offline changes, retain meaningful behavioural coverage and document implementation and verification scope.",
        "Review candidate changes for private data. Report suspected vulnerabilities through the repository’s approved private security process.",
      ],
      claims: ["license", "architecture"],
    },
  ],
} as const;
