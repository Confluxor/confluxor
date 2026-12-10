export const routes = [
  [
    "",
    "Orchestrate AI. Keep engineering in control.",
    "Confluxor coordinates AI models, agents and engineering workflows with governed routing, cost controls and independent verification.",
  ],
  [
    "features/",
    "Features",
    "Explore provider routing, engineering workflows, independent verification, accounting and recovery.",
  ],
  [
    "architecture/",
    "Architecture",
    "How Core, adapters, scheduling, accounting and optional clients fit together.",
  ],
  [
    "getting-started/",
    "Getting started",
    "Choose a headless, optional portal or team setup and prepare a provider route.",
  ],
  [
    "installation/",
    "Installation",
    "Deployment options and the availability of Confluxor installation channels.",
  ],
  [
    "configuration/",
    "Configuration",
    "Configure identity, provider routes, model limits, financial controls and durable storage.",
  ],
  [
    "cli/",
    "CLI",
    "How engineers use the headless client for sessions, tasks, runs, usage and recovery.",
  ],
  [
    "portal/",
    "Portal",
    "Explore Admin and User modes in the optional Confluxor portal.",
  ],
  [
    "security/",
    "Security and governance",
    "Understand workspace authority, protected verification, exact approval and recovery.",
  ],
  [
    "observability/",
    "Observability",
    "Follow execution, resources, measured outcomes, model comparison and drift evidence.",
  ],
  [
    "docs/",
    "Documentation",
    "A curated index of Confluxor architecture, setup, workflow and operations guides.",
  ],
  [
    "roadmap/",
    "Roadmap",
    "V1 governs engineering work from request to deployment. Two planned stages extend that workflow to pull request review and improvements informed by production outcomes.",
  ],
  [
    "contributing/",
    "Contributing",
    "Confluxor licensing, source access and project contribution principles.",
  ],
  [
    "releases/",
    "Releases",
    "Confluxor availability, approved artifacts and public release requirements.",
  ],
];
export const navigation = [
  "features/",
  "architecture/",
  "portal/",
  "docs/",
  "releases/",
];
export function getRoute(path) {
  const route = routes.find(([slug]) => slug === path);
  if (!route) throw new Error("Unknown site route: " + path);
  const [slug, title, description] = route;
  return { slug, title, description };
}
