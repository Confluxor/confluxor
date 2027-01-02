export const articles = {
  "getting-started": [
    {
      title: "Start with a local check",
      paragraphs: [
        "Validate your checkout without a database, account or model call. If you have an approved Mac installation, you can also rehearse a Build with sample files. For browser access, the optional portal adds Admin and User modes. Team deployments use the same runtime with workspace membership, role grants and shared management APIs.",
      ],
      links: [
        ["Configure Confluxor locally", "installation/#local"],
        ["Cloud configuration · Coming soon", "installation/#cloud"],
        ["Compare deployment topologies", "architecture/#deployments"],
        ["Explore the optional portal", "portal/"],
      ],
      claims: ["architecture", "portal"],
    },
    {
      title: "Prepare a provider route",
      paragraphs: [
        "Identify the model, provider recipient, provider credential, execution mechanism and available funding. Enable combinations that meet your deployment’s capabilities, controls and funding policy.",
      ],
      links: [
        ["Configure providers and identity", "configuration/"],
        ["Review provider scope", "features/#providers"],
      ],
      claims: ["routing", "providers", "accounting"],
    },
    {
      title: "Check installation availability",
      paragraphs: [
        "See the installation page for available channels and supported options.",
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
        ["Step-by-step local configuration", "installation/#local"],
        ["Cloud configuration · Coming soon", "installation/#cloud"],
        ["Core and persistence", "architecture/"],
        ["Installation channel status", "installation/#channels"],
      ],
      claims: ["architecture", "source", "security"],
    },
    {
      title: "Configure provider and model",
      paragraphs: [
        "Choose the adapter, exact recipient and model identity. Record allowed capabilities and request limits, validate the route against your deployment policy, and enable only the applicable disclosure and execution permissions.",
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
        "Deployments configure their organisation-facing identity integration separately from model access. Amazon Cognito is the reference identity provider. Alternative identity systems must meet the same deployment contract.",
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
      title: "Recover from uncertain outcomes",
      paragraphs: [
        "After an uncertain external effect, reconcile the original provider settlement or publication intent against attributable evidence. Recover only under current authority.",
      ],
      links: [
        ["Product roadmap", "roadmap/"],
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
      links: [["CLI investigation workflow", "cli/#investigation"]],
      claims: ["accounting", "recovery"],
    },
    {
      title: "Measure quality and drift",
      paragraphs: [
        "Report check outcomes, independent review and publication evidence separately. Reviewed outcomes can add human acceptance, rework, confirmed regressions and adoption signals.",
        "Compare identified model revisions only across compatible inputs and limits. Show sample counts, missing evidence and known costs alongside outcome rates. A drift policy evaluates a defined baseline and threshold for its cohort. Rule breaches support investigation and incident handling.",
      ],
      claims: ["observability", "drift", "outcomes"],
    },
    {
      title: "Keep exports optional",
      paragraphs: [
        "Deployment operators can configure scoped OTLP or Prometheus-compatible outputs for selected signals.",
      ],
      links: [["Observability data flow", "architecture/#signals"]],
      claims: ["observability", "recovery"],
    },
  ],
  contributing: [
    {
      title: "Licence and attribution",
      paragraphs: [
        "Confluxor uses the source-available Confluxor Public License 1.1, with incorporated Apache 2.0 base terms, eligibility and competing-use conditions. Contributors must have authority to submit their work, sign the applicable contributor agreement, disclose AI use and preserve third-party notices. Earlier valid grants remain in force.",
      ],
      claims: ["license"],
    },
    {
      title: "Engineering contributions",
      paragraphs: [
        "Keep provider and platform specifics behind adapters. Document changes to behaviour and include regression coverage where it is needed.",
        "Use an issue branch and open a pull request against the agreed target. Declare AI use and third-party material. Follow CONTRIBUTING.md for agreement and review requirements. Use SECURITY.md to report vulnerabilities privately.",
      ],
      claims: ["license", "architecture"],
    },
  ],
} as const;
