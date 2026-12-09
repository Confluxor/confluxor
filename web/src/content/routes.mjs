export const routes = [
  [
    "",
    "Engineering orchestration",
    "Provider-independent engineering orchestration with explicit authority, bounded spending and independent verification.",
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
    "Source checkout prerequisites and the status of Orchestrix release channels.",
  ],
  [
    "configuration/",
    "Configuration",
    "Configure identity, provider routes, model limits, financial controls and durable storage.",
  ],
  [
    "cli/",
    "CLI",
    "Explore documented engineer CLI commands for sessions, tasks, runs, usage and recovery.",
  ],
  [
    "portal/",
    "Portal",
    "Explore the intended Admin and User modes of the optional Orchestrix portal.",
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
    "A curated index of Orchestrix architecture, setup, workflow and operations guides.",
  ],
  [
    "roadmap/",
    "Roadmap",
    "Follow the planned work from V06 through packaging, qualification and public V1.",
  ],
  [
    "contributing/",
    "Contributing",
    "Orchestrix licensing, source access and project contribution principles.",
  ],
  [
    "releases/",
    "Releases",
    "Orchestrix availability, approved artifacts and public release requirements.",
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
