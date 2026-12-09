export const portalExperience = {
  summary:
    "The optional portal gives administrators and engineers one sign-in with views tailored to their work.",
  modes: [
    {
      title: "Admin",
      description:
        "Manage workspaces, membership, work sources and spending allowances. Review provider credential custody, model discovery and current model eligibility. Inspect installation-wide usage, quality, drift, governance and recovery. Installation defaults and provider sign-in use supported deployment configuration and headless tools.",
    },
    {
      title: "User",
      description:
        "Follow assigned work through Analyze, Assist and Build. Answer clarification requests, inspect run evidence and review candidates. Authorised engineers can approve an exact candidate and separately request draft publication. Personal views show usage, quality and run history.",
    },
  ],
  identity: [
    "Workspace sign-in is separate from provider credentials. Amazon Cognito is the reference identity provider. Other identity systems must meet the deployment’s identity contract.",
    "Individuals and organisations can use the same workspace model with the optional portal or operate headlessly through the CLI and management API.",
  ],
} as const;
