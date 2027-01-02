// Each positive capability needs its own release evidence. The launch clock is independent.
export const resources = Object.freeze({
  source: "Public source repository",
  downloads: "Product downloads",
  installation: "Installation commands",
  homebrew: "Homebrew",
  packages: "Package-manager distribution",
  containers: "Container images",
  contributing: "Public contribution workflow",
  artifacts: "Release artifacts",
  documentation: "Final product documentation",
  screenshots: "Production portal screenshots",
});

export function resourceAvailability(key, publication) {
  if (!Object.hasOwn(resources, key))
    throw new Error("Unknown public resource.");
  const released = publication.mode === "public-release";
  const channels = new Set(publication.downloads.map((item) => item.channel));
  const approved = {
    source: Boolean(publication.repository),
    downloads: channels.size > 0,
    installation: channels.size > 0,
    homebrew: false,
    packages: channels.has("native"),
    containers: channels.has("container"),
    contributing: Boolean(publication.repository),
    artifacts: channels.size > 0,
    documentation: released && publication.docsVersion === publication.version,
    screenshots: false,
  };
  return {
    label: resources[key],
    available:
      (released || key === "source" || key === "contributing") && approved[key],
  };
}
