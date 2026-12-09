export const portalExperience = {
  status: "V06.1 implementation · acceptance pending",
  summary:
    "The unified portal has one sign-in and two access modes. Native browser, identity-provider and integrated acceptance remain open.",
  modes: [
    {
      title: "Admin",
      mapped:
        "The V06.1 frontend maps workspace membership, assignments, work sources, credits, allowances, quality, incident response and receipt recovery to existing management APIs.",
      pending:
        "System settings provides read-only setup guidance. The V1 target includes installation management, provider and model configuration, agent routing, execution environments, installation-wide finance, governance and operational observability. Those workflows require canonical backend authority.",
      claims: ["portal", "portal-acceptance", "accounting", "observability"],
    },
    {
      title: "User",
      mapped:
        "The frontend maps assigned work, Analyze, Assist and Build, clarification, run investigation, exact approval, separate draft publication, personal usage, quality and draft recovery to existing management APIs.",
      pending:
        "Personal incident and governance projections await backend support. The CLI uses the same server-owned authority, and the headless journey remains part of integrated acceptance.",
      claims: ["portal", "portal-acceptance", "workflow", "publication", "cli"],
    },
  ],
  identity: [
    "Both modes share an in-memory PKCE session. Switching modes clears scoped state and checks current membership again. Admin also checks a scoped management read.",
    "Amazon Cognito is the default reference identity provider. The baseline Worker adapter supports Auth0 configuration. Organisation-managed or in-house providers can be evaluated against the same identity contracts. Real identity-provider qualification remains open, and model credentials stay at the provider boundary.",
    "An individual can begin with one active owner in a provisioned workspace. Teams can use the same model. Individuals and organisations can omit portal assets and use the CLI, configuration or applicable management APIs.",
  ],
} as const;
